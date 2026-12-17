using System;
using System.IO;
using System.Threading;
using Avalonia.Headless;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LaunchPageProviderAcceptanceTests
{
    private const string Cap = "page.launch";
    private const string Owner = "community.acceptance.page";
    private const string Broken = "test.acceptance.broken";

    private static void RetryDelete(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Delete(path, true); return; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(50); }
        }
    }

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static PagePresentation Page(string title, params PageCard[] cards) => new(title, cards);

    [Fact]
    public void SafeModeKeepsTheNativeLaunchPageAndRejectsSelection()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-s1-page-safe-").FullName;
        try
        {
            string profile = Path.Combine(home, "composition.json");
            File.WriteAllText(profile, """
                {"schema":1,"layers":[{"id":"custom","select":{"page.launch":"community.acceptance.page@1.0.0"}}]}
                """);
            byte[] saved = File.ReadAllBytes(profile);
            var safe = new CompositionHost(profile, safeMode: true);
            using (CompositionHost.UseForTests(safe))
            using (new DefaultServiceBundle(safe))
            using (new DesktopPageBundle(safe))
            {
                Assert.Equal("tipcl.launch", safe.Provider(Cap));
                Assert.Same(DesktopPageBundle.Find("launch"), safe.Resolve<IPageProvider>(Cap));
                Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, null));
            }
            Assert.Equal(saved, File.ReadAllBytes(profile));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void AlternativeLaunchPageRendersAndRevokesAndBrokenProvidersFallBack() => TestApp.Run(() =>
    {
        using var extensions = ExtensionScope.Use();
        var home = Directory.CreateTempSubdirectory("tipcl-s1-page-").FullName;
        var host = new CompositionHost(Path.Combine(home, "composition.json"));
        using var isolated = CompositionHost.UseForTests(host);
        var original = Utils.ROOT;
        var previous = SynchronizationContext.Current;
        var motion = Motion.Enabled;
        MainWindow? window = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Motion.Enabled = false;
            DesktopPages.EnsureDefaults();
            window = new MainWindow { Width = 1000, Height = 660 };
            window.Show();
            Tick();
            window.Navigate("launch", true);
            Tick();

            // A: the shell route resolves the registered native default.
            Assert.Equal("tipcl.launch", host.Provider(Cap));
            Assert.Same(DesktopPageBundle.Find("launch"), host.Resolve<IPageProvider>(Cap));
            var native = Assert.IsType<LaunchPage>(window.CurrentPage);

            var adapter = host.RegisterAdapter<IPageProvider>(Cap, Owner,
                Page("Acceptance", new PageCard("Library", "Instance library", "library")),
                "1.0.0", Array.Empty<string>(), new[] { Cap });

            // F: a held lease blocks this capability, an unrelated page stays switchable.
            using (host.Acquire(Cap))
            {
                Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner));
                host.Select("slot.launch.news", "tipcl.launch.digest");
                Assert.Equal("tipcl.launch.digest", host.Provider("slot.launch.news"));
                host.Select("slot.launch.news", null);
            }

            // B: the approved data-only page replaces the real shell page.
            host.Select(Cap, Owner + "@1.0.0");
            Tick();
            Assert.Equal("Acceptance", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);

            // C: clearing the choice restores the same native page instance.
            host.Select(Cap, null);
            Tick();
            Assert.Same(native, window.CurrentPage);

            // E: a throwing native factory and a malformed presentation both leave the
            // current page in place instead of crashing the shell.
            host.Select(Cap, Owner + "@1.0.0");
            Tick();
            Assert.IsType<PresentationPage>(window.CurrentPage);
            using (host.Register<IPageProvider>(Cap, Broken,
                       new NativePageFactory("launch", "broken", "", () => throw new InvalidOperationException())))
            {
                host.Select(Cap, Broken);
                Tick();
                Assert.Same(native, window.CurrentPage);
            }
            using var malformed = host.RegisterAdapter<IPageProvider>(Cap, "community.acceptance.page.bad",
                Page("Bad", new PageCard("Unsafe", "External", "https://invalid.example/")),
                "1.0.0", Array.Empty<string>(), new[] { Cap });
            host.Select(Cap, "community.acceptance.page.bad");
            Tick();
            Assert.Same(native, window.CurrentPage);
            malformed.Dispose();
            adapter.Dispose();
            Tick();
            Assert.Same(native, window.CurrentPage);
            Assert.Contains(Cap, host.Pending);
        }
        finally
        {
            window?.Close();
            Tick();
            DesktopPages.Shutdown();
            Motion.Enabled = motion;
            Utils.SetRoot(original);
            Config.Reset();
            SynchronizationContext.SetSynchronizationContext(previous);
            RetryDelete(home);
        }
    });
}
