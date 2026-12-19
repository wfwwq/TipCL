using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginViewConfigCommitTests
{
    [Fact]
    public void ReviewedViewSettingCommitsWithItsLivePresentationOrNotAtAll()
    {
        const string id = "view-config-commit";
        const string slot = "slot.launch.news";
        const string owner = "community." + id;
        Assert.False(string.IsNullOrWhiteSpace(TestWriteGuard.IsolationRoot));
        var root = Directory.CreateDirectory(Path.Combine(TestWriteGuard.IsolationRoot, $"view-config-{Guid.NewGuid():N}"));
        var hook = PluginHooks.OnFailure; // A test host installs a process-wide callback.
        try
        {
            var registry = new CompositionHost();
            using var scope = CompositionHost.UseForTests(registry);
            using var host = new PluginHost(new PluginDirs(root.FullName));
            host.Runtime.Locate = _ => throw new InvalidOperationException("The data-only fixture must not look up Node.");
            host.Runtime.HostFactory = (_, _, _) => throw new InvalidOperationException("The data-only fixture must not start a host.");
            using var fallback = registry.RegisterDefault<IPageProvider>(slot, "tipcl.launch.news",
                new PagePresentation("Stock fallback", Array.Empty<PageCard>()));
            var manager = host.Management();
            manager.Entries = () => throw new InvalidOperationException("The local fixture must not look up a package.");
            var source = Directory.CreateDirectory(Path.Combine(root.FullName, "source"));
            File.WriteAllText(Path.Combine(source.FullName, PluginManifest.FileName), """
                {"id":"view-config-commit","version":"1.0.0","runtime":"declarative","permissions":["slot.launch.news"],
                "config":{"showTip":{"type":"boolean","label":"Show tip","default":true}},
                "contributes":{"providers":[{"capability":"slot.launch.news","title":"Fixture","cards":[
                    {"title":"Reading","text":"Permanent content"},
                    {"title":"Tip","text":"Optional content","when":"showTip"}]}]}}
                """);
            using (var plan = manager.PrepareLocal(source.FullName)) manager.Execute(plan);
            Assert.Throws<ValueError>(() => host.SetEnabled(id, true));
            var manifest = host.Info(id).Manifest;
            host.ApproveAndEnable(id, new[] { slot }, host.StateStore.Get(id).ContentHash);
            registry.Select(slot, owner);
            var original = registry.Resolve<IPageProvider>(slot);
            Assert.Equal(2, Assert.IsType<PagePresentation>(original).Cards.Count);

            host.StateStore.Update("view-config-neighbor", r => r.Config["keep"] = true);
            string file = host.Dirs.StateFile;
            byte[] before = File.ReadAllBytes(file);
            var change = PyDict.Of("showTip", false);
            using (registry.Acquire(slot))
                Assert.Throws<ValueError>(() => host.SaveRunningViewConfig(id, manifest, change));
            Unchanged();

            // Simulate an ordinary write failure using only our own isolated temporary state path.
            var unavailable = Directory.CreateDirectory(file + ".tmp");
            try
            {
                var failure = Record.Exception(() => host.SaveRunningViewConfig(id, manifest, change));
                Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
            }
            finally { unavailable.Delete(); }
            Unchanged();

            Assert.Throws<ValueError>(() => host.SaveRunningViewConfig(id, manifest, PyDict.Of("other", false)));
            Assert.Throws<ValueError>(() => host.SaveRunningViewConfig(id, manifest, PyDict.Of("showTip", "false")));
            Unchanged();

            string installed = Path.Combine(host.Dirs.PluginDir(id), PluginManifest.FileName);
            string verified = File.ReadAllText(installed);
            File.AppendAllText(installed, "\n");
            try { Assert.Throws<ValueError>(() => host.SaveRunningViewConfig(id, manifest, change)); }
            finally { File.WriteAllText(installed, verified); }
            Unchanged();

            host.SaveRunningViewConfig(id, manifest, change);
            Assert.Single(Assert.IsType<PagePresentation>(registry.Resolve<IPageProvider>(slot)).Cards);
            var reloaded = new PluginStateStore(file);
            Assert.Equal(false, reloaded.Get(id).Config.Get("showTip"));
            Assert.Equal(true, reloaded.Get("view-config-neighbor").Config.Get("keep"));
            Assert.Equal(new[] { slot }, reloaded.Get(id).GrantedPermissions);
            Assert.False(host.Runtime.HostRunning);

            void Unchanged()
            {
                Assert.Equal(before, File.ReadAllBytes(file));
                Assert.Same(original, registry.Resolve<IPageProvider>(slot));
                Assert.False(host.StateStore.Get(id).Config.ContainsKey("showTip"));
            }
        }
        finally
        {
            PluginHooks.OnFailure = hook;
            root.Delete(recursive: true);
        }
    }
}
