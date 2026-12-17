using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// End-to-end acceptance for the instance/save capability ids. Each test drives
/// the real host entry point (Instances/Saves/SaveManager), not the policy objects
/// directly, and records selection, revocation, safe mode and missing providers.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class InstanceSaveCapabilityTests : IDisposable
{
    private const string InstancesKey = "service.instances";
    private const string SavesKey = "service.saves";
    private const string Community = "community.test.instances";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-capability-").FullName;
    private readonly string _original = Utils.ROOT;

    public InstanceSaveCapabilityTests()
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

    private static string Choices(params (string Key, string Value)[] entries) =>
        JsonSerializer.Serialize(new { schema = 1, layers = new[] { new { id = "custom", select = entries.ToDictionary(x => x.Key, x => x.Value) } } });

    private static CompositionHost Host(string? profile = null, bool safe = false) =>
        new(profile, safe);

    private static void RegisterInstances(CompositionHost host) =>
        host.RegisterAdapter<InstanceIndex>(InstancesKey, Community,
            new InstanceIndex("rules", "name", "phrase", Array.Empty<string>()), "1.0.0",
            Array.Empty<string>(), new[] { InstancesKey });

    private static string[] Names() =>
        Instances.ListInstances().Select(Py.Str).ToArray();

    [Fact]
    public void InstanceOrderingProviderIsSelectableReversibleAndSafeModeIgnoresIt()
    {
        Instances.CreateUniqueInstance("Zeta");
        Instances.CreateUniqueInstance("alpha");
        Config.CONFIG.Set("default_instance", "Zeta");
        Directory.CreateDirectory(Path.Combine(Instances.RootDir(), "keep-me"));
        File.WriteAllText(Path.Combine(Instances.RootDir(), "keep-me", ".instance.json"), "{}");
        File.WriteAllText(Path.Combine(Instances.RootDir(), "keep-me", "marker"), "user data");
        // Source order (ordinal) puts the upper-case folder first; the reviewed
        // provider sorts by name ignoring case, so the two lists are visibly different.
        Assert.Equal(new[] { "game", "Zeta", "alpha", "keep-me" }, Names());

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            RegisterInstances(host);
            Assert.Equal("tipcl.instances", host.Provider(InstancesKey));
            host.Select(InstancesKey, "tipcl.instances.sorted");
            Assert.Equal(new[] { "game", "alpha", "keep-me", "Zeta" }, Names());
            long generation = host.Generation;
            host.Select(InstancesKey, Community);
            Assert.NotEqual(generation, host.Generation);
            Assert.Equal("community.test.instances", host.Provider(InstancesKey));
            Assert.Equal(new[] { "game", "alpha", "keep-me", "Zeta" }, Names());
            host.Select(InstancesKey, null);
            Assert.Equal("tipcl.instances", host.Provider(InstancesKey));
            Assert.Equal(new[] { "game", "Zeta", "alpha", "keep-me" }, Names());
            Assert.Equal("user data", File.ReadAllText(Path.Combine(Instances.RootDir(), "keep-me", "marker")));
            Assert.Equal("Zeta", Config.CONFIG.Get("default_instance"));
        }

        // A persisted selection is ignored by safe mode and the file stays untouched.
        string json = Choices((InstancesKey, Community));
        File.WriteAllText(Profile, json);
        byte[] bytes = File.ReadAllBytes(Profile);
        var safe = Host(Profile, safe: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        {
            RegisterInstances(safe);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.instances", safe.Provider(InstancesKey));
            Assert.Equal(new[] { "game", "Zeta", "alpha", "keep-me" }, Names());
            Assert.Throws<InvalidOperationException>(() => safe.Select(InstancesKey, Community));
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));

        // A selection whose provider is not registered stays pending instead of
        // crashing, and the default keeps serving the real list.
        File.WriteAllText(Profile, Choices((InstancesKey, "community.test.gone@9.9.9")));
        bytes = File.ReadAllBytes(Profile);
        var missing = Host(Profile);
        using (var scope = CompositionHost.UseForTests(missing))
        using (var bundle = new DefaultServiceBundle(missing))
        {
            Assert.Contains(InstancesKey, missing.Pending);
            Assert.Equal("tipcl.instances", missing.Provider(InstancesKey));
            Assert.Equal(new[] { "game", "Zeta", "alpha", "keep-me" }, Names());
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void RegisterSaves(CompositionHost host) =>
        host.RegisterAdapter<SaveIndex>(SavesKey, "community.test.saves",
            new SaveIndex("rules", "oldest", "oldest", "phrase"), "1.0.0",
            Array.Empty<string>(), new[] { SavesKey });

    [Fact]
    public void SaveOrderProviderIsSelectableReversibleAndSafeModeIgnoresIt()
    {
        var instance = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(instance.path, "saves");
        Write(Path.Combine(saves, "A", "level.dat"), "world A");
        Write(Path.Combine(saves, "Z", "level.dat"), "world Z");
        Directory.SetLastWriteTimeUtc(Path.Combine(saves, "A"), DateTime.UtcNow.AddDays(-2));
        Directory.SetLastWriteTimeUtc(Path.Combine(saves, "Z"), DateTime.UtcNow.AddDays(-1));
        var older = Saves.BackupSave(instance, "A");
        var newer = Saves.BackupSave(instance, "Z");
        File.SetLastWriteTimeUtc(Py.S(older["path"]), DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(Py.S(newer["path"]), DateTime.UtcNow.AddDays(-1));
        string[] Worlds() => Saves.ListSaves(instance).Select(row => Py.S(Py.D(row)["name"])).ToArray();
        string[] Backups() => Saves.ListBackups(instance).Select(row => Py.S(Py.D(row)["name"])).ToArray();
        Assert.Equal(new[] { "A", "Z" }, Worlds());
        Assert.Equal(new[] { Py.S(newer["name"]), Py.S(older["name"]) }, Backups());

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            RegisterSaves(host);
            host.Select(SavesKey, "tipcl.saves.latest");
            Assert.Equal(new[] { "Z", "A" }, Worlds());
            host.Select(SavesKey, "community.test.saves");
            Assert.Equal(new[] { "A", "Z" }, Worlds());
            Assert.Equal(new[] { Py.S(older["name"]), Py.S(newer["name"]) }, Backups());
            host.Select(SavesKey, null);
            Assert.Equal("tipcl.saves", host.Provider(SavesKey));
            Assert.Equal(new[] { "A", "Z" }, Worlds());
            Assert.Equal(new[] { Py.S(newer["name"]), Py.S(older["name"]) }, Backups());
            Assert.Equal("world A", File.ReadAllText(Path.Combine(saves, "A", "level.dat")));
            Assert.Equal("world Z", File.ReadAllText(Path.Combine(saves, "Z", "level.dat")));
        }

        string json = Choices((SavesKey, "community.test.saves"));
        File.WriteAllText(Profile, json);
        byte[] bytes = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        {
            RegisterSaves(safe);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.saves", safe.Provider(SavesKey));
            Assert.Equal(new[] { "A", "Z" }, Worlds());
            Assert.Equal(new[] { Py.S(newer["name"]), Py.S(older["name"]) }, Backups());
            Assert.Throws<InvalidOperationException>(() => safe.Select(SavesKey, "community.test.saves"));
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));

        File.WriteAllText(Profile, Choices((SavesKey, "community.test.gone@9.9.9")));
        bytes = File.ReadAllBytes(Profile);
        var missing = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(missing))
        using (var bundle = new DefaultServiceBundle(missing))
        {
            Assert.Contains(SavesKey, missing.Pending);
            Assert.Equal("tipcl.saves", missing.Provider(SavesKey));
            Assert.Equal(new[] { "A", "Z" }, Worlds());
        }
        Assert.Equal(bytes, File.ReadAllBytes(Profile));
    }
}
