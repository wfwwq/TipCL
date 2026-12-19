using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class FirstRunIngressTests
{
    [Fact]
    public Task StartupAndSettingsRerunShareOneWizardUntilItCloses() => TestApp.RunAsync(async () =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var extensions = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-first-run-ingress-").FullName;
        string oldRoot = Utils.ROOT;
        var oldConfig = Config.CONFIG.data;
        long oldRevision = Config.CONFIG.revision;
        var owner = Dlg.Owner;
        bool motion = Motion.Enabled;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        var oldHook = PluginHooks.OnFailure;
        var host = new CompositionHost(Path.Combine(home, "composition.json"));
        using var scope = CompositionHost.UseForTests(host);
        MainWindow? window = null;
        Task? startup = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string game = Path.Combine(home, "game");
            Config.CONFIG.Set("instances_dir", game);
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("feedback_consent", false);
            Config.CONFIG.Set("auto_check_update", false);
            Config.CONFIG.Set("default_memory_mb", 3072L);
            Config.CONFIG.Save();
            byte[] before = File.ReadAllBytes(Config.CONFIG_FILE);
            Motion.Enabled = false;
            DesktopPages.EnsureDefaults();
            using var plugins = new PluginHost(new PluginDirs(home));
            const string id = "rule-first-run";
            ReviewedPlan.Install(plugins, host, id, FirstRunPlan.Capability, ReviewedPlan.Package(home, id));

            window = new MainWindow { Width = 1120, Height = 780 };
            Dlg.Owner = window;
            startup = window.RunStartupPromptsAsync();
            Assert.Empty(window.OwnedWindows);
            window.Show();
            await Wait(() => window.OwnedWindows.Count > 0, "first-start wizard");
            var first = Assert.Single(window.OwnedWindows);

            window.Navigate("settings", instant: true);
            var settings = Assert.IsType<SettingsPage>(window.CurrentPage);
            settings.SelectTab(6); // The existing Settings → Feedback & About subpage.
            var rerun = ButtonNamed(settings, "重新运行向导");
            Assert.True(rerun.IsEffectivelyVisible && rerun.IsEnabled);
            Click(rerun);
            Assert.Same(first, Assert.Single(window.OwnedWindows));
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.True(Py.Truthy(Config.CONFIG.Get("first_run")));

            Click(ButtonNamed(first, I18nCore.Tr("跳过向导")));
            await startup.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(window.OwnedWindows);
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.Equal(3072L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            byte[] saved = File.ReadAllBytes(Config.CONFIG_FILE);

            Click(rerun);
            var repeat = Assert.Single(window.OwnedWindows);
            Assert.NotSame(first, repeat);
            Click(rerun);
            Assert.Same(repeat, Assert.Single(window.OwnedWindows));
            repeat.Close();
            await Wait(() => window.OwnedWindows.Count == 0, "closed revisit wizard");
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.False(Directory.Exists(game));
        }
        finally
        {
            if (window != null)
            {
                foreach (var panel in window.OwnedWindows.ToArray()) panel.Close();
                window.Close();
            }
            if (startup != null) await startup.WaitAsync(TimeSpan.FromSeconds(5));
            DesktopPages.Shutdown();
            PluginHooks.OnFailure = oldHook;
            Dlg.Owner = owner;
            Motion.Enabled = motion;
            Utils.SetRoot(oldRoot);
            Config.Reset();
            Config.CONFIG.data = oldConfig;
            Config.CONFIG.revision = oldRevision;
            TipCL.App.Ui.Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
            Directory.Delete(home, recursive: true);
        }
    });

    private static Button ButtonNamed(Control root, string text) => Assert.Single(root.GetLogicalDescendants().OfType<Button>(),
        button => AutomationProperties.GetName(button) == text);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Wait(Func<bool> ready, string label)
    {
        for (int i = 0; i < 150 && !ready(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }
        Assert.True(ready(), label);
    }
}
