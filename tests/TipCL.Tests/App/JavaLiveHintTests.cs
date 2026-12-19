using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class JavaLiveHintTests
{
    [Fact]
    public Task MountedJavaHintTracksOnlyCurrentPolicyAndStopsWhenDetached() => TestApp.RunAsync(async () =>
    {
        string priorRoot = Utils.ROOT;
        var priorConfig = Config.CONFIG;
        var priorData = priorConfig.data;
        long priorRevision = priorConfig.revision;
        var previousHook = PluginHooks.OnFailure;
        var home = Directory.CreateTempSubdirectory("tipcl-java-hint-");
        Window? window = null;
        JavaView? view = null;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", "inert-instances");
            Config.CONFIG.Set("java_dir", "inert-managed-empty");
            Config.CONFIG.Save();
            byte[] saved = File.ReadAllBytes(Config.CONFIG_FILE);
            Assert.False(Directory.Exists(Config.CONFIG.java_dir));
            var previousTasks = TaskStore.Rows.Select(row => row.Id).ToArray();
            int outbound = 0;
            using var offline = TestNetworkIsolation.Fake(_ =>
            {
                Interlocked.Increment(ref outbound);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            string stock = Java.AutomaticSelectionHint();
            view = new JavaView();
            window = new Window { Width = 1020, Height = 760, Content = view };
            window.Show();
            view.ShellAttach(null);
            await Wait(() => Text(view, I18nCore.Tr("没有找到 Java")) != null, "empty initial managed inventory not shown");
            var inventory = Assert.IsType<TextBlock>(Text(view, I18nCore.Tr("没有找到 Java")));
            var hint = Assert.IsType<TextBlock>(Text(view, stock));
            string local = I18nCore.Tr("自动选择：只使用本机 Java，启动游戏时不会自动下载。");
            string unavailable = I18nCore.Tr("Java 自动选择扩展不可用，请手动指定兼容的 Java。");

            // This flow can change the visible text only when the official runtime recipe
            // is available; the runtime/revoke checks below also cover missing official files.
            if (JavaRuntimePlan.Current(host).Available)
            {
                ReviewedPlan.Install(plugins, host, "local-first-launch", LaunchWorkflow.Capability,
                    ReviewedPlan.Package(home.FullName, "local-first-launch"));
                Assert.Equal(local, Java.AutomaticSelectionHint());
                await Wait(() => hint.Text == local, "launch workflow did not update the mounted hint");
                await Task.Run(() => host.Select(LaunchWorkflow.Capability, null));
                await Wait(() => hint.Text == stock, "worker-thread launch workflow reset did not update the hint");
            }

            ReviewedPlan.Install(plugins, host, "local-java", JavaRuntimePlan.Capability,
                ReviewedPlan.Package(home.FullName, "local-java"));
            Assert.Equal(local, Java.AutomaticSelectionHint());
            await Wait(() => hint.Text == local, "runtime policy did not update the mounted hint");
            await Task.Run(() => plugins.SetEnabled("local-java", false));
            Assert.Contains(JavaRuntimePlan.Capability, host.Pending);
            await Wait(() => hint.Text == unavailable, "revocation did not replace the old mounted hint");
            Assert.Same(inventory, Text(view, I18nCore.Tr("没有找到 Java")));

            window.Content = null;
            window.UpdateLayout();
            Assert.Null(view.GetVisualRoot());
            await Task.Run(() => host.Select(JavaRuntimePlan.Capability, null));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(unavailable, hint.Text);
            window.Content = view;
            window.UpdateLayout();
            await Wait(() => hint.Text == stock, "reattached view did not read the current policy");
            Assert.Same(inventory, Text(view, I18nCore.Tr("没有找到 Java")));
            Assert.Equal(previousTasks, TaskStore.Rows.Select(row => row.Id).ToArray());
            Assert.False(Directory.Exists(Config.CONFIG.java_dir));
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(0, Volatile.Read(ref outbound));
        }
        finally
        {
            view?.ShellDetach();
            window?.Close();
            PluginHooks.OnFailure = previousHook;
            Utils.SetRoot(priorRoot);
            Config.Reset();
            var restoredConfig = Config.CONFIG;
            restoredConfig.data = priorData;
            restoredConfig.revision = priorRevision;
            home.Delete(true);
        }
    });

    private static TextBlock? Text(Control view, string text) =>
        view.GetLogicalDescendants().OfType<TextBlock>().SingleOrDefault(block => block.Text == text);

    private static async Task Wait(Func<bool> ready, string expected)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < 4000)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(12);
        }
        Assert.True(ready(), expected);
    }
}
