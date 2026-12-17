using System.IO.Compression;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// F: a long entry point holds the host lease while it works, so a switch of the
/// same capability is refused, unrelated capabilities still switch, and the same
/// switch succeeds once the operation ends. The lease is observed from inside the
/// real operation (WorldLocks.Changed or a progress callback), never by calling
/// Acquire directly.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class CapabilityLeaseTests : IDisposable
{
    private const string AlternateOwner = "test.alternate";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-capability-lease-").FullName;
    private readonly string _original = Utils.ROOT;

    public CapabilityLeaseTests()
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

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void AssertBusySwitch(CompositionHost host, string key)
    {
        Assert.True(host.IsBusy(key), "entry point should hold a lease for " + key);
        Assert.Throws<InvalidOperationException>(() => host.Select(key, AlternateOwner));
        host.Select("service.news", "tipcl.news.cached");
        Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
    }

    private static string VersionFixture(Instance instance)
    {
        string folder = Path.Combine(instance.VersionsDir(), "Original");
        Write(Path.Combine(folder, "Original.json"), """{"id":"Original","type":"release","libraries":[]}""");
        Write(Path.Combine(folder, "tipcl.json"), """{"isolation":"all"}""");
        Write(Path.Combine(folder, "saves", "World", "level.dat"), "private world");
        Write(Path.Combine(folder, "saves", "World", "region", "r.0.0.mca"), "region");
        return folder;
    }

    private static Instance CreateInstance(string name = "Alpha")
    {
        var instance = Instances.CreateUniqueInstance(name);
        Write(Path.Combine(instance.path, "saves", "World", "level.dat"), "shared world");
        return instance;
    }

    [Fact]
    public void InstanceListingHoldsTheLeaseAndRejectsConcurrentSwitches()
    {
        Instances.CreateUniqueInstance("Zeta");
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register<InstanceIndex>("service.instances", AlternateOwner, new InstanceIndex("preset", "name", "phrase", Array.Empty<string>()));
        var gate = typeof(ExternalInstances).GetField("Gate", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocker = new Thread(() =>
        {
            lock (gate)
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
        }) { IsBackground = true };
        Task<List<object>>? listing = null;
        try
        {
            blocker.Start();
            Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
            listing = Task.Run(() => Instances.ListInstances());
            Assert.True(SpinWait.SpinUntil(() => host.IsBusy("service.instances"), 5000));
            AssertBusySwitch(host, "service.instances");
        }
        finally
        {
            release.Set();
            Assert.True(listing!.Wait(TimeSpan.FromSeconds(10)));
            blocker.Join(5000);
        }
        Assert.False(host.IsBusy("service.instances"));
        host.Select("service.instances", AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider("service.instances"));
    }

    [Fact]
    public void InstanceCopyHoldsTheLeaseForTheWholeStagedCopy()
    {
        var instance = Instances.CreateUniqueInstance("Alpha");
        VersionFixture(instance);
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register(InstanceCopyPlan.Capability, AlternateOwner, InstanceCopyPlan.Default);
        bool observed = false;
        void Watch(string key)
        {
            if (!host.IsBusy(InstanceCopyPlan.Capability)) return;
            observed = true;
            AssertBusySwitch(host, InstanceCopyPlan.Capability);
        }
        WorldLocks.Changed += Watch;
        try
        {
            Assert.Equal("Clone", VersionOps.CopyVersion(instance, "Original", "Clone"));
        }
        finally { WorldLocks.Changed -= Watch; }
        Assert.True(observed);
        Assert.False(host.IsBusy(InstanceCopyPlan.Capability));
        host.Select(InstanceCopyPlan.Capability, AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider(InstanceCopyPlan.Capability));
    }

    [Fact]
    public void BackupHoldsTheCompressionLeaseUntilTheArchiveIsPublished()
    {
        var instance = CreateInstance();
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register(BackupPlan.Capability, AlternateOwner, BackupPlan.Default);
        bool observed = false;
        Saves.BackupSave(instance, "World", null, (_, done, total) =>
        {
            if (done < total) return;
            observed = true;
            AssertBusySwitch(host, BackupPlan.Capability);
        });
        Assert.True(observed);
        Assert.False(host.IsBusy(BackupPlan.Capability));
        host.Select(BackupPlan.Capability, AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider(BackupPlan.Capability));
    }

    [Fact]
    public void RestoreHoldsThePlanLeaseFromSelectionToPublication()
    {
        var instance = CreateInstance();
        var backup = Saves.BackupSave(instance, "World");
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register(RestorePlan.Capability, AlternateOwner, RestorePlan.Default);
        string archive = Py.S(backup["path"]);
        string key = WorldLocks.Key(archive);
        bool observed = false;
        void Watch(string locked)
        {
            if (locked != key || !host.IsBusy(RestorePlan.Capability)) return;
            observed = true;
            AssertBusySwitch(host, RestorePlan.Capability);
        }
        WorldLocks.Changed += Watch;
        try
        {
            var restored = Saves.RestoreBackup(instance, backup["name"], null, "Copy");
            Assert.Equal("Copy", Py.S(restored["name"]));
        }
        finally { WorldLocks.Changed -= Watch; }
        Assert.True(observed);
        Assert.False(host.IsBusy(RestorePlan.Capability));
        host.Select(RestorePlan.Capability, AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider(RestorePlan.Capability));
        Assert.Equal("shared world", File.ReadAllText(Path.Combine(instance.path, "saves", "World", "level.dat")));
        Assert.Equal("shared world", File.ReadAllText(Path.Combine(instance.path, "saves", "Copy", "level.dat")));
    }

    [Fact]
    public void BackupRemovalHoldsTheLeaseWhileTheArchiveIsLocked()
    {
        var instance = CreateInstance();
        var backup = Saves.BackupSave(instance, "World");
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register(BackupRemovalPlan.Capability, AlternateOwner, BackupRemovalPlan.Default);
        string archive = Py.S(backup["path"]);
        string key = WorldLocks.Key(archive);
        bool observed = false;
        void Watch(string locked)
        {
            if (locked != key || !host.IsBusy(BackupRemovalPlan.Capability)) return;
            observed = true;
            AssertBusySwitch(host, BackupRemovalPlan.Capability);
        }
        WorldLocks.Changed += Watch;
        try { Saves.DeleteBackup(instance, backup["name"]); }
        finally { WorldLocks.Changed -= Watch; }
        Assert.True(observed);
        Assert.False(File.Exists(archive));
        Assert.False(host.IsBusy(BackupRemovalPlan.Capability));
        host.Select(BackupRemovalPlan.Capability, AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider(BackupRemovalPlan.Capability));
    }

    [Fact]
    public void DatapackInstallHoldsTheLeaseWhileTheWorldIsLocked()
    {
        var instance = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(instance);
        Write(Path.Combine(version, "datapacks", "pack.zip"), "pack");
        string world = Path.Combine(version, "saves", "World");
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        host.Register(WorldDatapackPlan.Capability, AlternateOwner, WorldDatapackPlan.Default);
        string key = WorldLocks.Key(world);
        bool observed = false;
        void Watch(string locked)
        {
            if (locked != key || !host.IsBusy(WorldDatapackPlan.Capability)) return;
            observed = true;
            AssertBusySwitch(host, WorldDatapackPlan.Capability);
        }
        WorldLocks.Changed += Watch;
        string target;
        try { target = new Saves.DatapackTarget(instance, "World", "Original").Install("pack.zip"); }
        finally { WorldLocks.Changed -= Watch; }
        Assert.True(observed);
        Assert.Equal("pack", File.ReadAllText(target));
        Assert.False(host.IsBusy(WorldDatapackPlan.Capability));
        host.Select(WorldDatapackPlan.Capability, AlternateOwner);
        Assert.Equal(AlternateOwner, host.Provider(WorldDatapackPlan.Capability));
    }
}
