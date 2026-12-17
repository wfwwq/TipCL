using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class AppearancePlanTests
{
    private const string Id = "rule-appearance", Cap = AppearancePlan.Capability;

    [Fact]
    public async Task ReviewedThemeRulesLimitBothStoredAndImportedPackagesAtColdStart()
    {
        string expected = ReviewedPlan.Expected("appearance", "114994666CABD3BF348CB8E615A8A3E2EAE4F2DF340EC12AC0F2AADDF8B26D28");
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        string root = home.Dir;
        var api = GameDirectoryProbeTests.Offline(new EventBus());
#else
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-themes-").FullName;
        Utils.SetRoot(root);
        var api = InProcessApi.Instance;
#endif
        try
        {
            Config.Reset();
            Config.CONFIG.Set("ui_background", "private-wallpaper");
            Config.CONFIG.Set("custom_homepage", "old homepage");
            Config.CONFIG.Set("theme_color", "#673389");
            Config.CONFIG.Set("ui_dark", false);
            Config.CONFIG.Save();
            string profile = Path.Combine(root, "composition.json");
            var first = new CompositionHost(profile);
            await ReviewedPlan.WithManager(first, root, plugins =>
            {
                var plan = AppearancePlan.Current(first);
                Assert.Equal(expected, plan.Kind);
                if (plan.Available)
                {
                    Assert.Equal("#14181D", plan.Background("mist", true)![0]);
                    Assert.Contains("ui_background", Themes.SaveTheme("A").Keys);
                }
                else
                {
                    Assert.Null(plan.Background("mist", true));
                    Assert.Throws<ValueError>(() => Themes.SaveTheme("A"));
                }
                ReviewedPlan.Install(plugins, first, Id, Cap, ReviewedPlan.Package(root, Id));
                return Task.CompletedTask;
            });
            var host = new CompositionHost(profile);
#if WPF_CLIENT_TESTS
            await ReviewedPlan.WithManager(host, root, plugins =>
            {
                plugins.Discover();
#else
            await ReviewedPlan.WithManager(host, root, async plugins =>
            {
#endif
                plugins.LoadEnabled();
                var plan = AppearancePlan.Current(host);
                Assert.Equal("rules", plan.Kind);
                Assert.False(plan.AllowMotion);
                Assert.Equal(1000, plan.FpsSampleMs);
                Assert.Equal("#191B30", plan.Background("mist", true)![0]);
                string source = Path.Combine(root, "external.json");
                string destination = Path.Combine(root, "export.json");
                File.WriteAllText(source, """
                    {"name":"Z","theme_color":"#207766","ui_dark":true,"ui_background":"ignored",
                     "custom_homepage":"ignored","instances_dir":"ignored","ai_api_key":"ignored"}
                    """);
#if WPF_CLIENT_TESTS
                if (expected != "publisher") api.save_theme("A");
                api.save_theme("B");
                Assert.Equal("Z", api.import_theme(source));
                var rows = Assert.IsType<List<object>>(api.list_themes());
                api.load_theme("Z");
                Assert.Equal(destination, api.export_theme("A", destination));
                api.delete_theme("B");
#else
                if (expected != "publisher") await api.CallAsync<PyDict>("save_theme", new { name = "A" });
                await api.CallAsync<PyDict>("save_theme", new { name = "B" });
                Assert.Equal("Z", await api.CallAsync<string>("import_theme", new { path = source }));
                var rows = (await api.CallAsync<List<object>>("list_themes"))!;
                await api.CallAsync<PyDict>("load_theme", new { name = "Z" });
                Assert.Equal(destination, await api.CallAsync<string>("export_theme", new { name = "A", dest = destination }));
                await api.CallAsync<PyDict>("delete_theme", new { name = "B" });
#endif
                Assert.Equal(new[] { "Z", "A", "B" }, rows.Cast<PyDict>().Select(row => Py.S(row["name"])));
                Assert.Equal("#207766", Config.CONFIG.Get("theme_color"));
                Assert.Equal(true, Config.CONFIG.Get("ui_dark"));
                Assert.Equal("private-wallpaper", Config.CONFIG.Get("ui_background"));
                Assert.Equal("old homepage", Config.CONFIG.Get("custom_homepage"));
                Assert.NotEqual("ignored", Config.CONFIG.Get("instances_dir"));
                string imported = Path.Combine(root, "themes", "Z.json");
                Assert.DoesNotContain("ignored", File.ReadAllText(imported));
                Assert.Contains("#673389", File.ReadAllText(destination));
                Assert.DoesNotContain("private-wallpaper", File.ReadAllText(destination));
                Assert.False(File.Exists(Path.Combine(root, "themes", "B.json")));
                var saved = File.ReadAllBytes(imported);
                plugins.SetEnabled(Id, false);
                Assert.Contains(Cap, host.Pending);
                Assert.Throws<ValueError>(() => Themes.DeleteTheme("Z"));
                Assert.Equal(saved, File.ReadAllBytes(imported));
                host.Select(Cap, null);
                Assert.Equal(expected, AppearancePlan.Current(host).Kind);
                if (expected == "publisher")
                {
                    Assert.Equal("A", ((PyDict)Themes.ListThemes()[0])["name"]);
                    Assert.Contains("ui_background", Themes.SaveTheme("C").Keys);
                }
#if WPF_CLIENT_TESTS
                return Task.CompletedTask;
#endif
            });
        }
        finally
        {
#if !WPF_CLIENT_TESTS
            Utils.SetRoot(previous);
            Directory.Delete(root, true);
#endif
            Config.Reset();
        }
    }

    [Theory]
    [InlineData("\"palette\"", "\"ai_api_key\"")]
    [InlineData("#E8EAF7", "#010203")]
    [InlineData("#191B30", "#FFFFFF")]
    [InlineData("#E5F3ED", "not-css")]
    [InlineData("1000", "0")]
    [InlineData("\"order\":", "\"script\": \"unsafe\", \"order\":")]
    public void AppearancePackagesCannotUseScriptsOtherSettingsOrUnreadableColors(string field, string invalid)
    {
        string text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(field, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(field, invalid)));
    }
}
