using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LauncherStateProjectionTests
{
    private const string Capability = "service.instances";
    private const string Rule = "launcher-state-order";

    private sealed class Backend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }

    [Fact]
    public async Task CurrentStateAndInstanceListUseTheSameReadOnlyInventory()
    {
        string previous = Utils.ROOT;
        var failure = PluginHooks.OnFailure;
        string root = Directory.CreateTempSubdirectory("tipcl-launcher-state-").FullName;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(root, "game"));
            var alpha = Instances.CreateUniqueInstance("Alpha");
            Instances.CreateUniqueInstance("Zulu");
            Config.CONFIG.Set("default_instance", alpha.name);
            Config.CONFIG.Save();

            string version = Path.Combine(alpha.VersionsDir(), "fixture");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, "fixture.json"), """{"id":"fixture","libraries":[]}""");
            File.WriteAllText(Path.Combine(alpha.path, "mods", "enabled.jar"), "inert file");
            File.WriteAllText(Path.Combine(alpha.path, "mods", "disabled.jar.disabled"), "inert file");

            string source = Path.Combine(root, "linked-volume");
            string linkedVersion = Path.Combine(source, "versions", "fixture");
            Directory.CreateDirectory(linkedVersion);
            File.WriteAllText(Path.Combine(linkedVersion, "fixture.json"), """{"id":"fixture","libraries":[]}""");
            string linkedMods = Directory.CreateDirectory(Path.Combine(source, "mods")).FullName;
            File.WriteAllText(Path.Combine(linkedMods, "enabled.jar"), "inert external file");
            File.WriteAllText(Path.Combine(linkedMods, "disabled.jar.disabled"), "inert disabled file");
            string linked = ExternalInstances.Attach(new LauncherCandidate
                { Launcher = "Existing", Root = source, GameDirectory = source, Version = "fixture" });

            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(root));
            var runner = new ToolRunner(new Backend()) { PermissionMode = "plan", Instance = alpha.name };

            async Task Check(string[] order, int linkedCount = 1)
            {
                string[] before = Snapshot(root);
                var listing = Assert.IsType<List<object>>(PyJson.Loads(await runner.RunAsync(
                    new ToolCall("listing", "list_instances", new PyDict()))));
                var state = Assert.IsType<PyDict>(PyJson.Loads(await runner.RunAsync(
                    new ToolCall("state", "get_launcher_state", new PyDict()))));
                Assert.True(state.ContainsKey("instances"), PyJson.Dumps(state));
                var rows = Assert.IsType<List<object>>(state.Get("instances")).Cast<PyDict>().ToArray();
                var listed = listing.Cast<PyDict>().ToArray();
                Assert.Equal(order, listed.Select(r => Py.S(r.Get("name"))));
                Assert.Equal(order, rows.Select(r => Py.S(r.Get("name"))));
                Assert.Equal(alpha.name, state.Get("default_instance"));
                var selected = Assert.Single(rows, r => Py.Truthy(r.Get("is_default")));
                Assert.Equal(alpha.name, selected.Get("name"));
                Assert.Equal(1L, selected.Get("versions"));
                Assert.Equal(1L, selected.Get("mods"));
                var link = Assert.Single(listed, r => Py.S(r.Get("name")) == linked);
                Assert.Equal(source, link.Get("path"));
                Assert.Equal(false, link.Get("is_root"));
                Assert.Equal(linkedCount, Assert.IsType<List<object>>(link.Get("versions")).Count);
                var projected = Assert.Single(rows, r => Py.S(r.Get("name")) == linked);
                Assert.Equal((long)linkedCount, projected.Get("versions"));
                Assert.Equal((long)linkedCount, projected.Get("mods"));
                Assert.Equal(false, projected.Get("is_default"));
                Assert.All(rows.Where(r => Py.S(r.Get("name")) is "game" or "Zulu"), r =>
                {
                    Assert.Equal(0L, r.Get("versions"));
                    Assert.Equal(0L, r.Get("mods"));
                });
                Assert.Equal(before, Snapshot(root));
            }

            string[] stock = { "game", "Alpha", "Zulu", linked };
            await Check(stock);
            string offline = Path.Combine(root, "linked-volume-moved");
            Directory.Move(source, offline);
            await Check(stock, linkedCount: 0);
            Directory.Move(offline, source);
            await Check(stock);

            string package = Path.Combine(root, Rule + ".zip");
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
            using (var entry = new StreamWriter(zip.CreateEntry(PluginManifest.FileName).Open()))
                entry.Write("""
                    {"id":"launcher-state-order","name":"Launcher state order","version":"1.0.0",
                    "runtime":"declarative","permissions":["service.instances"],
                    "contributes":{"providers":[{"capability":"service.instances","order":"descending",
                    "match":"exact","prioritize":[]}]}}
                    """);
            var manager = plugins.Management();
            manager.Entries = () => throw new InvalidOperationException("Local fixture must stay offline.");
            using (var plan = manager.PrepareLocal(package)) manager.Execute(plan);
            Assert.Empty(plugins.StateStore.Get(Rule).GrantedPermissions);
            Assert.Throws<InvalidOperationException>(() => host.Select(Capability, "community." + Rule));
            plugins.ApproveAndEnable(Rule, new[] { Capability });
            Assert.Equal(new[] { Capability }, plugins.StateStore.Get(Rule).GrantedPermissions);
            Assert.False(plugins.Runtime.HostRunning);
            host.Select(Capability, "community." + Rule);
            await Check(new[] { "game", "Zulu", linked, "Alpha" });
            plugins.SetEnabled(Rule, false);
            await Check(stock);
        }
        finally
        {
            PluginHooks.OnFailure = failure;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, recursive: true);
        }
    }

    private static string[] Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(path =>
            Path.GetRelativePath(root, path) + (Directory.Exists(path) ? "/" :
                ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))))
        .OrderBy(item => item, StringComparer.Ordinal).ToArray();
}
