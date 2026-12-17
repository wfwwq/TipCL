using System;
using System.IO;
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
public sealed class FirstRunPlanTests
{
    private const string Id = "rule-first-run", Cap = FirstRunPlan.Capability;

    [Fact]
    public async Task ReviewedWizardChangesTheFlowWithoutImplicitOrHiddenWrites()
    {
        string expected = ReviewedPlan.Expected("first-run", "259C99FF32B841BA5C8BE34E999FD4C3C4C6C008D4CA75951C87C5656BCBDEBB");
        var host = new CompositionHost();
        using var defaults = new DefaultServiceBundle(host);
        var stock = FirstRunPlan.Current(host);
        Assert.Equal(expected, stock.Kind);
        Assert.Equal(expected, FirstRunPlan.Current(new CompositionHost(safeMode: true)).Kind);
        if (stock.Available)
        {
            Assert.Equal(new[] { "directory", "runtime", "import", "ai", "tips" }, stock.Steps(true, true));
            Assert.Equal(new[] { "directory", "runtime", "ai", "tips" }, stock.Steps(false, false));
        }
        else Assert.Null(await stock.DecisionAsync(host, Task.FromResult(true)));

#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        using var scope = ReviewedPlan.Scope(host);
        string root = home.Dir;
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var plugins = new PluginManager(null, null, new PluginDirs(root));
#else
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-wizard-plan-").FullName;
        Utils.SetRoot(root);
        using var scope = CompositionHost.UseForTests(host);
        var plugins = new PluginHost(new PluginDirs(root));
#endif
        try
        {
            Config.Reset();
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("download_source", "official");
            Config.CONFIG.Set("ai_model", "retained");
            Config.CONFIG.Save();
            var before = File.ReadAllBytes(Config.CONFIG_FILE);
            ReviewedPlan.Install(plugins, host, Id, Cap, ReviewedPlan.Package(root, Id));
            var selected = FirstRunPlan.Current(host);
            Assert.Equal("rules", selected.Kind);
            Assert.Equal(new[] { "runtime", "tips" }, selected.Steps(true, true));
            Assert.Equal(new[] { "runtime", "directory", "import" }, selected.Steps(false, true));
            Assert.Equal(new[] { "runtime", "directory" }, selected.Steps(false, false));
            Assert.Equal((6144, "mods"), selected.Presets[1]);
            var unanswered = new TaskCompletionSource<bool>();
            Assert.False(await selected.DecisionAsync(host, unanswered.Task, Task.CompletedTask));
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.True(await selected.DecisionAsync(host, Task.FromResult(true)));
            var data = selected.Settings(true, "bmclapi", 6144, "mods");
            Assert.DoesNotContain("download_source", data.Keys);
            Assert.DoesNotContain("ai_model", data.Keys);
            Assert.DoesNotContain("ai_api_key", data.Keys);
#if WPF_CLIENT_TESTS
            // save_settings needs only CONFIG for this payload. Avoid unrelated login warmup.
            var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
            api.save_settings(new PyDict(data));
            Assert.Equal(6144L, Py.Int(Config.CONFIG.Get("memory_mb")));
#else
            await InProcessApi.Instance.CallAsync<PyDict>("save_settings", new { data });
            Assert.Equal(6144L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
#endif
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.Equal("mods", Config.CONFIG.Get("default_isolation"));
            Assert.Equal("official", Config.CONFIG.Get("download_source"));
            Assert.Equal("retained", Config.CONFIG.Get("ai_model"));
            var saved = File.ReadAllBytes(Config.CONFIG_FILE);
            var pending = selected.DecisionAsync(host, unanswered.Task);
            plugins.SetEnabled(Id, false);
            Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(FirstRunPlan.Current(host).Available);
            host.Select(Cap, null);
            Assert.Same(stock, FirstRunPlan.Current(host));
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
        }
        finally
        {
#if WPF_CLIENT_TESTS
            plugins.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
#else
            plugins.Dispose();
            Utils.SetRoot(previous);
            Directory.Delete(root, true);
#endif
            Config.Reset();
        }
    }

    [Theory]
    [InlineData("\"runtime\", \"tips\"", "\"tips\", \"tips\"")]
    [InlineData("\"runtime\", \"tips\"", "\"ai\", \"tips\"")]
    [InlineData("\"directory\"", "\"shell\"")]
    [InlineData("\"memory\": 2048", "\"memory\": 50000")]
    [InlineData("\"memory\": 2048", "\"ai_api_key\": \"invalid\", \"memory\": 2048")]
    public void RulesCannotRunCommandsRequestSecretsOrSetUnboundedMemory(string from, string to)
    {
        string manifest = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(from, to)));
    }
}
