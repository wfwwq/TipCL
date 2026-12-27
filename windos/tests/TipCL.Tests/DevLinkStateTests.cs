using System;
using System.IO;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class DevLinkStateTests
{
    public sealed class NoOp : ITipCLPlugin { public void Apply(IPluginContext ctx) { } }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SwitchingBetweenOwnedPackageAndDevFolderRequiresExplicitRemoval(bool wasDev)
    {
        using var tools = ExtensionScope.Use(Assembly.Load("TipCL.DevTools"));
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var beforeDirs = PluginAttachments.Dirs;
        var beforeHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        const string id = "link-ownership";
        string Source(string folder, string version)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "node", "main", "index.js")));
            File.WriteAllText(Path.Combine(folder, "index.js"), "// inert " + version);
            return folder;
        }
        try
        {
            string current = Source(wasDev ? Path.Combine(home.Dir, "original-dev") : dirs.PluginDir(id), "1.0.0");
            string proposed = Source(Path.Combine(home.Dir, "replacement"), "2.0.0");
            manager.State.Update(id, r =>
            {
                r.Source = wasDev ? "dev" : "local"; r.DevPath = wasDev ? current : "";
                r.Enabled = false; r.Version = "1.0.0"; r.GrantedPermissions.Add(PluginPermissions.System);
            });
            manager.Discover();
            if (wasDev)
            {
                int fetches = 0;
                manager.Market.FetchJson = _ => { fetches++; return new PyDict(); };
                Assert.Throws<ValueError>(() => manager.Market.InstallFromMarket(null, id));
                Assert.Equal(0, fetches);
            }
            Assert.Throws<ValueError>(() => manager.Market.InstallPackage(null, proposed,
                new PluginMarket.InstallOptions { Source = wasDev ? "local" : "dev" }));
            Assert.Equal(current, manager.Get(id).Dir);
            Assert.Equal("1.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
            Assert.False(manager.State.Get(id).Enabled);
            Assert.Equal("// inert 1.0.0", File.ReadAllText(Path.Combine(current, "index.js")));
            Assert.Equal("// inert 2.0.0", File.ReadAllText(Path.Combine(proposed, "index.js")));
            manager.Market.Uninstall(id, false);
            manager.Discover();
            Assert.True(manager.Get(id) == null);
            Assert.Equal(wasDev, Directory.Exists(current));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(2));
            PluginAttachments.Dirs = beforeDirs;
            PluginHooks.OnError = beforeHook;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RelinkPreservesDisabledChoiceAndDoesNotUnloadOnRejectedSave(bool rejectSave)
    {
        using var tools = ExtensionScope.Use(Assembly.Load("TipCL.DevTools"));
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var beforeDirs = PluginAttachments.Dirs;
        var beforeHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        const string id = "dev-relink";
        string Source(string version)
        {
            string folder = Directory.CreateDirectory(Path.Combine(home.Dir, version)).FullName;
            string dll = Path.GetFileName(typeof(NoOp).Assembly.Location);
            File.Copy(typeof(NoOp).Assembly.Location, Path.Combine(folder, dll));
            File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "dotnet", "assembly", dll, "entryType", typeof(NoOp).FullName)));
            return folder;
        }
        try
        {
            string original = Source("1.0.0"), replacement = Source("2.0.0");
            manager.State.Update(id, r => { r.Source = "dev"; r.Version = "1.0.0"; r.DevPath = original; r.Enabled = rejectSave; });
            manager.Discover();
            manager.LoadEnabled();
            Assert.Equal(rejectSave, manager.Get(id).DotNetLoaded);
            string blocked = dirs.StateFile + ".tmp";
            if (rejectSave) Directory.CreateDirectory(blocked);
            var ex = Record.Exception(() => manager.Market.InstallPackage(null, replacement, new PluginMarket.InstallOptions { Source = "dev" }));
            if (rejectSave) Assert.True(ex is IOException || ex is UnauthorizedAccessException, ex?.ToString());
            else Assert.True(ex == null, ex?.ToString());
            var saved = new PluginStateStore(dirs.StateFile).Get(id);
            Assert.Equal(rejectSave, saved.Enabled);
            Assert.Equal(rejectSave ? original : replacement, saved.DevPath);
            var current = manager.Get(id);
            Assert.NotNull(current);
            Assert.Equal(saved.DevPath, current.Dir);
            Assert.Equal(rejectSave, current.DotNetLoaded);
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(2));
            PluginAttachments.Dirs = beforeDirs;
            PluginHooks.OnError = beforeHook;
        }
    }
}
