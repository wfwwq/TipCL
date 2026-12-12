using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginProviderTests : IDisposable
{
    private const string Id = "reading-desk";
    private const string Owner = "community.reading-desk";
    private const string Slot = "slot.launch.news";
    private readonly string _root = Directory.CreateTempSubdirectory("tipcl-providers-").FullName;
    private readonly CompositionHost _registry = new CompositionHost();
    private readonly IDisposable _scope;
    private readonly PluginHost _host;
    private readonly PluginLifecycle _manager;

    public PluginProviderTests()
    {
        _scope = CompositionHost.UseForTests(_registry);
        _host = new PluginHost(new PluginDirs(_root));
        _manager = _host.Management();
        _manager.Entries = () => throw new InvalidOperationException("No network lookup allowed.");
        _registry.RegisterDefault<IPageProvider>(Slot, "tipcl.launch.news",
            new PagePresentation("Default", Array.Empty<PageCard>()));
        _registry.RegisterDefault<INewsPolicy>("service.news", "tipcl.news", new NewsPolicy(NewsMode.Official));
        _registry.RegisterDefault<IDownloadSearchPolicy>("service.download.search", "tipcl.search",
            new DownloadSearchPolicy(DownloadSourceChoice.Auto));
    }

    public void Dispose()
    {
        _host.Dispose();
        _scope.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    internal static string Sample()
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root != null; root = root.Parent)
        {
            var path = Path.Combine(root.FullName, "plugins", "examples", Id, PluginManifest.FileName);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException("Missing SDK sample");
    }

    private string Source(string manifest, string? code = null)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), manifest);
        if (code != null) File.WriteAllText(Path.Combine(folder, "index.js"), code);
        return folder;
    }

    private PluginManifest Install(string source)
    {
        using var plan = _manager.PrepareLocal(source);
        _manager.Execute(plan);
        var record = _host.StateStore.Get(Id);
        Assert.False(record.Enabled);
        Assert.True(record.RequiresConsent);
        Assert.Empty(record.GrantedPermissions);
        Assert.Empty(_host.LoadEnabled());
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
        return _host.Info(Id).Manifest;
    }

    [Fact]
    public void ShippedDataOnlyZipIsReviewedThenSelectedAndRestoredWithoutStartingNode()
    {
        var zip = Path.Combine(_root, "view.zip");
        ZipFile.CreateFromDirectory(Source(Sample()), zip);
        _host.Runtime.Locate = _ => throw new InvalidOperationException("Never provision Node here.");
        var m = Install(zip);
        Assert.Throws<ValueError>(() => _host.SetEnabled(Id, true));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, new[] { Slot }));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, m.Permissions.Append("system").ToList()));
        Assert.Equal("running", _host.ApproveAndEnable(Id, m.Permissions).Get("state"));
        Assert.Throws<PluginRpcException>(() => _host.Runtime.RequireManifest(Id));
        Assert.False(_host.Runtime.HostRunning);
        Assert.Equal("tipcl.launch.news", _registry.Provider(Slot));
        Assert.Equal(2, _registry.Describe().Count(e => e.IsAdapter && e.Provider == Owner));
        _registry.Select(Slot, Owner + "@1.0.0");
        _registry.Select("service.news", Owner);
        Assert.Equal(NewsMode.CacheOnly, _registry.Resolve<INewsPolicy>("service.news")!.Mode);
        PagePresentation Page() => Assert.IsType<PagePresentation>(_registry.Resolve<IPageProvider>(Slot));
        Assert.Equal("library", Page().Cards.First().Route);
        Assert.Equal(2, Page().Cards.Count);
        _host.StateStore.Update(Id, r => r.Config["showDownloads"] = false);
        Assert.True(_host.CanReload(Id));
        Assert.True(Py.Truthy(_host.Reload(Id).Get("ok")));
        Assert.Single(Page().Cards);
        var old = Page();
        using (_registry.Acquire(Slot))
        {
            Assert.False(_host.CanReload(Id));
            Assert.Throws<ValueError>(() => _host.Reload(Id));
            Assert.Same(old, Page());
        }
        var file = Path.Combine(_host.Dirs.PluginDir(Id), PluginManifest.FileName);
        var original = File.ReadAllText(file);
        File.AppendAllText(file, "\n");
        Assert.Throws<ValueError>(() => _host.Reload(Id));
        Assert.Same(old, Page());
        _host.SetEnabled(Id, false);
        Assert.Equal("Default", Page().Title);
        Assert.Equal(NewsMode.Official, _registry.Resolve<INewsPolicy>("service.news")!.Mode);
        Assert.Throws<ValueError>(() => _host.SetEnabled(Id, true));
        File.WriteAllText(file, original);
        _host.SetEnabled(Id, true);
        Assert.Single(Page().Cards);
        _host.Uninstall(Id, false);
        Assert.Equal("Default", Page().Title);
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
    }

    [Fact]
    public void ExactCapabilityVersionsArePreflightedBeforeGrantOrAnyRegistration()
    {
        var text = Sample().Replace("\"cards\":", "\"requires\":[\"service.download.search@2.0.0\"],\"cards\":");
        var m = Install(Source(text));
        var error = Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, m.Permissions));
        Assert.Contains("service.download.search@2.0.0", error.Message);
        Assert.True(_host.StateStore.Get(Id).RequiresConsent);
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
        var next = Install(Source(text.Replace("@2.0.0", "@1.0.0")));
        Assert.Equal("running", _host.ApproveAndEnable(Id, next.Permissions).Get("state"));
        _registry.Select(Slot, Owner);
        Assert.Equal(Owner, _registry.Provider(Slot));
    }

    [Fact]
    public void SameVersionWithDifferentContentInvalidatesOpenConsentAndShutdownDetachesTheLease()
    {
        var original = Install(Source(Sample()));
        var receipt = _host.StateStore.Get(Id).ContentHash;
        var updated = Install(Source(Sample().Replace("showDownloads", "showMore")));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, original.Permissions, receipt));
        Assert.True(_host.StateStore.Get(Id).RequiresConsent);
        var folder = _host.Dirs.PluginDir(Id);
        var extra = Directory.CreateDirectory(Path.Combine(folder, "extra"));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, updated.Permissions));
        extra.Delete();
        _host.ApproveAndEnable(Id, updated.Permissions, _host.StateStore.Get(Id).ContentHash);
        _registry.Select(Slot, Owner);
        _host.Runtime.ShutdownHost();
        Assert.False(_host.IsRunning(Id));
        Assert.Equal("tipcl.launch.news", _registry.Provider(Slot));
        Assert.Contains(Id, _host.LoadEnabled());
        Assert.Equal(Owner, _registry.Provider(Slot));
    }

    [Fact]
    public void ExtraPayloadAndUnreviewedCopiesCannotActivate()
    {
        var source = Source(Sample(), "// not a declarative payload");
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(source));
        var copied = _host.Dirs.PluginDir(Id);
        Directory.CreateDirectory(copied);
        File.WriteAllText(Path.Combine(copied, PluginManifest.FileName), Sample());
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, new[] { Slot, "service.news" }));
        Assert.False(Py.Truthy(_host.Start(Id).Get("ok")));
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
    }

    [Fact]
    public void WpfReceiptsCannotAuthorizeExecutableCodeOrAnyGrantInTheOtherHost()
    {
        string dir = _host.Dirs.PluginDir(Id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), Sample());
        _host.StateStore.Update(Id, r => { r.Enabled = true; r.Source = "wpf-view"; });
        Assert.Empty(_host.LoadEnabled());
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, new[] { Slot, "service.news" }));
        Assert.Throws<ValueError>(() => _host.SetEnabled(Id, true));
        Assert.Throws<ValueError>(() => _host.Uninstall(Id, false));
        Assert.Throws<ValueError>(() => _host.Installer.Uninstall(Id, false));
        Assert.True(Directory.Exists(dir));
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
    }

    [Fact]
    public void IsolatedNodeDiscoveryIsScopedToItsApprovedStaticDeclarations()
    {
        const string key = "service.download.search";
        const string manifest = """
            {"id":"reading-desk","version":"1.0.0","runtime":"node","main":"index.js",
            "permissions":["service.download.search"],"contributes":{"providers":[
            {"capability":"service.download.search","policy":"modrinth"}]}}
            """;
        var m = Install(Source(manifest, """
            module.exports = { async apply(ctx) {
              const entry = await ctx.composition.describe("service.download.search");
              if (entry.provider !== "community.reading-desk" || entry.version !== "1.0.0" ||
                  entry.hostVersion !== "1.0.0" || entry.capability !== "service.download.search")
                throw new Error("Incorrect host identity");
              let refused = false;
              try { await ctx.composition.describe("service.news"); } catch { refused = true; }
              if (!refused) throw new Error("Undeclared capability");
            }};
            """));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable(Id, new[] { key }));
        Assert.Throws<ValueError>(() => _manager.SetHostMode(Id, "shared"));
        Assert.Equal("isolated", _host.StateStore.Get(Id).HostMode);
        if (NodeRuntime.Locate(_host.Dirs) == null) return; // CI supplies Node 22+.
        var started = _host.ApproveAndEnable(Id, m.Permissions);
        Assert.True(_host.IsRunning(Id), PyJson.Dumps(started));
        Assert.False(_host.Runtime.HostRunning); // not in the shared Node process
        _registry.Select(key, Owner);
        Assert.Equal(DownloadSourceChoice.Modrinth, _registry.Resolve<IDownloadSearchPolicy>(key)!.Source);
        Assert.True(SpinWait.SpinUntil(() => _host.CanReload(Id), TimeSpan.FromSeconds(3)));
        Assert.True(Py.Truthy(_host.Reload(Id).Get("ok")));
        Assert.Single(_registry.Describe(), e => e.IsAdapter);
        Assert.Equal(Owner, _registry.Provider(key));
        _host.SetEnabled(Id, false);
        Assert.Equal(DownloadSourceChoice.Auto, _registry.Resolve<IDownloadSearchPolicy>(key)!.Source);
        Assert.DoesNotContain(_registry.Describe(), e => e.IsAdapter);
    }
}
