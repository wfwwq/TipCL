using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class InitialMarketLoadTests
{
    public sealed class NoOp : ITipCLPlugin { public void Apply(IPluginContext context) { } }

    [Fact]
    public async Task FailedFirstActivationDoesNotReportInstalledOrRetainAnEnabledRecord()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var oldDirs = PluginAttachments.Dirs;
        var oldHook = PluginHooks.OnError;
        var host = new PluginManager(null, null, dirs);
        var events = host.Bus.Subscribe();
        const string id = "first-activation";
        string src = Directory.CreateDirectory(Path.Combine(home.Dir, "candidate")).FullName;
        string dll = Path.GetFileName(typeof(NoOp).Assembly.Location);
        File.WriteAllText(Path.Combine(src, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
            "id", id, "version", "1.0.0", "runtime", "dotnet", "assembly", dll, "entryType", typeof(NoOp).FullName)));
        string saved = Path.Combine(Directory.CreateDirectory(dirs.DataDir(id)).FullName, "saved.txt");
        File.WriteAllText(saved, "retain data from previous uninstall");
        async Task<Exception?> Install()
        {
            var operation = Task.Factory.StartNew(() => host.Market.InstallPackage(null, src, new PluginMarket.InstallOptions()),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            string request = "";
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict prompt &&
                        Equals(prompt.Get("plugin"), id)) request = Py.S(prompt.Get("request_id"));
                return request.Length > 0;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(host.Reply(request, true));
            return await Record.ExceptionAsync(async () => { await operation; });
        }
        try
        {
            // Valid manifest, but a broken distribution omitted its declared assembly.
            Assert.IsType<RuntimeError>(await Install());
            Assert.Null(host.Get(id));
            Assert.Null(new PluginStateStore(dirs.StateFile).Get(id));
            Assert.False(Directory.Exists(dirs.PluginDir(id)));
            Assert.Equal("retain data from previous uninstall", File.ReadAllText(saved));

            File.Copy(typeof(NoOp).Assembly.Location, Path.Combine(src, dll));
            Assert.Null(await Install());
            Assert.True(host.Get(id).DotNetLoaded);
            Assert.True(new PluginStateStore(dirs.StateFile).Get(id).Enabled);
            Assert.Equal("retain data from previous uninstall", File.ReadAllText(saved));
        }
        finally
        {
            host.Shutdown(TimeSpan.FromSeconds(2));
            host.Bus.Unsubscribe(events);
            events.Dispose();
            PluginAttachments.Dirs = oldDirs;
            PluginHooks.OnError = oldHook;
        }
    }
}
