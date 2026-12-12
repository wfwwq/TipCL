using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed partial class ExtensionPackTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-packs-").FullName;
    private const string Id = ExtensionPacks.Wallpaper;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    private ExtensionPackStore Open(params ExtensionPack[] catalog) => new(new PluginDirs(_home), catalog);

    // No test-supplied code is run. Real DLL loading is checked by the release CLI smoke.
    private (ExtensionPack Pack, string Path) Fixture(string target = ExtensionPack.Target,
        string version = "1.0.0", string range = ">=1.3.0", string? platform = null,
        int api = 1, string id = Id)
    {
        var json = JsonSerializer.Serialize(new
        {
            id, version, target, name = "壁纸", nameEn = "Wallpapers", description = "", descriptionEn = "",
            assembly = "TipCL.Wallpaper", hostApi = api, engines = new { tipcl = range },
            entryPoints = new { avalonia = new[] { "TipCL.Extensions.WallpaperFeature" } },
            platforms = new[] { platform ?? ExtensionPack.Platform }, capabilities = new[] { "ui.appearance" }
        });
        string path = Path.Combine(_home, Guid.NewGuid() + ".tipclx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] bytes)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes);
            }
            Add("manifest.json", Bytes(json));
            Add("TipCL.Wallpaper.dll", Bytes("inert test fixture"));
            Add("assets/dynamic/scene.json", Bytes("{}"));
        }
        using var doc = JsonDocument.Parse(json);
        string pin = VerifiedPack.Hash(File.ReadAllBytes(path));
        return (new ExtensionPack(doc.RootElement, new Dictionary<string, string> { [id] = pin }), path);
    }

    [Fact]
    public void CleanHomeHasNoActivePackOrStateEvenIfLegacyPluginUsesSameId()
    {
        var catalog = ExtensionPack.Catalog();
        var ids = new[] {
            ExtensionPacks.TimeMachine, ExtensionPacks.Layout, ExtensionPacks.Wallpaper, ExtensionPacks.DevTools,
            ExtensionPacks.Mcp, ExtensionPacks.PhoneSync, ExtensionPacks.SimpleLayout, ExtensionPacks.TimedWallpaper, ExtensionPacks.InstanceIcons
        };
        Assert.Equal(ids.OrderBy(v => v), catalog.Select(x => x.Id).OrderBy(v => v));
        var dirs = new PluginDirs(_home);
        File.WriteAllText(dirs.StateFile, "{\"plugins\":{\"tipcl.wallpaper\":{\"enabled\":true}}}");
        var store = new ExtensionPackStore(dirs, catalog);
        foreach (var pack in catalog)
        {
            Assert.True(pack.Compatible);
            Assert.NotEmpty(pack.Capabilities);
            Assert.False(store.Status(pack.Id).Installed);
            Assert.False(store.Status(pack.Id).Enabled);
            Assert.Null(store.Active(pack.Id));
        }
        Assert.False(Directory.Exists(Path.Combine(_home, "extensions")));
        Assert.True(new PluginStateStore(dirs.StateFile).Get(Id).Enabled);
        File.WriteAllText(Path.Combine(_home, "mcp_server.json"), "{\"enabled\":true}");
        var legacy = store.Status(ExtensionPacks.Mcp);
        Assert.True(legacy.HasSavedData);
        Assert.False(legacy.Active);
        Assert.Throws<ArgumentException>(() => store.Uninstall("unknown"));
    }

    [Fact]
    public void LifecycleIsIndependentRestartBoundAndPreservesUserFiles()
    {
        var (pack, path) = Fixture();
        var (other, second) = Fixture(id: ExtensionPacks.Layout);
        var store = Open(pack, other);
        string prefs = Path.Combine(_home, "config.json");
        File.WriteAllText(prefs, "{\"ui_background\":\"mine.jpg\"}");
        store.Install(path);
        store.Install(second);
        Assert.True(store.Status(Id).Installed);
        Assert.False(store.Status(Id).Enabled);
        Assert.Null(store.AssetPath(Id, "dynamic/scene.json"));
        store.SetEnabled(Id, true);
        Assert.True(store.Status(Id).RestartRequired);
        Assert.Null(store.Active(Id));

        var restarted = Open(pack, other);
        Assert.True(restarted.Status(Id).Active);
        Assert.False(restarted.Status(other.Id).Active);
        string? asset = restarted.AssetPath(Id, "dynamic/scene.json");
        Assert.Equal("{}", File.ReadAllText(asset!));
        Assert.Null(restarted.AssetPath(Id, "../config.json"));
        Assert.Null(restarted.AssetPath(Id, "/config.json"));
        restarted.SetEnabled(Id, false);
        Assert.True(restarted.Status(Id).RestartRequired);
        Assert.False(Open(pack).Status(Id).Active);
        restarted.Uninstall(Id);
        Assert.False(File.Exists(asset));
        Assert.False(restarted.Status(Id).Installed);
        Assert.True(restarted.Status(other.Id).Installed);
        Assert.Equal("{\"ui_background\":\"mine.jpg\"}", File.ReadAllText(prefs));
    }

    [Fact]
    public void TamperingIsRejectedAtInstallAndAgainOnStartup()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        Assert.Throws<InvalidDataException>(() => store.Install(path, ExtensionPacks.Mcp));
        store.Install(path);
        store.SetEnabled(Id, true);
        File.AppendAllText(path, "changed");
        Assert.Throws<InvalidDataException>(() => store.Install(path));
        Assert.True(Open(pack).Status(Id).Active); // failed replacement did not clobber it
        string installed = Path.Combine(_home, "extensions", ExtensionPack.Target, Id + ".tipclx");
        File.AppendAllText(installed, "changed");
        var restarted = Open(pack);
        Assert.False(restarted.Status(Id).Active);
        Assert.NotEmpty(restarted.Status(Id).Problem);
        Assert.Throws<InvalidDataException>(() => restarted.SetEnabled(Id, true));
        restarted.Uninstall(Id);
        Assert.False(File.Exists(installed));
    }

    [Fact]
    public void InstallOfferUsesThePinnedUiCapabilitiesAndPreviousChoice()
    {
        var ui = Fixture(version: "1.0.1").Pack;
        var status = new ExtensionPackStatus { Manifest = ui };
        Assert.True(PluginsPage.OfferPackEnable(status));
        // A mismatched capability set cannot opt even a known official ID in.
        Assert.False(PluginsPage.OfferPackEnable(new() { Manifest = Fixture(id: ExtensionPacks.Layout).Pack }));
        Assert.False(PluginsPage.OfferPackEnable(new() { Manifest = Fixture(id: ExtensionPacks.Mcp).Pack }));
        Assert.False(PluginsPage.OfferPackEnable(new() { Manifest = Fixture(api: 2).Pack }));
        status.Installed = true;
        status.Problem = "damaged";
        Assert.False(PluginsPage.OfferPackEnable(status));
        status.InstalledVersion = "1.0.0";
        status.UpgradeAvailable = true;
        Assert.False(PluginsPage.OfferPackEnable(status));
        status.PreviouslyEnabled = true;
        Assert.True(PluginsPage.OfferPackEnable(status));
        Assert.False(status.Enabled); // Offering is not authorization.
    }

    [Fact]
    public void ReviewedInstallCannotOverrideAnotherInstallationWhileDownloading()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        var reviewed = store.Status(Id);
        var verified = VerifiedPack.Read(path, store.Catalog);
        store.Install(path);
        Assert.Throws<InvalidOperationException>(() => store.InstallVerified(verified, reviewed));
        Assert.True(store.Status(Id).Installed);
        Assert.False(store.Status(Id).Enabled);
        Assert.False(store.Status(Id).Active);
    }

    [Fact]
    public void UpgradeDoesNotInheritConsentAcrossBuildsOrDeleteTheOldPackage()
    {
        var old = Fixture();
        var next = Fixture(version: "1.0.1");
        var store = Open(old.Pack);
        store.Install(old.Path);
        store.SetEnabled(Id, true);
        var updated = Open(next.Pack);
        Assert.NotEmpty(updated.Status(Id).Problem);
        Assert.False(updated.Status(Id).PreviouslyEnabled);
        Assert.False(updated.Status(Id).Active);
        Assert.True(Open(old.Pack).Status(Id).Active);
        updated.Install(next.Path);
        Assert.False(updated.Status(Id).Enabled);
        Assert.Empty(updated.Status(Id).Problem);
    }

    [Theory]
    [InlineData("wpf", ">=1.3.0", null, 1)]
    [InlineData("avalonia", ">=99.0.0", null, 1)]
    [InlineData("avalonia", ">=1.3.0", "other", 1)]
    [InlineData("avalonia", ">=1.3.0", null, 2)]
    public void PinCannotOverrideIncompatibleRuntime(string target, string range, string? platform, int api)
    {
        var (pack, path) = Fixture(target, range: range, platform: platform, api: api);
        var store = Open(pack);
        Assert.Throws<InvalidDataException>(() => store.Install(path));
        Assert.False(store.Status(Id).Installed);
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);
}
