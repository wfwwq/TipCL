using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public sealed class RollbackPreviewCell
{
    public string Dimension = "";
    public int X, Y, Z, Before, Current = -1, Result = -1;
    public bool Conflict;
    public string Details = "";
}

public sealed class RollbackVisualPreview
{
    public RollbackPlan Plan = new RollbackPlan();
    public NetChangeSet Changes = new NetChangeSet();
    public List<RollbackPreviewCell> Cells = new List<RollbackPreviewCell>();
    public List<string> Details = new List<string>();
}

public sealed partial class RollbackService
{
    public static RollbackPlan PreviewArea(string gameDir, string world,
        IEnumerable<(string SessionId, string OperationId)> operations, string mode, RollbackArea? area, out NetChangeSet merged)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposeAnalyze);
        RollbackPlan original = PreviewSelection(gameDir, world, operations, mode, out merged);
        if (area == null) return original;
        area.Validate();
        List<BlockChange> selected = merged.Blocks.Where(area.Contains).ToList();
        OperationEditing.ValidatePartners(merged.Blocks, selected, TableFor(store));
        merged.Blocks = selected;
        merged.Entities.Clear();
        merged.Files.Clear();
        using HeadWorld head = new HeadWorld(store.WorldPath, TableFor(store));
        RollbackPlan plan = RollbackPlanner.PlanNet(merged, head, head, store, mode);
        plan.OperationIds = original.OperationIds;
        plan.Notes.Add(I18nCore.Tr("已按区域和高度筛选方块；实体整区块与玩家整文件不参与区域回档"));
        return plan;
    }

    public static RollbackVisualPreview VisualPreview(string gameDir, string world,
        IEnumerable<(string SessionId, string OperationId)> operations, string mode, RollbackArea? area = null)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposeAnalyze);
        RollbackVisualPreview result = new RollbackVisualPreview();
        result.Plan = PreviewArea(gameDir, world, operations, mode, area, out NetChangeSet merged);
        result.Changes = merged;
        BlockStateTable table = TableFor(store);
        using HeadWorld head = new HeadWorld(store.WorldPath, table);
        var writes = result.Plan.Writes.ToDictionary(w => (w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z));
        var conflicts = new HashSet<(string, int, int, int)>(result.Plan.Conflicts.Select(f => (f.Change.Dimension, f.Change.X, f.Change.Y, f.Change.Z)));
        foreach (BlockChange c in merged.Blocks)
        {
            var cell = new RollbackPreviewCell { Dimension = c.Dimension, X = c.X, Y = c.Y, Z = c.Z, Before = c.Before };
            try { cell.Current = head.GetBlock(c.Dimension, c.X, c.Y, c.Z); }
            catch (Exception) { cell.Current = -1; }
            bool write = writes.TryGetValue((c.Dimension, c.X, c.Y, c.Z), out PlannedWrite? planned);
            cell.Result = write ? c.Before : cell.Current;
            byte[]? currentBe = null;
            bool beKnown = !c.HasBeInfo;
            if (c.HasBeInfo)
            {
                try { currentBe = head.GetBlockEntity(c.Dimension, c.X, c.Y, c.Z); beKnown = true; }
                catch (Exception) { }
            }
            cell.Conflict = conflicts.Contains((c.Dimension, c.X, c.Y, c.Z))
                || (write && (cell.Current != c.After || (c.BeChanged && !BlockEntityNbt.SemanticEquals(currentBe, c.BeAfter))));
            cell.Details = c.X + "," + c.Y + "," + c.Z + " · " + table.Get(c.Before)
                + " ← " + (cell.Current < 0 ? I18nCore.Tr("未知") : table.Get(cell.Current))
                + " → " + (cell.Result < 0 ? I18nCore.Tr("未知") : table.Get(cell.Result));
            if (c.HasBeInfo)
            {
                byte[]? resultBe = write && (planned!.WriteBe || (c.HasBeInfo && c.BeBefore == null)) ? c.BeBefore : currentBe;
                cell.Details += "\n" + I18nCore.Tr("容器/方块实体：")
                    + I18nCore.Tr("操作前") + " " + NbtSummary(c.BeBefore)
                    + "\n" + I18nCore.Tr("现在") + " " + (beKnown ? NbtSummary(currentBe) : I18nCore.Tr("未知"))
                    + "\n" + I18nCore.Tr("回档后") + " " + (beKnown ? NbtSummary(resultBe) : I18nCore.Tr("未知"));
            }
            result.Cells.Add(cell);
        }
        var entityWrites = new HashSet<(string, int, int)>(result.Plan.EntityWrites.Select(w => (w.Change.Dimension, w.Change.ChunkX, w.Change.ChunkZ)));
        foreach (EntityChange c in merged.Entities)
        {
            string current;
            try { current = NbtSummary(head.GetEntityChunk(c.Dimension, c.ChunkX, c.ChunkZ)); }
            catch (Exception) { current = I18nCore.Tr("未知"); }
            result.Details.Add(I18nCore.Tr("实体整区块") + " " + c.Dimension + " [" + c.ChunkX + "," + c.ChunkZ + "]\n"
                + I18nCore.Tr("操作前") + ": " + NbtSummary(c.Before) + "\n" + I18nCore.Tr("现在") + ": " + current
                + "\n" + I18nCore.Tr("回档后") + ": " + (entityWrites.Contains((c.Dimension, c.ChunkX, c.ChunkZ)) ? NbtSummary(c.Before) : current));
        }
        var fileWrites = new HashSet<string>(result.Plan.FileWrites.Select(w => w.Change.RelativePath), StringComparer.Ordinal);
        foreach (PlayerDataChange c in merged.Files)
        {
            string before;
            try { before = c.BeforeSha.Length == 0 ? I18nCore.Tr("不存在") : SummarizeFile(store.ResolveObjectPath(c.BeforeSha)); }
            catch (Exception) { before = I18nCore.Tr("未知"); }
            string? path = RollbackPlanner.ResolvePlayerDataPath(store.WorldPath, c.RelativePath);
            string current = path == null ? I18nCore.Tr("未知") : File.Exists(path) ? SummarizeFile(path) : I18nCore.Tr("不存在");
            result.Details.Add(I18nCore.Tr("整文件恢复") + " " + c.RelativePath + "\n"
                + I18nCore.Tr("操作前") + ": " + before + "\n" + I18nCore.Tr("现在") + ": " + current
                + "\n" + I18nCore.Tr("回档后") + ": " + (fileWrites.Contains(c.RelativePath) ? before : current));
        }
        return result;
    }

    private static string SummarizeFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return I18nCore.Tr("文件较大，详情未加载");
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length > 0 && bytes[0] == (byte)'{')
            {
                string text = System.Text.Encoding.UTF8.GetString(bytes);
                return text.Substring(0, Math.Min(text.Length, 400));
            }
            return NbtSummary(bytes);
        }
        catch (Exception ex) { return I18nCore.Tr("无法读取详情：") + ex.Message; }
    }

    private static string NbtSummary(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return I18nCore.Tr("无");
        try
        {
            NbtTag tag;
            if (bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
            {
                using var input = new MemoryStream(bytes);
                using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                tag = NbtIo.Read(output.ToArray());
            }
            else tag = NbtIo.Read(bytes);
            int budget = 80;
            return DescribeTag(tag, 0, ref budget);
        }
        catch (Exception) { return I18nCore.Tr("未知格式") + " (" + bytes.Length + " B)"; }
    }

    private static string DescribeTag(NbtTag tag, int depth, ref int budget)
    {
        if (--budget < 0 || depth > 6) return "…";
        if (tag is NbtString s) return s.Value;
        if (tag is NbtByte b) return b.Value.ToString();
        if (tag is NbtShort sh) return sh.Value.ToString();
        if (tag is NbtInt i) return i.Value.ToString();
        if (tag is NbtLong l) return l.Value.ToString();
        if (tag is NbtFloat f) return f.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (tag is NbtDouble d) return d.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        List<string> parts = new List<string>();
        if (tag is NbtCompound compound)
        {
            foreach (string key in compound.Keys)
            {
                if (budget <= 0) { parts.Add("…"); break; }
                parts.Add(key + "=" + DescribeTag(compound.Get(key)!, depth + 1, ref budget));
            }
            return "{" + string.Join(", ", parts) + "}";
        }
        if (tag is NbtList list)
        {
            foreach (NbtTag item in list.Items)
            {
                if (budget <= 0) { parts.Add("…"); break; }
                parts.Add(DescribeTag(item, depth + 1, ref budget));
            }
            return "[" + string.Join(", ", parts) + "]";
        }
        return tag.Type.ToString();
    }
}
