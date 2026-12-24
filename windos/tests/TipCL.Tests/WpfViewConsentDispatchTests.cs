using System;
using System.IO;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class WpfViewConsentDispatchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeclarativeReviewPromptIsPublishedBeforeWaitingForReply(bool expire)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        string source = Directory.CreateDirectory(Path.Combine(home.Dir, "package")).FullName;
        File.WriteAllText(Path.Combine(source, PluginManifest.FileName), """
            {"id":"consent-dispatch","runtime":"declarative","version":"1.0.0","permissions":["slot.launch.news"],
             "contributes":{"providers":[{"capability":"slot.launch.news","title":"Read","cards":[{"title":"Library","text":"Go to library","route":"library"}]}]}}
            """);
        const string id = "consent-dispatch";
        var priorDirs = PluginAttachments.Dirs;
        var priorHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        using var events = manager.Bus.Subscribe();
        PyDict consent = null;
        try
        {
            manager.Market.InstallPackage(null, source, new PluginMarket.InstallOptions { Source = "local", Verified = false, SkipConfirm = true });
            while (events.TryTake(out _)) { }
            if (expire)
                typeof(PluginManager).GetField("_permissionReviewTimeout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(manager, TimeSpan.FromMilliseconds(50));
            var pending = manager.SetEnabled(id, true);
            Assert.True(Py.Truthy(pending.Get("pending")));
            // The prompt must be addressable when enable returns, even if no worker can run yet.
            while (events.TryTake(out var ev))
                if (Equals(ev.Get("event"), "plugins.confirm")) { consent = (PyDict)ev.Get("data"); break; }
            Assert.NotNull(consent);
            Assert.Equal(id, consent.Get("plugin"));
            Assert.False(manager.State.Get(id).Enabled);
            string requestId = Py.S(consent.Get("request_id"));
            if (expire)
            {
                bool finished = false;
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    if (!events.TryTake(out var ev, TimeSpan.FromMilliseconds(100))) continue;
                    if (Equals(ev.Get("event"), "plugins.changed")) { finished = true; break; }
                }
                Assert.True(finished);
                Assert.False(manager.Reply(requestId, true)); // Expired approval cannot be consumed.
            }
            else
                Assert.True(manager.Reply(requestId, false));
            consent = null;
            Assert.False(manager.State.Get(id).Enabled);
            Assert.Empty(manager.Granted(id));
        }
        finally
        {
            if (consent != null) manager.Reply(Py.S(consent.Get("request_id")), false);
            // If the old implementation queued a prompt despite this test failing, decline it.
            if (manager.Get(id) != null) manager.SetEnabled(id, false);
            while (events.TryTake(out var ev))
                if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict late)
                    manager.Reply(Py.S(late.Get("request_id")), false);
            manager.Bus.Unsubscribe(events);
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = priorDirs;
            PluginHooks.OnError = priorHook;
        }
    }

    [Fact]
    public void LegacySynchronousPermissionReviewStillWaitsForReply()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var priorDirs = PluginAttachments.Dirs;
        var priorHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        using var events = manager.Bus.Subscribe();
        var timeout = typeof(PluginManager).GetField("_permissionReviewTimeout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(TimeSpan.FromMinutes(10), timeout.GetValue(manager));
        timeout.SetValue(manager, TimeSpan.FromSeconds(3));
        string requestId = null;
        bool? result = null;
        var worker = new Thread(() => result = manager.ConfirmPermissions("fixture", new System.Collections.Generic.List<string> { "slot.launch.news" },
            new System.Collections.Generic.List<string> { "slot.launch.news" }, false, "enable")) { IsBackground = true };
        try
        {
            worker.Start();
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline)
            {
                if (!events.TryTake(out var ev, TimeSpan.FromMilliseconds(100))) continue;
                if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict data)
                {
                    requestId = Py.S(data.Get("request_id"));
                    break;
                }
            }
            Assert.NotNull(requestId);
            Assert.False(worker.Join(TimeSpan.FromMilliseconds(20)));
            Assert.True(manager.Reply(requestId, false));
            Assert.True(worker.Join(TimeSpan.FromSeconds(2)));
            Assert.Equal(false, result);
        }
        finally
        {
            if (requestId != null) manager.Reply(requestId, false);
            worker.Join(TimeSpan.FromSeconds(4));
            manager.Bus.Unsubscribe(events);
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = priorDirs;
            PluginHooks.OnError = priorHook;
        }
    }
}
