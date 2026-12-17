using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

// S1 acceptance evidence for the launch-account domain capabilities. Each test drives
// the real host entry point, not the provider object directly.
public sealed class LaunchServiceAcceptanceTests : IDisposable
{
    private const string Cap = "service.launch";
    private const string Owner = "community.acceptance.launch";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-s1-launch-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static PyDict Fullscreen() => PyDict.Of("window_mode", "fullscreen");

    private static PyDict[] Notices() => new[]
    {
        PyDict.Of("level", "ok", "code", "ready", "title", "Ready", "detail", "checked"),
        PyDict.Of("level", "warn", "code", "warn", "title", "Warn", "detail", "checked"),
        PyDict.Of("level", "error", "code", "error", "title", "Error", "detail", "checked")
    };

    private static LaunchPresentation Rules(long width, long height, bool ready) =>
        new("rules", width, height, ready);

    [Fact]
    public void EveryScopedCapabilityResolvesThroughItsRegisteredDefaultProvider()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["service.launch"] = "tipcl.launch",
            ["service.launch.account"] = "tipcl.launch.account",
            ["service.launch.workflow"] = "tipcl.launch.workflow",
            ["service.java.runtime"] = "tipcl.java.runtime",
            ["service.playtime"] = "tipcl.playtime",
            ["service.playtime.summary"] = "tipcl.playtime.summary",
            ["service.crash.diagnosis"] = "tipcl.crash.diagnosis",
            ["service.auth.status"] = "tipcl.auth",
            ["page.launch"] = "tipcl.launch"
        };
        foreach (var pair in expected)
            Assert.Equal(pair.Value, host.Provider(pair.Key));
        Assert.Same(LaunchPresentation.Standard, host.Resolve<LaunchPresentation>(Cap));
        Assert.Same(LaunchAccountPlan.Default, host.Resolve<LaunchAccountPlan>("service.launch.account"));
        Assert.Same(LaunchWorkflow.Default, host.Resolve<LaunchWorkflow>("service.launch.workflow"));
        Assert.Same(JavaRuntimePlan.Default, host.Resolve<JavaRuntimePlan>("service.java.runtime"));
        Assert.Same(PlaytimeFormat.Standard, host.Resolve<PlaytimeFormat>("service.playtime"));
        Assert.Same(PlaytimePlan.Default, host.Resolve<PlaytimePlan>("service.playtime.summary"));
        Assert.Same(CrashPlan.Default, host.Resolve<CrashPlan>("service.crash.diagnosis"));
        Assert.Same(AccountStatus.Standard, host.Resolve<AccountStatus>("service.auth.status"));
        Assert.Same(DesktopPageBundle.Find("launch"), host.Resolve<IPageProvider>("page.launch"));
    }

    [Fact]
    public void LaunchDisplayAlternativeIsSelectedRevokedSafeAndPendingWithoutTouchingUserState()
    {
        File.WriteAllText(Path.Combine(_home, "user-data.txt"), "keep-me");
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: the real display entry resolves the registered default.
        Assert.Equal("tipcl.launch", host.Provider(Cap));
        Assert.Equal(new object[] { 1280L, 720L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
        Assert.Equal(new[] { "[预检:warn] Warn: checked", "[预检:error] Error: checked" },
            LaunchDisplay.Notices(BusinessServices.LaunchView, Notices()));

        // B: an approved data-only provider is selectable and changes observable output.
        var adapter = host.RegisterAdapter<LaunchPresentation>(Cap, Owner, Rules(960, 540, true),
            "1.0.0", Array.Empty<string>(), new[] { Cap });

        // F: an in-flight launch holds the lease, so this capability cannot switch;
        // an unrelated capability still can.
        using (host.Acquire(Cap))
        {
            Assert.True(host.IsBusy(Cap));
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        host.Select(Cap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(Cap));
        Assert.Equal("1.0.0", host.Version(Cap));
        Assert.Equal(new object[] { 960L, 540L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
        Assert.Contains(LaunchDisplay.Notices(BusinessServices.LaunchView, Notices()),
            line => line.StartsWith("[预检:ok] Ready", StringComparison.Ordinal));

        // C: revoking the selection returns to the default display policy without
        // removing the user's own files or unrelated choices.
        host.Select(Cap, null);
        Assert.Equal("tipcl.launch", host.Provider(Cap));
        Assert.Equal(new object[] { 1280L, 720L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
        Assert.DoesNotContain(LaunchDisplay.Notices(BusinessServices.LaunchView, Notices()),
            line => line.StartsWith("[预检:ok]", StringComparison.Ordinal));
        Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        Assert.Equal("keep-me", File.ReadAllText(Path.Combine(_home, "user-data.txt")));

        // D: safe mode ignores the saved selection and refuses writes.
        host.Select(Cap, Owner + "@1.0.0");
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.launch", safe.Provider(Cap));
            Assert.Equal(new object[] { 1280L, 720L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, null));
            Assert.Throws<InvalidOperationException>(() => safe.Reload());
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // E: removing the provider keeps the selection pending, degrades to the neutral
        // display policy and never removes or rewrites the profile.
        adapter.Dispose();
        Assert.Contains(Cap, host.Pending);
        Assert.Equal("tipcl.launch", host.Provider(Cap));
        Assert.Equal("off", LaunchPresentation.Current(host).Kind);
        var fallback = LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L);
        Assert.Equal(new object[] { 100L, 100L }, fallback); // Neutral imposes no floor
        Assert.DoesNotContain(LaunchDisplay.Notices(BusinessServices.LaunchView, Notices()),
            line => line.StartsWith("[预检:ok]", StringComparison.Ordinal));
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(Cap, cold.Pending);
            Assert.Equal("off", LaunchPresentation.Current(cold).Kind);
            Assert.Equal(new object[] { 100L, 100L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
            // A different version cannot satisfy the pinned reference.
            using (cold.RegisterAdapter<LaunchPresentation>(Cap, Owner, Rules(960, 540, true),
                       "1.0.1", Array.Empty<string>(), new[] { Cap }))
            {
                Assert.Contains(Cap, cold.Pending);
                Assert.Equal("tipcl.launch", cold.Provider(Cap));
                Assert.Equal(new object[] { 100L, 100L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
            }
            // Restoring the exact pinned receipt activates it without editing the profile.
            using var restored = cold.RegisterAdapter<LaunchPresentation>(Cap, Owner, Rules(960, 540, true),
                "1.0.0", Array.Empty<string>(), new[] { Cap });
            Assert.Empty(cold.Pending);
            Assert.Equal(Owner, cold.Provider(Cap));
            Assert.Equal(new object[] { 960L, 540L }, LaunchFlow.ResolveResolution(Fullscreen(), 100L, 100L));
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }
}
