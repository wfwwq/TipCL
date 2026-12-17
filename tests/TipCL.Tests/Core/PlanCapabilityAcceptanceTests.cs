using System.IO.Compression;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A provider must be selectable, reversible and ignored in safe mode for every
/// plan capability. The probes below are the same values each host entry point
/// consumes (copy exclusions, repair client, compression, restore suffix,
/// conflict rules, replacement flags). Real file-level differences are covered
/// by LocalWorkflowProviderTests through installed declarative packages.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class PlanCapabilityAcceptanceTests : IDisposable
{
    private const string Owner = "community.test.plan";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-plan-capability-").FullName;
    private readonly string _original = Utils.ROOT;

    public PlanCapabilityAcceptanceTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        Config.CONFIG.Set("instances_dir", Path.Combine(_home, "game"));
        Directory.CreateDirectory(Instances.RootDir());
    }

    public void Dispose()
    {
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    private string Profile => Path.Combine(_home, "composition.json");

    private static string Choices(string key, string value) =>
        JsonSerializer.Serialize(new { schema = 1, layers = new[] { new { id = "custom", select = new Dictionary<string, string> { [key] = value } } } });

    private static bool Throws(Action probe)
    {
        try { probe(); return false; }
        catch (SaveError) { return true; }
    }

    /// <summary>
    /// A: default is registered and resolves. B: an approved adapter changes the
    /// exact value the entry point reads. C: clearing the choice or revoking the
    /// receipt returns the default and keeps the saved choice file intact.
    /// D: safe mode ignores the persisted choice. E: a missing or mismatched
    /// provider stays pending and never breaks the default.
    /// </summary>
    private void Lifecycle<T>(string key, string defaultProvider, T adapter,
        Func<CompositionHost, T> current, Func<T, object> probe, object defaultProbe, object adapterProbe) where T : class
    {
        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            Assert.Equal(defaultProvider, host.Provider(key));
            Assert.Equal(defaultProbe, probe(current(host)));
            var token = host.RegisterAdapter<T>(key, Owner, adapter, "1.0.0", Array.Empty<string>(), new[] { key });
            Assert.Equal(defaultProvider, host.Provider(key));
            host.Select(key, Owner);
            Assert.Equal(Owner, host.Provider(key));
            Assert.Same(adapter, current(host));
            Assert.Equal(adapterProbe, probe(current(host)));
            string saved = File.ReadAllText(Profile);
            host.Select(key, null);
            Assert.Equal(defaultProvider, host.Provider(key));
            Assert.Equal(defaultProbe, probe(current(host)));

            // Revoking the approved receipt without clearing the choice falls back
            // and keeps the persisted selection so a re-grant can restore it.
            host.Select(key, Owner);
            Assert.Equal(adapterProbe, probe(current(host)));
            token.Dispose();
            Assert.Equal(defaultProvider, host.Provider(key));
            Assert.Contains(key, host.Pending);
            Assert.Equal(saved, File.ReadAllText(Profile));
        }

        // Safe mode ignores a persisted selection and cannot rewrite it.
        File.WriteAllText(Profile, Choices(key, Owner));
        byte[] bytes = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        {
            using var safeOffer = safe.RegisterAdapter<T>(key, Owner, adapter, "1.0.0", Array.Empty<string>(), new[] { key });
            Assert.True(safe.SafeMode);
            Assert.Equal(defaultProvider, safe.Provider(key));
            Assert.Equal(defaultProbe, probe(current(safe)));
            Assert.Throws<InvalidOperationException>(() => safe.Select(key, Owner));
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));

        // A pinned version that is not registered (or no provider at all) stays
        // pending; the trusted default keeps working and the file is not rewritten.
        File.WriteAllText(Profile, Choices(key, Owner + "@9.9.9"));
        bytes = File.ReadAllBytes(Profile);
        var missing = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(missing))
        using (var bundle = new DefaultServiceBundle(missing))
        {
            using var missingOffer = missing.RegisterAdapter<T>(key, Owner, adapter, "1.0.0", Array.Empty<string>(), new[] { key });
            Assert.Contains(key, missing.Pending);
            Assert.Equal(defaultProvider, missing.Provider(key));
            // Pending selections serve the capability's rescue plan, never the
            // absent adapter, and never throw while the user fixes the package.
            Assert.NotSame(adapter, current(missing));
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));
    }

    [Fact]
    public void InstanceCopyRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(InstanceCopyPlan.Capability, "tipcl.instances.copy",
            new InstanceCopyPlan("rules", new[] { "logs" }, Array.Empty<string>()),
            InstanceCopyPlan.Current, plan => plan.IncludeFolder("logs"), true, false);

    [Fact]
    public void InstanceRepairRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(InstanceRepairPlan.Capability, "tipcl.instances.repair",
            new InstanceRepairPlan("rules", "preferLocal", 2),
            InstanceRepairPlan.Current, plan => plan.Client, "installer", "preferLocal");

    [Fact]
    public void BackupCompressionRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(BackupPlan.Capability, "tipcl.saves.backup",
            new BackupPlan("rules", CompressionLevel.NoCompression, Array.Empty<BackupPlan.Rule>()),
            BackupPlan.Current, plan => plan.Compression("region", 1024L),
            CompressionLevel.Optimal, CompressionLevel.NoCompression);

    [Fact]
    public void RestoreRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(RestorePlan.Capability, "tipcl.saves.restore",
            new RestorePlan("rules", "副本", "any", false),
            RestorePlan.Current, plan => plan.CopySuffix(1), "-还原", "-副本");

    [Fact]
    public void BackupRemovalRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(BackupRemovalPlan.Capability, "tipcl.saves.backup.remove",
            new BackupRemovalPlan("rules", "rollbackOnly"),
            BackupRemovalPlan.Current, plan => Throws(() => plan.Check(false)), false, true);

    [Fact]
    public void WorldCopyRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(WorldCopyPlan.Capability, "tipcl.saves.copy",
            new WorldCopyPlan("rules", true, "suffix", "副本"),
            WorldCopyPlan.Current, plan => plan.CollisionSuffix(), "", "-副本");

    [Fact]
    public void WorldRemovalRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(WorldRemovalPlan.Capability, "tipcl.saves.remove",
            new WorldRemovalPlan("rules", true, false),
            WorldRemovalPlan.Current, plan => Throws(() => plan.Check(true)), false, true);

    [Fact]
    public void WorldExportRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(WorldExportPlan.Capability, "tipcl.saves.export",
            new WorldExportPlan("rules", false, true),
            WorldExportPlan.Current, plan => plan.ReplaceExisting, true, false);

    [Fact]
    public void WorldImportRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(WorldImportPlan.Capability, "tipcl.saves.import",
            new WorldImportPlan("rules", true, 0, "refuse", "refuse"),
            WorldImportPlan.Current, plan => plan.AcceptsArchive(1), true, false);

    [Fact]
    public void WorldDatapackRulesAreSelectableReversibleAndRecoverable() =>
        Lifecycle(WorldDatapackPlan.Capability, "tipcl.saves.datapack",
            new WorldDatapackPlan("rules", false, false),
            WorldDatapackPlan.Current, plan => plan.SharedFallback, true, false);

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void RollbackRetentionHonorsASelectedBackupRemovalRefusal()
    {
        var instance = Instances.CreateUniqueInstance("Alpha");
        Write(Path.Combine(instance.path, "saves", "World", "level.dat"), "world");
        Config.CONFIG.Set("timemachine.keep_rollback_backups", 1);
        string backups = Saves.BackupsDir(instance);
        int Archives() => Directory.GetFiles(backups, "*.zip").Length;
        for (int i = 0; i < 3; i++) Saves.BackupBeforeRollback(instance, "World");
        Assert.Equal(1, Archives());

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            host.RegisterAdapter<BackupRemovalPlan>(BackupRemovalPlan.Capability, Owner,
                new BackupRemovalPlan("rules", "none"), "1.0.0",
                Array.Empty<string>(), new[] { BackupRemovalPlan.Capability });
            host.Select(BackupRemovalPlan.Capability, Owner);
            for (int i = 0; i < 2; i++) Saves.BackupBeforeRollback(instance, "World");
            // The automatic retention pass must not delete archived worlds while
            // the selected rule forbids every backup removal.
            Assert.Equal(3, Archives());
            host.Select(BackupRemovalPlan.Capability, null);
            Saves.BackupBeforeRollback(instance, "World");
            Assert.Equal(1, Archives());
        }
    }
}
