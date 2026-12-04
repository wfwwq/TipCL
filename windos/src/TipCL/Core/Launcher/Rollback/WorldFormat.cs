// 存档格式探测：读 level.dat 的 DataVersion / Version.Name / version，再看磁盘布局，
// 给出「时光机能做到哪一步」。界面（存档管理、时光机对话框）用它显示支持程度与不支持的原因，
// 而不是让 diff 在旧档上报一堆解析错误。
//
// 支持分级（从高到低）：
//   Full       1.18+（含 26.x 的 dimensions/ 布局、LZ4）：方块 + 方块实体 + 实体 + 玩家数据选择性回档
//   Blocks     1.13–1.17（palette）、1.2.1–1.12.2（数字 ID）：方块 + 方块实体 + 玩家数据；
//              实体在 1.17（20w45a）之前嵌在区块里，不做选择性回档
//   Snapshot   Beta McRegion（.mcr）、Alpha、基岩版 LevelDB、认不出的布局：只能整档快照 / 整档回档
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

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

public static class WorldFormat
{
    /// <summary>1.20.5（24w14a 前后）：物品 NBT 换成数据组件。只影响方块实体里的物品，按整段 NBT 比对/写回。</summary>
    public const int DataComponentsDataVersion = 3837;

    public static WorldFormatInfo Probe(string worldDir)
    {
        WorldFormatInfo info = new WorldFormatInfo();
        try
        {
            ProbeCore(worldDir, info);
        }
        catch (Exception ex)
        {
            info.Era = WorldEra.Unknown;
            info.Support = TimeMachineSupport.Snapshot;
            info.Note = Tr("读不出存档格式（{msg}），只能整档快照与回档").Replace("{msg}", ex.Message);
        }
        return info;
    }

    private static void ProbeCore(string worldDir, WorldFormatInfo info)
    {
        if (Directory.Exists(Path.Combine(worldDir, "db")) && File.Exists(Path.Combine(worldDir, "levelname.txt")))
        {
            info.Era = WorldEra.Bedrock;
            info.Support = TimeMachineSupport.Snapshot;
            info.VersionName = "Bedrock";
            info.Note = Tr("基岩版存档（LevelDB），时光机只支持整档快照与回档");
            return;
        }

        NbtCompound? data = ReadLevelData(worldDir);
        int dv = 0;
        int storage = 0;
        if (data != null)
        {
            dv = data.GetInt("DataVersion", 0);
            storage = data.GetInt("version", 0);
            info.VersionName = data.GetCompound("Version")?.GetString("Name", "") ?? "";
        }
        info.DataVersion = dv;

        string? regionDir = FindRegionDir(worldDir);
        bool hasMca = regionDir != null && Directory.EnumerateFiles(regionDir, "*.mca").Any();
        bool hasMcr = regionDir != null && Directory.EnumerateFiles(regionDir, "*.mcr").Any();
        if (hasMca) info.Compression = SampleCompression(regionDir!);

        if (!hasMca && (hasMcr || storage == 19132))
        {
            info.Era = WorldEra.McRegion;
            info.Support = TimeMachineSupport.Snapshot;
            if (info.VersionName.Length == 0) info.VersionName = "Beta 1.3 – 1.1";
            info.Note = Tr("McRegion 存档（Beta 1.3 – 1.1），时光机只支持整档快照与回档；用 1.2 以上版本打开一次会自动转换");
            return;
        }
        if (!hasMca && data != null && storage == 0 && dv == 0 && LooksAlpha(worldDir))
        {
            info.Era = WorldEra.Alpha;
            info.Support = TimeMachineSupport.Snapshot;
            info.VersionName = "Alpha";
            info.Note = Tr("Alpha 存档（每个区块一个文件），时光机只支持整档快照与回档");
            return;
        }
        if (data == null && !hasMca)
        {
            info.Era = WorldEra.Unknown;
            info.Support = TimeMachineSupport.Snapshot;
            info.Note = Tr("没有 level.dat 也没有区域文件，时光机只支持整档快照与回档");
            return;
        }

        // DataVersion 是 1.9 起才写的；更早的 Anvil 存档（1.2.1–1.8.9）一律按数字 ID 处理。
        if (dv >= LegacyChunkCodec.ModernDataVersion)
        {
            info.Era = WorldEra.Modern;
            info.Support = TimeMachineSupport.Full;
            if (info.VersionName.Length == 0) info.VersionName = "1.18+";
            info.Note = dv >= DataComponentsDataVersion
                ? Tr("完整支持：方块、方块实体、实体与玩家数据都能按操作回档（1.20.5+ 物品数据组件按整段比对）")
                : Tr("完整支持：方块、方块实体、实体与玩家数据都能按操作回档");
        }
        else if (dv >= LegacyChunkCodec.FlatteningDataVersion)
        {
            info.Era = WorldEra.Flattened;
            if (info.VersionName.Length == 0) info.VersionName = "1.13 – 1.17";
            bool split = dv >= LegacyChunkCodec.EntitiesSplitDataVersion;
            info.Support = split ? TimeMachineSupport.Full : TimeMachineSupport.Blocks;
            info.Note = split
                ? Tr("支持：1.17 区块格式，方块、方块实体、实体与玩家数据都能按操作回档")
                : Tr("支持方块、方块实体与玩家数据按操作回档；这个版本的实体存在区块里，实体只能整档回档");
        }
        else
        {
            info.Era = WorldEra.AnvilNumeric;
            info.Support = TimeMachineSupport.Blocks;
            if (info.VersionName.Length == 0) info.VersionName = dv > 0 ? "1.9 – 1.12.2" : "1.2.1 – 1.8.9";
            info.Note = Tr("支持方块（数字 ID）、方块实体与玩家数据按操作回档；实体只能整档回档，模组方块按数字 ID 显示");
        }
    }

    /// <summary>读 level.dat（gzip NBT）的 Data；读不到返回 null。</summary>
    public static NbtCompound? ReadLevelData(string worldDir)
    {
        string path = Path.Combine(worldDir, "level.dat");
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        NbtTag root = bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B ? NbtIo.ReadGzip(bytes) : NbtIo.Read(bytes);
        return (root as NbtCompound)?.GetCompound("Data");
    }

    private static string? FindRegionDir(string worldDir)
    {
        string modern = Path.Combine(worldDir, "dimensions", "minecraft", "overworld", "region");
        if (Directory.Exists(modern)) return modern;
        string classic = Path.Combine(worldDir, "region");
        return Directory.Exists(classic) ? classic : null;
    }

    private static bool LooksAlpha(string worldDir)
    {
        // Alpha：世界根下是 base36 两级目录（如 1a/2b/c.1a.2b.dat）
        foreach (string d in Directory.EnumerateDirectories(worldDir))
        {
            string n = Path.GetFileName(d);
            if (n.Length <= 2 && n.All(char.IsLetterOrDigit) && Directory.EnumerateDirectories(d).Any()) return true;
        }
        return false;
    }

    private static string SampleCompression(string regionDir)
    {
        foreach (string f in Directory.EnumerateFiles(regionDir, "*.mca").Take(4))
        {
            try
            {
                using RegionFile region = RegionFile.Open(f);
                for (int z = 0; z < 32; z++)
                {
                    for (int x = 0; x < 32; x++)
                    {
                        if (!region.HasChunk(x, z)) continue;
                        return CompressionName(region.CompressionType(x, z));
                    }
                }
            }
            catch (Exception)
            {
                // 坏文件换下一个
            }
        }
        return "";
    }

    public static string CompressionName(byte type)
    {
        switch (type & 0x7F)
        {
            case 1: return "gzip";
            case 2: return "zlib";
            case 3: return "none";
            case 4: return "lz4";
            case 127: return "custom";
            default: return "type " + (type & 0x7F).ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string Tr(string key) => I18nCore.Tr(key);
}
