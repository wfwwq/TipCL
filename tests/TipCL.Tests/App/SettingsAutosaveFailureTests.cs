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
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class SettingsAutosaveFailureTests
{
    [Fact]
    public Task UnwritableConfigNeverAppearsSavedAndAnExplicitRetryPersistsTheEdit() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        var previousRoot = Utils.ROOT;
        var previousHttp = HttpHandlerHook.Wrap;
        var previousOwner = Dlg.Owner;
        using var directory = new Scratch();
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            HttpHandlerHook.Wrap = (_, _) => new Offline();
            Net.ResetClients();
            Utils.SetRoot(directory.Path);
            Config.Reset();
            const long initial = 4096, edit = 8192;
            Config.CONFIG.Set("default_memory_mb", initial);
            Config.CONFIG.Save();
            string path = Config.CONFIG_FILE, original = path + ".fixture";
            byte[] saved = File.ReadAllBytes(path);
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            var page = new SettingsPage();
            T Field<T>(string key) => (T)typeof(SettingsPage).GetField(key, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var status = Field<TextBlock>("_saveState");
            var memory = Field<Slider>("_mem");
            window.Content = page;
            Dlg.Owner = window;
            window.Show();
            await Wait(() => page.IsEnabled && Field<bool>("_loaded"));
            Assert.Equal(initial, memory.Value);

            File.Move(path, original);
            Directory.CreateDirectory(path);
            string? failedStatus;
            try
            {
                memory.Value = edit;
                Assert.Equal(I18nCore.Tr("保存中…"), status.Text);
                Assert.True(Field<DispatcherTimer>("_saveTimer").IsEnabled);
                Assert.Equal(saved, File.ReadAllBytes(original));
                await Wait(() => !Field<DispatcherTimer>("_saveTimer").IsEnabled && !Field<bool>("_saving"));
                failedStatus = status.Text;
                Assert.Equal(edit, memory.Value); // Keep the user's correction in the mounted form.
                // Keep the obstruction in place through the legacy two-second retry.
                await Task.Delay(TimeSpan.FromSeconds(2.5));
                Assert.Equal(saved, File.ReadAllBytes(original));
            }
            finally
            {
                Directory.Delete(path);
                File.Move(original, path);
            }
            Assert.Equal(I18nCore.Tr("保存失败"), failedStatus);
            Assert.Equal(saved, File.ReadAllBytes(path));
            // Retry the same final value through actual editor changes. A stale saved cache would skip it.
            memory.Value = edit + 256;
            memory.Value = edit;
            Assert.Equal(I18nCore.Tr("保存中…"), status.Text);
            await Wait(() => !Field<DispatcherTimer>("_saveTimer").IsEnabled && !Field<bool>("_saving"));
            Assert.Equal(I18nCore.Tr("已自动保存"), status.Text);
            Assert.Equal(edit, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Config.Reset();
            Assert.Equal(edit, Py.Int(Config.CONFIG.Get("default_memory_mb")));
        }
        finally
        {
            window.Close();
            Dlg.Owner = previousOwner;
            Utils.SetRoot(previousRoot);
            Config.Reset();
            HttpHandlerHook.Wrap = previousHttp;
            Net.ResetClients();
        }
    });

    private static async Task Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(condition(), "Mounted settings page did not settle.");
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = request });
    }

    private sealed class Scratch : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("tipcl-s04-autosave-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
