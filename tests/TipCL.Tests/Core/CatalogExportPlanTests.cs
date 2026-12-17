using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogExportPlanTests : IDisposable
{
    private const string Id = "parcel-export", Cap = CatalogExportPlan.Capability, Jar = "a.jar.disabled";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-parcel-").FullName;
    private readonly string _previousRoot = Utils.ROOT;
    private readonly PyDict _original = Config.CONFIG.data.Copy();
    private string Output => Path.Combine(_home, "out");
    private string Profile => Path.Combine(_home, "composition.json");

    public CatalogExportPlanTests()
    {
        Utils.SetRoot(_home);
        Config.CONFIG.Set("instances_dir", "game");
        var instance = new Instance(Instances.RootName());
        instance.Create();
        File.WriteAllText(Path.Combine(instance.path, "mods", Jar), "shared");
        string root = Path.Combine(instance.path, "versions", "V");
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        File.WriteAllText(Path.Combine(root, "V.json"), "{}");
        File.WriteAllText(Path.Combine(root, "tipcl.json"), "{\"isolation\":\"all\"}");
        File.WriteAllText(Path.Combine(root, "mods", Jar), "isolated");
        Directory.CreateDirectory(Path.Combine(root, "saves", "Home"));
        File.WriteAllText(Path.Combine(root, "saves", "Home", "level.dat"), "world");
    }

    public void Dispose()
    {
        Utils.SetRoot(_previousRoot);
        Config.CONFIG.data = _original;
        Directory.Delete(_home, true);
    }

#if WPF_CLIENT_TESTS
    private readonly RpcDispatcher _rpc = new(new BackendApi(new EventBus()));
    private Task<T> Call<T>(string method, PyDict args) => Task.FromResult(Assert.IsType<T>(_rpc.Call(method, args)));
#else
    private async Task<T> Call<T>(string method, PyDict args) =>
        Assert.IsType<T>(await TipCL.App.Common.InProcessApi.Instance.CallAsync<T>(method, args));
#endif

    private PyDict Request(object names, bool batch = false, string kind = "mod") =>
        PyDict.Of("instance", Instances.RootName(), "version", "V", "kind", kind, "dest_dir", Output,
            batch ? "names" : "name", names);

    private static void CheckZip(string file, string entry, string expected)
    {
        using var zip = ZipFile.OpenRead(file);
        using var text = new StreamReader(zip.GetEntry(entry)!.Open());
        Assert.Equal(expected, text.ReadToEnd());
    }

    [Fact]
    public async Task PublisherUsesTheSelectedVersionAndPreservesNamesAndPriorExports()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            Assert.Equal(ReviewedPlan.Expected("catalog-export", "C24D08DE5BB0C29E674B8BA40C09AE55F717F94535735F16AEEFE4AF7DCFFAD1"), CatalogExportPlan.Default.Kind);
            if (!CatalogExportPlan.Default.Available)
            {
                await Assert.ThrowsAsync<ExportError>(() => Call<string>("export_content", Request(Jar)));
                await Assert.ThrowsAsync<ExportError>(() => Call<PyDict>("export_contents", Request(Jar, true)));
                Assert.False(Directory.Exists(Output));
                return;
            }

            Directory.CreateDirectory(Output);
            Assert.Equal(Output, await Call<string>("remember_export_dir", PyDict.Of("path", Output)));
            Assert.Equal(Output, await Call<string>("default_export_dir", new PyDict()));
            string first = await Call<string>("export_content", Request(Jar));
            Assert.Equal(Jar, Path.GetFileName(first));
            Assert.Equal("isolated", File.ReadAllText(first));

            var batch = await Call<PyDict>("export_contents", Request(Jar, true));
            Assert.Equal("a (2).jar.disabled", Path.GetFileName((string)Assert.Single(Py.ListOr(batch.Get("exported")))));
            Assert.Empty(Py.ListOr(batch.Get("failed")));
            var partial = await Call<PyDict>("export_contents", Request(new List<object> { Jar, "missing.jar" }, true));
            Assert.Single(Py.ListOr(partial.Get("exported")));
            Assert.Single(Py.ListOr(partial.Get("failed")));
#if WPF_CLIENT_TESTS
            var wire = ReviewedPlan.ReadDto<TipCL.Models.ExportResult>(PyJson.Dumps(partial));
            Assert.Equal(Output, wire.Dir);
            Assert.Single(wire.Exported);
            var failure = Assert.Single(wire.Failed);
            Assert.Equal("missing.jar", failure.Name);
            Assert.NotEmpty(failure.Error);
#endif
            string existing = Path.Combine(Output, "Home.zip");
            File.WriteAllText(existing, "prior");
            string world = await Call<string>("export_content", Request("Home", kind: "world"));
            Assert.Equal("Home (2).zip", Path.GetFileName(world));
            CheckZip(world, "Home/level.dat", "world");
            Assert.Equal("prior", File.ReadAllText(existing));
        });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("payload")]
    [InlineData("permission")]
    [InlineData("safe")]
    public async Task ReviewedExportZipWorksWithOrWithoutPublisherAndFailsClosedWhenRevoked(string state)
    {
        var first = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(first, _home, manager =>
        {
            ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(_home, Id));
            if (state == "payload")
                File.AppendAllText(Path.Combine(new PluginDirs(_home).PluginDir(Id), PluginManifest.FileName), " ");
            if (state == "permission")
#if WPF_CLIENT_TESTS
                manager.State.Update(Id, r => r.GrantedPermissions.Clear());
#else
                manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
            return Task.CompletedTask;
        });

        var profile = File.ReadAllBytes(Profile);
        var host = new CompositionHost(Profile, safeMode: state == "safe");
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(profile, File.ReadAllBytes(Profile));
            if (state == "safe")
            {
                Assert.Same(CatalogExportPlan.Default, CatalogExportPlan.Current(host));
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                return;
            }
            if (state == "valid")
            {
                Assert.Equal("community." + Id, host.Provider(Cap));
                using (host.Acquire(Cap)) Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                Config.CONFIG.Set("export_dir", _home);
                Directory.CreateDirectory(Output);
                await Call<string>("remember_export_dir", PyDict.Of("path", Output));
                Assert.Equal(_home, Config.CONFIG.Get("export_dir"));
                Assert.NotEqual(_home, await Call<string>("default_export_dir", new PyDict()));
                string one = await Call<string>("export_content", Request(Jar));
                Assert.Equal("Mod-a.jar.disabled.zip", Path.GetFileName(one));
                CheckZip(one, Jar, "isolated");
                var many = await Call<PyDict>("export_contents", Request(new List<object> { Jar, Jar, "absent.jar" }, true));
                var second = (string)Assert.Single(Py.ListOr(many.Get("exported")));
                Assert.Equal("Mod-a.jar.disabled-2.zip", Path.GetFileName(second));
                CheckZip(second, Jar, "isolated");
                Assert.Single(Py.ListOr(many.Get("failed")));
                string world = await Call<string>("export_content", Request("Home", kind: "world"));
                Assert.Equal("World-Home.zip", Path.GetFileName(world));
                CheckZip(world, "Home/level.dat", "world");
                await Assert.ThrowsAsync<ExportError>(() => Call<string>("export_content", Request("../tipcl.json")));
                manager.SetEnabled(Id, false);
            }

            Assert.Contains(Cap, host.Pending);
            Assert.False(CatalogExportPlan.Current(host).Available);
            var before = Directory.GetFiles(_home, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();
            await Assert.ThrowsAsync<ExportError>(() => Call<string>("export_content", Request(Jar)));
            await Assert.ThrowsAsync<ExportError>(() => Call<PyDict>("export_contents", Request(Jar, true)));
            await Assert.ThrowsAsync<ExportError>(() => Call<string>("remember_export_dir", PyDict.Of("path", _home)));
            Assert.Equal(before, Directory.GetFiles(_home, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray());
            host.Select(Cap, null);
            Assert.Same(CatalogExportPlan.Default, CatalogExportPlan.Current(host));
        });
    }

    [Theory]
    [InlineData("\"prefix\": \"Mod-\"", "\"prefix\": \"../\"")]
    [InlineData("\"as\": \"copy\"", "\"as\": \"run\"")]
    [InlineData("\"collision\": \"-{n}\"", "\"collision\": \"../{n}\"")]
    [InlineData("\"rememberDestination\": false", "\"destination\": \"C:\"")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    public void ManifestCannotChoosePathsOrRunCode(string from, string to)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(from, to)));
    }
}
