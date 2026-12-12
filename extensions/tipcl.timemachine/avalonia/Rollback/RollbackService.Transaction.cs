using System;
using System.IO;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public sealed partial class RollbackService
{
    // 测试在阶段落盘后模拟中断，不依赖 UI 或全局故障开关。
    internal static Action<string>? TransactionCheckpoint;

    private static void CompleteTransaction(SnapshotStore store, SessionRecord inverse, RollbackApplyResult result)
    {
        PyDict intent = Utils.ReadJson(ApplyIntentPath(store)) as PyDict ?? throw new IOException("Missing apply intent");
        if (inverse.IsSnapshotRestore) VerifySnapshotResult(store, intent, inverse, store.WorldPath);
        intent["phase"] = "applied";
        intent["undo"] = inverse.Id;
        TimelineStore.WriteDurable(ApplyIntentPath(store), intent);
        TransactionCheckpoint?.Invoke("applied");
        TimelineStore.SaveFull(store, inverse);
        TransactionCheckpoint?.Invoke("undo-saved");
        result.UndoSessionId = inverse.Id;
        intent["phase"] = "committed";
        TimelineStore.WriteDurable(ApplyIntentPath(store), intent);
        TransactionCheckpoint?.Invoke("committed");
        DeleteApplyIntent(store);
    }

    private static bool TryCompletePending(SnapshotStore store, PendingApplyInfo info, string worldDir, RollbackApplyResult result)
    {
        PyDict? intent;
        try { intent = Utils.ReadJson(info.Path) as PyDict; }
        catch (Exception ex) { result.Errors.Add(I18nCore.Tr("事务标记损坏：") + ex.Message); return true; }
        if (intent == null) { result.Errors.Add(I18nCore.Tr("事务标记损坏，已停止恢复")); return true; }
        string phase = Py.Str(intent?.Get("phase") ?? "");
        if (phase != "applied" && phase != "committed")
        {
            if (phase.Length == 0 || phase == "prepared") return false;
            result.Errors.Add(I18nCore.Tr("未知事务阶段，已停止恢复")); return true;
        }
        try
        {
            if (WorldInUse.Check(worldDir, null, out string busy)) throw new IOException(InUseMessage(busy));
            using FileStream? gameLock = TryAcquireWorldLock(worldDir);
            if (gameLock == null) throw new IOException(I18nCore.Tr("世界仍在运行，不能恢复事务"));
            // intent 与草稿是一对，迁移后不能从新仓库读旧事务的草稿；旧状态编号也必须翻译。
            string source = Path.GetDirectoryName(info.Path)!;
            int[]? map = SnapshotStore.SamePath(source, store.Root) ? null : TimelineStore.StateMap(store, source);
            SessionRecord inverse = TimelineStore.ReadSessionData(Path.Combine(source, "apply-undo.json"), map);
            if (inverse.SnapshotId != info.Before || inverse.Id != Py.Str(intent!.Get("undo")))
                throw new IOException("Undo draft does not belong to this transaction");
            if (!inverse.IsRollback) throw new IOException("Invalid rollback undo draft");
            if (inverse.IsSnapshotRestore) VerifySnapshotResult(store, intent, inverse, worldDir);
            else VerifyUndoResult(inverse, worldDir, TableFor(store));
            TimelineStore.SaveFull(store, inverse);
            result.UndoSessionId = inverse.Id;
            DeleteApplyIntent(store, info.Path);
        }
        catch (Exception ex) { result.Errors.Add(I18nCore.Tr("补登记撤销失败：") + ex.Message); }
        return true;
    }

    private static void VerifySnapshotResult(SnapshotStore store, PyDict intent, SessionRecord inverse, string worldDir)
    {
        PyDict? expected = intent.Get("result_files") as PyDict;
        if (expected == null)
        {
            // 兼容升级前的 applied 标记；仍需校验，不能直接把已变动的世界登记为恢复成功。
            string targetId = inverse.RollbackOf.Substring("snapshot:".Length);
            SnapshotManifest target = store.LoadManifest(targetId) ?? throw new IOException("Missing transaction target snapshot");
            if (intent.Get("files") is not System.Collections.Generic.IEnumerable<object> files)
                throw new IOException("Missing transaction file list");
            expected = new PyDict();
            foreach (object item in files)
            {
                string rel = Py.Str(item);
                expected[rel] = target.Files.TryGetValue(rel, out SnapshotFile? file) ? file.Sha : "";
            }
        }
        if (expected.Count == 0) throw new IOException("Empty transaction result");
        foreach (string rel in expected.Keys)
        {
            string path = SnapshotCoverage.Resolve(worldDir, rel) ?? throw new IOException("Invalid transaction path: " + rel);
            string sha = Py.Str(expected.Get(rel));
            if (Directory.Exists(path) || (sha.Length == 0 ? File.Exists(path)
                : !File.Exists(path) || !string.Equals(SnapshotStore.Sha256File(path), sha, StringComparison.Ordinal)))
                throw new IOException("Snapshot restore result differs from plan: " + rel);
        }
    }

    private static void VerifyUndoResult(SessionRecord inverse, string worldDir, BlockStateTable table)
    {
        using HeadWorld head = new HeadWorld(worldDir, table);
        foreach (WorldOperation op in inverse.Operations)
        {
            foreach (BlockChange c in op.Changes)
            {
                if (head.GetBlock(c.Dimension, c.X, c.Y, c.Z) != c.After
                    || (c.HasBeInfo && !BlockEntityNbt.SemanticEquals(head.GetBlockEntity(c.Dimension, c.X, c.Y, c.Z), c.BeAfter)))
                    throw new IOException("Rollback result differs from plan: " + c.Dimension + " " + c.X + "," + c.Y + "," + c.Z);
            }
            foreach (EntityChange c in op.EntityChanges)
                if (!EntityChange.ByteEq(head.GetEntityChunk(c.Dimension, c.ChunkX, c.ChunkZ), c.After))
                    throw new IOException("Rollback entity verification failed");
            foreach (PlayerDataChange c in op.FileChanges)
            {
                string path = RollbackPlanner.ResolvePlayerDataPath(worldDir, c.RelativePath)
                    ?? throw new IOException("Invalid player path");
                string sha = File.Exists(path) ? SnapshotStore.Sha256File(path) : "";
                if (!string.Equals(sha, c.AfterSha, StringComparison.Ordinal))
                    throw new IOException("Rollback file verification failed: " + c.RelativePath);
            }
        }
    }
}
