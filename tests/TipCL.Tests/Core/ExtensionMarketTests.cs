using System.Net;
using System.Net.Http;
using System.Text.Json;
using TipCL.Core.Plugins;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed partial class ExtensionPackTests
{
    private static byte[] Index(ExtensionPack pack, long size, string tag = "", bool preview = false) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, target = ExtensionPack.Target, repository = "wfwwq/TipCL",
            releaseTag = tag, preview, runId = "12345",
            packs = new[] { new { id = pack.Id, version = pack.Version, hostApi = pack.HostApi,
                sha256 = pack.Sha256, file = pack.FileName, size } }
        });

    [Fact]
    public async Task SelectingCatalogDoesNotInstallAndOnlyPinnedBytesCanBeInstalled()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        var data = Index(pack, new FileInfo(path).Length);
        var market = new ExtensionMarket(store, data, () => throw new Exception("No HTTP permitted"));
        Assert.True(market.Available);
        Assert.Null(market.DownloadUri(pack));
        Assert.Equal("https://github.com/wfwwq/TipCL/actions/runs/12345", market.BuildUrl);
        Assert.Single(market.Search("wallpaper"));
        Assert.Single(market.Search("壁纸"));
        Assert.Empty(market.Search("unknown"));
        var catalog = Path.Combine(_home, market.CatalogFile);
        var archive = Path.Combine(_home, pack.FileName);
        File.Copy(path, archive);
        File.WriteAllText(catalog, "{\"url\":\"https://example.invalid\"}");
        Assert.Throws<InvalidDataException>(() => market.Connect(catalog));
        Assert.False(market.Connected);
        File.WriteAllBytes(catalog, data);
        market.Connect(catalog);
        Assert.False(store.Status(pack.Id).Installed);
        var next = new ExtensionMarket(store, data);
        Assert.True(next.Connected);
        Assert.True(next.OfflineReady);
        File.Delete(archive);
        Assert.True(next.Connected);
        Assert.False(next.OfflineReady);
        Assert.Throws<InvalidDataException>(() => next.Connect(catalog));
        Assert.True(next.Connected);
        File.Copy(path, archive);
        Assert.True(next.OfflineReady);
        File.AppendAllText(catalog, " ");
        await Assert.ThrowsAsync<InvalidDataException>(() => next.InstallAsync(pack.Id));
        File.WriteAllBytes(catalog, data);
        File.AppendAllText(archive, "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => next.InstallAsync(pack.Id));
        File.Copy(path, archive, true);
        await next.InstallAsync(pack.Id);
        Assert.True(store.Status(pack.Id).Installed);
        Assert.False(store.Status(pack.Id).Enabled);
        next.Disconnect();
        Assert.False(market.Connected);
        Assert.True(store.Status(pack.Id).Installed);
        Assert.True(File.Exists(archive));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyCompiledOfficialOriginsCanServeAnOptInDownload(bool preview)
    {
        var (pack, path) = Fixture();
        var bytes = File.ReadAllBytes(path);
        var store = Open(pack);
        var index = Index(pack, bytes.Length, preview ? "" : "v" + AppInfo.APP_VERSION, preview);
        var calls = new List<Uri>();
        var market = new ExtensionMarket(store, index, () => new FakeSource(url =>
        {
            calls.Add(url);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));
        Assert.Single(market.Search("TipCL"));
        Assert.Empty(calls);
        string expected = preview
            ? "https://raw.githubusercontent.com/wfwwq/TipCL-market/extension-previews/sha256/" + pack.Sha256 + ".tipclx"
            : "https://github.com/wfwwq/TipCL/releases/download/v" + AppInfo.APP_VERSION + "/" + pack.FileName;
        Assert.Equal(expected, market.DownloadUri(pack)!.AbsoluteUri);
        Assert.Empty(calls);
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id, allowDownload: false));
        Assert.Empty(calls);
        await market.InstallAsync(pack.Id);
        Assert.Equal(expected, Assert.Single(calls).AbsoluteUri);
        Assert.False(store.Status(pack.Id).Enabled);
        Assert.False(new ExtensionMarket(store, Index(pack, bytes.Length, "../evil")).Available);
    }

    [Theory]
    [InlineData("https://github.com.attacker.invalid/file")]
    [InlineData("http://release-assets.githubusercontent.com/asset")]
    [InlineData("https://release-assets.githubusercontent.com:8443/asset")]
    [InlineData("https://user@objects.githubusercontent.com/asset")]
    [InlineData("/local")]
    public async Task ExternalOrNonHttpsRedirectNeverReceivesARequest(string destination)
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        var count = 0;
        var market = new ExtensionMarket(store, Index(pack, new FileInfo(path).Length, "v" + AppInfo.APP_VERSION), () =>
            new FakeSource(_ =>
            {
                count++;
                return new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri(destination, UriKind.RelativeOrAbsolute) }
                };
            }));
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.Equal(1, count);
        Assert.False(store.Status(pack.Id).Installed);
    }

    [Fact]
    public async Task DamagedRemoteResponseDoesNotOverwritePreviousPackageOrConsent()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        store.Install(path);
        store.SetEnabled(pack.Id, true);
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        var market = new ExtensionMarket(store, Index(pack, bytes.Length, "v" + AppInfo.APP_VERSION), () =>
            new FakeSource(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.True(store.Status(pack.Id).Enabled);
        Assert.NotNull(Open(pack).Active(pack.Id));
    }

    [Fact]
    public async Task MissingOrMalformedCatalogNeverTriggersAnOnlineFallback()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        var length = new FileInfo(path).Length;
        foreach (byte[] bad in new[] { Bytes("{"), Bytes("{}"), Bytes("[]"), Index(pack, length, "v0.0.0") })
        {
            var invalid = new ExtensionMarket(store, bad);
            Assert.False(invalid.Available);
            Assert.Null(invalid.DownloadUri(pack));
            Assert.Single(invalid.Listings);
        }
        var data = Index(pack, length, preview: true);
        var market = new ExtensionMarket(store, data, () => throw new Exception("unexpected download"));
        var catalog = Path.Combine(_home, market.CatalogFile);
        File.Copy(path, Path.Combine(_home, pack.FileName));
        File.WriteAllBytes(catalog, data);
        market.Connect(catalog);
        Assert.True(market.OfflineReady);
        File.Delete(catalog);
        Assert.True(market.Connected);
        Assert.False(market.OfflineReady);
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.False(store.Status(pack.Id).Installed);
        market.Disconnect();
        Assert.False(market.Connected);
    }

    [Fact]
    public async Task PinnedReleaseUsesOptedInGitHubThenConfiguredCnbOnlyAfterOutage()
    {
        var (pack, path) = Fixture(version: "1.0.1");
        byte[] bytes = File.ReadAllBytes(path);
        var calls = new List<Uri>();
        var rows = PluginMarket.DefaultMirrors();
        Assert.Empty(PluginMarket.PackMirrors("v1.4.0", pack, rows));
        var github = rows.Single(x => x.Id == PluginMarket.PackGitHub);
        github.Enabled = true;
        github.RawPrefix = "https://wrong.invalid/";
        var cnb = rows.Single(x => x.Id == PluginMarket.PackCnb);
        cnb.Enabled = true;
        cnb.RawPrefix = "https://cnb.cool/public-org/TipCL-market";
        var store = Open(pack);
        var market = new ExtensionMarket(store, Index(pack, bytes.Length, "v" + AppInfo.APP_VERSION), () =>
            new FakeSource(url =>
            {
                calls.Add(url);
                return calls.Count == 1 ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : calls.Count == 2 ? throw new HttpRequestException("connection unavailable")
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }), () => rows);

        await market.InstallAsync(pack.Id);
        string tag = "v" + AppInfo.APP_VERSION + "/";
        Assert.Equal(new[]
        {
            "https://github.com/wfwwq/TipCL/releases/download/" + tag + pack.FileName,
            "https://raw.githubusercontent.com/wfwwq/TipCL-market/main/official/" + tag + pack.FileName,
            "https://cnb.cool/public-org/TipCL-market/-/git/raw/main/official/" + tag + pack.FileName
        }, calls.Select(u => u.AbsoluteUri));
        Assert.True(store.Status(pack.Id).Installed);
        Assert.False(store.Status(pack.Id).Enabled);
    }

    [Fact]
    public void LegacyV140PacksUseThePublishedLegacyFolderOnlyForThatVersion()
    {
        var (pack, _) = Fixture(version: "1.0.0");
        var rows = PluginMarket.DefaultMirrors();
        rows.Single(x => x.Id == PluginMarket.PackGitHub).Enabled = true;
        string prefix = "https://raw.githubusercontent.com/wfwwq/TipCL-market/main/official/";
        Assert.Equal(prefix + "v1.4.0/legacy/" + pack.FileName,
            Assert.Single(PluginMarket.PackMirrors("v1.4.0", pack, rows)).AbsoluteUri);
        Assert.Equal(prefix + "v1.5.0/" + pack.FileName,
            Assert.Single(PluginMarket.PackMirrors("v1.5.0", pack, rows)).AbsoluteUri);
    }

    [Theory]
    [InlineData("https://cnb.cool/user/project?secret")]
    [InlineData("https://cnb.cool/user/..")]
    [InlineData("https://cnb.cool.evil.invalid/a/b")]
    [InlineData("https://user@cnb.cool/a/b")]
    [InlineData("https://cnb.cool/user/project%2Fprivate")]
    [InlineData("https://cnb.cool/")]
    public void CnbIsOnlyAPublicProjectNotACustomUrl(string value)
    {
        var (pack, _) = Fixture();
        var invalid = new PluginMarket.GhMirror { Id = PluginMarket.PackCnb, Enabled = true, RawPrefix = value };
        Assert.Empty(PluginMarket.PackMirrors("v1.4.0", pack, new[] { invalid }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackMirrorCannotRedirectOrSupplyUnpinnedBytes(bool redirect)
    {
        var (pack, path) = Fixture(version: "1.0.1");
        var store = Open(pack);
        byte[] bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        var rows = PluginMarket.DefaultMirrors();
        rows.Single(x => x.Id == PluginMarket.PackGitHub).Enabled = true;
        var cnb = rows.Single(x => x.Id == PluginMarket.PackCnb);
        cnb.Enabled = true;
        cnb.RawPrefix = "https://cnb.cool/public-org/market";
        int calls = 0;
        var market = new ExtensionMarket(store, Index(pack, bytes.Length, "v" + AppInfo.APP_VERSION), () =>
            new FakeSource(_ =>
            {
                if (++calls == 1) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                return redirect ? new HttpResponseMessage(HttpStatusCode.Found)
                    { Headers = { Location = new Uri("https://objects.githubusercontent.com/not-a-release") } }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }), () => rows);
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.Equal(2, calls);
        Assert.False(store.Status(pack.Id).Installed);
    }

    [Fact]
    public async Task PackOutagesOnlyReportSourceHostsAndStatusCodes()
    {
        var (pack, path) = Fixture(version: "1.0.1");
        var store = Open(pack);
        var rows = PluginMarket.DefaultMirrors();
        rows.Single(x => x.Id == PluginMarket.PackGitHub).Enabled = true;
        var index = Index(pack, new FileInfo(path).Length, "v" + AppInfo.APP_VERSION);
        var market = new ExtensionMarket(store, index, () => new FakeSource(url =>
            url.IdnHost == "github.com" ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : throw new HttpRequestException("https://private.invalid/path?token=secret")), () => rows);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.Contains("github.com: HTTP 404", failure.Message);
        Assert.Contains("raw.githubusercontent.com:", failure.Message);
        Assert.DoesNotContain("private", failure.Message);
        Assert.DoesNotContain("secret", failure.Message);
        Assert.DoesNotContain(pack.FileName, failure.Message);
        Assert.False(store.Status(pack.Id).Installed);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(200)]
    public async Task AuthorizationOrIntegrityFailureDoesNotSwitchProviders(int status)
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        int requests = 0;
        var rows = PluginMarket.DefaultMirrors();
        rows.Single(x => x.Id == PluginMarket.PackGitHub).Enabled = true;
        var market = new ExtensionMarket(store, Index(pack, bytes.Length, "v" + AppInfo.APP_VERSION), () =>
            new FakeSource(_ =>
            {
                requests++;
                return new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(bytes) };
            }), () => rows);
        await Assert.ThrowsAsync<InvalidDataException>(() => market.InstallAsync(pack.Id));
        Assert.Equal(1, requests);
        Assert.False(store.Status(pack.Id).Installed);
    }

    private sealed class FakeSource : HttpMessageHandler
    {
        private readonly Func<Uri, HttpResponseMessage> _response;
        internal FakeSource(Func<Uri, HttpResponseMessage> response) => _response = response;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(_response(request.RequestUri!));
    }
}
