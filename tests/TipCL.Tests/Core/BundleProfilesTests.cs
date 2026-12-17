using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class BundleProfilesTests
{
    [Fact]
    public void EmbeddedBundlesPinTheActualRouteFactoriesAndTypedModules()
    {
        var host = new CompositionHost();
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        Assert.Equal("default", BundleProfiles.Active(host));
        Assert.False(host.HasProfile);
        Assert.True(BundleProfiles.Migrate(host));
        Assert.False(BundleProfiles.Migrate(host));
        var entries = host.Describe().Where(x => x.IsDefault).ToArray();
        Assert.Equal(10, entries.Count(x => x.Capability.StartsWith("page.")));
        Assert.Equal(41, entries.Count(x => x.Capability.StartsWith("service.")));
        Assert.Equal(2, entries.Count(x => x.Capability.StartsWith("slot.")));
        foreach (var preset in BundleProfiles.All)
        {
            Assert.Equal(entries.Length, preset.Choices.Count);
            Assert.Equal("tipcl.market.browse@1.0.0", preset.Choices[MarketBrowsePlan.Capability]);
            BundleProfiles.Apply(host, preset.Id);
            foreach (var pair in preset.Choices)
                Assert.Equal(pair.Value, host.Provider(pair.Key) + "@" + host.Version(pair.Key));
            Assert.Equal(preset.Id, BundleProfiles.Active(host));
        }
        var quick = Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>("page.launch"));
        Assert.Equal(new[] { "library", "download", "tasks" }, quick.Cards.Select(c => c.Route));
        Assert.Equal(1, host.Resolve<TransferPlan>("service.download.transfer")!.WorkerCount(4, 8));
        Assert.Equal(new[] { "root", "a", "z" },
            host.Resolve<InstanceIndex>("service.instances")!.Names("root", ["z", "a"], []).Cast<string>());
        host.Select("page.launch", null);
        Assert.IsType<NativePageFactory>(host.Resolve<IPageProvider>("page.launch"));
        Assert.Equal("custom", BundleProfiles.Active(host));
        Assert.Equal(NewsMode.CacheOnly, host.Resolve<INewsPolicy>("service.news")!.Mode);
        host.Select("service.news", null);
        Assert.Equal(NewsMode.Official, host.Resolve<INewsPolicy>("service.news")!.Mode);
    }

    [Fact]
    public void CliDoesNotInstallUnknownProvidersOrOverwriteDamagedConfiguration()
    {
        var temp = Directory.CreateTempSubdirectory("tipcl-composition-command-");
        try
        {
            string file = Path.Combine(temp.FullName, "composition.json");
            int Run(params string[] args)
            {
                using var host = CompositionHost.UseForTests(new CompositionHost(file));
                return BundleCommand.Run([BundleCommand.Flag, ..args], TextWriter.Null, TextWriter.Null);
            }
            Assert.Equal(0, Run("list"));
            Assert.False(File.Exists(file));
            Assert.Equal(0, Run("use", "replacement"));
            var good = File.ReadAllBytes(file);
            Assert.Equal(1, Run("select", "page.launch", "community.missing"));
            Assert.Equal(1, Run("use", "../../bad"));
            Assert.Equal(1, Run("import", @"\\remote\share\profile.json"));
            Assert.Equal(2, Run("bad-verb"));
            Assert.Equal(good, File.ReadAllBytes(file));
            File.WriteAllText(file, "not json");
            Assert.Equal(1, Run("doctor"));
            Assert.Equal(0, Run("safe"));
            Assert.Equal(1, Run("migrate"));
            Assert.Equal("not json", File.ReadAllText(file));
            Assert.Empty(temp.EnumerateFiles("*.tipclx", SearchOption.AllDirectories));
        }
        finally { temp.Delete(true); }
    }
}
