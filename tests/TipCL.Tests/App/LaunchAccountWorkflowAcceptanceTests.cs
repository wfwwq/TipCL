using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LaunchAccountWorkflowAcceptanceTests : IDisposable
{
    private const string AccountCap = "service.launch.account";
    private const string WorkflowCap = "service.launch.workflow";
    private const string Owner = "community.acceptance.launch";
    private const string Version = "1.20.1";
    private readonly string _original = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-s1-account-workflow-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public LaunchAccountWorkflowAcceptanceTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        Utils.WriteJson(Auth.ACCOUNTS_FILE, PyDict.Of("active", "One", "accounts", new List<object>
        {
            PyDict.Of("name", "One", "type", "offline", "uuid", "one-uuid"),
            PyDict.Of("name", "Two", "type", "offline", "uuid", "two-uuid")
        }));
    }

    public void Dispose()
    {
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    private static LaunchAccountPlan ExplicitPlan() => new("rules", new[]
    {
        LaunchAccountPlan.Source.CheckAgreement,
        LaunchAccountPlan.Source.Bound,
        LaunchAccountPlan.Source.Requested,
        LaunchAccountPlan.Source.Sole
    });

    private static string? Pick(LaunchAccountPlan plan, string account, string binding = "")
    {
        var manager = new AccountManager();
        var row = LaunchRoster.Select(plan, manager.accounts.OfType<PyDict>(), manager.active,
            binding, account, "");
        return row == null ? null : Py.S(row.Get("name"));
    }

    [Fact]
    public void LaunchAccountAlternativeIsSelectableReversibleSafeAndPending()
    {
        byte[] accounts = File.ReadAllBytes(Auth.ACCOUNTS_FILE);
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: the default plan drives the real roster selector used before a launch.
        Assert.Equal("tipcl.launch.account", host.Provider(AccountCap));
        Assert.Equal("publisher", LaunchAccountPlan.Require().Kind);
        Assert.Equal("One", Pick(LaunchAccountPlan.Require(), ""));
        Assert.Equal("One", Pick(LaunchAccountPlan.Require(), "", binding: "One"));
        Assert.Equal("One", Pick(LaunchAccountPlan.Require(), "Two", binding: "One"));

        var adapter = host.RegisterAdapter<LaunchAccountPlan>(AccountCap, Owner, ExplicitPlan(),
            "1.0.0", Array.Empty<string>(), new[] { AccountCap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(AccountCap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(AccountCap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected plan refuses implicit re-use and bound/requested conflicts,
        // while an explicit request still works.
        host.Select(AccountCap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(AccountCap));
        var plan = LaunchAccountPlan.Require();
        Assert.Equal("rules", plan.Kind);
        Assert.Throws<LaunchError>(() => Pick(plan, ""));
        Assert.Equal("Two", Pick(plan, "Two"));
        Assert.Throws<LaunchError>(() => Pick(plan, "Two", binding: "One"));

        // D: safe mode ignores the saved selection and refuses writes.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.launch.account", safe.Provider(AccountCap));
            Assert.Equal("One", Pick(LaunchAccountPlan.Require(), ""));
            Assert.Throws<InvalidOperationException>(() => safe.Select(AccountCap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing the choice restores the default policy without touching accounts.
        host.Select(AccountCap, null);
        Assert.Equal("publisher", LaunchAccountPlan.Require().Kind);
        Assert.Equal("One", Pick(LaunchAccountPlan.Require(), ""));
        Assert.Equal(accounts, File.ReadAllBytes(Auth.ACCOUNTS_FILE));

        // E: a removed or mismatched provider fails closed before any account is used
        // and keeps the saved choice and account bytes intact.
        host.Select(AccountCap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(AccountCap, host.Pending);
        Assert.Equal("tipcl.launch.account", host.Provider(AccountCap));
        Assert.Throws<LaunchError>(() => LaunchAccountPlan.Require());
        Assert.Equal(saved, File.ReadAllBytes(Profile));
        Assert.Equal(accounts, File.ReadAllBytes(Auth.ACCOUNTS_FILE));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(AccountCap, cold.Pending);
            Assert.Throws<LaunchError>(() => LaunchAccountPlan.Require());
            Assert.Null(new LaunchRoster(new[] { ("One", true), ("Two", false) }).Initial(""));
            using (cold.RegisterAdapter<LaunchAccountPlan>(AccountCap, Owner, ExplicitPlan(),
                       "1.0.1", Array.Empty<string>(), new[] { AccountCap }))
            {
                Assert.Contains(AccountCap, cold.Pending);
                Assert.Throws<LaunchError>(() => LaunchAccountPlan.Require());
            }
            using var restored = cold.RegisterAdapter<LaunchAccountPlan>(AccountCap, Owner, ExplicitPlan(),
                "1.0.0", Array.Empty<string>(), new[] { AccountCap });
            Assert.Empty(cold.Pending);
            Assert.Equal("Two", Pick(LaunchAccountPlan.Require(), "Two"));
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }

    private Instance Game()
    {
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        Directory.CreateDirectory(Path.Combine(game.VersionsDir(), Version));
        VersionSettings.Save(game, Version, PyDict.Of("isolation", "none", "server", "saved.invalid",
            "port", 25567L, "window_mode", "fullscreen", "memory_mb", 1024L));
        Directory.CreateDirectory(GlobalMods.Root());
        File.WriteAllText(Path.Combine(GlobalMods.Root(), "probe.jar"), "test");
        return game;
    }

    private static object[] Args(PyDict options) => ((List<object>)options["extra_game_args"]).ToArray();

    [Fact]
    public void LaunchWorkflowAlternativeIsSelectableReversibleSafeAndPending()
    {
        var game = Game();
        string settings = VersionSettings._file(game, Version);
        byte[] original = File.ReadAllBytes(settings);
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: the default workflow drives the real preview/workspace preparation.
        Assert.Equal("tipcl.launch.workflow", host.Provider(WorkflowCap));
        Assert.Equal("publisher", LaunchWorkflow.Require().Kind);
        var official = LaunchFlow.Prepare(game, Version);
        Assert.Equal(1L, official["global_mods"]);
        Assert.Equal(new object[] { "--server", "saved.invalid", "--port", "25567", "--fullscreen" },
            Args(official));

        var adapter = host.RegisterAdapter<LaunchWorkflow>(WorkflowCap, Owner,
            new LaunchWorkflow("rules", new[] { LaunchWorkflow.Stage.Runtime, LaunchWorkflow.Stage.Workspace },
                Array.Empty<string>()),
            "1.0.0", Array.Empty<string>(), new[] { WorkflowCap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(WorkflowCap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(WorkflowCap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected workflow removes automatic global mods and saved-server reuse.
        host.Select(WorkflowCap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(WorkflowCap));
        var local = LaunchFlow.Prepare(game, Version);
        Assert.Equal(0L, local["global_mods"]);
        Assert.Equal(new object[] { "--fullscreen" }, Args(local));
        Assert.Equal(new object[] { "--server", "manual.invalid", "--port", "25566", "--fullscreen" },
            Args(LaunchFlow.Prepare(game, Version, new object[] { "--server", "manual.invalid", "--port", "25566", "--fullscreen" })));

        // D: safe mode ignores the saved selection and refuses writes.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.launch.workflow", safe.Provider(WorkflowCap));
            var options = LaunchFlow.Prepare(game, Version);
            Assert.Equal(1L, options["global_mods"]);
            Assert.Equal(new object[] { "--server", "saved.invalid", "--port", "25567", "--fullscreen" }, Args(options));
            Assert.Throws<InvalidOperationException>(() => safe.Select(WorkflowCap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing restores the default workflow without rewriting version settings.
        host.Select(WorkflowCap, null);
        var restored = LaunchFlow.Prepare(game, Version);
        Assert.True(File.Exists(Path.Combine((string)restored["game_dir"], "mods", "probe.jar")));
        Assert.Equal(new object[] { "--server", "saved.invalid", "--port", "25567", "--fullscreen" }, Args(restored));
        Assert.Equal(original, File.ReadAllBytes(settings));

        // E: a removed or mismatched provider fails closed before any launch mutation
        // and keeps the saved choice and settings bytes intact.
        host.Select(WorkflowCap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(WorkflowCap, host.Pending);
        Assert.Equal("tipcl.launch.workflow", host.Provider(WorkflowCap));
        Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
        Assert.Equal(saved, File.ReadAllBytes(Profile));
        Assert.Equal(original, File.ReadAllBytes(settings));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(WorkflowCap, cold.Pending);
            Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
            using (cold.RegisterAdapter<LaunchWorkflow>(WorkflowCap, Owner,
                       new LaunchWorkflow("rules", new[] { LaunchWorkflow.Stage.Runtime, LaunchWorkflow.Stage.Workspace },
                           Array.Empty<string>()),
                       "1.0.1", Array.Empty<string>(), new[] { WorkflowCap }))
            {
                Assert.Contains(WorkflowCap, cold.Pending);
                Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
            }
            using var receipt = cold.RegisterAdapter<LaunchWorkflow>(WorkflowCap, Owner,
                new LaunchWorkflow("rules", new[] { LaunchWorkflow.Stage.Runtime, LaunchWorkflow.Stage.Workspace },
                    Array.Empty<string>()),
                "1.0.0", Array.Empty<string>(), new[] { WorkflowCap });
            Assert.Empty(cold.Pending);
            Assert.Equal(0L, LaunchFlow.Prepare(game, Version)["global_mods"]);
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }
}
