namespace TipCL.Core.Launcher.Rollback;

public enum WorldEra
{
    Unknown = 0,
    Bedrock = 1,
    Alpha = 2,
    McRegion = 3,
    AnvilNumeric = 4,
    Flattened = 5,
    Modern = 6,
}

public enum TimeMachineSupport
{
    /// <summary>只能整档快照 / 整档回档（备份 zip）。</summary>
    Snapshot = 0,

    /// <summary>方块 / 方块实体 / 玩家数据可以选择性回档；实体不行。</summary>
    Blocks = 1,

    /// <summary>全部（方块、方块实体、实体、玩家数据）。</summary>
    Full = 2,
}

public sealed class WorldFormatInfo
{
    public WorldEra Era;
    public TimeMachineSupport Support;
    public int DataVersion;

    /// <summary>level.dat 里的 Version.Name（1.9+ 才有）；没有时是按 DataVersion/布局推断的区间。</summary>
    public string VersionName = "";

    public bool SelectiveBlocks => Support >= TimeMachineSupport.Blocks;
    public bool SelectiveEntities => Support >= TimeMachineSupport.Full;

    /// <summary>区块压缩：gzip/zlib/none/lz4/custom，读 region 第一个区块得到；没有区块为空。</summary>
    public string Compression = "";

    /// <summary>一句话说明（已本地化），界面直接显示。</summary>
    public string Note = "";
}
