// 时光机（路线 A）：按操作选择性回档 —— 公共数据模型。
// 这里只放类型与纯换算，不放算法：Nbt/Anvil 与 Diff/Cluster/Planner 各自引用本文件，互相不引用。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>维度标识 ↔ 存档内目录。</summary>
public static class Dimensions
{
    public const string Overworld = "minecraft:overworld";
    public const string Nether = "minecraft:the_nether";
    public const string End = "minecraft:the_end";

    /// <summary>1.12 及更早 Forge 模组维度（世界根下的 DIM&lt;n&gt;/，n 可为负）的标识命名空间：legacy:dim&lt;n&gt;。</summary>
    public const string LegacyNamespace = "legacy";

    /// <summary>
    /// 维度标识换成世界目录下的相对目录（不含 region）。
    /// 原版三维度走经典布局；legacy:dim&lt;n&gt; → DIM&lt;n&gt;；其它（模组 / 数据包维度）一律
    /// dimensions/&lt;ns&gt;/&lt;path…&gt;（标识里第一个冒号是命名空间分隔，path 可以带多级 /）。
    /// </summary>
    public static string DirOf(string dimension)
    {
        string dim = dimension ?? Overworld;
        if (dim == Overworld) return "";
        if (dim == Nether) return "DIM-1";
        if (dim == End) return "DIM1";
        if (TryLegacyDimNumber(dim, out int n)) return "DIM" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ModernDirOf(dim);
    }

    /// <summary>
    /// 目录换回维度标识；认不出返回 null。认：经典布局（region/、DIM-1/、DIM1/）、1.12 Forge 的 DIM&lt;n&gt;/、
    /// 1.16+ / 26.x 的 dimensions/&lt;ns&gt;/&lt;path…&gt;/（path 可多级，标识为 ns:path）。
    /// </summary>
    public static string? FromDir(string dir)
    {
        string d = (dir ?? "").Replace('\\', '/').Trim('/');
        if (d.Length == 0 || d == "region") return Overworld;
        if (d == "DIM-1") return Nether;
        if (d == "DIM1") return End;
        if (IsLegacyDimDir(d, out int n)) return LegacyNamespace + ":dim" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (d.StartsWith("dimensions/", StringComparison.Ordinal))
        {
            string tail = d.Substring("dimensions/".Length);
            int slash = tail.IndexOf('/');
            if (slash <= 0 || slash == tail.Length - 1) return null; // 只有命名空间没有路径
            if (tail == "minecraft/overworld") return Overworld;
            if (tail == "minecraft/the_nether") return Nether;
            if (tail == "minecraft/the_end") return End;
            return tail.Substring(0, slash) + ":" + tail.Substring(slash + 1);
        }
        return null;
    }

    /// <summary>世界根下的 DIM&lt;n&gt; 目录名（1.12 Forge 维度；DIM-1 / DIM1 也匹配，调用方先判原版）。</summary>
    public static bool IsLegacyDimDir(string name, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(name) || name.Length < 4 || !name.StartsWith("DIM", StringComparison.Ordinal)) return false;
        string digits = name.Substring(3);
        for (int i = 0; i < digits.Length; i++)
        {
            char ch = digits[i];
            if (!(ch >= '0' && ch <= '9') && !(i == 0 && ch == '-' && digits.Length > 1)) return false;
        }
        return int.TryParse(digits, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out number);
    }

    private static bool TryLegacyDimNumber(string dim, out int number)
    {
        number = 0;
        string prefix = LegacyNamespace + ":dim";
        if (!dim.StartsWith(prefix, StringComparison.Ordinal)) return false;
        return IsLegacyDimDir("DIM" + dim.Substring(prefix.Length), out number);
    }

    /// <summary>维度标识换成 1.16+ / 26.x 的 dimensions/&lt;ns&gt;/&lt;path…&gt; 相对目录。</summary>
    public static string ModernDirOf(string dimension)
    {
        string dim = dimension ?? Overworld;
        int i = dim.IndexOf(':');
        string ns = i >= 0 ? dim.Substring(0, i) : "minecraft";
        string name = i >= 0 ? dim.Substring(i + 1) : dim;
        return "dimensions/" + ns + "/" + name;
    }

    /// <summary>
    /// 维度在存档里的 region 目录。26.x 把主世界/下界/末地也挪到了 dimensions/&lt;ns&gt;/&lt;name&gt;/region/，
    /// 这里先探测磁盘上真实存在的那个，再退回经典布局。
    /// </summary>
    public static string RegionDir(string worldDir, string dimension) => LeafDir(worldDir, dimension, "region");

    /// <summary>维度在存档里的实体目录（26.3 起为 entities/，与 region/ 同级）。</summary>
    public static string EntityDir(string worldDir, string dimension) => LeafDir(worldDir, dimension, "entities");

    private static string LeafDir(string worldDir, string dimension, string leaf)
    {
        string rel = DirOf(dimension);
        string modern = System.IO.Path.Combine(worldDir,
            ModernDirOf(dimension).Replace('/', System.IO.Path.DirectorySeparatorChar), leaf);
        // 模组 / 数据包维度只有 dimensions/ 布局：以前这里退回了世界根的 region/（主世界），
        // 找不到目录时会把自定义维度的坐标当主世界读写。
        if (rel.StartsWith("dimensions/", StringComparison.Ordinal)) return modern;
        string classic = rel.Length == 0
            ? System.IO.Path.Combine(worldDir, leaf)
            : System.IO.Path.Combine(worldDir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar), leaf);
        if (System.IO.Directory.Exists(modern)) return modern;
        if (System.IO.Directory.Exists(classic)) return classic;
        return classic;
    }
}

/// <summary>方块类别（§9.2）。数字值会被写进时间线，别改既有顺序。</summary>
public enum BlockCategory
{
    Other = 0,
    Building = 1,
    Farming = 2,
    Redstone = 3,
    Terrain = 4,
    Decor = 5,

    /// <summary>实体（26.3 起在维度目录的 entities/*.mca）。</summary>
    Entity = 6,

    /// <summary>玩家数据（playerdata / advancements / stats / level.dat），文件级整体恢复。</summary>
    PlayerData = 7,
}

/// <summary>单个坐标上的方块变化。<see cref="Before"/> / <see cref="After"/> 是 BlockStateTable 的 id。</summary>
public sealed class BlockChange
{
    public string Dimension = Dimensions.Overworld;
    public int X;
    public int Y;
    public int Z;
    public int Before;
    public int After;

    /// <summary>该坐标回滚时要写回的方块实体 NBT（无压缩大端）；null = 当时没有方块实体。</summary>
    public byte[]? BeBefore;

    /// <summary>会话结束时该坐标的方块实体 NBT；null = 没有。</summary>
    public byte[]? BeAfter;

    /// <summary>
    /// 这条记录明确记了方块实体：BeBefore / BeAfter 为 null 时表示「确实没有」，而不是「没记录」。
    /// BeBefore / BeAfter 有一个不为 null 时本来就算记录了（见 <see cref="HasBeInfo"/>），这个标志只用来表达
    /// 「记了，且两端都没有」。日志的 blk 记录不带 BE、快照 diff 只在 BE 变化时才填，这两种 null/null 都是「没记录」。
    /// 改写 BeBefore / BeAfter 的代码（对账等）应同时把它置 true。持久化键 "bk"。
    /// </summary>
    public bool BeRecorded;

    /// <summary>这条记录带方块实体信息（BeBefore / BeAfter 可信，null = 没有方块实体）。合并净变化时只采信这种记录的 BE。</summary>
    public bool HasBeInfo => BeRecorded || BeBefore != null || BeAfter != null;

    /// <summary>被噪声规则认定为自然变化（默认不回滚，但保留在记录里）。</summary>
    public bool Natural;

    /// <summary>路线 B：会话内序号（排序 / 去重）。</summary>
    public long? Seq;

    /// <summary>路线 B：毫秒时间戳。</summary>
    public long? TimeMs;

    /// <summary>路线 B：来源串（player.break / explosion / command / natural …）。</summary>
    public string? Cause;

    /// <summary>路线 B：玩家名（没有就 null）。</summary>
    public string? Actor;

    public int ChunkX => X >> 4;
    public int ChunkZ => Z >> 4;

    public bool BeChanged => !ByteEq(BeBefore, BeAfter);

    public static bool ByteEq(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return a == null && b == null;
        return a.AsSpan().SequenceEqual(b);
    }
}

/// <summary>
/// 一个区块的实体变化（26.3 的 entities/*.mca，与 region 同格式）。
/// Before/After 是区块 Entities 列表的规范化 NBT（外层包一个只含 Entities 的 compound，方便 NbtIo 编解码）；
/// null 表示当时区块里没有实体。回滚时只替换 Entities 键，区块里其它数据原样保留。
/// </summary>
public sealed class EntityChange
{
    public string Dimension = Dimensions.Overworld;
    public int ChunkX;
    public int ChunkZ;

    public byte[]? Before;
    public byte[]? After;

    /// <summary>本次 diff 里该区块新增 / 消失 / 改动的实体数（按 UUID 对齐后统计）。</summary>
    public int Added;
    public int Removed;
    public int Modified;

    /// <summary>只有位置、运动这些每 tick 都会变的字段不同：算噪声，默认不参与回滚。</summary>
    public bool Natural;

    /// <summary>变化实体里出现最多的类型（注册名），用于命名；没有就空串。</summary>
    public string TopType = "";

    public int MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

    public int EntityCount => Added + Removed + Modified;

    public bool Changed => Added + Removed + Modified > 0 || !ByteEq(Before, After);

    public static bool ByteEq(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return a == null && b == null;
        return a.AsSpan().SequenceEqual(b);
    }
}

/// <summary>
/// 一个玩家数据文件的整文件变化。回滚是文件级复制（不是 NBT patch）：
/// BeforeSha 为空表示当时没有这个文件，回滚时删除；否则从快照对象库复制回原位。
/// </summary>
public sealed class PlayerDataChange
{
    public string RelativePath = "";

    /// <summary>会话前的内容对象 sha；空 = 会话前没有这个文件。</summary>
    public string BeforeSha = "";

    /// <summary>会话结束时的内容对象 sha；空 = 会话结束时没有这个文件。</summary>
    public string AfterSha = "";

    public long BeforeSize;
    public long AfterSize;

    /// <summary>playerdata / advancements / stats / level。</summary>
    public string Kind = PlayerDataKind.Player;

    public bool Changed => !string.Equals(BeforeSha, AfterSha, StringComparison.Ordinal);
}

public static class PlayerDataKind
{
    public const string Player = "playerdata";
    public const string Advancements = "advancements";
    public const string Stats = "stats";
    public const string Level = "level";
}

/// <summary>一个「操作」：一次会话里玩家做的一件事（房子、农田、挖掘……）。</summary>
public sealed class WorldOperation
{
    public string Id = "";
    public string Name = "";

    /// <summary>占比最高的类别，用于命名与上色。</summary>
    public BlockCategory Category = BlockCategory.Other;

    public string Dimension = Dimensions.Overworld;
    public List<BlockChange> Changes = new List<BlockChange>();

    /// <summary>实体操作：按区块的 Entities 列表变化（见 <see cref="EntityChange"/>）。</summary>
    public List<EntityChange> EntityChanges = new List<EntityChange>();

    /// <summary>玩家数据操作：按文件的整体内容变化。</summary>
    public List<PlayerDataChange> FileChanges = new List<PlayerDataChange>();

    /// <summary>时间线索引里的实体数；明细没读进来时命名 / 界面用它。</summary>
    public int EntityCountHint;

    /// <summary>玩家数据操作影响的文件数；明细没读进来时用它。</summary>
    public int FileCountHint;

    /// <summary>
    /// 默认是否勾选。玩家数据会影响玩家本人（背包/位置/进度），默认不勾；方块与实体默认勾。
    /// 界面可以在批量勾选时读它，单个操作仍由用户自己决定。
    /// </summary>
    public bool DefaultSelected = true;

    public int EntityCount => EntityChanges.Count > 0
        ? EntityChanges.Sum(c => c.EntityCount)
        : EntityCountHint;

    public int FileCount => FileChanges.Count > 0 ? FileChanges.Count : FileCountHint;

    /// <summary>操作影响的「条目数」：方块按块、实体按只、玩家数据按文件。</summary>
    public int ItemCount => BlockCount + EntityCount + FileCount;

    public int Placed;
    public int Removed;

    public int MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

    public Dictionary<BlockCategory, int> CategoryCounts = new Dictionary<BlockCategory, int>();

    /// <summary>出现最多的几种方块（规范名 → 块数），最多 5 条。</summary>
    public List<KeyValuePair<string, int>> TopBlocks = new List<KeyValuePair<string, int>>();

    // —— 混合方案（A+B）加的可选字段：路线 A 产出时留默认值 ——
    public string SessionId = "";
    public OperationKind Kind = OperationKind.Mixed;
    public SourceKind Source = SourceKind.SnapshotDiff;
    public Confidence Confidence = Confidence.Medium;
    public long? StartMs;
    public long? EndMs;
    public string? PlayerUuid;
    public string? PlayerName;

    /// <summary>
    /// 操作级说明 / 风险提示（面向用户，已翻译）：游戏升级后回滚会写回旧版本数据、level.dat 会同时回滚房主背包、
    /// 单人世界里单独回滚房主 playerdata 可能不生效、只有容器内容变化等。空串 = 没有要提示的。
    /// </summary>
    public string Note = "";

    /// <summary>机器可读的标记（常量见 <see cref="OperationTags"/>），界面 / AI 工具按它上色或过滤。</summary>
    public List<string> Tags = new List<string>();

    /// <summary>时间线索引里记录的块数。Changes 还没读进来时用它，读进来后以明细为准。</summary>
    public int CountHint;

    public int BlockCount => Changes.Count > 0 ? Changes.Count : CountHint;

    public void Recompute()
    {
        Placed = 0;
        Removed = 0;
        CategoryCounts.Clear();
        if (Changes.Count == 0)
        {
            MinX = MinY = MinZ = MaxX = MaxY = MaxZ = 0;
            return;
        }
        MinX = MinY = MinZ = int.MaxValue;
        MaxX = MaxY = MaxZ = int.MinValue;
        foreach (BlockChange c in Changes)
        {
            if (c.Before != c.After) { }
            if (MinX > c.X) MinX = c.X;
            if (MaxX < c.X) MaxX = c.X;
            if (MinY > c.Y) MinY = c.Y;
            if (MaxY < c.Y) MaxY = c.Y;
            if (MinZ > c.Z) MinZ = c.Z;
            if (MaxZ < c.Z) MaxZ = c.Z;
        }
        Dimension = Changes[0].Dimension;
    }
}

/// <summary>一次游戏会话（启动前快照 → 退出后 diff）。</summary>
public sealed class SessionRecord
{
    public string Id = "";
    public string WorldName = "";
    public string WorldPath = "";
    public long StartedAt;
    public long EndedAt;

    public int DataVersion;
    public string GameVersion = "";

    /// <summary>这一次是「回滚」而不是玩家游玩：撤销回滚就是再回滚一次。</summary>
    public bool IsRollback;
    public string RollbackOf = "";

    /// <summary>RollbackOf 以它开头 = 这是「整体还原到快照」登记的撤销会话（SnapshotId = 还原前的快照）。</summary>
    public const string SnapshotRestorePrefix = "snapshot:";

    /// <summary>
    /// 整体还原登记的撤销会话（RC-16）：它的操作来自 WorldDiff，目标快照有、写前快照没有的区块会被当新区块跳过，
    /// 按操作撤销会漏；精确撤销 = 再 RestoreSnapshot 到 <see cref="SnapshotId"/>（见 RollbackService.UndoRollback）。
    /// </summary>
    public bool IsSnapshotRestore => IsRollback && (RollbackOf ?? "").StartsWith(SnapshotRestorePrefix, StringComparison.Ordinal);

    /// <summary>基线快照清单文件名（timemachine/<world>/sessions/ 下）。</summary>
    public string SnapshotId = "";

    /// <summary>会话结束时拍的 Head 快照清单 id（对账 / 事后切来源要它；GC 保留会话时一并保留）。旧数据为空串。</summary>
    public string HeadSnapshotId = "";

    /// <summary>本局异常退出（游戏崩溃 / 被杀 / 启动器崩溃后补整理）：保留策略固定保留它，直到用户手动删。</summary>
    public bool Crashed;

    public int ChangeCount;
    public int NaturalCount;
    public int NewChunkCount;

    public List<WorldOperation> Operations = new List<WorldOperation>();

    /// <summary>被噪声规则判定为自然变化、不参与聚类的那些 Change（默认不回滚）。</summary>
    public List<BlockChange> NaturalChanges = new List<BlockChange>();

    /// <summary>只有位置/运动变化的实体区块（同样默认不回滚，留档备查）。</summary>
    public List<EntityChange> NaturalEntityChanges = new List<EntityChange>();

    /// <summary>diff 是否算完；算完但没有变化时也为 true。</summary>
    public bool Analyzed;

    /// <summary>算完 diff 后的说明（错误、暂不支持等）。</summary>
    public string Note = "";

    // —— 混合方案（A+B）——
    public string WorldId = "";
    public SourceKind Source = SourceKind.SnapshotDiff;
    public SessionHealth Health = SessionHealth.Unverified;

    /// <summary>对账发现的「日志没记到的变化」，单独一组，默认不勾选。</summary>
    public List<WorldOperation> Unrecorded = new List<WorldOperation>();

    /// <summary>外部会话：世界里有伴生模组日志，但 TipCL 没有这次会话前的快照（只读展示）。</summary>
    public bool External;

    /// <summary>会话结束时 level.dat 的 DataVersion / 版本名（0 / 空 = 读不出或旧时间线）。基线的在 <see cref="DataVersion"/>。</summary>
    public int HeadDataVersion;
    public string HeadGameVersion = "";

    /// <summary>
    /// 基线与会话结束时的游戏版本不同（这次会话里游戏升级 / 降级过）。不落盘，按字段现算。
    /// 1.9 以前的世界没有 DataVersion（基线为 0）：会话结束时 &gt;0 也算升级（RV-09）。
    /// 会话结束时为 0 是旧时间线 / 读不出，这时只在两边版本名都有且不同时算变了。
    /// </summary>
    public bool VersionChanged => HeadDataVersion > 0
        ? DataVersion != HeadDataVersion
        : GameVersion.Length > 0 && HeadGameVersion.Length > 0 && !string.Equals(GameVersion, HeadGameVersion, StringComparison.Ordinal);

    /// <summary>面向用户的问题清单（已翻译）：整个区域文件读不出被跳过、区块读不出、游戏升级等。</summary>
    public List<string> Warnings = new List<string>();

    /// <summary>diff 有区域文件 / 区块被跳过：列出的变化不完整，被跳过的地方的改动看不到、也回滚不了。</summary>
    public bool DiffIncomplete;

    /// <summary>日志来源时用到的模组会话 id（世界 tipcl/journal 下的文件名前缀）；清理过期会话时一并删它们的日志段。</summary>
    public List<string> JournalSessions = new List<string>();
}

/// <summary>冲突：Head 既不是 before 也不是 after。</summary>
public sealed class RollbackConflict
{
    public BlockChange Change = null!;
    public int HeadState;
    public byte[]? HeadBe;
}

/// <summary>一条待写入：把 Head 上的某个坐标写回 before。</summary>
public sealed class PlannedWrite
{
    public BlockChange Change = null!;
    public int HeadState;
    public bool WriteBe;
}

/// <summary>一条待写入的实体区块：把 Entities 列表恢复成 before。</summary>
public sealed class PlannedEntityWrite
{
    public EntityChange Change = null!;
}

/// <summary>一条待写入的玩家数据文件：整文件恢复（BeforeSha 为空则删除）。</summary>
public sealed class PlannedFileWrite
{
    public PlayerDataChange Change = null!;
}

/// <summary>实体冲突：Head 的 Entities 既不是 before 也不是 after。</summary>
public sealed class EntityRollbackConflict
{
    public EntityChange Change = null!;
    public byte[]? HeadEntities;
}

/// <summary>玩家数据冲突：文件在会话之后又被改过。</summary>
public sealed class FileRollbackConflict
{
    public PlayerDataChange Change = null!;
    public string HeadSha = "";
}

/// <summary>回滚计划（纯数据，UI 与 AI 都读它）。</summary>
public sealed class RollbackPlan
{
    public List<string> OperationIds = new List<string>();
    public List<PlannedWrite> Writes = new List<PlannedWrite>();
    public List<PlannedEntityWrite> EntityWrites = new List<PlannedEntityWrite>();
    public List<PlannedFileWrite> FileWrites = new List<PlannedFileWrite>();

    public List<RollbackConflict> Conflicts = new List<RollbackConflict>();
    public List<EntityRollbackConflict> EntityConflicts = new List<EntityRollbackConflict>();
    public List<FileRollbackConflict> FileConflicts = new List<FileRollbackConflict>();

    /// <summary>Head 已经是 before，不需要写。</summary>
    public int AlreadyDone;

    /// <summary>被影响的区块数（按 region 文件分组前的去重计数）。</summary>
    public int AffectedChunks;

    /// <summary>冲突处理策略：skip / force。</summary>
    public string ConflictMode = "skip";

    /// <summary>
    /// force 模式下因为来自日志不完整的会话（SourceSelector.ForceAllowed = false）而没有强制、仍算冲突的位置数。
    /// </summary>
    public int ForceRefused;

    /// <summary>给用户 / 模型看的说明（例如 force 被降级成 skip 的原因）。</summary>
    public List<string> Notes = new List<string>();

    public int ConflictCount => Conflicts.Count + EntityConflicts.Count + FileConflicts.Count;

    /// <summary>有没有任何要写的东西（方块、实体、玩家数据、冲突）。</summary>
    public bool HasWork => Writes.Count > 0 || EntityWrites.Count > 0 || FileWrites.Count > 0 || ConflictCount > 0;

    public int Total => Writes.Count + EntityWrites.Count + FileWrites.Count + ConflictCount;
}

/// <summary>阈值与保留策略（来自 config.json 的 timemachine.* 键）。</summary>
public sealed class RollbackOptions
{
    public bool Enabled = true;
    public int KeepSessions = 20;
    public int KeepDays = 30;

    /// <summary>每个世界保留最近几个「回滚前」整档备份（Saves.BackupBeforeRollback）；0 = 不限。手动备份不受影响。</summary>
    public int KeepRollbackBackups = 5;

    /// <summary>保留最近几份手动快照（SaveManager.SnapshotNow 的 manual-*）。</summary>
    public int KeepManualSnapshots = 3;

    /// <summary>
    /// 异常退出（Crashed）的会话最多固定保留最近几个（RC-15）；更早的按普通会话的保留策略处理。0 = 不固定保留。
    /// </summary>
    public int KeepCrashedSessions = 3;
    public int ClusterGap = 2;
    public int SplitMinBlocks = 30;
    public double SplitMinRatio = 0.15;
    public bool AiNaming = false;

    /// <summary>少于这个块数的小分量并入邻近操作（§9.3）。</summary>
    public int MergeMinBlocks = 8;

    /// <summary>并入邻近操作的最大距离（格）。</summary>
    public int MergeRadius = 6;

    /// <summary>单个实体操作最多包含多少只实体；超过就拆成多个操作。</summary>
    public int EntityMaxPerOp = 200;

    /// <summary>一次会话最多保留多少个实体操作；超出的并成一个，避免刷怪塔刷屏。</summary>
    public int EntityMaxOps = 100;

    public static RollbackOptions FromConfig()
    {
        RollbackOptions o = new RollbackOptions();
        try
        {
            PyDict cfg = Config.CONFIG.data;
            // 键存在就按它来（以前写的是 if (Truthy) …，配置成 false 永远关不掉）
            object? enabled = cfg.Get("timemachine.enabled");
            if (enabled != null) o.Enabled = Py.Truthy(enabled);
            o.KeepSessions = (int)Py.Int(Py.Or(cfg.Get("timemachine.keep_sessions"), (long)o.KeepSessions));
            o.KeepDays = (int)Py.Int(Py.Or(cfg.Get("timemachine.keep_days"), (long)o.KeepDays));
            object? keepRb = cfg.Get("timemachine.keep_rollback_backups");
            if (keepRb != null) o.KeepRollbackBackups = (int)Py.Int(keepRb);
            object? keepManual = cfg.Get("timemachine.keep_manual_snapshots");
            if (keepManual != null) o.KeepManualSnapshots = (int)Py.Int(keepManual);
            object? keepCrashed = cfg.Get("timemachine.keep_crashed_sessions");
            if (keepCrashed != null) o.KeepCrashedSessions = (int)Py.Int(keepCrashed);
            o.ClusterGap = (int)Py.Int(Py.Or(cfg.Get("timemachine.cluster_gap"), (long)o.ClusterGap));
            o.SplitMinBlocks = (int)Py.Int(Py.Or(cfg.Get("timemachine.split_min_blocks"), (long)o.SplitMinBlocks));
            double ratio = Py.Float(Py.Or(cfg.Get("timemachine.split_min_ratio"), o.SplitMinRatio));
            o.SplitMinRatio = ratio;
            object? ai = cfg.Get("timemachine.ai_naming");
            o.AiNaming = ai != null && Py.Truthy(ai);
            o.EntityMaxPerOp = (int)Py.Int(Py.Or(cfg.Get("timemachine.entity_max_per_op"), (long)o.EntityMaxPerOp));
            o.EntityMaxOps = (int)Py.Int(Py.Or(cfg.Get("timemachine.entity_max_ops"), (long)o.EntityMaxOps));
        }
        catch (Exception)
        {
            // config 读不出来就用默认值：时光机不该因为配置损坏把启动流程带崩。
        }
        return o;
    }
}

/// <summary>读当前世界（Head）的方块与方块实体。实现见 HeadWorld（WorldDiff 一侧）。</summary>
public interface IBlockReader
{
    /// <summary>读方块状态 id；区块不存在抛 <see cref="RollbackChunkMissingException"/>。</summary>
    int GetBlock(string dimension, int x, int y, int z);

    /// <summary>读方块实体 NBT（无压缩大端）；没有返回 null。</summary>
    byte[]? GetBlockEntity(string dimension, int x, int y, int z);
}

/// <summary>读当前世界某个区块的 Entities 列表（规范化 NBT；没有实体返回 null）。</summary>
public interface IEntityReader
{
    byte[]? GetEntityChunk(string dimension, int chunkX, int chunkZ);
}

/// <summary>坐标所在区块不存在（世界被删过 / 只读了一部分）。</summary>
public sealed class RollbackChunkMissingException : Exception
{
    public RollbackChunkMissingException(string message) : base(message) { }
}
