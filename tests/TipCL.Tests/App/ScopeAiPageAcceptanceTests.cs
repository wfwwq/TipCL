using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Ai;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

/// <summary>
/// A–F acceptance for page.ai: a declarative card can replace the page without
/// creating a new AI page, revocation returns the cached native page with its
/// unsent draft, and safe mode keeps the shipped page provider.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class ScopeAiPageAcceptanceTests
{
    private const string Cap = "page.ai";
    private const string Provider = "community.scope-ai";
    private const string Stock = "tipcl.ai";

    private static T Field<T>(object page, string name) =>
        (T)page.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static string Draft(object page)
    {
        var input = Field<object>(page, "_input");
        return (string)input.GetType().GetProperty("Text")!.GetValue(input)!;
    }

    private static void SetDraft(object page, string text)
    {
        var input = Field<object>(page, "_input");
        input.GetType().GetProperty("Text")!.SetValue(input, text);
    }

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static PagePresentation Cards() =>
        new("AI 速览", new[] { new PageCard("实例库", "打开本地实例", "library") });

    // A closed headless window can release its directory handle a frame later on Windows.
    private static void DeleteHome(string home)
    {
        for (int attempt = 0; ; attempt++)
            try
            {
                Directory.Delete(home, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(25);
            }
    }

    [Fact]
    public void DeclarativeReplacementRestoresTheSameAiPageWithItsUnsentDraft() => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ =>
            new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        using var extensions = ExtensionScope.Use();
        var home = Directory.CreateTempSubdirectory("tipcl-ai-page-").FullName;
        var host = new CompositionHost(Path.Combine(home, "composition.json"));
        using var isolated = CompositionHost.UseForTests(host);
        var originalRoot = Utils.ROOT;
        var previous = SynchronizationContext.Current;
        var motion = Motion.Enabled;
        var owner = Dlg.Owner;
        MainWindow? window = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(
                new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Motion.Enabled = false;
            DesktopPages.EnsureDefaults();
            Assert.Equal(Stock, host.Provider(Cap));
            window = new MainWindow { Width = 1000, Height = 660 };
            window.Show();
            Tick();
            window.Navigate("ai", true);
            Tick();
            var ai = Assert.IsType<AiPage>(window.CurrentPage);
            SetDraft(ai, "draft before the provider switch");

            using (host.RegisterAdapter<IPageProvider>(Cap, Provider, Cards(), "1.0.0", Array.Empty<string>(), new[] { Cap }))
            {
                host.Select(Cap, Provider);
                Tick();
                Assert.Equal(Provider, host.Provider(Cap));
                Assert.Equal("AI 速览", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
            }
            Tick();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Same(ai, window.CurrentPage);
            Assert.Equal("draft before the provider switch", Draft(ai));
            Assert.Contains(Cap, host.Pending);
        }
        finally
        {
            window?.Close();
            Tick();
            DesktopPages.Shutdown();
            Dlg.Owner = owner;
            Motion.Enabled = motion;
            Utils.SetRoot(originalRoot);
            Config.Reset();
            SynchronizationContext.SetSynchronizationContext(previous);
            DeleteHome(home);
        }
    });

    [Fact]
    public void SafeModeIgnoresTheSavedChoiceAndARevokedProviderKeepsTheNativePage()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-ai-page-host-").FullName;
        string profile = Path.Combine(home, "composition.json");
        string choices = """{"schema":1,"layers":[{"id":"custom","select":{"page.ai":"community.scope-ai"}}]}""";
        try
        {
            File.WriteAllText(profile, choices);
            byte[] before = File.ReadAllBytes(profile);
            var host = new CompositionHost(profile);
            using (var scope = CompositionHost.UseForTests(host))
            using (var pages = new DesktopPageBundle(host))
            {
                var adapter = host.RegisterAdapter<IPageProvider>(Cap, Provider, Cards(), "1.0.0",
                    Array.Empty<string>(), new[] { Cap });
                Assert.Equal(Provider, host.Provider(Cap));
                adapter.Dispose();
                Assert.Equal(Stock, host.Provider(Cap));
                Assert.Contains(Cap, host.Pending);
                Assert.Same(DesktopPageBundle.Find("ai"), host.Resolve<IPageProvider>(Cap));
                Assert.Equal(before, File.ReadAllBytes(profile));

                host.Select(Cap, null);
                Assert.Empty(host.Pending);
                Assert.Equal(Stock, host.Provider(Cap));
            }

            File.WriteAllText(profile, choices);
            byte[] saved = File.ReadAllBytes(profile);
            var safe = new CompositionHost(profile, safeMode: true);
            using (var scope = CompositionHost.UseForTests(safe))
            using (var pages = new DesktopPageBundle(safe))
            using (safe.RegisterAdapter<IPageProvider>(Cap, Provider, Cards(), "1.0.0", Array.Empty<string>(), new[] { Cap }))
            {
                Assert.True(safe.SafeMode);
                Assert.Equal(Stock, safe.Provider(Cap));
                Assert.Same(DesktopPageBundle.Find("ai"), safe.Resolve<IPageProvider>(Cap));
                Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
                Assert.Equal(saved, File.ReadAllBytes(profile));
            }
        }
        finally
        {
            DeleteHome(home);
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedPageSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var pages = new DesktopPageBundle(host);
        using var adapter = host.RegisterAdapter<IPageProvider>(Cap, Provider, Cards(), "1.0.0",
            Array.Empty<string>(), new[] { Cap });

        using (host.Acquire(Cap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Provider));
            host.Select("page.launch", "tipcl.launch.quick");
        }
        Assert.Equal("tipcl.launch.quick", host.Provider("page.launch"));
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
    }
}
