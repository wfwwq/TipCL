using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class DisabledPluginUpdateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AcceptingAnUpdateDoesNotEnableAPreviouslyDisabledExtension(bool accept)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        const string id = "disabled-update";
        var events = manager.Bus.Subscribe();
        static void Package(string dir, string version)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
                "{\"id\":\"disabled-update\",\"version\":\"" + version + "\",\"runtime\":\"node\",\"main\":\"main.js\"}");
            File.WriteAllText(Path.Combine(dir, "main.js"), "exports.apply = () => {};");
        }
        try
        {
            string update = Path.Combine(home.Dir, "new");
            Package(dirs.PluginDir(id), "1.0.0");
            Package(update, "2.0.0");
            manager.State.Update(id, r => { r.Enabled = false; r.Version = "1.0.0"; r.Source = "local"; });
            manager.Discover();
            var install = Task.Factory.StartNew(() => manager.Market.InstallPackage(null, update,
                new PluginMarket.InstallOptions { Source = "local" }), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            string request = "";
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict prompt &&
                        Equals(prompt.Get("action"), "update") && Equals(prompt.Get("plugin"), id))
                        request = Py.S(prompt.Get("request_id"));
                return request.Length > 0;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(manager.Reply(request, accept));
            if (accept) install.GetAwaiter().GetResult();
            else Assert.Throws<TaskCancelled>(() => install.GetAwaiter().GetResult());
            var record = new PluginStateStore(dirs.StateFile).Get(id);
            Assert.False(record.Enabled);
            Assert.Equal(accept ? "2.0.0" : "1.0.0", record.Version);
            Assert.Equal("stopped", manager.Get(id).State);
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(2));
            manager.Bus.Unsubscribe(events);
            events.Dispose();
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }
}
