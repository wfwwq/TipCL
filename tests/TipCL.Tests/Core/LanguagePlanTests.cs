using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if WPF_CLIENT_TESTS
using System.Runtime.CompilerServices;
#else
using TipCL.App.Common;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LanguagePlanTests
{
    private const string Id = "rule-language", Cap = LanguagePlan.Capability;

    [Theory]
    [InlineData("valid")]
    [InlineData("permission")]
    [InlineData("payload")]
    [InlineData("safe")]
#if WPF_CLIENT_TESTS
    public void LanguagePackageControlsTheRealBridgeAfterRestartAndRevocation(string state)
#else
    public async Task LanguagePackageControlsTheRealBridgeAfterRestartAndRevocation(string state)
#endif
    {
        var expected = ReviewedPlan.Expected("language", "70FC6087744165EA8236D9538A7DE75BAE0A1831300827486ED9CE746F0A10A4");
        string oldLanguage = I18nCore.CurrentLang;
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        string root = home.Dir;
        var attachments = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
        IDisposable Scope(CompositionHost host) => ReviewedPlan.Scope(host);
#else
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-language-").FullName;
        Utils.SetRoot(root);
        var api = InProcessApi.Instance;
        IDisposable Scope(CompositionHost host) => CompositionHost.UseForTests(host);
#endif
        try
        {
            Config.Reset();
            Config.CONFIG.Set("language", "en");
            Config.CONFIG.Save();
            byte[] before = File.ReadAllBytes(Config.CONFIG_FILE);
            var dirs = new PluginDirs(root);
            string profile = Path.Combine(root, "composition.json");
            var first = new CompositionHost(profile);
            using (Scope(first))
            using (new DefaultServiceBundle(first))
            {
                var stock = LanguagePlan.Current(first);
                Assert.Equal(expected, stock.Kind);
                Assert.Equal(stock.Available ? "Settings" : "设置", I18nCore.Tr("设置", "xx"));
                if (stock.Available) Assert.Equal("zh_CN", I18nCore.AvailableLanguages().Keys.First());
                else Assert.Empty(I18nCore.AvailableLanguages());
                I18nCore.InitLanguage("zh-CN");
                Assert.Equal("zh_CN", I18nCore.CurrentLanguage());
                Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
#if WPF_CLIENT_TESTS
                var manager = new PluginManager(null, null, dirs);
                try
                {
                    ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(root, Id));
                    if (state == "permission") manager.State.Update(Id, r => r.GrantedPermissions.Clear());
                }
                finally { manager.Shutdown(TimeSpan.FromSeconds(1)); }
#else
                using var manager = new PluginHost(dirs);
                ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(root, Id));
                if (state == "permission") manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
                if (state == "payload") File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            }

            byte[] selection = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile, safeMode: state == "safe");
            using var scope = Scope(cold);
            using var bundle = new DefaultServiceBundle(cold);
            Config.Reset();
            I18nCore.InitLanguage();
            Assert.Equal("en", I18nCore.CurrentLanguage());
            if (state != "safe") Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
#if WPF_CLIENT_TESTS
            var plugins = new PluginManager(null, null, dirs);
            try
            {
                plugins.Discover();
#else
            using var plugins = new PluginHost(dirs);
            {
#endif
                plugins.LoadEnabled();
                Assert.Equal(selection, File.ReadAllBytes(profile));
                var current = LanguagePlan.Current(cold);
                if (state == "safe") { Assert.Equal(expected, current.Kind); return; }
                if (state != "valid")
                {
                    Assert.Contains(Cap, cold.Pending);
                    Assert.False(current.Available);
                    Assert.Throws<ValueError>(() => I18nCore.SetLanguage("zh_CN"));
                    Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
                    return;
                }

                Assert.Equal("rules", current.Kind);
                Assert.Equal(new[] { "实例库", "下载", "模组", "设置" }, current.Preview);
                Assert.Equal("设置", I18nCore.Tr("设置", "xx"));
                using (cold.Acquire(Cap)) Assert.Throws<InvalidOperationException>(() => cold.Select(Cap, null));
#if WPF_CLIENT_TESTS
                Assert.Equal("en", api.available_languages().Keys.First());
                api.set_language("zh-Hans");
                Assert.Equal("zh_CN", api.get_language());
                Assert.Equal("设置", api.translate("设置"));
                Assert.Equal("Settings", api.translate("设置", "en-GB"));
                api.set_language("en-GB");
#else
                var languages = await api.CallAsync<Dictionary<string, string>>("available_languages");
                Assert.Equal("en", languages!.Keys.First());
                await api.CallAsync<PyDict>("set_language", new { lang = "zh-Hans" });
                Assert.Equal("zh_CN", await api.CallAsync<string>("get_language"));
                Assert.Equal("设置", await api.CallAsync<string>("translate", new { key = "设置" }));
                Assert.Equal("Settings", await api.CallAsync<string>("translate", new { key = "设置", lang = "en-GB" }));
                await api.CallAsync<PyDict>("save_settings", new { data = new { language = "en-GB" } });
#endif
                Assert.Equal("en", I18nCore.CurrentLanguage());
                Assert.Equal("en", Config.CONFIG.Get("language"));
                plugins.SetEnabled(Id, false);
                Assert.Contains(Cap, cold.Pending);
                Assert.Empty(I18nCore.AvailableLanguages());
                Assert.Equal("Settings", I18nCore.Tr("设置")); // trusted UI remains readable
#if WPF_CLIENT_TESTS
                byte[] revoked = File.ReadAllBytes(Config.CONFIG_FILE);
                Assert.Throws<ValueError>(() => api.set_language("zh_CN"));
                Assert.Throws<ValueError>(() => api.translate("设置", "zh_CN"));
#else
                await api.CallAsync<PyDict>("update_settings", new { language = "en", download_threads = 7 });
                Assert.Equal(7, Py.Int(Config.CONFIG.Get("download_threads")));
                byte[] revoked = File.ReadAllBytes(Config.CONFIG_FILE);
                await Assert.ThrowsAsync<ValueError>(() => api.CallAsync<PyDict>("set_language", new { lang = "zh_CN" }));
                await Assert.ThrowsAsync<ValueError>(() => api.CallAsync<string>("translate", new { key = "设置" }));
                await Assert.ThrowsAsync<ValueError>(() => api.CallAsync<PyDict>("save_settings",
                    new { data = new { language = "zh_CN", download_threads = 9 } }));
                Assert.Equal(7, Py.Int(Config.CONFIG.Get("download_threads")));
#endif
                Assert.Equal(revoked, File.ReadAllBytes(Config.CONFIG_FILE));
                int changes = 0;
                cold.Changed += key => { if (key == Cap) changes++; };
                cold.Select(Cap, null);
                Assert.Equal(1, changes);
                Assert.Equal(expected, LanguagePlan.Current(cold).Kind);
                Assert.Equal("en", I18nCore.CurrentLanguage());
            }
#if WPF_CLIENT_TESTS
            finally { plugins.Shutdown(TimeSpan.FromSeconds(1)); }
#endif
        }
        finally
        {
            I18nCore.CurrentLang = oldLanguage;
#if WPF_CLIENT_TESTS
            PluginAttachments.Dirs = attachments;
            PluginHooks.OnError = hook;
#else
            Utils.SetRoot(previous);
            Directory.Delete(root, true);
#endif
            Config.Reset();
        }
    }

    [Theory]
    [InlineData("\"en_GB\": \"en\"", "\"zh_CN\": \"en\"")]
    [InlineData("\"zh_Hans\": \"zh_CN\"", "\"zh_Hans\": \"untrusted\"")]
    [InlineData("\"实例库\"", "\"approve service\"")]
    [InlineData("\"aliases\":", "\"script\":")]
    public void PackagesCannotOverrideCanonicalLocalesOrInjectUiText(string from, string to)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(from, to)));
    }
}
