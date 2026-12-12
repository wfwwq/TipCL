// 路线 B 的来源：JournalReader + OperationSegmenter → SessionRecord。
// 只负责「日志里有什么、切成什么操作」；快照、规划、写回、时间线仍走路线 A 的引擎。
// 单位：SessionRecord.StartedAt / EndedAt 是秒；操作与变化的时间是毫秒（见 TimeUnits）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.Core.Launcher.Rollback;

public sealed class CompanionLogSource : IOperationSource
{
    public SourceKind Kind => SourceKind.CompanionLog;

    public static string JournalDir(WorldRef world)
        => JournalReader.JournalDir(SnapshotDiffSource.ResolveWorldDir(world));

    public SourceAvailability Probe(WorldRef world, SessionStub stub)
    {
        string dir = JournalDir(world);
        if (!Directory.Exists(dir)) return SourceAvailability.No("世界目录里没有 tipcl/journal");
        if (!JournalReader.HasAnyJournal(dir)) return SourceAvailability.No("journal 目录里没有段文件");
        List<string> ids = SourceSelector.LocateJournalSessions(world, stub);
        if (ids.Count > 0) return SourceAvailability.Yes("找到本次会话的伴生模组日志");
        return SourceAvailability.No(string.IsNullOrEmpty(stub.SessionId)
            ? "没有与本次会话对得上的日志"
            : "没有本次会话的日志: " + stub.SessionId);
    }

    public SessionRecord Build(WorldRef world, SessionStub stub, Action<double>? progress, CancellationToken ct)
    {
        SessionRecord? session = BuildSession(world, stub, null, null, progress, ct, null);
        if (session != null) return session;
        return new SessionRecord
        {
            Id = stub.SessionId,
            WorldName = world.WorldName,
            WorldPath = SnapshotDiffSource.ResolveWorldDir(world),
            WorldId = world.WorldId,
            SnapshotId = stub.BaseSnapshot,
            StartedAt = TimeUnits.ToSeconds(stub.StartMs),
            EndedAt = TimeUnits.ToSeconds(stub.EndMs),
            Source = SourceKind.CompanionLog,
            Health = SessionHealth.Incomplete,
            Analyzed = false,
            Note = I18nCore.Tr("没有找到可读的伴生模组日志"),
        };
    }

    /// <summary>读日志、切分、产出会话。没有日志 / 读不了返回 null（调用方退回快照）。</summary>
    public static SessionRecord? BuildSession(WorldRef world, SessionStub stub, BlockStateTable? table = null,
        SegmenterOptions? segmenter = null, Action<double>? progress = null, CancellationToken ct = default,
        Action<string>? log = null)
    {
        string worldDir = SnapshotDiffSource.ResolveWorldDir(world);
        string journalDir = JournalReader.JournalDir(worldDir);
        if (!Directory.Exists(journalDir)) return null;

        List<string> ids = SourceSelector.LocateJournalSessions(world, stub);
        if (ids.Count == 0) return null;
        ct.ThrowIfCancellationRequested();

        table ??= BlockStateTable.Shared;
        // 选择阶段刚读过同一份日志就直接用，不再解压解析一遍。
        JournalSession journal = JournalHandoff.Take(journalDir, ids, table)
            ?? JournalReader.ReadMerged(journalDir, ids, SourceSelector.MergedId(stub, ids), table, log);
        if (!journal.Exists) return null;
        progress?.Invoke(0.3);
        ct.ThrowIfCancellationRequested();

        FillUnknownBlockStates(journal.Changes, worldDir, table, log);

        List<WorldOperation> ops = OperationSegmenter.Segment(journal, table, segmenter);
        progress?.Invoke(0.8);
        ct.ThrowIfCancellationRequested();

        long startedAt = TimeUnits.ToSeconds(stub.StartMs);
        if (startedAt <= 0) startedAt = TimeUnits.ToSeconds(journal.Header?.StartMs ?? 0);
        long lastMs = journal.Segments.Count > 0 ? journal.Segments.Max(s => s.LastTimeMs) : 0;
        if (lastMs <= 0 && journal.Changes.Count > 0)
            lastMs = journal.Changes.Where(c => c.TimeMs.HasValue).Select(c => c.TimeMs!.Value).DefaultIfEmpty(0).Max();
        long endedAt = TimeUnits.ToSeconds(lastMs);
        if (endedAt <= 0) endedAt = TimeUnits.ToSeconds(stub.EndMs);
        if (endedAt <= 0) endedAt = (long)Py.Time();
        if (startedAt > 0 && endedAt < startedAt) endedAt = startedAt;

        JournalIndexCheck indexCheck = JournalReader.VerifyIndex(journal);
        bool complete = SourceSelector.IsComplete(journal, indexCheck);
        string id = journal.Id.Length > 0 ? journal.Id : SourceSelector.MergedId(stub, ids);
        SessionRecord session = new SessionRecord
        {
            Id = id,
            WorldName = world.WorldName,
            WorldPath = worldDir,
            WorldId = string.IsNullOrEmpty(world.WorldId) ? WorldId.TryRead(worldDir) ?? "" : world.WorldId,
            StartedAt = startedAt,
            EndedAt = endedAt,
            DataVersion = journal.Header?.DataVersion ?? 0,
            GameVersion = journal.Header?.Mc ?? "",
            SnapshotId = stub.BaseSnapshot,
            ChangeCount = journal.Changes.Count,
            NaturalCount = journal.NaturalTotal,
            NewChunkCount = 0,
            Analyzed = true,
            Operations = ops,
            Source = SourceKind.CompanionLog,
            Health = complete ? SessionHealth.Complete : SessionHealth.Incomplete,
            External = string.IsNullOrEmpty(stub.BaseSnapshot),
            Note = Describe(journal, indexCheck, complete),
        };
        progress?.Invoke(1.0);
        log?.Invoke($"时光机: {world.WorldName} 日志切出 {ops.Count} 个操作（{journal.Changes.Count} 条变化，{journal.NaturalTotal} 处自然变化）"); // i18n:ignore(日志)
        return session;
    }

    private static string Describe(JournalSession journal, JournalIndexCheck indexCheck, bool complete)
    {
        List<string> notes = new List<string>();
        if (journal.HasError)
            notes.Add(I18nCore.Tr("伴生模组报告错误")
                + (journal.ErrorCode.Length > 0 ? "（" + journal.ErrorCode + "）" : "")
                + (journal.ErrorMessage.Length > 0 ? ": " + journal.ErrorMessage : ""));
        if (!journal.HasEnd) notes.Add(I18nCore.Tr("日志不完整（缺少 end 记录）"));
        else if (journal.Segments.Any(s => s.Truncated)) notes.Add(I18nCore.Tr("日志在最后一条完整记录后被截断，已按可读部分切分"));
        if (journal.Dropped > 0) notes.Add(I18nCore.Tr("伴生模组丢弃了 {n} 条记录").Replace("{n}", journal.Dropped.ToString()));
        else if (journal.HasEnd && !journal.DroppedKnown) notes.Add(I18nCore.Tr("无法确认模组是否丢过记录"));
        if (journal.MissingReferences > 0) notes.Add(I18nCore.Tr("{n} 条记录缺字符串 / 玩家索引，已丢弃").Replace("{n}", journal.MissingReferences.ToString()));
        int bad = journal.ParseErrors - journal.MissingReferences;
        if (bad > 0) notes.Add(I18nCore.Tr("跳过 {n} 条坏行").Replace("{n}", bad.ToString()));
        if (journal.FutureVersion) notes.Add(I18nCore.Tr("日志格式 v{version} 高于本版支持的 v{supported}")
            .Replace("{version}", journal.Version.ToString())
            .Replace("{supported}", JournalReader.CurrentVersion.ToString()));
        if (!indexCheck.Ok) notes.Add(indexCheck.Reason);
        if (journal.Parts.Count > 1) notes.Add(I18nCore.Tr("由 {n} 次进入世界的记录拼成").Replace("{n}", journal.Parts.Count.ToString()));
        // 标记保持原文：SourceSelector.ForceAllowed 按它识别（界面显示时同样可读）。
        if (!complete) notes.Add(SourceSelector.NoForceNote); // i18n:ignore(机读标记)
        return string.Join("; ", notes);
    }

    /// <summary>be 记录不带方块状态：能从上文推出的已由 JournalReader 推；剩下用当前世界补齐，补不到按空气算。</summary>
    private static void FillUnknownBlockStates(List<BlockChange> changes, string worldDir, BlockStateTable table, Action<string>? log)
    {
        if (!changes.Any(c => c.Before < 0 || c.After < 0)) return;
        HeadWorld? head = null;
        try
        {
            if (Directory.Exists(worldDir)) head = new HeadWorld(worldDir, table);
        }
        catch (Exception)
        {
            head = null;
        }
        int patched = 0;
        foreach (BlockChange c in changes)
        {
            if (c.Before >= 0 && c.After >= 0) continue;
            int state = table.Air;
            if (head != null)
            {
                try { state = head.GetBlock(c.Dimension, c.X, c.Y, c.Z); }
                catch (RollbackChunkMissingException) { state = table.Air; }
                catch (Exception) { state = table.Air; }
            }
            if (c.Before < 0) c.Before = state;
            if (c.After < 0) c.After = state;
            patched++;
        }
        head?.Dispose();
        if (patched > 0) log?.Invoke($"日志: {patched} 条方块实体记录按当前世界补齐了方块状态"); // i18n:ignore(日志)
    }
}
