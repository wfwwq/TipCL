using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.Tests.App;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class VersionBrowsePlanTests
{
    private const string Id = "rule-versions", Cap = "service.download.versions";
    private const string Pin = "2D7593ACD0666F322D1B40073938040C23310106C4F8D6E59DF6C18221C71EF2";
    private const string Snapshot = "1.20.4-pre1";
    private const string SnapshotUrl = "https://piston-meta.mojang.com/test/manifest-snapshot.json";
    private const string Feed = """
        {"versions":[
          {"id":"1.20.1","type":"release","releaseTime":"2023-01-01","url":"https://example.invalid/alpha"},
          {"id":"1.20.3","type":"release","releaseTime":"2023-03-01","url":"https://example.invalid/beta"},
          {"id":"1.20.4-pre1","type":"snapshot","releaseTime":"2023-04-01",
                "url":"https://piston-meta.mojang.com/test/manifest-snapshot.json"},
          {"id":"a1","type":"old_alpha","releaseTime":"2010-07-01","url":"https://example.invalid/archive"},
          {"id":"1.20.2","type":"release","releaseTime":"2023-02-01","url":"https://example.invalid/second"}
        ]}
        """;

    private static async Task<string[]> Browse(bool refresh = false)
    {
        string method = refresh ? "fetch_version_list" : "get_version_list";
#if WPF_CLIENT_TESTS
        var api = new RpcDispatcher(new BackendApi(new EventBus()));
        var rows = Assert.IsType<List<object>>(await Task.Run(() => api.Call(method, new PyDict())));
        return rows.Select(row => Assert.IsType<string>(Assert.IsType<PyDict>(row).Get("version"))).ToArray();
#else
        var data = await InProcessApi.Instance.CallAsync<PyDict>(method);
        return Assert.IsType<PyDict>(data).Keys.ToArray();
#endif
    }

#if !WPF_CLIENT_TESTS
    private sealed class ApiBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default) =>
            InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }
#endif

    private static async Task<object> SearchTool(PyDict args)
    {
#if WPF_CLIENT_TESTS
        return await Task.Run(() => Tools.ExecuteTool(new BackendApi(new EventBus()), "search_versions", args));
#else
        var call = new ToolCall("browse", "search_versions", args);
        string text = await new ToolRunner(new ApiBackend()) { PermissionMode = "default" }.RunAsync(call);
        Assert.Equal(ToolCallStatus.COMPLETED, call.status);
        return PyJson.Loads(text);
#endif
    }

    private static async Task<string[]> Search(string query, string kind)
    {
        var result = await SearchTool(PyDict.Of("query", query, "kind", kind));
        if (result is "没有匹配版本") return Array.Empty<string>();
        return Assert.IsType<List<object>>(result).Select(row => Assert.IsType<string>(Assert.IsType<PyDict>(row).Get("version"))).ToArray();
    }

    private static string Seed(string root)
    {
        Utils.SetRoot(root);
        Config.Reset();
        Config.CONFIG.Set("download_source", "official");
        string cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(cache);
        string file = Path.Combine(cache, "version_manifest.json");
        Utils.WriteJson(file, PyJson.Loads(Feed));
        Utils.WriteJson(Path.Combine(cache, "version_manifest.meta"), PyDict.Of("fetched_at", Py.Time()));
        return file;
    }

    [Fact]
    public async Task ReviewedCatalogCanVetoANearestReleaseButCannotChangeAnExactManifestRecord()
    {
        const string id = "strict-version-match", cap = "service.catalog";
        var home = Directory.CreateTempSubdirectory("tipcl-catalog-match-");
        string original = Utils.ROOT;
        try
        {
            var file = Seed(home.FullName);
            var pristine = File.ReadAllBytes(file);
            var host = new CompositionHost();
            await ReviewedPlan.WithManager(host, home.FullName, manager =>
            {
                Assert.Equal("1.20.3", Manifest.ResolvePlayableVersion(null, "1.20.8"));
                ReviewedPlan.Install(manager, host, id, cap, ReviewedPlan.Package(home.FullName, id));
                Assert.Null(Manifest.ResolvePlayableVersion(null, "1.20.8"));
                Assert.Equal("1.20.2", Manifest.ResolvePlayableVersion(null, "1.20.2"));
                Assert.Equal("1.20.2", Manifest.ResolvePlayableVersion(null, "1.20.2-forge"));
                var row = (PyDict)Manifest.ListRemoteVersions(null)[Snapshot];
                Assert.Equal(SnapshotUrl, row.Get("url"));
                manager.SetEnabled(id, false);
                Assert.Contains(cap, host.Pending);
                Assert.Null(Manifest.ResolvePlayableVersion(null, "1.20.8"));
                host.Select(cap, null);
                Assert.Equal("1.20.3", Manifest.ResolvePlayableVersion(null, "1.20.8"));
                Assert.Equal(pristine, File.ReadAllBytes(file));
                return Task.CompletedTask;
            });
        }
        finally { Utils.SetRoot(original); Config.Reset(); home.Delete(true); }
    }

    [Theory]
    [InlineData("\"no-nearest-release\"", "\"allow-any\"")]
    [InlineData("\"no-nearest-release\"", "\"no-nearest-release\", \"url\": \"https://example.invalid\"")]
    [InlineData("\"no-nearest-release\"", "\"no-nearest-release\", \"version\": \"1.20.3\"")]
    [InlineData("\"declarative\"", "\"node\"")]
    public void CatalogAdapterCannotSupplyVersionsEndpointsOrCode(string from, string to)
    {
        var text = File.ReadAllText(ReviewedPlan.Sample("strict-version-match"));
        Assert.Contains(from, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(from, to)));
    }

    [Fact]
    public async Task ReviewedVanillaBrowseChangesActualApiAndAiWithoutRewritingInstallManifest()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-browse-");
        string original = Utils.ROOT;
        try
        {
            string file = Seed(home.FullName);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var replay = new LoaderInventoryTests.Replay(url =>
                url == SnapshotUrl ? "{\"id\":\"1.20.4-pre1\",\"libraries\":[]}" :
                url.EndsWith("/versions/loader/1.20.1", StringComparison.Ordinal) ?
                    """[{"loader":{"version":"0.16.2","stable":true}},{"loader":{"version":"0.15.11","stable":true}}]""" : Feed);
            var pristine = SHA256.HashData(File.ReadAllBytes(file));
            var host = new CompositionHost();
            var publisher = ReviewedPlan.Expected("version-browse", Pin) == "publisher";
            var plain = new[] { "1.20.1", "1.20.3", Snapshot, "a1", "1.20.2" };
            var normal = new[] { Snapshot, "1.20.3", "1.20.2", "1.20.1", "a1" };
            await ReviewedPlan.WithManager(host, home.FullName, async manager =>
            {
                Assert.Equal(publisher ? normal : plain, await Browse());
                Assert.Equal(new[] { Snapshot }, await Search("PRE1", "snapshot"));
                Assert.Empty(replay.Requests);
                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(home.FullName, Id));
                Assert.Equal(new[] { "1.20.1", "1.20.2", "1.20.3" }, await Browse());
                Assert.Equal(new[] { "1.20.1", "1.20.2" }, await Search("1.20", "all"));
                Assert.Empty(await Search("pre1", "snapshot"));
                Assert.Equal(pristine, SHA256.HashData(File.ReadAllBytes(file)));
                Assert.Equal(Snapshot, Manifest.GetVersionJson(new DownloadManager(token: deadline.Token), Snapshot).Get("id"));
                Assert.Equal(SnapshotUrl, Assert.Single(replay.Requests));
                Assert.Equal(new[] { "1.20.1", "1.20.2", "1.20.3" }, await Browse(refresh: true));
                Assert.Equal(2, replay.Requests.Count);
                var loader = Assert.IsType<PyDict>(await SearchTool(PyDict.Of(
                    "query", "1.20.1", "kind", "release", "loader", "FaBrIc")));
                Assert.Equal("1.20.1", loader.Get("mc_version"));
                Assert.Equal("fabric", loader.Get("loader"));
                Assert.Equal(new[] { "0.16.2", "0.15.11" }, Assert.IsType<List<object>>(loader.Get("versions")));
                Assert.Equal(3, replay.Requests.Count);
                Assert.EndsWith("/versions/loader/1.20.1", replay.Requests.Last());
                Assert.Equal(pristine, SHA256.HashData(File.ReadAllBytes(file)));
                manager.SetEnabled(Id, false);
                Assert.Contains(Cap, host.Pending);
                Assert.Equal(plain, await Browse());
                Assert.Equal(new[] { Snapshot }, await Search("PRE1", "snapshot"));
                host.Select(Cap, null);
                Assert.Equal(publisher ? normal : plain, await Browse());
            });
        }
        finally { Utils.SetRoot(original); Config.Reset(); home.Delete(true); }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("permission")]
    [InlineData("payload")]
    [InlineData("safe")]
    public async Task ColdBrowseUsesOnlyAReviewedReceiptAndNeverChangesTheSavedChoice(string state)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-version-receipt-");
        string original = Utils.ROOT;
        try
        {
            Seed(home.FullName);
            string profile = Path.Combine(home.FullName, "composition.json");
            var first = new CompositionHost(profile);
            await ReviewedPlan.WithManager(first, home.FullName, manager =>
            {
                ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(home.FullName, Id));
                if (state == "permission")
                {
#if WPF_CLIENT_TESTS
                    manager.State.Update(Id, record => record.GrantedPermissions.Clear());
#else
                    manager.StateStore.Update(Id, record => record.GrantedPermissions.Clear());
#endif
                }
                return Task.CompletedTask;
            });
            if (state == "payload")
                File.AppendAllText(Path.Combine(new PluginDirs(home.FullName).PluginDir(Id), PluginManifest.FileName), " ");
            byte[] selection = File.ReadAllBytes(profile);
            bool official = ReviewedPlan.Expected("version-browse", Pin) == "publisher";
            bool safe = state == "safe";
            var trusted = official && safe
                ? new[] { Snapshot, "1.20.3", "1.20.2", "1.20.1", "a1" }
                : new[] { "1.20.1", "1.20.3", Snapshot, "a1", "1.20.2" };
            var cold = new CompositionHost(profile, safeMode: safe);
            await ReviewedPlan.WithManager(cold, home.FullName, async manager =>
            {
                Assert.Equal(trusted, await Browse());
#if WPF_CLIENT_TESTS
                manager.Discover();
#endif
                manager.LoadEnabled();
                var expected = state == "valid" ? new[] { "1.20.1", "1.20.2", "1.20.3" } : trusted;
                Assert.Equal(expected, await Browse());
                Assert.Equal(state == "valid", cold.Provider(Cap) == "community." + Id);
                Assert.Equal(state == "permission" || state == "payload", cold.Pending.Contains(Cap));
                Assert.Equal(selection, File.ReadAllBytes(profile));
            });
        }
        finally { Utils.SetRoot(original); Config.Reset(); home.Delete(true); }
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task SelectionAndRevocationUpdateTheMountedDownloadList() => TestApp.RunAsync(async () =>
    {
        var home = Directory.CreateTempSubdirectory("tipcl-browse-ui-");
        string original = Utils.ROOT;
        try
        {
            Seed(home.FullName);
            await using var replay = new LoaderInventoryTests.Replay(_ => Feed);
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var manager = new PluginHost(new PluginDirs(home.FullName));
            try
            {
                var page = new DownloadPage();
                var window = new Window { Width = 900, Height = 640, Content = page };
                window.Show();
                page.ShellAttach(null);
                window.UpdateLayout();
                try
                {
                    var list = Assert.Single(page.GetVisualDescendants().OfType<ListBox>());
                    Button Filter(string label) => Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                        b => b.Content is TextBlock t && t.Text == I18nCore.Tr(label));
                    void Pick(string label) => Filter(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    async Task WaitFor(Func<bool> condition)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        while (!condition()) await Task.Delay(10, timeout.Token);
                    }
                    Pick("快照");
                    await WaitFor(() => list.Items.Count == 1);
                    Assert.Equal(Snapshot, Assert.IsType<DownloadPage.VersionRow>(list.Items[0]).Version);
                    ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(home.FullName, Id));
                    Pick("正式版");
                    await WaitFor(() => list.Items.Count == 3);
                    Assert.Equal("1.20.1", Assert.IsType<DownloadPage.VersionRow>(list.Items[0]).Version);
                    Pick("快照");
                    Assert.Empty(list.Items);
                    manager.SetEnabled(Id, false);
                    await WaitFor(() => list.Items.Count == 1);
                    Assert.Equal(Snapshot, Assert.IsType<DownloadPage.VersionRow>(list.Items[0]).Version);
                }
                finally { page.ShellDetach(); window.Close(); }
            }
            finally { TipCL.Presentation.DesktopPages.Shutdown(); }
        }
        finally { Utils.SetRoot(original); Config.Reset(); home.Delete(true); }
    });
#endif

    [Theory]
    [InlineData("\"release\"", "\"nightly\"")]
    [InlineData("\"release\"", "\"release\", \"release\"")]
    [InlineData("\"release\"", "")]
    [InlineData("\"oldest\"", "\"fetch\"")]
    [InlineData("\"aiLimit\": 2", "\"aiLimit\": 21")]
    [InlineData("\"aiLimit\": 2", "\"aiLimit\": 2.5")]
    [InlineData("\"aiLimit\": 2", "\"url\": \"https://example.invalid\"")]
    [InlineData("\"declarative\"", "\"node\"")]
    public void OnlyBoundedVersionDisplayRulesAreAdmitted(string from, string to)
    {
        var text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(from, to)));
    }
}
