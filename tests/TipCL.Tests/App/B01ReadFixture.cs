using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Tests.App;

// Scratch fixture only. The product-facing grouping assertions wait for the common B01 model.
internal sealed class B01ReadFixture : IDisposable
{
    internal const string InstanceName = "B01-Fixture-Alpha";
    internal const string OtherInstanceName = "B01-Fixture-Beta";
    internal const string IsolatedVersion = "read-fixture-1.21.5";
    internal const string SharedFolder = "orchard";
    internal const string SharedTitle = "Orchard Ledger";
    internal const string SameScopeFolder = "ridge";
    internal const string SameScopeTitle = "Ridge Ledger";
    internal const string OtherInstanceFolder = "harbour";
    internal const string OtherInstanceTitle = "Harbour Ledger";
    internal const string IsolatedFolder = "dunes";
    internal const string IsolatedTitle = "Dunes Ledger";
    internal const string SharedVersionLabel = "Fixture One";
    internal const string IsolatedVersionLabel = "Fixture Two";
    internal const string IsolatedSeed = "47021";

    private readonly string _oldRoot = Utils.ROOT;
    private readonly PyDict _oldData = Config.CONFIG.data;
    private readonly long _oldRevision = Config.CONFIG.revision;
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("tipcl-b01-readonly-");
    internal string Home => _home.FullName;
    internal string SharedGameDir { get; }
    internal string IsolatedGameDir { get; }
    internal string OtherGameDir { get; }
    internal IReadOnlyDictionary<string, string> OriginalGameState { get; }

    internal B01ReadFixture()
    {
        Utils.SetRoot(Home);
        Config.Reset();
        Config.CONFIG.Set("instances_dir", "game");
        var inst = new Instance(InstanceName);
        inst.Create();
        SharedGameDir = inst.path;
        string existingVersion = Path.Combine(inst.VersionsDir(), IsolatedVersion);
        Directory.CreateDirectory(existingVersion);
        Utils.WriteJson(Path.Combine(existingVersion, IsolatedVersion + ".json"),
            PyDict.Of("id", IsolatedVersion, "type", "release", "libraries", new List<object>()));
        VersionSettings.Save(inst, IsolatedVersion, PyDict.Of("isolation", VersionSettings.ISOLATION_SAVES));
        IsolatedGameDir = VersionSettings.GameDir(inst, IsolatedVersion);
        var other = new Instance(OtherInstanceName);
        other.Create();
        OtherGameDir = other.path;
        // Name order (orchard/ridge) disagrees with trusted modification order.
        WriteWorld(SharedGameDir, SharedFolder, SharedTitle, SharedVersionLabel, 0, 1, 3955, 1730000000000L);
        WriteWorld(SharedGameDir, SameScopeFolder, SameScopeTitle, SharedVersionLabel, 2, 2, 4050, 1733000000000L);
        WriteWorld(IsolatedGameDir, IsolatedFolder, IsolatedTitle, IsolatedVersionLabel, 1, 3, 4189, 1731000000000L);
        WriteWorld(OtherGameDir, OtherInstanceFolder, OtherInstanceTitle, SharedVersionLabel, 3, 0, 4050, 1732000000000L);
        OriginalGameState = GameState();
    }

    private static void WriteWorld(string gameDir, string folder, string title, string version,
        int mode, sbyte difficulty, int dataVersion, long last)
    {
        string dir = Path.Combine(gameDir, "saves", folder);
        Directory.CreateDirectory(dir);
        var data = new NbtCompound().Set("LevelName", new NbtString(title))
            .Set("Version", new NbtCompound().Set("Name", new NbtString(version)))
            .Set("GameType", new NbtInt(mode))
            .Set("Difficulty", new NbtByte(difficulty))
            .Set("DataVersion", new NbtInt(dataVersion))
            .Set("LastPlayed", new NbtLong(last));
        if (folder == IsolatedFolder)
        {
            data.Set("WorldGenSettings", new NbtCompound().Set("seed", new NbtLong(47021)));
            data.Set("allowCommands", new NbtByte(1));
        }
        var root = new NbtCompound().Set("Data", data);
        File.WriteAllBytes(Path.Combine(dir, "level.dat"), NbtIo.WriteGzip(root));
        Directory.SetLastWriteTimeUtc(dir, DateTimeOffset.FromUnixTimeMilliseconds(last).UtcDateTime);
    }

    internal void RequireNoRecoveryArtifacts()
    {
        foreach (string game in new[] { SharedGameDir, IsolatedGameDir, OtherGameDir })
        {
            var saves = Path.Combine(game, "saves");
            if (Directory.EnumerateFileSystemEntries(saves, ".restore-*").Any())
                throw new InvalidOperationException("A synthetic saves root unexpectedly has recovery metadata.");
            var backups = Path.Combine(game, "backups");
            if (Directory.Exists(backups) && Directory.EnumerateFileSystemEntries(backups).Any())
                throw new InvalidOperationException("A synthetic game root unexpectedly has backup artifacts.");
        }
        if (new Instance(InstanceName).IsExternal || new Instance(OtherInstanceName).IsExternal)
            throw new InvalidOperationException("The synthetic instances must remain local and managed.");
    }

    internal WorldSummary ReadFixtureDetail(string gameDir, string folder)
    {
        bool known = (gameDir == SharedGameDir && (folder is SharedFolder or SameScopeFolder))
            || (gameDir == IsolatedGameDir && folder == IsolatedFolder)
            || (gameDir == OtherGameDir && folder == OtherInstanceFolder);
        if (!known) throw new InvalidOperationException("Not one of the synthetic save fixtures.");
        string path = Path.Combine(gameDir, "saves", folder);
        return SaveManager.DescribeWithLockProbe(gameDir, folder, candidate =>
        {
            if (candidate != path) throw new InvalidOperationException("Unexpected synthetic lock path.");
            // Supply only the lock/status fact; the ordinary host readers parse everything else.
            return folder == IsolatedFolder;
        });
    }

    internal IReadOnlyDictionary<string, string> GameState() =>
        Directory.EnumerateFileSystemEntries(Path.Combine(Home, "game"), "*", SearchOption.AllDirectories)
            .ToDictionary(entry => Path.GetRelativePath(Home, entry), entry => Directory.Exists(entry)
                ? "directory:" + Directory.GetLastWriteTimeUtc(entry).Ticks
                : File.GetLastWriteTimeUtc(entry).Ticks + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry))), StringComparer.Ordinal);

    public void Dispose()
    {
        Utils.SetRoot(_oldRoot);
        Config.Reset();
        var config = Config.CONFIG;
        config.data = _oldData;
        config.revision = _oldRevision;
        // Fixtures remain in the isolated harness output until the owning team archives/discards them.
    }
}
