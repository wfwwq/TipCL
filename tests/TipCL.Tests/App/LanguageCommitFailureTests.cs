using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LanguageCommitFailureTests
{
    [Fact]
    public Task CanceledOrFailedChoiceStaysUnconfirmedUntilAnExplicitSuccessfulRetry() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string original = Utils.ROOT, oldLanguage = I18nCore.CurrentLanguage();
        var oldNetwork = HttpHandlerHook.Wrap;
        var oldHook = PluginHooks.OnFailure;
        var oldOwner = Dlg.Owner;
        var home = Directory.CreateTempSubdirectory("tipcl-language-failure-");
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            HttpHandlerHook.Wrap = (_, _) => new Offline();
            Net.ResetClients();
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("language", "en");
            Config.CONFIG.Save();
            I18nCore.CurrentLang = "en";
            string path = Config.CONFIG_FILE;
            byte[] initial = File.ReadAllBytes(path);
            var host = new CompositionHost(Path.Combine(home.FullName, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            const string id = "rule-language";
            ReviewedPlan.Install(plugins, host, id, LanguagePlan.Capability, ReviewedPlan.Package(home.FullName, id));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var choices = Field<ComboBox>("_lang");
            var preview = Field<TextBlock>("_langPreview");
            var status = Field<TextBlock>("_saveState");
            bool Settled() => Field<DispatcherTimer?>("_saveTimer")?.IsEnabled != true && !Field<bool>("_saving");
            window.Content = page;
            Dlg.Owner = window;
            window.Show();
            await Wait(() => page.IsEnabled && Field<bool>("_loaded") && choices.IsEnabled && choices.ItemCount == 2);
            Assert.Equal(0, choices.SelectedIndex);

            choices.SelectedIndex = 1;
            choices.SelectedIndex = 0; // Revert before the ordinary debounce commits.
            await Wait(Settled);
            Assert.Equal("en", I18nCore.CurrentLanguage());
            Assert.Equal(initial, File.ReadAllBytes(path));

            string originalFile = path + ".fixture";
            File.Move(path, originalFile);
            Directory.CreateDirectory(path);
            string? failedStatus, languageAfterFailure, draftReceipt;
            object configuredAfterFailure;
            try
            {
                choices.SelectedIndex = 1;
                Assert.True(Field<DispatcherTimer>("_saveTimer").IsEnabled);
                await Wait(Settled);
                failedStatus = status.Text;
                languageAfterFailure = I18nCore.CurrentLanguage();
                configuredAfterFailure = Config.CONFIG.Get("language");
                draftReceipt = Field<string>("_lang0");
                Assert.Equal(1, choices.SelectedIndex);
                // The previous implementation retries after two seconds; keep the obstruction present throughout.
                await Task.Delay(TimeSpan.FromSeconds(2.4));
                Assert.Equal(initial, File.ReadAllBytes(originalFile));
            }
            finally
            {
                Directory.Delete(path);
                File.Move(originalFile, path);
            }

            Assert.Equal(I18nCore.Tr("保存失败", "en"), failedStatus);
            Assert.Equal("en", languageAfterFailure);
            Assert.Equal("en", configuredAfterFailure);
            Assert.Equal("en", draftReceipt);
            Assert.Equal(initial, File.ReadAllBytes(path));

            choices.SelectedIndex = 0;
            choices.SelectedIndex = 1;
            await Wait(Settled);
            Assert.Equal("zh_CN", Field<string>("_lang0"));
            Assert.Equal("zh_CN", I18nCore.CurrentLanguage());
            await Wait(() => preview.Text?.Contains("实例库 · 下载 · 模组 · 设置") == true);
            byte[] committed = File.ReadAllBytes(path);
            Assert.NotEqual(initial, committed);
            plugins.SetEnabled(id, false);
            await Wait(() => !choices.IsEnabled);
            Assert.Contains(LanguagePlan.Capability, host.Pending);
            Assert.Equal("zh_CN", I18nCore.CurrentLanguage());
            Assert.Equal(committed, File.ReadAllBytes(path));
            Config.Reset();
            I18nCore.InitLanguage();
            Assert.Equal("zh_CN", Config.CONFIG.Get("language"));
            Assert.Equal("zh_CN", I18nCore.CurrentLanguage());
            Assert.Equal(committed, File.ReadAllBytes(path));
        }
        finally
        {
            window.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(original);
            Config.Reset();
            I18nCore.CurrentLang = oldLanguage;
            HttpHandlerHook.Wrap = oldNetwork;
            Net.ResetClients();
            PluginHooks.OnFailure = oldHook;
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
        Assert.True(ready(), "Mounted language editor did not settle.");
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = request });
    }
}
