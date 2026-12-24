using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginDirectPublicationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARejectedStateWriteDoesNotPublishNewOrReplacementPackageFiles(bool update)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        var events = manager.Bus.Subscribe();
        const string id = "view-example";
        string source = Directory.CreateDirectory(Path.Combine(home.Dir, "source")).FullName;
        void Install(string version)
        {
            File.WriteAllText(Path.Combine(source, PluginManifest.FileName), """
                {"id":"view-example","runtime":"declarative","version":"VERSION","permissions":["slot.launch.news"],
                 "contributes":{"providers":[{"capability":"slot.launch.news","title":"Read",
                 "cards":[{"title":"Library","text":"Go to library","route":"library"}]}]}}
                """.Replace("VERSION", version));
            var action = Task.Factory.StartNew(() => manager.Market.InstallPackage(null, source,
                new PluginMarket.InstallOptions { Source = "local" }), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            string request = "";
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict prompt &&
                        Equals(prompt.Get("plugin"), id)) request = Py.S(prompt.Get("request_id"));
                return request.Length > 0;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(manager.Reply(request, true));
            action.GetAwaiter().GetResult();
        }
        try
        {
            if (update) Install("1.0.0");
            // A prior release used this fixed path for the only recovery copy.
            string recovery = Directory.CreateDirectory(Path.Combine(dirs.BackupRoot, id)).FullName;
            string oldBytes = Path.Combine(recovery, "previous-package.txt");
            File.WriteAllText(oldBytes, "retained");
            string current = dirs.PluginDir(id);
            string blocked = dirs.StateFile + ".tmp";
            Directory.CreateDirectory(blocked);
            var error = Record.Exception(() => Install("2.0.0"));
            Assert.True(error is IOException || error is UnauthorizedAccessException, error?.ToString());
            Assert.Equal(update, Directory.Exists(current));
            if (update) Assert.Equal("1.0.0", PluginManifest.LoadDir(current).Version);
            Assert.Equal(update ? "1.0.0" : null, new PluginStateStore(dirs.StateFile).Get(id)?.Version);
            Assert.False(Directory.Exists(Path.Combine(dirs.StagingRoot, id)));
            Directory.Delete(blocked);
            Install("2.0.0");
            Assert.Equal("2.0.0", PluginManifest.LoadDir(current).Version);
            var installed = new PluginStateStore(dirs.StateFile).Get(id);
            Assert.Equal("2.0.0", installed.Version);
            Assert.False(installed.Enabled);
            Assert.Equal("retained", File.ReadAllText(oldBytes));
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
