using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class ThemeApplyDurabilityTests
{
    [Fact]
    public Task FailedBenignThemeApplicationStaysUnappliedAndCanBeRetried() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previousRoot = Utils.ROOT;
        var previousHttp = HttpHandlerHook.Wrap;
        var previousOwner = Dlg.Owner;
        var previousToastOwner = ToastHost.Owner;
        var previousHook = PluginHooks.OnFailure;
        var themeState = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground, Motion.UserEnabled);
        var home = Directory.CreateTempSubdirectory("tipcl-s06-theme-");
        var owner = new Window { Width = 1100, Height = 680 };
        try
        {
            HttpHandlerHook.Wrap = (_, _) => new Offline();
            Net.ResetClients();
            Utils.SetRoot(home.FullName);
            Config.Reset();
            const string originalColor = "#673389", chosenColor = "#236A8A", sample = "Synthetic Calm", broken = "Synthetic Broken";
            Config.CONFIG.Set("theme_color", originalColor);
            Config.CONFIG.Set("ui_dark", false);
            Config.CONFIG.Set("default_memory_mb", 3072L);
            Config.CONFIG.Save();
            string path = Config.CONFIG_FILE;
            byte[] settings = File.ReadAllBytes(path);
            var folder = home.CreateSubdirectory("themes");
            string themeFile = Path.Combine(folder.FullName, sample + ".json");
            File.WriteAllText(themeFile, """{"name":"Synthetic Calm","theme_color":"#236A8A"}""");
            File.WriteAllText(Path.Combine(folder.FullName, broken + ".json"), "{");
            byte[] theme = File.ReadAllBytes(themeFile);
            var host = new CompositionHost(Path.Combine(home.FullName, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            const string id = "rule-appearance";
            ReviewedPlan.Install(plugins, host, id, AppearancePlan.Capability, ReviewedPlan.Package(home.FullName, id));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var picker = Field<ComboBox>("_themePack");
            owner.Content = page;
            Dlg.Owner = owner;
            ToastHost.Owner = owner;
            owner.Show();
            await Wait(() => page.IsEnabled && Field<bool>("_loaded") && picker.Items.Count > 0);
            Assert.Equal(sample, Assert.Single(picker.Items));
            Button FindButton(string text) => Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(text));
            bool Toast(string text) => owner.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == I18nCore.Tr(text));
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Click(FindButton("保存为主题包"));
            await Wait(() => owner.OwnedWindows.Any());
            var prompt = Assert.Single(owner.OwnedWindows);
            Click(Assert.Single(prompt.GetLogicalDescendants().OfType<Button>(), b => b.IsCancel));
            await Wait(() => !owner.OwnedWindows.Any());
            Assert.Equal(2, Directory.GetFiles(folder.FullName).Length);
            Assert.Equal(settings, File.ReadAllBytes(path));

            var api = InProcessApi.Instance;
            await Assert.ThrowsAsync<ValueError>(() => api.CallAsync<PyDict>("load_theme", new { name = broken }));
            Assert.Equal(originalColor, Config.CONFIG.Get("theme_color"));
            Assert.Equal(settings, File.ReadAllBytes(path));

            var load = FindButton("加载");
            string preserved = path + ".fixture";
            File.Move(path, preserved);
            Directory.CreateDirectory(path);
            bool failed;
            object liveColor;
            try
            {
                Click(load);
                await Wait(() => Toast("加载失败") || Toast("已加载") || Equals(chosenColor, Config.CONFIG.Get("theme_color")));
                failed = Toast("加载失败");
                liveColor = Config.CONFIG.Get("theme_color");
                // Cover the old best-effort retry while the owned obstruction is still in place.
                await Task.Delay(TimeSpan.FromSeconds(2.4));
                Assert.Equal(settings, File.ReadAllBytes(preserved));
            }
            finally
            {
                Directory.Delete(path);
                File.Move(preserved, path);
            }
            Assert.True(failed, "The theme action reported success or silently changed live settings despite a blocked write.");
            Assert.Equal(originalColor, liveColor);
            Assert.Equal(settings, File.ReadAllBytes(path));
            Assert.Equal(theme, File.ReadAllBytes(themeFile));

            Click(load);
            await Wait(() => Toast("已加载"));
            Assert.Equal(chosenColor, Config.CONFIG.Get("theme_color"));
            Assert.Equal(3072L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            byte[] committed = File.ReadAllBytes(path);
            Assert.NotEqual(settings, committed);
            plugins.SetEnabled(id, false);
            await Wait(() => picker.Items.Count == 0);
            Assert.Contains(AppearancePlan.Capability, host.Pending);
            await Assert.ThrowsAsync<ValueError>(() => api.CallAsync<PyDict>("load_theme", new { name = sample }));
            Assert.Equal(committed, File.ReadAllBytes(path));
            Assert.Equal(theme, File.ReadAllBytes(themeFile));
            Config.Reset();
            Assert.Equal(chosenColor, Config.CONFIG.Get("theme_color"));
            Assert.Equal(3072L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previousOwner;
            ToastHost.Owner = previousToastOwner;
            Utils.SetRoot(previousRoot);
            Config.Reset();
            PluginHooks.OnFailure = previousHook;
            TipCL.App.Ui.Ui.ApplyTheme(themeState.IsDark);
            ThemeService.Apply(themeState.CurrentColor, themeState.CurrentBackground);
            Motion.Enabled = themeState.UserEnabled;
            HttpHandlerHook.Wrap = previousHttp;
            Net.ResetClients();
            home.Delete(recursive: true);
        }
    });

    private static async Task Wait(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(ready(), "Mounted appearance controls did not settle.");
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = request });
    }
}
