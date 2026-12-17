using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class JavaRuntimeServiceAcceptanceTests : IDisposable
{
    private const string Cap = "service.java.runtime";
    private const string Owner = "community.acceptance.java";
    private readonly string _original = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-s1-java-").FullName;
    private readonly Func<string, string> _probe = Java.VersionOutputHook;
    private readonly Dictionary<string, long> _majors = new();
    private string _exact = "", _near = "", _newest = "";
    private string Profile => Path.Combine(_home, "composition.json");

    public JavaRuntimeServiceAcceptanceTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        Java.ResetCaches();
    }

    public void Dispose()
    {
        Java.VersionOutputHook = _probe;
        Java.ResetCaches();
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    private static PyDict Need(long major) =>
        PyDict.Of("id", "1.20.1", "arguments", new PyDict(),
            "javaVersion", PyDict.Of("majorVersion", major));

    private string Runtime(string folder, long major)
    {
        string exe = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName, "java.exe");
        File.WriteAllText(exe, "fixture");
        Utils.WriteJson(Path.Combine(folder, "runtime.meta.json"), PyDict.Of("major", major));
        _majors[exe] = major;
        return exe;
    }

    private void SystemCandidates()
    {
        var rows = new List<object>
        {
            PyDict.Of("exe", _exact, "major", 17L, "name", "System 17")
        };
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        typeof(Java).GetField("_SYS_JAVA_DATA", flags)!.SetValue(null, rows);
        typeof(Java).GetField("_SYS_JAVA_T", flags)!.SetValue(null, Py.Time());
    }

    private void Fixture()
    {
        _newest = Runtime(Path.Combine(Config.CONFIG.java_dir, "a-newest"), 25L);
        _near = Runtime(Path.Combine(Config.CONFIG.java_dir, "b-nearest"), 21L);
        _exact = Runtime(Path.Combine(_home, "system"), 17L);
        Java.VersionOutputHook = path => "openjdk version \"" + _majors[path] + ".0.1\"";
        SystemCandidates();
    }

    private static JavaRuntimePlan ExplicitPlan() => new("rules",
        new[]
        {
            new JavaRuntimePlan.Step(true, JavaRuntimePlan.Pick.Exact, 1),
            new JavaRuntimePlan.Step(false, JavaRuntimePlan.Pick.Exact, 1),
            new JavaRuntimePlan.Step(true, JavaRuntimePlan.Pick.Newest, 17)
        },
        new[]
        {
            new JavaRuntimePlan.Step(true, JavaRuntimePlan.Pick.Exact, 1),
            new JavaRuntimePlan.Step(false, JavaRuntimePlan.Pick.Exact, 1),
            new JavaRuntimePlan.Step(true, JavaRuntimePlan.Pick.Nearest, 1)
        },
        provision: false);

    [Fact]
    public void RuntimeProvisioningHoldsTheLeaseUntilTheDownloadFinishes()
    {
        Fixture();
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<JavaRuntimePlan>(Cap, Owner, ExplicitPlan(),
            "1.0.0", Array.Empty<string>(), new[] { Cap });
        bool busy = false, rejected = false;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            busy = host.IsBusy(Cap);
            try { host.Select(Cap, Owner); }
            catch (InvalidOperationException) { rejected = true; }
            throw new HttpRequestException("offline fixture");
        });
        Assert.ThrowsAny<Exception>(() => Java.EnsureJavaForVersion(Need(99L), new DownloadManager(1)));
        Assert.True(busy);
        Assert.True(rejected);
        Assert.False(host.IsBusy(Cap));
        host.Select(Cap, Owner);
        Assert.Equal(Owner, host.Provider(Cap));
    }

    [Fact]
    public void JavaRuntimeAlternativeIsSelectableReversibleSafeAndPending()
    {
        Fixture();
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: the real selection entries resolve the shipped default.
        Assert.Equal("tipcl.java.runtime", host.Provider(Cap));
        Assert.Equal("publisher", JavaRuntimePlan.Require().Kind);
        Assert.Equal(_near, Java.PickJavaForVersion(Need(17L)));
        Assert.Equal(_newest, Java.JavaForInstaller("forge", null));
        Assert.Contains("自动下载", Java.AutomaticSelectionHint());

        var adapter = host.RegisterAdapter<JavaRuntimePlan>(Cap, Owner, ExplicitPlan(),
            "1.0.0", Array.Empty<string>(), new[] { Cap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(Cap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected rules prefer an exact system runtime and stop provisioning.
        host.Select(Cap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(Cap));
        Assert.Equal("rules", JavaRuntimePlan.Require().Kind);
        Assert.Equal(_exact, Java.PickJavaForVersion(Need(17L)));
        Assert.Equal(_exact, Java.JavaForInstaller("forge", null));
        Assert.Throws<LaunchError>(() => JavaRuntimePlan.Require().CheckProvision(17L));
        Assert.Contains("不会自动下载", Java.AutomaticSelectionHint());

        // D: safe mode ignores the saved selection and refuses writes.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.java.runtime", safe.Provider(Cap));
            Assert.Equal(_near, Java.PickJavaForVersion(Need(17L)));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing restores the default ranking without touching Java settings.
        host.Select(Cap, null);
        Assert.Equal("publisher", JavaRuntimePlan.Require().Kind);
        Assert.Equal(_near, Java.PickJavaForVersion(Need(17L)));
        Assert.Equal(_newest, Java.JavaForInstaller("forge", null));

        // E: a removed or mismatched provider fails closed instead of picking a runtime.
        host.Select(Cap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(Cap, host.Pending);
        Assert.Equal("tipcl.java.runtime", host.Provider(Cap));
        Assert.Throws<LaunchError>(() => JavaRuntimePlan.Require());
        Assert.Throws<LaunchError>(() => Java.PickJavaForVersion(Need(17L)));
        Assert.Throws<LaunchError>(() => Java.JavaForInstaller("forge", null));
        Assert.Contains("不可用", Java.AutomaticSelectionHint());
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(Cap, cold.Pending);
            Assert.Throws<LaunchError>(() => Java.PickJavaForVersion(Need(17L)));
            using (cold.RegisterAdapter<JavaRuntimePlan>(Cap, Owner, ExplicitPlan(),
                       "1.0.1", Array.Empty<string>(), new[] { Cap }))
            {
                Assert.Contains(Cap, cold.Pending);
                Assert.Throws<LaunchError>(() => Java.PickJavaForVersion(Need(17L)));
            }
            using var restored = cold.RegisterAdapter<JavaRuntimePlan>(Cap, Owner, ExplicitPlan(),
                "1.0.0", Array.Empty<string>(), new[] { Cap });
            Assert.Empty(cold.Pending);
            Assert.Equal(_exact, Java.PickJavaForVersion(Need(17L)));
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }
}
