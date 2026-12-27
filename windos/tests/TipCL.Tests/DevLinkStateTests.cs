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
