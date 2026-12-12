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

    private sealed class FakeSource : HttpMessageHandler
    {
        private readonly Func<Uri, HttpResponseMessage> _response;
        internal FakeSource(Func<Uri, HttpResponseMessage> response) => _response = response;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(_response(request.RequestUri!));
    }
}
