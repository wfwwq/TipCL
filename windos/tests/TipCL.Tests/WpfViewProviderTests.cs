using System;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class WpfViewProviderTests
{
    private const string Manifest = """
        {"id":"view-example","runtime":"declarative","version":"1.0.0","permissions":["slot.launch.news"],
         "contributes":{"providers":[{"capability":"slot.launch.news","title":"Read",
          "cards":[{"title":"Library","text":"Go to library","route":"library"}]}]}}
        """;

    [Fact]
    public void OnlyInertOfferingsOnLegacyHost()
    {
        Assert.True(PluginManifest.Parse(Manifest).IsDeclarative);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Manifest.Replace("\"declarative\"", "\"node\",\"main\":\"source.js\"")));
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Manifest.Replace("slot.launch.news", "page.account")));
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Manifest.Replace("\"route\":", "\"command\":")));
    }

    [Fact]
    public void RealLegacyInstallReviewLoadsDataOnlyAndRevokesItOnDisableOrChangedReceipt()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var source = Directory.CreateDirectory(Path.Combine(home.Dir, "package")).FullName;
        File.WriteAllText(Path.Combine(source, PluginManifest.FileName), Manifest);
        const string id = "view-example";
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        using var events = manager.Bus.Subscribe();
        bool Bound() => CompositionHost.Current.Describe().Any(x => x.Provider == "community.view-example");
        try
        {
            var options = new PluginMarket.InstallOptions { Source = "local", Verified = false, SkipConfirm = true };
            manager.Market.InstallPackage(null, source, options);
            Assert.False(manager.State.Get(id).Enabled);
            Assert.Empty(manager.Granted(id));
            Assert.False(Bound());
            var pending = manager.SetEnabled(id, true);
            Assert.True(Py.Truthy(pending.Get("pending")));
            PyDict consent = null;
            bool WaitFor(string name) => SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (ev.Get("event") as string == name)
                    {
                        if (name == "plugins.confirm") consent = (PyDict)ev.Get("data");
                        return true;
                    }
                return false;
            }, TimeSpan.FromSeconds(5));
            Assert.True(WaitFor("plugins.confirm"));
            manager.SetEnabled(id, false);
            while (events.TryTake(out _)) { }
            Assert.True(manager.Reply(Py.S(consent.Get("request_id")), true));
            Assert.True(WaitFor("plugins.changed"));
            Assert.False(manager.State.Get(id).Enabled);
            Assert.False(Bound());
            manager.SetEnabled(id, true);
            Assert.True(WaitFor("plugins.confirm"));
            Assert.Equal("declarative", consent.Get("runtime"));
            Assert.False(Py.Truthy(consent.Get("system")));
            Assert.False(Bound());
            Assert.True(manager.Reply(Py.S(consent.Get("request_id")), true));
            Assert.True(SpinWait.SpinUntil(() => manager.Get(id).State == "running", TimeSpan.FromSeconds(5)),
                manager.Get(id).Error);
            Assert.True(Bound());
            Assert.False(manager.HostRunning);
            Assert.Equal(new[] { "slot.launch.news" }, manager.Granted(id));
            manager.SetEnabled(id, false);
            Assert.False(Bound());
            manager.SetEnabled(id, true);
            Assert.True(Bound());
            var installed = Path.Combine(dirs.PluginDir(id), PluginManifest.FileName);
            File.AppendAllText(installed, " ");
            manager.Discover();
            manager.LoadEnabled();
            Assert.False(Bound());
            Assert.False(manager.HostRunning);
            Assert.Equal("error", manager.Get(id).State);
            manager.Market.Uninstall(id, false);
            Assert.Null(manager.Get(id));
        }
        finally
        {
            manager.Bus.Unsubscribe(events);
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
        }
    }
}
