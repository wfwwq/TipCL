using System.Text.Json;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class DownloadSurfaceProviderTests
{
    private const string Owner = "community.download-surface";

    private static string WriteProfile(string home, params (string key, string value)[] selects)
    {
        string path = Path.Combine(home, "composition.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schema = 1,
            layers = new[] { new { id = "user", select = selects.ToDictionary(x => x.key, x => x.value) } }
        }));
        return path;
    }

    private static PagePresentation View(string title) =>
        new(title, new[] { new PageCard("入口", "由宿主渲染的纯文本卡片", "library") });

    [Fact]
    public void DownloadPageAndSourceSlotAcceptReviewedAdaptersAndRevokeToNative()
    {
        var host = new CompositionHost();
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);

        Assert.Equal("tipcl.download", host.Provider("page.download"));
        Assert.Equal("tipcl.download.sources", host.Provider("slot.download.sources"));

        using var page = host.RegisterAdapter<IPageProvider>("page.download", Owner,
            View("下载示例"), "1.0.0", Array.Empty<string>(), new[] { "page.download" });
        host.Select("page.download", Owner);
        Assert.Equal(Owner, host.Provider("page.download"));
        Assert.Equal("下载示例", Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>("page.download")).Title);

        using var slot = host.RegisterAdapter<IPageProvider>("slot.download.sources", Owner,
            View("来源示例"), "1.0.0", Array.Empty<string>(), new[] { "slot.download.sources" });
        host.Select("slot.download.sources", Owner);
        Assert.Equal(Owner, host.Provider("slot.download.sources"));
        Assert.Equal("来源示例", Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>("slot.download.sources")).Title);

        host.Select("page.download", null);
        host.Select("slot.download.sources", null);
        Assert.Same(DesktopPageBundle.Find("download"), host.Resolve<IPageProvider>("page.download"));
        Assert.Equal("tipcl.download.sources", host.Provider("slot.download.sources"));
    }

    [Fact]
    public void SafeModeKeepsTheDownloadSurfaceNativeAndReadOnly()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-download-safe-").FullName;
        try
        {
            string path = WriteProfile(home,
                ("page.download", Owner + "@1.0.0"), ("slot.download.sources", Owner + "@1.0.0"));
            string before = File.ReadAllText(path);
            var host = new CompositionHost(path, safeMode: true);
            using var services = new DefaultServiceBundle(host);
            using var pages = new DesktopPageBundle(host);

            Assert.True(host.SafeMode);
            Assert.Equal("tipcl.download", host.Provider("page.download"));
            Assert.Same(DesktopPageBundle.Find("download"), host.Resolve<IPageProvider>("page.download"));
            Assert.Equal("tipcl.download.sources", host.Provider("slot.download.sources"));
            Assert.Throws<InvalidOperationException>(() => host.Select("page.download", Owner));
            Assert.Throws<InvalidOperationException>(() => host.Select("slot.download.sources", Owner));
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void MissingDownloadProvidersStayPendingAndKeepTheNativeSurface()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-download-missing-").FullName;
        try
        {
            string path = WriteProfile(home,
                ("page.download", "community.gone@1.0.0"), ("slot.download.sources", "community.gone@1.0.0"));
            var host = new CompositionHost(path);
            using var services = new DefaultServiceBundle(host);
            using var pages = new DesktopPageBundle(host);

            Assert.False(host.SafeMode);
            Assert.Contains("page.download", host.Pending);
            Assert.Contains("slot.download.sources", host.Pending);
            Assert.Same(DesktopPageBundle.Find("download"), host.Resolve<IPageProvider>("page.download"));
            Assert.Equal("tipcl.download.sources", host.Provider("slot.download.sources"));
        }
        finally { Directory.Delete(home, true); }
    }
}
