using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
#if WPF_CLIENT_TESTS
using System.Diagnostics;
#else
using TipCL.App.Common;
#endif
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class ModpackExportPolicyTests
{
    private const string Id = "rule-modpack-export", Cap = ModpackExportPolicy.Capability;
    private sealed class Offline : IModpackSource
    {
        public PyDict? ModrinthVersionByHash(string sha1) => null;
        public Dictionary<long, PyDict> CurseForgeMatches(IList<long> fingerprints) => new();
        public Dictionary<string, PyDict> CurseForgeMods(IList<string> ids) => new();
#if !WPF_CLIENT_TESTS
        public List<object> SearchModrinth(string query, string mc, string loader, string? category, int limit) => throw new NotSupportedException();
        public PyDict? ModrinthLatestVersion(string project, string mc, string loader) => throw new NotSupportedException();
        public Dictionary<string, PyDict> ModrinthProjects(IList<string> ids) => throw new NotSupportedException();
#endif
    }

    private static async Task<string> ExportThroughDesktop(string instance, string file, string format)
    {
#if WPF_CLIENT_TESTS
        var bus = new EventBus();
        var rpc = new RpcDispatcher(new BackendApi(bus)); // TestIsolation suppresses authentication warmup.
        using var events = bus.Subscribe();
        try
        {
            string id = Assert.IsType<string>(rpc.Call("export_modpack", PyDict.Of("instance", instance, "dest", file, "format", format)));
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10))
                if (events.TryTake(out var ev, 100) && ev.Get("event") is "finished" &&
                    ev.Get("data") is PyDict row && Equals(row.Get("task_id"), id))
                {
                    Assert.True(Py.Truthy(row.Get("success")), Py.S(row.Get("message")));
                    return file;
                }
            throw new TimeoutException("No WPF export task result: " + id);
        }
        finally { bus.Unsubscribe(events); }
#else
        string id = Assert.IsType<string>(await InProcessApi.Instance.CallAsync<string>("export_modpack",
            new { instance, dest = file, format }));
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (!File.Exists(file) || TaskStore.Get(id)?.Success != true) await Task.Delay(20, timeout.Token);
            return file;
        }
        finally { TaskStore.Remove(id); }
#endif
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("changed-payload")]
    [InlineData("revoked-grant")]
    [InlineData("safe")]
    public async Task ColdApprovedModpackRulesChangeRealFormatsAndFailClosedWithoutStock(string state)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-modpack-rules-").FullName;
        string previous = Utils.ROOT;
        var config = Config.CONFIG.data.Copy();
        var previousSource = ModpackSources.Factory;
        try
        {
            Utils.SetRoot(home);
            Config.CONFIG.Set("instances_dir", Path.Combine(home, "game"));
            var inst = new Instance(Instances.RootName());
            inst.Create();
            const string versionId = "fabric-loader-0.15.11-1.20.1";
            string versionDir = Path.Combine(inst.path, "versions", versionId);
            Directory.CreateDirectory(versionDir);
            File.WriteAllText(Path.Combine(versionDir, versionId + ".json"), "{\"id\":\"" + versionId + "\"}");
            foreach (string dir in ExportPack.OVERRIDE_DIRS)
            {
                string path = Path.Combine(inst.path, dir);
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "fixture.txt"), new string('x', 12000));
            }
            File.WriteAllText(Path.Combine(inst.path, "mods", "fixture.jar"), "unknown source");
            var source = new Offline();
            ModpackSources.Factory = () => source;
            ModpackDistribution.ClearCache();
            string profile = Path.Combine(home, "composition.json");
            string expectation = ReviewedPlan.Expected("modpack-export",
                "B8305901878B6FF846673DB8378A452FFD1E12407F5C37787240788DD7751E0D");
            var first = new CompositionHost(profile);
            await ReviewedPlan.WithManager(first, home, manager =>
            {
                Assert.Equal(expectation, ModpackExportPolicy.Current(first).Kind);
                ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(home, Id));
                if (state == "changed-payload")
                    File.AppendAllText(Path.Combine(new PluginDirs(home).PluginDir(Id), PluginManifest.FileName), " ");
                if (state == "revoked-grant")
#if WPF_CLIENT_TESTS
                    manager.State.Update(Id, r => r.GrantedPermissions.Clear());
#else
                    manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
                return Task.CompletedTask;
            });

            var recorded = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile, safeMode: state == "safe");
            await ReviewedPlan.WithManager(cold, home, async manager =>
            {
#if WPF_CLIENT_TESTS
                manager.Discover();
#endif
                manager.LoadEnabled();
                Assert.Equal(recorded, File.ReadAllBytes(profile));
                string output = Path.Combine(home, "exports");
                string PathFor(string name, string format) => Path.Combine(output, name + ModpackExport.Extension(format));
                void AssertOff()
                {
                    Assert.Throws<ModpackError>(() => ExportPack.Export(inst, PathFor("off", "mrpack"), "mrpack", false));
                    Assert.Throws<ModpackError>(() => ExportPack.Export(inst, PathFor("off", "curseforge"), "curseforge", false));
                }

                if (state == "safe")
                {
                    Assert.DoesNotContain(cold.Describe(), e => e.IsAdapter);
                    Assert.Equal(expectation, ModpackExportPolicy.Current(cold).Kind);
                    return;
                }
                if (state == "valid")
                {
                    Assert.Equal("community." + Id, cold.Provider(Cap));
                    foreach (var (format, include, index) in new[] { ("mrpack", "resourcepacks", "modrinth.index.json"), ("curseforge", "shaderpacks", "manifest.json") })
                    {
                        string file = await ExportThroughDesktop(inst.name, PathFor(format, format), format);
                        using var zip = ZipFile.OpenRead(file);
                        using var manifest = new StreamReader(zip.GetEntry(index)!.Open());
                        var document = Assert.IsType<PyDict>(PyJson.Loads(manifest.ReadToEnd()));
                        if (format == "curseforge")
                        {
                            Assert.Equal("minecraftModpack", document.Get("manifestType"));
                            Assert.Equal("1.20.1", Py.D(document.Get("minecraft")).Get("version"));
                        }
                        else Assert.Equal("1.20.1", Py.D(document.Get("dependencies")).Get("minecraft"));
                        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("overrides/mods/", StringComparison.Ordinal));
                        var member = Assert.Single(zip.Entries, e => e.FullName.StartsWith("overrides/", StringComparison.Ordinal));
                        Assert.Equal("overrides/" + include + "/fixture.txt", member.FullName);
                        if (format == "mrpack") Assert.Equal(member.Length, member.CompressedLength);
                        else Assert.True(member.CompressedLength < member.Length);
                    }

                    // Change the actual mounted policy during public export planning.
                    // The completed archive may not be published using the revoked choice.
                    var options = new ModpackExportOptions { Source = source, CheckDistribution = false, AllowBundledJars = true };
                    bool revoked = false;
                    string revokedPath = PathFor("revoked", "mrpack");
                    Assert.Throws<ModpackError>(() => ModpackExport.Export(inst, revokedPath, options, onNote: (_, _, _) =>
                    {
                        if (!revoked) { revoked = true; manager.SetEnabled(Id, false); }
                    }));
                    Assert.True(revoked);
                    Assert.False(File.Exists(revokedPath));
                    Assert.Empty(Directory.GetFiles(output, "*.part"));
                }
                Assert.Contains(Cap, cold.Pending);
                AssertOff();
                if (state != "valid") Assert.False(Directory.Exists(output));
                cold.Select(Cap, null);
                Assert.Equal(expectation, ModpackExportPolicy.Current(cold).Kind);
                if (expectation == "off") AssertOff();
                else
                {
                    using var official = ZipFile.OpenRead(ExportPack.Export(inst, PathFor("official", "mrpack"), "mrpack", false));
                    Assert.NotNull(official.GetEntry("overrides/config/fixture.txt"));
                    Assert.NotNull(official.GetEntry("overrides/mods/fixture.jar"));
                }
            });
        }
        finally
        {
            ModpackSources.Factory = previousSource;
            ModpackDistribution.ClearCache();
            Utils.SetRoot(previous);
            Config.CONFIG.data = config;
            Directory.Delete(home, true);
        }
    }

    [Fact]
    public async Task AnInFlightExportHoldsTheLeaseAndRefusesAProviderSwitch()
    {
        string home = Directory.CreateTempSubdirectory("tipcl-modpack-lease-").FullName;
        string previous = Utils.ROOT;
        var config = Config.CONFIG.data.Copy();
        var previousSource = ModpackSources.Factory;
        try
        {
            Utils.SetRoot(home);
            Config.CONFIG.Set("instances_dir", Path.Combine(home, "game"));
            var inst = new Instance(Instances.RootName());
            inst.Create();
            const string versionId = "fabric-loader-0.15.11-1.20.1";
            string versionDir = Path.Combine(inst.path, "versions", versionId);
            Directory.CreateDirectory(versionDir);
            File.WriteAllText(Path.Combine(versionDir, versionId + ".json"), "{\"id\":\"" + versionId + "\"}");
            Directory.CreateDirectory(Path.Combine(inst.path, "resourcepacks"));
            File.WriteAllText(Path.Combine(inst.path, "resourcepacks", "fixture.txt"), "pack");
            Directory.CreateDirectory(Path.Combine(inst.path, "mods"));
            File.WriteAllText(Path.Combine(inst.path, "mods", "fixture.jar"), "offline fixture");
            ModpackSources.Factory = () => new Offline();
            ModpackDistribution.ClearCache();

            var host = new CompositionHost(Path.Combine(home, "composition.json"));
            await ReviewedPlan.WithManager(host, home, manager =>
            {
                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(home, Id));
                string output = Path.Combine(home, "lease.mrpack");
                bool probed = false;
                ExportPack.Export(inst, output, "mrpack", true, null, (_, _, _) =>
                {
                    if (probed) return;
                    Assert.False(File.Exists(output), "the switch must be attempted before publication");
                    Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                    Assert.Equal("community." + Id, host.Provider(Cap));
                    probed = true;
                });

                Assert.True(probed);
                using (var zip = ZipFile.OpenRead(output))
                {
                    Assert.NotNull(zip.GetEntry("overrides/resourcepacks/fixture.txt"));
                    Assert.Null(zip.GetEntry("overrides/mods/fixture.jar"));
                }
                host.Select(Cap, null);
                Assert.Equal("tipcl.modpack.export", host.Provider(Cap));
                host.Select(Cap, "community." + Id);
                Assert.Equal("community." + Id, host.Provider(Cap));
                return Task.CompletedTask;
            });
        }
        finally
        {
            ModpackSources.Factory = previousSource;
            ModpackDistribution.ClearCache();
            Utils.SetRoot(previous);
            Config.CONFIG.data = config;
            Directory.Delete(home, true);
        }
    }

    [Theory]
    [InlineData("\"store\"", "\"run\"")]
    [InlineData("\"resourcepacks\"", "\"../outside\"")]
    [InlineData("\"bundleJars\": false", "\"destination\": \"output\"")]
    [InlineData("\"bundleJars\": false", "\"bundleJars\": false, \"allowUnlicensed\": true")]
    public void ModpackRulesCannotChoosePathsOrConsent(string original, string replacement)
    {
        string manifest = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(original, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(original, replacement)));
    }
}
