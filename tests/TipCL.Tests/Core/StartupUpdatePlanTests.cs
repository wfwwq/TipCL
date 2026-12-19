using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using System.Linq;
using System.Text.Json;
using TipCL.ExtensionUi;
using TipCL.Presentation;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class StartupUpdatePlanTests
{
    private const string Id = "rule-update-notice", Cap = StartupUpdatePlan.Capability;
    private static readonly string Minor = Updater._parse(AppInfo.APP_VERSION)[0] + ".999.0";

    [Fact]
    public void ReviewedPackageChoosesQuietHoursAndNotificationsIndependentlyOfStock()
    {
        var host = new CompositionHost();
        using var defaults = new DefaultServiceBundle(host);
        var stock = StartupUpdatePlan.Current(host);
        Assert.Equal(ReviewedPlan.Expected("update-notice", "34697D0B796EC04460F19C9DBC5B3812774838889AD0B1BE62CA1936708CCA6A"), stock.Kind);
        if (stock.Kind == "publisher")
        {
            Assert.Equal(3, stock.DelaySeconds(0));
            Assert.Equal("confirm", stock.Notice(Minor));
        }
        else Assert.Null(stock.DelaySeconds(12));
        Assert.Null(StartupUpdatePlan.Current(new CompositionHost(safeMode: true)).DelaySeconds(12));
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        using var scope = ReviewedPlan.Scope(host);
        string root = home.Dir;
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var plugins = new PluginManager(null, null, new PluginDirs(root));
#else
        using var pages = new DesktopPageBundle(host);
        void CheckNoticeReport(bool missing)
        {
            using var output = new StringWriter();
            int code = BundleCommand.Execute(host, [BundleCommand.Flag, "doctor"], output, TextWriter.Null);
            using var report = JsonDocument.Parse(output.ToString());
            Assert.Equal(missing, report.RootElement.GetProperty("missing").EnumerateArray().Any(x => x.GetString() == Cap));
            if (missing) Assert.Equal(1, code);
        }
        CheckNoticeReport(stock.Kind == "off");
        var home = Directory.CreateTempSubdirectory("tipcl-update-plan-");
        using var scope = CompositionHost.UseForTests(host);
        string root = home.FullName;
        var plugins = new PluginHost(new PluginDirs(root));
#endif
        try
        {
            ReviewedPlan.Install(plugins, host, Id, Cap, ReviewedPlan.Package(root, Id));
            var selected = StartupUpdatePlan.Current(host);
            Assert.Equal("rules", selected.Kind);
#if !WPF_CLIENT_TESTS
            CheckNoticeReport(false);
#endif
            Assert.Null(selected.DelaySeconds(7));
            Assert.Equal(10, selected.DelaySeconds(8));
            Assert.Equal(5, selected.DelaySeconds(12));
            Assert.Null(selected.DelaySeconds(22));
            Assert.Equal("skip", selected.Notice("9000.0.0-preview"));
            Assert.Equal("confirm", selected.Notice("9000.0.0"));
            Assert.Equal("toast", selected.Notice(Minor));
            Assert.Equal("skip", selected.Notice("v9000.0.0-rc.1+build-linux"));
            Assert.Equal("skip", selected.Notice("9000.0.0-"));
            Assert.Equal("confirm", selected.Notice("9000.0.0+build-linux"));
            Assert.Equal("toast", selected.Notice("v" + Minor + "+build-linux"));
            plugins.SetEnabled(Id, false);
            Assert.Contains(Cap, host.Pending);
#if !WPF_CLIENT_TESTS
            CheckNoticeReport(false);
#endif
            Assert.Null(StartupUpdatePlan.Current(host).DelaySeconds(8));
            host.Select(Cap, null);
            Assert.Same(stock, StartupUpdatePlan.Current(host));
        }
        finally
        {
#if WPF_CLIENT_TESTS
            plugins.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
#else
            plugins.Dispose();
            home.Delete(true);
#endif
        }
    }

    [Theory]
    [InlineData("\"from\": 12", "\"from\": 11")]
    [InlineData("\"delaySeconds\": 10", "\"delaySeconds\": 0.5")]
    [InlineData("\"show\": \"confirm\"", "\"show\": \"install\"")]
    [InlineData("\"when\": \"preview\"", "\"url\": \"https://example.invalid\"")]
    public void RejectsAmbiguousOrUnsafeUpdatePrograms(string from, string to)
    {
        string manifest = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(from, to)));
    }

#if !WPF_CLIENT_TESTS
    [Theory]
    [InlineData("{\"auto_check_update\":false}", true)]
    [InlineData("{\"auto_check_update\":true}", false)]
    [InlineData("{\"auto_check_update\":\"false\"}", false)]
    [InlineData("{", false)]
    public void DoctorOnlyHonorsAnExplicitOptOutWithoutChangingSettings(string json, bool disabled)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-notice-opt-out-");
        try
        {
            var path = Path.Combine(home.FullName, "config.json");
            File.WriteAllText(path, json);
            Assert.Equal(disabled, BundleCommand.AutomaticUpdatesDisabled(path));
            Assert.Equal(json, File.ReadAllText(path));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public async Task RealStartupSequenceHonorsConsentAndDiscardsRevokedOrDisabledResults()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-startup-notice-");
        try
        {
            string path = Path.Combine(home.FullName, "composition.json");
            var first = new CompositionHost(path);
            var dirs = new PluginDirs(home.FullName);
            using (CompositionHost.UseForTests(first))
            using (var bundle = new DefaultServiceBundle(first))
            using (var plugins = new PluginHost(dirs))
            {
                // Keep the shipped decision rules but make the test independent of local hour.
                string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
                string anytime = sample[..sample.IndexOf("\"schedule\"", StringComparison.Ordinal)]
                    + "\"schedule\":[{\"from\":0,\"until\":24,\"delaySeconds\":0}],"
                    + sample[sample.IndexOf("\"rules\"", StringComparison.Ordinal)..];
                ReviewedPlan.Install(plugins, first, Id, Cap, ReviewedPlan.Package(home.FullName, Id, anytime));
            }

            var host = new CompositionHost(path);
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var restarted = new PluginHost(dirs);
            var startup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool enabled = true, approve = false, revoke = false, disableDuringCheck = false;
            int checks = 0, prompts = 0, toasts = 0, downloads = 0;
            Task Run(string latest) => StartupUpdatePlan.RunAsync(host, startup.Task, () => enabled,
                () =>
                {
                    checks++;
                    if (disableDuringCheck) enabled = false;
                    return Task.FromResult((latest, "release notes"));
                },
                version => { Assert.Equal(latest, version); toasts++; },
                (version, notes) =>
                {
                    Assert.Equal(latest, version);
                    Assert.Equal("release notes", notes);
                    prompts++;
                    if (revoke) restarted.SetEnabled(Id, false);
                    return Task.FromResult(approve);
                },
                () => { downloads++; return Task.CompletedTask; });

            var pending = Run(Minor);
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, checks);
            Assert.Contains(Id, restarted.LoadEnabled());
            startup.SetResult(true);
            await pending;
            await Run("9000.0.0-preview");
            await Run("");
            await Run("9000.0.0");
            Assert.Equal((4, 1, 1, 0), (checks, prompts, toasts, downloads));
            approve = true;
            await Run("9000.0.0");
            disableDuringCheck = true;
            await Run("9000.0.0");
            await Run("9000.0.0");
            Assert.Equal((6, 2, 1, 1), (checks, prompts, toasts, downloads));
            enabled = true;
            disableDuringCheck = false;
            revoke = true;
            await Run("9000.0.0");
            await Run(Minor);
            Assert.Equal((7, 3, 1, 1), (checks, prompts, toasts, downloads));
        }
        finally { home.Delete(true); }
    }
#endif
}
