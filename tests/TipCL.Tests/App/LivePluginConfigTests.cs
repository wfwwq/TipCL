using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LivePluginConfigTests
{
    [Fact]
    public void SavingThenResettingANumberUpdatesTheRunningExtensionWithoutRestart() => TestApp.Run(() =>
    {
        var host = Runtime.Host;
        if (NodeRuntime.Locate(host.Dirs) == null) return;
        using var network = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("""{"schema":1,"plugins":[]}""") });
        string id = "live-config-" + Guid.NewGuid().ToString("N");
        string source = Directory.CreateTempSubdirectory("tipcl-live-config-").FullName;
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        try
        {
            File.WriteAllText(Path.Combine(source, PluginManifest.FileName), $$$$"""
                {"id":"{{{{id}}}}","name":"Config test","version":"1.0.0","runtime":"node","main":"main.js",
                 "config":{"count":{"type":"integer","min":1,"max":8,"default":4}}}
                """);
            File.WriteAllText(Path.Combine(source, "main.js"), """
                const fs = require("node:fs"), path = require("node:path");
                module.exports = { apply(ctx) {
                  const log = path.join(ctx.paths.data, "changes.txt");
                  fs.appendFileSync(log, "start:" + ctx.config.get().count + "\n");
                  ctx.config.onChange((key, value) => fs.appendFileSync(log, key + ":" + value + ":" + ctx.config.get()[key] + "\n"));
                }};
                """);
            var manager = host.Management();
            using (var plan = manager.PrepareLocal(source)) manager.Execute(plan);
            var result = host.ApproveAndEnable(id, host.Info(id).Manifest.Permissions);
            Assert.True(host.IsRunning(id), PyJson.Dumps(result));
            var page = new PluginsPage();
            var info = new PluginInfo { Id = id };
            string log = Path.Combine(host.Dirs.DataDir(id), "changes.txt");
            window.Show();
            void Save(string text)
            {
                page.FillAutoForm(info, panel);
                Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>()).Text = text;
                Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                        b => AutomationProperties.GetName(b) == I18nCore.Tr("保存"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Save("20"); // Invalid input must not publish any event.
            Assert.False(new PluginStateStore(host.Dirs.StateFile).Get(id).Config.ContainsKey("count"));
            Save("6");
            Assert.Equal(6L, new PluginStateStore(host.Dirs.StateFile).Get(id).Config["count"]);
            Save("");
            Assert.False(new PluginStateStore(host.Dirs.StateFile).Get(id).Config.ContainsKey("count"));
            Assert.True(SpinWait.SpinUntil(() => File.ReadAllLines(log).Length >= 3, TimeSpan.FromSeconds(3)),
                "Stored changes were not delivered: " + File.ReadAllText(log));
            Assert.Equal(new[] { "start:4", "count:6:6", "count:4:4" }, File.ReadAllLines(log));
        }
        finally
        {
            window.Close();
            if (host.StateStore.Get(id) != null) host.Uninstall(id, true);
            Directory.Delete(source, true);
        }
    });
}
