// 全局存档管理的核心逻辑（SaveManager）。全部在临时目录里构造，不碰真实 .minecraft 与 TipCL 目录。
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using TipCL.Core.Launcher;
using TipCL.Core;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(GlobalStateCollection.Name)]
public class SaveManagerTests
{
    private static string TempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tm-saves-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    /// <summary>gameDir/saves/folder，带 1.21 风格的 level.dat。</summary>
    private static string MakeWorld(string gameDir, string folder, string levelName = "My World", bool modern = true)
    {
        string dir = Path.Combine(gameDir, "saves", folder);
        Directory.CreateDirectory(Path.Combine(dir, "region"));
        NbtCompound data = new NbtCompound();
        data.Set("LevelName", new NbtString(levelName));
        data.Set("LastPlayed", new NbtLong(1733300000000));
        data.Set("GameType", new NbtInt(1));
        data.Set("hardcore", new NbtByte(0));
        data.Set("allowCommands", new NbtByte(1));
        data.Set("Difficulty", new NbtByte(2));
        if (modern)
        {
            data.Set("DataVersion", new NbtInt(3955));
            data.Set("Version", new NbtCompound().Set("Name", new NbtString("1.21.1")));
            data.Set("WorldGenSettings", new NbtCompound().Set("seed", new NbtLong(-123456789L)));
        }
        else
        {
            data.Set("RandomSeed", new NbtLong(42L));
        }
        data.Set("version", new NbtInt(19133));
        File.WriteAllBytes(Path.Combine(dir, "level.dat"), NbtIo.WriteGzip(new NbtCompound().Set("Data", data)));
        File.WriteAllBytes(Path.Combine(dir, "icon.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        File.WriteAllText(Path.Combine(dir, "session.lock"), "x");
        File.WriteAllBytes(Path.Combine(dir, "region", "r.0.0.mca"), new byte[8192]);
        return dir;
    }

    private static string LevelNameOf(string worldDir)
    {
        NbtCompound root = (NbtCompound)NbtIo.ReadGzip(File.ReadAllBytes(Path.Combine(worldDir, "level.dat")));
        return root.GetCompound("Data")!.GetString("LevelName");
    }

    [Fact]
    public void 详情_读出世界名种子模式难度版本图标与大小()
    {
        string game = TempDir("desc");
        try
        {
            MakeWorld(game, "w1");
            WorldSummary s = SaveManager.Describe(game, "w1", computeSize: true);
            Assert.True(s.LevelDatOk, s.Error);
            Assert.Equal("My World", s.LevelName);
            Assert.Equal("My World", s.DisplayName);
            Assert.Equal("-123456789", s.Seed);
            Assert.Equal("creative", s.GameMode);
            Assert.Equal("normal", s.Difficulty);
            Assert.True(s.Cheats);
            Assert.False(s.Hardcore);
            Assert.Equal("1.21.1", s.VersionName);
            Assert.Equal(3955, s.DataVersion);
            Assert.Equal(1733300000000, s.LastPlayedMs);
            Assert.EndsWith("icon.png", s.IconPath);
            Assert.True(s.Bytes > 8192);
            Assert.False(s.Locked);
            Assert.Equal(0, s.SnapshotCount);

            MakeWorld(game, "old", "Old", modern: false);
            WorldSummary o = SaveManager.Describe(game, "old");
            Assert.Equal("42", o.Seed);
            Assert.Equal(-1, o.Bytes); // 不算大小时由界面后台补
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 详情_坏level点dat不抛异常_列表与ListSaves同口径()
    {
        string game = TempDir("bad");
        try
        {
            string bad = Path.Combine(game, "saves", "broken");
            Directory.CreateDirectory(bad);
            File.WriteAllBytes(Path.Combine(bad, "level.dat"), new byte[] { 0x1F, 0x8B, 9, 9 });
            Directory.CreateDirectory(Path.Combine(game, "saves", "not-a-world"));
            Directory.CreateDirectory(Path.Combine(game, "saves", ".hidden", "region"));
            MakeWorld(game, "ok");

            Assert.Equal(new[] { "broken", "not-a-world", "ok" }, SaveManager.ListWorldFolders(Path.Combine(game, "saves")).ToArray());
            WorldSummary s = SaveManager.Describe(game, "broken");
            Assert.False(s.LevelDatOk);
            Assert.Equal("broken", s.DisplayName);
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void DisabledTimeMachine_PreservesSettingsAndLeavesZipBackupAndRestoreAvailable()
    {
        string game = TempDir("no-pack");
        try
        {
            MakeWorld(game, "w");
            var instance = new Instance("no-pack") { path = game };
            string world = Path.Combine(game, "saves", "w");
            string config = Path.Combine(world, "tipcl", SaveManager.TimeMachineConfigName);
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            const string original = "{\"enabled\":true,\"other\":\"preserved\"}";
            File.WriteAllText(config, original);
            using (global::TipCL.Tests.ExtensionScope.Use())
            {
                Assert.Throws<InvalidOperationException>(() => SaveManager.SnapshotNow(game, "w"));
                Assert.Throws<InvalidOperationException>(() => SaveManager.SetTimeMachineEnabled(world, false));
                var result = global::TipCL.Core.Launcher.Ai.TimeMachineTools.Rollback(new PyDict(), instance.name);
                Assert.Equal("extension_disabled", result.Get("error"));
                Assert.Equal(original, File.ReadAllText(config));
                var zip = Saves.BackupSave(instance, "w");
                Saves.RestoreBackup(instance, zip["name"], target_name: "restored");
                Assert.Equal(original, File.ReadAllText(Path.Combine(game, "saves", "restored", "tipcl", SaveManager.TimeMachineConfigName)));
                Assert.False(Directory.Exists(Path.Combine(game, "backups", "timemachine")));
            }
            using (global::TipCL.Tests.ExtensionScope.Use(typeof(RollbackService).Assembly))
            {
                SaveManager.SetTimeMachineEnabled(world, false);
                Assert.False(SaveManager.IsTimeMachineEnabledFor(world));
                Assert.Equal("preserved", ((PyDict)Utils.ReadJson(config)).Get("other"));
            }
        }
        finally { TryDelete(game); }
    }

    private static void WriteManifest(string directory, string id)
    {
        var manifest = new SnapshotManifest { Id = id, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        File.WriteAllText(Path.Combine(directory, id + ".json"), PyJson.Dumps(manifest.ToJson()));
    }

    [Fact]
    public void 时光机_世界级开关与快照统计()
    {
        using var pack = global::TipCL.Tests.ExtensionScope.Use(typeof(global::TipCL.Core.Launcher.Rollback.RollbackService).Assembly);
        string game = TempDir("tm");
        try
        {
            string w = MakeWorld(game, "w");
            Assert.True(SaveManager.IsTimeMachineEnabledFor(w));
            SaveManager.SetTimeMachineEnabled(w, false);
            Assert.False(SaveManager.IsTimeMachineEnabledFor(w));
            Assert.False(SaveManager.Describe(game, "w").TimeMachineOn);
            SaveManager.SetTimeMachineEnabled(w, true);
            Assert.True(SaveManager.Describe(game, "w").TimeMachineWorld);

            // 按 world-id 的新目录 + 按世界名的老目录都算，同名清单只算一次
            string id = Guid.NewGuid().ToString("D");
            Assert.True(WorldId.Write(w, id));
            string byId = Path.Combine(game, "backups", "timemachine", id, "sessions");
            string legacy = Path.Combine(game, "backups", "timemachine", "w", "sessions");
            Directory.CreateDirectory(byId);
            Directory.CreateDirectory(legacy);
            WriteManifest(byId, "base-1");
            WriteManifest(byId, "base-2");
            WriteManifest(legacy, "base-2");
            WriteManifest(legacy, "base-0");
            // Corrupt and incomplete manifests must not inflate a user's restorable snapshot count.
            File.WriteAllText(Path.Combine(legacy, "broken.json"), "{}");
            File.WriteAllText(Path.Combine(legacy, "missing.json"),
                """{"id":"missing","files":{"level.dat":{"sha":"missing-object"}}}""");
            WorldSummary s = SaveManager.Describe(game, "w");
            Assert.Equal(id, s.WorldId);
            Assert.Equal(3, s.SnapshotCount);
            Assert.True(s.LatestSnapshotAt > 0);
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("a/b", false)]
    [InlineData("a:b", false)]
    [InlineData(".hidden", false)]
    [InlineData("trailing.", false)]
    [InlineData("CON", false)]
    [InlineData("com1.txt", false)]
    [InlineData("新的世界", true)]
    [InlineData("World (2)", true)]
    public void 文件夹名校验(string name, bool ok)
    {
        Assert.Equal(ok, SaveManager.ValidateFolderName(name).Length == 0);
    }

    [Fact]
    public void 不重名文件夹与名称清理()
    {
        string saves = TempDir("uniq");
        try
        {
            Assert.Equal("w", SaveManager.UniqueFolder(saves, "w"));
            Directory.CreateDirectory(Path.Combine(saves, "w"));
            Directory.CreateDirectory(Path.Combine(saves, "w (2)"));
            Assert.Equal("w (3)", SaveManager.UniqueFolder(saves, "w"));
            Assert.Equal("a_b_c", SaveManager.SanitizeFolder("a/b:c"));
            Assert.Equal("World", SaveManager.SanitizeFolder("..."));
            Assert.Equal("_CON", SaveManager.SanitizeFolder("CON"));
        }
        finally
        {
            TryDelete(saves);
        }
    }

    [Fact]
    public void 重命名_改文件夹与世界名_时间线跟着world_id走()
    {
        using var pack = global::TipCL.Tests.ExtensionScope.Use(typeof(global::TipCL.Core.Launcher.Rollback.RollbackService).Assembly);
        string game = TempDir("ren");
        try
        {
            string w = MakeWorld(game, "old");
            File.Delete(Path.Combine(w, "session.lock"));
            // 老世界没有 world-id，时间线按世界名存
            string legacySessions = Path.Combine(game, "backups", "timemachine", "old", "sessions");
            Directory.CreateDirectory(legacySessions);
            WriteManifest(legacySessions, "base-1");

            string dst = SaveManager.Rename(game, "old", "新名字", "New Name");
            Assert.False(Directory.Exists(w));
            Assert.True(Directory.Exists(dst));
            Assert.Equal("New Name", LevelNameOf(dst));
            string? id = WorldId.TryRead(dst);
            Assert.NotNull(id);
            Assert.True(File.Exists(Path.Combine(game, "backups", "timemachine", id!, "sessions", "base-1.json")));
            Assert.Equal(1, SaveManager.Describe(game, "新名字").SnapshotCount);

            // 只改大小写
            string upper = SaveManager.Rename(game, "新名字", "新名字X");
            string again = SaveManager.Rename(game, "新名字X", "新名字x");
            Assert.True(Directory.Exists(again));
            Assert.Equal("新名字x", Path.GetFileName(again));
            Assert.Equal(id, WorldId.TryRead(again));
            _ = upper;

            MakeWorld(game, "other");
            Assert.Throws<IOException>(() => SaveManager.Rename(game, "新名字x", "other"));
            Assert.Throws<ArgumentException>(() => SaveManager.Rename(game, "新名字x", "bad/name"));
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 复制_到另一个版本目录_换新world_id且不带session点lock()
    {
        string game = TempDir("copy");
        try
        {
            string w = MakeWorld(game, "w");
            string id = Guid.NewGuid().ToString("D");
            WorldId.Write(w, id);
            string otherSaves = Path.Combine(game, "versions", "1.21.1", "saves");

            string c1 = SaveManager.Copy(w, otherSaves);
            Assert.Equal("w", Path.GetFileName(c1));
            Assert.False(File.Exists(Path.Combine(c1, "session.lock")));
            Assert.True(File.Exists(Path.Combine(c1, "region", "r.0.0.mca")));
            string? newId = WorldId.TryRead(c1);
            Assert.NotNull(newId);
            Assert.NotEqual(id, newId);
            Assert.Equal(id, WorldId.TryRead(w)); // 原世界不动

            string c2 = SaveManager.Copy(w, otherSaves, null, "Clone");
            Assert.Equal("w (2)", Path.GetFileName(c2));
            Assert.Equal("Clone", LevelNameOf(c2));
            Assert.Throws<IOException>(() => SaveManager.Copy(w, otherSaves, "w"));
            // 没有残留的临时目录
            Assert.Equal(2, Directory.GetDirectories(otherSaves).Length);
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 导入_zip里世界在子目录_落到不重名文件夹()
    {
        string game = TempDir("imp");
        try
        {
            string src = MakeWorld(game, "src");
            string zipPath = Path.Combine(game, "pack.zip");
            using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(Path.Combine(src, "level.dat"), "outer/Cool World/level.dat");
                zip.CreateEntryFromFile(Path.Combine(src, "region", "r.0.0.mca"), "outer/Cool World/region/r.0.0.mca");
                zip.CreateEntryFromFile(Path.Combine(src, "session.lock"), "outer/Cool World/session.lock");
                zip.CreateEntry("outer/readme.txt");
            }
            string saves = Path.Combine(game, "saves");
            Directory.CreateDirectory(Path.Combine(saves, "Cool World"));

            string dst = SaveManager.Import(zipPath, saves);
            Assert.Equal("Cool World (2)", Path.GetFileName(dst));
            Assert.True(File.Exists(Path.Combine(dst, "level.dat")));
            Assert.True(File.Exists(Path.Combine(dst, "region", "r.0.0.mca")));
            Assert.False(File.Exists(Path.Combine(dst, "session.lock")));
            Assert.False(File.Exists(Path.Combine(dst, "readme.txt")));
            Assert.Equal("My World", SaveManager.Describe(game, "Cool World (2)").LevelName);

            // 导入文件夹 = 复制
            string fromDir = SaveManager.Import(src, Path.Combine(game, "versions", "x", "saves"));
            Assert.Equal("src", Path.GetFileName(fromDir));
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 导入_拒绝zip路径穿越与非世界压缩包()
    {
        string game = TempDir("slip");
        try
        {
            string saves = Path.Combine(game, "saves");
            string evil = Path.Combine(game, "evil.zip");
            using (ZipArchive zip = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                using (Stream s = zip.CreateEntry("level.dat").Open()) s.Write(new byte[] { 1 }, 0, 1);
                using (Stream s = zip.CreateEntry("../../escaped.txt").Open()) s.Write(Encoding.UTF8.GetBytes("x"), 0, 1);
            }
            Assert.Throws<InvalidDataException>(() => SaveManager.Import(evil, saves));
            Assert.False(File.Exists(Path.Combine(game, "escaped.txt")));
            Assert.Empty(Directory.GetDirectories(saves));

            string notWorld = Path.Combine(game, "nw.zip");
            using (ZipArchive zip = ZipFile.Open(notWorld, ZipArchiveMode.Create)) zip.CreateEntry("a.txt");
            Assert.Throws<InvalidDataException>(() => SaveManager.Import(notWorld, saves));
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 删除_永久删除_不存在时报错()
    {
        string game = TempDir("del");
        try
        {
            string w = MakeWorld(game, "w");
            Assert.True(SaveManager.Delete(w, permanent: true));
            Assert.False(Directory.Exists(w));
            Assert.Throws<DirectoryNotFoundException>(() => SaveManager.Delete(w, permanent: true));
        }
        finally
        {
            TryDelete(game);
        }
    }

    [Fact]
    public void 模式与难度代码()
    {
        Assert.Equal("survival", SaveManager.GameModeCode(0));
        Assert.Equal("spectator", SaveManager.GameModeCode(3));
        Assert.Equal("", SaveManager.GameModeCode(9));
        Assert.Equal("peaceful", SaveManager.DifficultyCode(0));
        Assert.Equal("hard", SaveManager.DifficultyCode(3));
    }
}
