// 混合方案（A+B）：来源选择、日志读取、切分、对账。
// 全部用临时目录里的合成日志，不依赖真实游戏。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Companion;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class SourceSelectionTests
{
    private const string Overworld = "minecraft:overworld";
    private const string Nether = "minecraft:the_nether";

    // —— 环境 ——

    private static string NewTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tipcl-hybrid-" + Guid.NewGuid().ToString("N").Substring(0, 10));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string NewWorld(string root, string name = "w")
    {
        string dir = Path.Combine(root, "instance", "saves", name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static WorldRef WorldRefOf(string worldDir)
    {
        string? saves = Path.GetDirectoryName(worldDir);
        string? instance = saves == null ? null : Path.GetDirectoryName(saves);
        return new WorldRef
        {
            GameDir = instance ?? "",
            WorldName = Path.GetFileName(worldDir),
            WorldPath = worldDir,
        };
    }

    private static SessionStub Stub(string worldDir, string sessionId, bool injected = true, string baseSnapshot = "base-1")
    {
        return new SessionStub
        {
            SessionId = sessionId,
            WorldName = Path.GetFileName(worldDir),
            WorldPath = worldDir,
            StartMs = 1764768600000,
            BaseSnapshot = baseSnapshot,
            CompanionInjected = injected,
        };
    }

    private static string WriteJournal(string worldDir, string sessionId, string text, bool gzip = false, int segment = 0)
    {
        string dir = Path.Combine(worldDir, "tipcl", "journal");
        Directory.CreateDirectory(dir);
        string name = sessionId + "." + segment.ToString("000") + ".tjl" + (gzip ? ".gz" : "");
        string path = Path.Combine(dir, name);
        if (gzip)
        {
            using FileStream fs = File.Create(path);
            using GZipStream gz = new GZipStream(fs, CompressionLevel.Fastest);
            using StreamWriter writer = new StreamWriter(gz, new UTF8Encoding(false));
            writer.Write(text);
        }
        else
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        return path;
    }

    private static void WriteIndex(string worldDir, string sessionId, params string[] segments)
    {
        string dir = Path.Combine(worldDir, "tipcl", "journal");
        List<object> list = new List<object>();
        foreach (string file in segments)
        {
            string path = Path.Combine(dir, file);
            list.Add(PyDict.Of("file", file, "sha256", SnapshotStore.Sha256File(path), "size", new FileInfo(path).Length));
        }
        PyDict index = PyDict.Of(
            "session", sessionId,
            "world", "w",
            "mc", "1.21.1",
            "records", 0L,
            "has_end", true,
            "segments", list);
        File.WriteAllText(Path.Combine(dir, sessionId + ".idx.json"), PyJson.DumpsU(index), new UTF8Encoding(false));
    }

    // —— §5 来源选择：表里五行 ——

    [Fact]
    public void 来源选择_注入了模组_完整日志_精确记录()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-complete");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            string file = WriteJournal(worldDir, "s-complete", jb.Text());
            WriteIndex(worldDir, "s-complete", Path.GetFileName(file));

            SourceSelection selection = Select(worldDir, "s-complete");
            Assert.Equal(SourceKind.CompanionLog, selection.Source);
            Assert.Equal(SessionHealth.Complete, selection.Health);
            Assert.True(selection.Availability.Available);
            Assert.False(selection.External);
            Assert.Contains("精确记录", selection.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void JournalWithoutDroppedCount_CannotClaimExactCapture()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-no-count");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-no-count", jb.Text().Replace(",\"dropped\":0", ""));
            var session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-no-count", new BlockStateTable());
            Assert.True(session.HasEnd);
            Assert.False(session.DroppedKnown);
            Assert.Equal(SessionHealth.Incomplete, Select(worldDir, "s-no-count").Health);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_注入了模组_日志不完整_部分记录()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-partial");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            WriteJournal(worldDir, "s-partial", jb.Text());

            SourceSelection selection = Select(worldDir, "s-partial");
            Assert.Equal(SourceKind.CompanionLog, selection.Source);
            Assert.Equal(SessionHealth.Incomplete, selection.Health);
            Assert.Contains("不完整", selection.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_日志里有err_退回快照()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-err");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.Err("mixin_failed", "Level.setBlock 注入失败");
            jb.End();
            WriteJournal(worldDir, "s-err", jb.Text());

            SourceSelection selection = Select(worldDir, "s-err");
            Assert.Equal(SourceKind.SnapshotDiff, selection.Source);
            Assert.Equal(SessionHealth.Unverified, selection.Health);
            Assert.Contains("伴生模组报告错误", selection.Reason);
            Assert.Contains("Level.setBlock", selection.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_没注入_没有日志_快照识别()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);

            SourceSelection injected = Select(worldDir, "s-none", injected: true);
            Assert.Equal(SourceKind.SnapshotDiff, injected.Source);
            Assert.Equal(SessionHealth.Unverified, injected.Health);
            Assert.Contains("没有找到本次会话的日志", injected.Reason);

            SourceSelection notInjected = Select(worldDir, "s-none", injected: false);
            Assert.Equal(SourceKind.SnapshotDiff, notInjected.Source);
            Assert.Contains("没有注入伴生模组", notInjected.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_更高版本_退回快照()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-v9", version: 9);
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-v9", jb.Text());

            SourceSelection selection = Select(worldDir, "s-v9");
            Assert.Equal(SourceKind.SnapshotDiff, selection.Source);
            Assert.Contains("高于本版支持", selection.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_外部会话_只读展示()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-external");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-external", jb.Text());

            SessionStub stub = Stub(worldDir, "s-external", injected: false, baseSnapshot: "");
            SourceSelection selection = SourceSelector.Select(WorldRefOf(worldDir), stub);
            Assert.Equal(SourceKind.CompanionLog, selection.Source);
            Assert.True(selection.External);
            Assert.Contains("外部会话", selection.Reason);
            Assert.Equal(SessionHealth.Complete, selection.Health);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 来源选择_用户强制指定_快照或日志()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-force");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-force", jb.Text());

            SourceSelection forcedSnapshot = SourceSelector.Select(WorldRefOf(worldDir), Stub(worldDir, "s-force"), SourcePreference.Snapshot);
            Assert.Equal(SourceKind.SnapshotDiff, forcedSnapshot.Source);
            Assert.Contains("用户指定", forcedSnapshot.Reason);

            SourceSelection forcedLog = SourceSelector.Select(WorldRefOf(worldDir), Stub(worldDir, "s-force"), SourcePreference.Companion);
            Assert.Equal(SourceKind.CompanionLog, forcedLog.Source);
            Assert.Equal(SessionHealth.Complete, forcedLog.Health);

            SourceSelection forcedMissing = SourceSelector.Select(WorldRefOf(worldDir), Stub(worldDir, "s-other"), SourcePreference.Companion);
            Assert.Equal(SourceKind.CompanionLog, forcedMissing.Source);
            Assert.False(forcedMissing.Availability.Available);
        }
        finally { Cleanup(root); }
    }

    private static SourceSelection Select(string worldDir, string sessionId, bool injected = true)
        => SourceSelector.Select(WorldRefOf(worldDir), Stub(worldDir, sessionId, injected));

    // —— JournalReader ——

    [Fact]
    public void 日志读取_正常段_gzip段_字符串表_玩家表_实体_NBT()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-read");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.Block(2, 1764768602000, Overworld, 1, 64, 0, "minecraft:stone", "minecraft:oak_planks", "player.break", "Steve");
            byte[] oldNbt = { 10, 0, 0, 0, 0 };
            byte[] newNbt = { 10, 0, 0, 0, 1, 2 };
            jb.BlockEntity(3, 1764768603000, Overworld, 2, 64, 0, oldNbt, newNbt, "player.use", "Steve");
            jb.Natural(48211, 512);
            jb.Rollback(4, 1764768604000, "rb-3", "s-read#1");
            jb.End("normal");
            WriteJournal(worldDir, "s-read", jb.Text());

            JournalBuilder jb2 = new JournalBuilder("s-read-gz");
            jb2.Block(1, 1764768700000, Nether, 10, 100, 10, "minecraft:air", "minecraft:netherrack", "player.place", "Alex");
            jb2.End();
            WriteJournal(worldDir, "s-read-gz", jb2.Text(), gzip: true);

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-read", new BlockStateTable());
            Assert.False(session.HasError);
            Assert.True(session.HasEnd);
            Assert.False(session.Incomplete);
            Assert.Single(session.Segments);
            Assert.Equal(3, session.Changes.Count);
            Assert.Equal(512, session.NaturalTotal);
            Assert.Single(session.Rollbacks);
            Assert.Equal("rb-3", session.Rollbacks[0].Id);
            Assert.Contains(session.Players, p => p.Name == "Steve");

            BlockChange first = session.Changes[0];
            Assert.Equal(1, first.Seq);
            Assert.Equal(1764768601000, first.TimeMs);
            Assert.Equal("player.place", first.Cause);
            Assert.Equal("Steve", first.Actor);
            Assert.Equal(Overworld, first.Dimension);
            Assert.NotEqual(first.Before, first.After);

            BlockChange be = session.Changes[2];
            Assert.Equal(oldNbt, be.BeBefore);
            Assert.Equal(newNbt, be.BeAfter);
            Assert.True(be.BeChanged);

            JournalSession gz = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-read-gz", new BlockStateTable());
            Assert.True(gz.Segments[0].Gzipped);
            Assert.Single(gz.Changes);
            Assert.Equal(Nether, gz.Changes[0].Dimension);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 日志读取_未关闭的段_读到最后一个完整行()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-trunc");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.Block(2, 1764768602000, Overworld, 1, 64, 0, "minecraft:air", "minecraft:dirt", "player.place", "Steve");
            string text = jb.Text() + "{\"t\":\"blk\",\"q\":3,\"ts\":1764";
            WriteJournal(worldDir, "s-trunc", text);

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-trunc", new BlockStateTable());
            Assert.True(session.Incomplete);
            Assert.False(session.HasEnd);
            Assert.True(session.Segments[0].Truncated);
            Assert.Equal(2, session.Changes.Count);
            Assert.Equal(0, session.ParseErrors);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 日志读取_坏行跳过并计数()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-bad");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            List<string> lines = jb.Text().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Insert(lines.Count - 1, "这不是 JSON");
            WriteJournal(worldDir, "s-bad", string.Join("\n", lines) + "\n");

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-bad", new BlockStateTable());
            Assert.Equal(1, session.ParseErrors);
            Assert.Single(session.Changes);
            Assert.True(session.HasEnd);
            Assert.True(session.Incomplete);
            Assert.Contains(session.Warnings, w => w.Contains("坏行"));
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 日志读取_更高版本_按已知字段读()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-future", version: 2);
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-future", jb.Text());

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-future", new BlockStateTable());
            Assert.True(session.FutureVersion);
            Assert.Equal(2, session.Header!.Version);
            Assert.Single(session.Changes);
            Assert.True(session.HasEnd);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 日志读取_err记录()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-err2");
            jb.Err("mixin_failed", "注入点失效");
            jb.End();
            WriteJournal(worldDir, "s-err2", jb.Text());

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-err2", new BlockStateTable());
            Assert.True(session.HasError);
            Assert.Equal("mixin_failed", session.ErrorCode);
            Assert.Equal("注入点失效", session.ErrorMessage);
        }
        finally { Cleanup(root); }
    }

    // —— OperationSegmenter ——

    [Fact]
    public void 切分_停手90秒_相邻两栋房子两个操作()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-houses");
            long t = 1764768600000;
            int q = 1;
            for (int i = 0; i < 8; i++)
            {
                jb.Block(q++, t + i * 1000, Overworld, i % 4, 64, i / 4, "minecraft:air", "minecraft:oak_planks", "player.place", "Steve");
            }
            for (int i = 0; i < 8; i++)
            {
                jb.Block(q++, t + 100_000 + i * 1000, Overworld, 6 + i % 4, 64, i / 4, "minecraft:air", "minecraft:oak_planks", "player.place", "Steve");
            }
            jb.End();
            WriteJournal(worldDir, "s-houses", jb.Text());

            List<WorldOperation> ops = Segment(worldDir, "s-houses");
            Assert.Equal(2, ops.Count);
            Assert.All(ops, o =>
            {
                Assert.Equal(SourceKind.CompanionLog, o.Source);
                Assert.Equal(Confidence.High, o.Confidence);
                Assert.Equal(OperationKind.Build, o.Kind);
                Assert.Equal("Steve", o.PlayerName);
                Assert.True(o.StartMs.HasValue && o.EndMs.HasValue);
                Assert.Contains("建造", o.Name);
            });
            Assert.True(ops[0].MaxX < ops[1].MinX, "两栋房子应该分属两个操作");
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 切分_来回跑两处_空间连通拆成两个操作()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-two-sites");
            long t = 1764768600000;
            int q = 1;
            for (int i = 0; i < 9; i++)
            {
                jb.Block(q++, t + q * 1000, Overworld, i % 3, 64, i / 3, "minecraft:air", "minecraft:oak_planks", "player.place", "Steve");
                jb.Block(q++, t + q * 1000, Overworld, 12 + i % 3, 64, i / 3, "minecraft:air", "minecraft:oak_planks", "player.place", "Steve");
            }
            jb.End();
            WriteJournal(worldDir, "s-two-sites", jb.Text());

            List<WorldOperation> ops = Segment(worldDir, "s-two-sites");
            Assert.Equal(2, ops.Count);
            Assert.True(ops[0].MaxX < 10 && ops[1].MinX >= 12);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 切分_停手90秒_断点()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-idle");
            long t = 1764768600000;
            int q = 1;
            for (int i = 0; i < 8; i++)
                jb.Block(q++, t + i * 1000, Overworld, i % 4, 64, i / 4, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            for (int i = 0; i < 8; i++)
                jb.Block(q++, t + 91_000 + i * 1000, Overworld, 8 + i % 4, 64, i / 4, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-idle", jb.Text());

            Assert.Equal(2, Segment(worldDir, "s-idle").Count);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 切分_换维度_断点()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-dims");
            long t = 1764768600000;
            int q = 1;
            for (int i = 0; i < 5; i++)
                jb.Block(q++, t + i * 1000, Overworld, i, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            for (int i = 0; i < 5; i++)
                jb.Block(q++, t + 10_000 + i * 1000, Nether, i, 64, 0, "minecraft:air", "minecraft:netherrack", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-dims", jb.Text());

            List<WorldOperation> ops = Segment(worldDir, "s-dims");
            Assert.Equal(2, ops.Count);
            Assert.Contains(ops, o => o.Dimension == Overworld);
            Assert.Contains(ops, o => o.Dimension == Nether);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 切分_爆炸与命令各自成操作_自然不成操作()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-events");
            long t = 1764768600000;
            for (int i = 0; i < 37; i++)
                jb.Block(i + 1, t + i, Overworld, i % 8, 64, i / 8, "minecraft:stone", "minecraft:air", "explosion.creeper", null);
            for (int i = 0; i < 12; i++)
                jb.Block(100 + i, t + 20_000 + i, Overworld, 40 + i, 64, 0, "minecraft:air", "minecraft:stone", "command", null);
            jb.Natural(100, 512);
            jb.End();
            WriteJournal(worldDir, "s-events", jb.Text());

            JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-events", new BlockStateTable());
            List<WorldOperation> ops = OperationSegmenter.Segment(session, new BlockStateTable());
            Assert.Equal(2, ops.Count);
            WorldOperation explosion = Assert.Single(ops.Where(o => o.Kind == OperationKind.Explosion));
            Assert.Contains("苦力怕爆炸", explosion.Name);
            Assert.Contains("37", explosion.Name);
            WorldOperation command = Assert.Single(ops.Where(o => o.Kind == OperationKind.Command));
            Assert.Contains("命令改动", command.Name);
            Assert.Equal(512, session.NaturalTotal);
            Assert.DoesNotContain(ops, o => o.Kind == OperationKind.Natural);
        }
        finally { Cleanup(root); }
    }

    private static List<WorldOperation> Segment(string worldDir, string sessionId)
    {
        BlockStateTable table = new BlockStateTable();
        JournalSession session = JournalReader.Read(JournalReader.JournalDir(worldDir), sessionId, table);
        return OperationSegmenter.Segment(session, table);
    }

    // —— Reconciler §6.1 六行 ——

    [Fact]
    public void 对账_两边都有且一致_正常()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:air", "minecraft:stone", 0, 64, 0));
        ReconcileResult r = Reconciler.Compare(session, SnapChanges(table, ("minecraft:air", "minecraft:stone", 0, 64, 0)), table);
        Assert.Equal(1, r.Matched);
        Assert.Equal(0, r.FixedCount);
        Assert.Empty(r.Unrecorded);
        Assert.Empty(r.Diagnostics);
    }

    [Fact]
    public void 对账_只在快照_非自然归未记录变化()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:air", "minecraft:stone", 0, 64, 0));
        ReconcileResult r = Reconciler.Compare(session,
            SnapChanges(table, ("minecraft:air", "minecraft:stone", 0, 64, 0), ("minecraft:stone", "minecraft:oak_planks", 1, 64, 0)), table);
        Assert.Single(r.Unrecorded);
        Assert.Equal(1, r.Unrecorded[0].BlockCount);
        Assert.Equal(Confidence.Low, r.Unrecorded[0].Confidence);
        Assert.Equal(SourceKind.SnapshotDiff, r.Unrecorded[0].Source);
        Assert.Contains("未记录的变化", r.Unrecorded[0].Name);
        Assert.Equal(0, r.NaturalOnly);
    }

    [Fact]
    public void 对账_只在快照_自然变化归自然()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:air", "minecraft:stone", 0, 64, 0));
        ReconcileResult r = Reconciler.Compare(session,
            SnapChanges(table, ("minecraft:wheat[age=0]", "minecraft:wheat[age=1]", 3, 64, 0)), table);
        Assert.Equal(1, r.NaturalOnly);
        Assert.Empty(r.Unrecorded);
        Assert.Single(session.NaturalChanges);
    }

    [Fact]
    public void 对账_只在日志且before等于after_忽略()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:stone", "minecraft:stone", 5, 64, 0));
        ReconcileResult r = Reconciler.Compare(session, Array.Empty<BlockChange>(), table);
        Assert.Equal(1, r.OnlyLogIgnored);
        Assert.Empty(r.Diagnostics);
        Assert.Empty(r.Unrecorded);
    }

    [Fact]
    public void 对账_只在日志且before不等于after_记诊断()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:stone", "minecraft:oak_planks", 6, 64, 0));
        ReconcileResult r = Reconciler.Compare(session, Array.Empty<BlockChange>(), table);
        ReconcileDiagnostic diagnostic = Assert.Single(r.Diagnostics);
        Assert.Equal("log-only", diagnostic.Code);
        Assert.Equal(6, diagnostic.X);
        Assert.Empty(r.Unrecorded);
    }

    [Fact]
    public void 对账_两边都有但值不同_按快照修正after()
    {
        BlockStateTable table = new BlockStateTable();
        SessionRecord session = LogSession("s1", table, ("minecraft:air", "minecraft:stone", 7, 64, 0));
        ReconcileResult r = Reconciler.Compare(session, SnapChanges(table, ("minecraft:air", "minecraft:glass", 7, 64, 0)), table);
        Assert.Equal(1, r.FixedCount);
        Assert.Single(r.Diagnostics);
        Assert.Equal("corrected", r.Diagnostics[0].Code);
        int glass = table.Intern("minecraft:glass");
        Assert.Equal(glass, session.Operations[0].Changes[0].After);
    }

    // —— 一致性：日志重放到 Base ≈ Head ——

    [Fact]
    public void 对账_日志重放到Base约等于Head()
    {
        string root = NewTempRoot();
        try
        {
            string gameDir = Path.Combine(root, "instance");
            string worldName = "w";
            string worldDir = Path.Combine(gameDir, "saves", worldName);
            Directory.CreateDirectory(worldDir);
            WriteLevelDat(worldDir);

            BlockStateTable table = new BlockStateTable();
            int stone = table.Intern("minecraft:stone");
            int planks = table.Intern("minecraft:oak_planks");
            int glass = table.Intern("minecraft:glass");
            int air = table.Intern("minecraft:air");

            WriteChunk(worldDir, table, 0, 0, chunk =>
            {
                for (int x = 0; x < 4; x++)
                for (int z = 0; z < 4; z++)
                    chunk.SetBlock(x, 64, z, stone);
            });

            SnapshotStore store = new SnapshotStore(gameDir, worldName, worldDir);
            SnapshotManifest baseManifest = store.TakeSnapshot(worldDir, "base-consistency", null);

            WriteChunk(worldDir, table, 0, 0, chunk =>
            {
                chunk.SetBlock(0, 64, 0, planks);
                chunk.SetBlock(1, 64, 0, air);
                chunk.SetBlock(2, 64, 0, glass);
            });

            JournalBuilder jb = new JournalBuilder("s-consistency");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:stone", "minecraft:oak_planks", "player.place", "Steve");
            jb.Block(2, 1764768602000, Overworld, 1, 64, 0, "minecraft:stone", "minecraft:air", "player.break", "Steve");
            jb.Block(3, 1764768603000, Overworld, 2, 64, 0, "minecraft:stone", "minecraft:glass", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, "s-consistency", jb.Text());

            JournalSession journal = JournalReader.Read(JournalReader.JournalDir(worldDir), "s-consistency", table);
            List<WorldOperation> ops = OperationSegmenter.Segment(journal, table, new SegmenterOptions { IdleBreakMs = 0 });
            SessionRecord session = new SessionRecord
            {
                Id = "s-consistency",
                StartedAt = 1764768600,
                EndedAt = 1764768700,
                Operations = ops,
                NaturalChanges = new List<BlockChange>(),
            };

            store.TakeSnapshot(worldDir, "head-consistency", baseManifest);
            ReconcileResult result = Reconciler.Reconcile(session, store, baseManifest, worldDir, table);

            Assert.Equal(0, result.FixedCount);
            Assert.Empty(result.Unrecorded);
            Assert.Empty(result.Diagnostics);
            Assert.True(result.Matched >= 3, "日志重放应该覆盖快照看到的全部变化，实际 matched=" + result.Matched);
            Assert.Equal(3, ops.SelectMany(o => o.Changes).Count());
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void CompanionHandshake_OneSessionPerProcess_RespectsExplicitProperties()
    {
        string root = NewTempRoot();
        try
        {
            string gameDir = Path.Combine(root, "instance");
            Instance instance = new Instance("tm-pair") { path = gameDir };
            var version = PyDict.Of("id", "fabric-loader-0.16.9-1.21.1", "inheritsFrom", "1.21.1");
            string mods = Path.Combine(gameDir, "mods");
            Directory.CreateDirectory(mods);
            File.WriteAllText(Path.Combine(mods, "tipcl-companion.jar"), "");
            var command = new List<string> { "java", "main" };
            Assert.Equal(0, CompanionHandshake.Begin(instance, gameDir, version, command));
            Assert.Equal(2, command.Count);

            WriteLevelDat(NewWorld(root, "one"));
            WriteLevelDat(NewWorld(root, "two"));
            Assert.Equal(2, CompanionHandshake.Begin(instance, gameDir, version, command));
            Assert.Equal(3, command.Count);
            foreach (string world in new[] { "one", "two" })
                Assert.Equal("-Dtipcl.session=" + ReadPendingSession(gameDir, world), command[1]);

            command[1] = "-Dtipcl.session=external";
            CompanionHandshake.Begin(instance, gameDir, version, command);
            Assert.Equal(new[] { "java", "-Dtipcl.session=external", "main" }, command);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 整链_退出时自动选日志_时间线按worldid存()
    {
        string root = NewTempRoot();
        try
        {
            string gameDir = Path.Combine(root, "instance");
            string worldName = "w";
            string worldDir = Path.Combine(gameDir, "saves", worldName);
            Directory.CreateDirectory(worldDir);
            WriteLevelDat(worldDir);

            BlockStateTable table = new BlockStateTable();
            int stone = table.Intern("minecraft:stone");
            WriteChunk(worldDir, table, 0, 0, chunk => chunk.SetBlock(0, 64, 0, stone));

            Instance instance = new Instance("tm-hybrid-e2e") { path = gameDir };
            string mods = Path.Combine(gameDir, "mods");
            Directory.CreateDirectory(mods);
            var version = PyDict.Of("id", "fabric-loader-0.16.9-1.21.1", "inheritsFrom", "1.21.1");
            Assert.False(CompanionHandshake.Installed(gameDir, version));
            // Only JVM session correlation: no JAR is loaded by the launcher.
            File.WriteAllText(Path.Combine(mods, "tipcl-companion-0.1.0.jar"), "");
            Assert.True(CompanionHandshake.Installed(gameDir, version));
            Assert.False(CompanionHandshake.Installed(gameDir, PyDict.Of("id", "1.21.1")));
            Assert.False(CompanionHandshake.Installed(gameDir, PyDict.Of("id", "fabric-loader-0.14.1-1.21.1")));
            var command = new List<string> { "java", "-Dfabric.addMods=user.jar", "main" };
            Assert.Equal(1, CompanionHandshake.Begin(instance, gameDir, version, command));
            string paired = ReadPendingSession(gameDir, worldName);
            Assert.Equal(new[] { "java", "-Dtipcl.session=" + paired, "-Dfabric.addMods=user.jar", "main" }, command);
            string worldId = File.ReadAllText(Path.Combine(worldDir, "tipcl", "world-id")).Trim();
            Assert.True(Guid.TryParse(worldId, out _));

            WriteChunk(worldDir, table, 0, 0, chunk =>
            {
                chunk.SetBlock(0, 64, 0, table.Intern("minecraft:oak_planks"));
                chunk.SetBlock(1, 64, 0, table.Intern("minecraft:glass"));
            });

            string sessionId = ReadPendingSession(gameDir, worldName);
            JournalBuilder jb = new JournalBuilder(sessionId);
            jb.Block(1, 1764768610000, Overworld, 0, 64, 0, "minecraft:stone", "minecraft:oak_planks", "player.place", "Steve");
            jb.Block(2, 1764768611000, Overworld, 1, 64, 0, "minecraft:air", "minecraft:glass", "player.place", "Steve");
            jb.End();
            WriteJournal(worldDir, sessionId, jb.Text());

            List<SessionRecord> sessions = RollbackService.EndSession(instance, gameDir, _ => { });
            SessionRecord session = Assert.Single(sessions);
            Assert.Equal(SourceKind.CompanionLog, session.Source);
            Assert.Equal(SessionHealth.Reconciled, session.Health);
            Assert.False(session.External);
            Assert.NotEmpty(session.Operations);
            Assert.Empty(session.Unrecorded);
            Assert.Equal(worldId, session.WorldId);

            // 新时间线落在 world-id 子目录；按世界名查仍然读得到（读旧目录 + 新目录）。
            Assert.True(File.Exists(Path.Combine(gameDir, "backups", "timemachine", worldId, "timeline.json")));
            Assert.Contains(RollbackService.Sessions(gameDir, worldName), s => s.Id == session.Id);
        }
        finally { Cleanup(root); }
    }

    private static string ReadPendingSession(string gameDir, string worldName)
    {
        string path = Path.Combine(RollbackService.TimeMachineRoot(gameDir), "pending.json");
        PyDict pending = (PyDict)Utils.ReadJson(path);
        foreach (object o in (IEnumerable<object>)pending.Get("worlds"))
        {
            if (o is not PyDict wd) continue;
            if (Py.Str(Py.Or(wd.Get("world"), "")) == worldName) return Py.Str(Py.Or(wd.Get("session"), ""));
        }
        return "";
    }

    [Fact]
    public void 来源选择_摘要校验失败_按不完整处理()
    {
        string root = NewTempRoot();
        try
        {
            string worldDir = NewWorld(root);
            JournalBuilder jb = new JournalBuilder("s-sha");
            jb.Block(1, 1764768601000, Overworld, 0, 64, 0, "minecraft:air", "minecraft:stone", "player.place", "Steve");
            jb.End();
            string file = WriteJournal(worldDir, "s-sha", jb.Text());
            WriteIndex(worldDir, "s-sha", Path.GetFileName(file));
            File.AppendAllText(file, Environment.NewLine, new UTF8Encoding(false));

            SourceSelection selection = Select(worldDir, "s-sha");
            Assert.Equal(SourceKind.CompanionLog, selection.Source);
            Assert.Equal(SessionHealth.Incomplete, selection.Health);
            Assert.Contains("摘要校验失败", selection.Reason);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 世界id_复制品冲突_换新id并写说明()
    {
        string root = NewTempRoot();
        try
        {
            string original = NewWorld(root, "original");
            string copy = NewWorld(root, "copy");
            string registry = Path.Combine(root, "world-ids.json");
            string id = WorldId.Ensure(original, registry);
            Assert.True(Guid.TryParse(id, out _));
            Assert.True(File.Exists(registry), "登记表应该已写入: " + registry);
            Assert.Contains(id, File.ReadAllText(registry));

            Assert.True(WorldId.Write(copy, id));
            string copyId = WorldId.Ensure(copy, registry);

            Assert.NotEqual(id, copyId);
            Assert.Equal(id, WorldId.TryRead(original));
            Assert.Equal(copyId, WorldId.TryRead(copy));
            Assert.True(File.Exists(WorldId.ConflictPath(copy)));
            string note = File.ReadAllText(WorldId.ConflictPath(copy));
            Assert.Contains(id, note);
            Assert.Contains(copyId, note);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 注入_判定与拼参数_路径分隔符()
    {
        string root = NewTempRoot();
        try
        {
            string home = Path.Combine(root, "home");
            string companionDir = Path.Combine(home, "runtime", "companion");
            Directory.CreateDirectory(companionDir);
            File.WriteAllText(Path.Combine(companionDir, "tipcl-companion-1.21.1-0.1.0.jar"), "jar");
            PyDict index = PyDict.Of("entries", new List<object>
            {
                PyDict.Of("mc", "1.21.1", "loader", "fabric", "version", "0.1.0", "url", "", "sha256", "", "minLoader", "0.12.0"),
            });
            File.WriteAllText(Path.Combine(companionDir, "companion-index.json"), PyJson.DumpsU(index));

            PyDict versionJson = PyDict.Of(
                "id", "fabric-loader-0.15.11-1.21.1",
                "mainClass", "net.fabricmc.loader.impl.launch.knot.KnotClient",
                "libraries", new List<object> { PyDict.Of("name", "net.fabricmc:fabric-loader:0.15.11") });

            string instanceDir = Path.Combine(root, "instance");
            Directory.CreateDirectory(instanceDir);
            Instance instance = new Instance("tm-inject") { path = instanceDir };
            string worldDir = Path.Combine(instanceDir, "saves", "w");
            Directory.CreateDirectory(worldDir);
            WorldRef world = new WorldRef { GameDir = instanceDir, WorldName = "w", WorldPath = worldDir };

            CompanionProbe probe = CompanionInjector.Probe(instance, versionJson, world, home);
            Assert.True(probe.CanInject, probe.Reason);
            Assert.Equal("1.21.1", probe.McVersion);
            Assert.Equal("0.15.11", probe.LoaderVersion);

            List<string> args = CompanionInjector.JvmArgs(probe.JarPath!, "s1", Path.Combine(worldDir, "tipcl", "journal"));
            Assert.Contains("-Dfabric.addMods=" + probe.JarPath, args);
            Assert.Contains("-Dtipcl.session=s1", args);
            Assert.True(args.Any(a => a.StartsWith("-Dtipcl.journal=", StringComparison.Ordinal)));

            string separator = Path.PathSeparator.ToString();
            Assert.Equal("a" + separator + "b", CompanionInjector.MergeAddMods("a", "b"));
            Assert.Equal("a" + separator + "b", CompanionInjector.MergeAddMods("a" + separator + "b", "b"));

            PyDict oldLoader = PyDict.Of(
                "id", "1.20.1",
                "mainClass", "net.fabricmc.loader.impl.launch.knot.KnotClient",
                "libraries", new List<object> { PyDict.Of("name", "net.fabricmc:fabric-loader:0.11.6") });
            Assert.False(CompanionInjector.Probe(instance, oldLoader, world, home).CanInject);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void 注入_Quilt用loader点addMods_Forge与NeoForge明确提示走快照()
    {
        string root = NewTempRoot();
        try
        {
            string home = Path.Combine(root, "home");
            string companionDir = Path.Combine(home, "runtime", "companion");
            Directory.CreateDirectory(companionDir);
            File.WriteAllText(Path.Combine(companionDir, "tipcl-companion-1.21.1-0.1.0.jar"), "jar");
            // 只有 Fabric 条目：Quilt 应当复用它
            PyDict index = PyDict.Of("entries", new List<object>
            {
                PyDict.Of("mc", "1.21.1", "loader", "fabric", "version", "0.1.0", "url", "", "sha256", "", "minLoader", "0.15.0"),
            });
            File.WriteAllText(Path.Combine(companionDir, "companion-index.json"), PyJson.DumpsU(index));

            string instanceDir = Path.Combine(root, "instance");
            Directory.CreateDirectory(instanceDir);
            Instance instance = new Instance("tm-quilt") { path = instanceDir };
            string worldDir = Path.Combine(instanceDir, "saves", "w");
            Directory.CreateDirectory(worldDir);
            WorldRef world = new WorldRef { GameDir = instanceDir, WorldName = "w", WorldPath = worldDir };

            // Quilt 版本 json 也带 Fabric 的 intermediary，必须先认成 Quilt
            PyDict quilt = PyDict.Of(
                "id", "quilt-loader-0.27.1-1.21.1",
                "inheritsFrom", "1.21.1",
                "mainClass", "org.quiltmc.loader.impl.launch.knot.KnotClient",
                "libraries", new List<object>
                {
                    PyDict.Of("name", "net.fabricmc:intermediary:1.21.1"),
                    PyDict.Of("name", "org.quiltmc:quilt-loader:0.27.1"),
                });
            Assert.Equal("quilt", CompanionInjector.LoaderKind(quilt));
            CompanionProbe probe = CompanionInjector.Probe(instance, quilt, world, home);
            Assert.True(probe.CanInject, probe.Reason);
            Assert.Equal("quilt", probe.Loader);
            Assert.Equal("0.27.1", probe.LoaderVersion);
            Assert.Equal("1.21.1", probe.McVersion);
            Assert.Equal(CompanionInjector.QuiltAddModsProperty, probe.AddModsProperty);

            List<string> args = CompanionInjector.JvmArgs(probe.JarPath!, "s1", null, probe.AddModsProperty);
            Assert.Contains("-Dloader.addMods=" + probe.JarPath, args);
            Assert.DoesNotContain(args, a => a.StartsWith("-Dfabric.addMods=", StringComparison.Ordinal));

            string separator = Path.PathSeparator.ToString();
            List<string> existing = new List<string> { "-Xmx2G", "-Dloader.addMods=other.jar" };
            CompanionInjector.MergeInto(existing, probe.JarPath!, "s2", null, probe.AddModsProperty);
            Assert.Contains("-Dloader.addMods=other.jar" + separator + probe.JarPath, existing);
            Assert.Contains("-Dtipcl.session=s2", existing);

            // 只有版本 id 时也能取出 Quilt Loader 与 MC 版本
            PyDict idOnly = PyDict.Of("id", "quilt-loader-0.26.4-beta.1-1.21.1");
            Assert.Equal("0.26.4-beta.1", CompanionInjector.QuiltLoaderVersion(idOnly));
            Assert.Equal("1.21.1", CompanionInjector.McVersionOf(idOnly));

            PyDict oldQuilt = PyDict.Of(
                "id", "quilt-loader-0.19.2-1.21.1",
                "inheritsFrom", "1.21.1",
                "mainClass", "org.quiltmc.loader.impl.launch.knot.KnotClient",
                "libraries", new List<object> { PyDict.Of("name", "org.quiltmc:quilt-loader:0.19.2") });
            CompanionProbe old = CompanionInjector.Probe(instance, oldQuilt, world, home);
            Assert.False(old.CanInject);
            Assert.Contains("Quilt Loader", old.Reason);

            PyDict forge = PyDict.Of(
                "id", "1.20.1-forge-47.3.0",
                "inheritsFrom", "1.20.1",
                "mainClass", "cpw.mods.bootstraplauncher.BootstrapLauncher",
                "libraries", new List<object> { PyDict.Of("name", "net.minecraftforge:fmlloader:1.20.1-47.3.0") });
            CompanionProbe f = CompanionInjector.Probe(instance, forge, world, home);
            Assert.False(f.CanInject);
            Assert.Equal("forge", f.Loader);
            Assert.Contains("快照", f.Reason);

            PyDict neo = PyDict.Of(
                "id", "neoforge-21.1.77",
                "inheritsFrom", "1.21.1",
                "mainClass", "cpw.mods.bootstraplauncher.BootstrapLauncher",
                "libraries", new List<object> { PyDict.Of("name", "net.neoforged.fancymodloader:loader:4.0.31") });
            CompanionProbe n = CompanionInjector.Probe(instance, neo, world, home);
            Assert.False(n.CanInject);
            Assert.Equal("neoforge", n.Loader);
            Assert.Contains("NeoForge", n.Reason);

            PyDict vanilla = PyDict.Of("id", "1.21.1", "mainClass", "net.minecraft.client.main.Main");
            Assert.Equal("vanilla", CompanionInjector.LoaderKind(vanilla));
            Assert.False(CompanionInjector.Probe(instance, vanilla, world, home).CanInject);
        }
        finally { Cleanup(root); }
    }

    // —— 测试工具 ——

    private static SessionRecord LogSession(string id, BlockStateTable table, params (string Before, string After, int X, int Y, int Z)[] cells)
    {
        WorldOperation op = new WorldOperation { Id = id + "#1", Name = "测试操作" };
        long seq = 1;
        foreach ((string before, string after, int x, int y, int z) in cells)
        {
            op.Changes.Add(new BlockChange
            {
                Dimension = Overworld,
                X = x,
                Y = y,
                Z = z,
                Before = table.Intern(before),
                After = table.Intern(after),
                Seq = seq++,
                TimeMs = 1764768600000 + seq * 1000,
            });
        }
        SessionRecord session = new SessionRecord { Id = id, StartedAt = 1764768600, EndedAt = 1764768700 };
        session.Operations.Add(op);
        return session;
    }

    private static List<BlockChange> SnapChanges(BlockStateTable table, params (string Before, string After, int X, int Y, int Z)[] cells)
    {
        List<BlockChange> list = new List<BlockChange>();
        foreach ((string before, string after, int x, int y, int z) in cells)
        {
            list.Add(new BlockChange
            {
                Dimension = Overworld,
                X = x,
                Y = y,
                Z = z,
                Before = table.Intern(before),
                After = table.Intern(after),
            });
        }
        return list;
    }

    private static void WriteLevelDat(string worldDir)
    {
        NbtCompound root = new NbtCompound();
        NbtCompound data = new NbtCompound();
        data.Set("DataVersion", new NbtInt(3955));
        data.Set("LevelName", new NbtString(Path.GetFileName(worldDir)));
        data.Set("LastPlayed", new NbtLong((long)Py.Time() * 1000));
        NbtCompound version = new NbtCompound();
        version.Set("Name", new NbtString("26.3"));
        data.Set("Version", version);
        root.Set("Data", data);
        File.WriteAllBytes(Path.Combine(worldDir, "level.dat"), NbtIo.WriteGzip(root));
    }

    private static DecodedChunk NewChunk(BlockStateTable table, int cx, int cz)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3955));
        root.Set("Status", new NbtString("minecraft:full"));
        root.Set("xPos", new NbtInt(cx));
        root.Set("zPos", new NbtInt(cz));
        root.Set("sections", new NbtList(NbtTagType.Compound));
        root.Set("block_entities", new NbtList(NbtTagType.Compound));
        root.Set("isLightOn", new NbtByte(1));
        return new DecodedChunk { Root = root, Table = table, DataVersion = 3955, Status = "minecraft:full" };
    }

    private static void WriteChunk(string worldDir, BlockStateTable table, int cx, int cz, Action<DecodedChunk> edit)
    {
        string regionDir = Path.Combine(worldDir, "region");
        Directory.CreateDirectory(regionDir);
        int rx = cx >> 5, rz = cz >> 5;
        string path = Path.Combine(regionDir, "r." + rx + "." + rz + ".mca");
        DecodedChunk chunk;
        using (RegionFile region = RegionFile.Open(path))
        {
            int lx = cx & 31, lz = cz & 31;
            if (region.HasChunk(lx, lz))
            {
                byte[] raw = region.ReadChunkRaw(lx, lz)!;
                chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
            }
            else
            {
                chunk = NewChunk(table, cx, cz);
            }
            edit(chunk);
            region.SetChunk(lx, lz, NbtIo.Write(ChunkCodec.Encode(chunk, table)), 2);
            region.Save();
        }
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, true); } catch (Exception) { }
    }

    /// <summary>合成日志的 NDJSON 构造器。</summary>
    private sealed class JournalBuilder
    {
        private readonly List<string> _lines = new List<string>();
        private readonly Dictionary<string, int> _strings = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _players = new Dictionary<string, int>(StringComparer.Ordinal);

        public string SessionId { get; }
        public string WorldId { get; }
        public int Version { get; }
        public long StartMs { get; } = 1764768600000;

        public JournalBuilder(string sessionId, string worldId = "00000000-0000-0000-0000-000000000001", int version = 1)
        {
            SessionId = sessionId;
            WorldId = worldId;
            Version = version;
            _lines.Add("{\"t\":\"hdr\",\"v\":" + version
                + ",\"session\":" + PyJson.DumpsU(sessionId)
                + ",\"world\":" + PyJson.DumpsU(worldId)
                + ",\"mc\":\"1.21.1\",\"loader\":\"fabric\",\"mod\":\"0.1.0\",\"dv\":3955,\"start\":" + StartMs + "}");
        }

        public string Text() => string.Join("\n", _lines) + "\n";

        public int Str(string value)
        {
            if (_strings.TryGetValue(value, out int existing)) return existing;
            int index = _strings.Count;
            _strings[value] = index;
            _lines.Add("{\"t\":\"str\",\"i\":" + index + ",\"s\":" + PyJson.DumpsU(value) + "}");
            return index;
        }

        public int Player(string name, string? uuid = null)
        {
            if (_players.TryGetValue(name, out int existing)) return existing;
            int index = _players.Count;
            _players[name] = index;
            if (string.IsNullOrEmpty(uuid)) uuid = "00000000-0000-0000-0000-" + (100000000000 + index).ToString("D12");
            _lines.Add("{\"t\":\"plr\",\"i\":" + index + ",\"uuid\":" + PyJson.DumpsU(uuid) + ",\"name\":" + PyJson.DumpsU(name) + "}");
            return index;
        }

        public void Block(long q, long ts, string dimension, int x, int y, int z, string from, string to, string cause, string? player = null)
        {
            int d = Str(dimension);
            int f = Str(from);
            int toIndex = Str(to);
            int c = Str(cause);
            string p = player == null ? "" : ",\"p\":" + Player(player);
            _lines.Add("{\"t\":\"blk\",\"q\":" + q + ",\"ts\":" + ts + ",\"tick\":" + (q * 10)
                + ",\"d\":" + d + ",\"x\":" + x + ",\"y\":" + y + ",\"z\":" + z
                + ",\"f\":" + f + ",\"to\":" + toIndex + ",\"c\":" + c + p + "}");
        }

        public void BlockEntity(long q, long ts, string dimension, int x, int y, int z, byte[]? before, byte[]? after, string cause, string? player = null)
        {
            int d = Str(dimension);
            int c = Str(cause);
            string f = before == null ? "null" : PyJson.DumpsU(Convert.ToBase64String(before));
            string to = after == null ? "null" : PyJson.DumpsU(Convert.ToBase64String(after));
            string p = player == null ? "" : ",\"p\":" + Player(player);
            _lines.Add("{\"t\":\"be\",\"q\":" + q + ",\"ts\":" + ts + ",\"tick\":" + (q * 10)
                + ",\"d\":" + d + ",\"x\":" + x + ",\"y\":" + y + ",\"z\":" + z
                + ",\"f\":" + f + ",\"to\":" + to + ",\"c\":" + c + p + "}");
        }

        public void Natural(long tick, int count)
            => _lines.Add("{\"t\":\"nat\",\"tick\":" + tick + ",\"n\":" + count + "}");

        public void Rollback(long q, long ts, string id, params string[] operations)
        {
            List<object> ops = new List<object>();
            foreach (string op in operations) ops.Add(op);
            _lines.Add("{\"t\":\"rb\",\"q\":" + q + ",\"ts\":" + ts + ",\"rollback\":" + PyJson.DumpsU(id)
                + ",\"ops\":" + PyJson.DumpsU(ops) + "}");
        }

        public void Heartbeat(long ts, long tick)
            => _lines.Add("{\"t\":\"hb\",\"ts\":" + ts + ",\"tick\":" + tick + "}");

        public void End(string reason = "normal")
            => _lines.Add("{\"t\":\"end\",\"dropped\":0,\"ts\":" + (StartMs + 60_000) + ",\"reason\":" + PyJson.DumpsU(reason) + "}");

        public void Err(string code, string message)
            => _lines.Add("{\"t\":\"err\",\"ts\":" + (StartMs + 30_000) + ",\"code\":" + PyJson.DumpsU(code)
                + ",\"msg\":" + PyJson.DumpsU(message) + "}");
    }
}
