// .mca 区域文件读写（Anvil 格式，§4 Anvil/RegionFile.cs）。
// 布局：前 4 KiB = 1024 个位置项（3 字节大端扇区偏移 + 1 字节扇区数），
// 接着 4 KiB = 1024 个时间戳（int32 大端，Unix 秒），扇区固定 4096 字节。
// 区块载荷 = int32 大端长度（含后面的压缩类型字节）+ 1 字节压缩类型 + 数据。
// 压缩类型低 7 位：1=gzip、2=zlib、3=未压缩、4=LZ4（lz4-java 块流，见 Lz4Block）；
// 0x80 位置位表示数据外置在 c.<chunkX>.<chunkZ>.mcc（chunkX = regionX*32 + localX）。
// 每个实例只服务一个线程，内部不加锁；Dispose 不自动保存。
//
// 写回（Save）的口径：
//   * 只有 SetChunk 过的区块重新压缩；其余区块按原始扇区字节原样拷贝（不解析、不校验），
//     所以一个坏区块不会让整个 region 写回失败；文件尾未对齐时按实际文件长度拷，缺的补 0。
//   * 压缩后超过 255 扇区的区块自动外置成 .mcc（与原版 RegionFile.write 一致：主文件里只留
//     长度 1 + 类型|0x80）；写成内联的区块删掉旧 .mcc（原版同样 deleteIfExists）。
//   * 顺序（崩溃安全）：所有新文件先写成 .tmp 并落盘 → 占用检查 → 新 .mcc 就位 → 主文件原子替换
//     → 删除不再引用的旧 .mcc。任何一步崩溃最多留下「孤儿 .mcc」（无害）或「某个原本就外置的
//     区块已是新内容」（区块级自洽），不会出现主文件指向不存在/半写的 .mcc。失败时清掉全部 .tmp。
//   * 替换前用 FileShare.None 试开目标（含 .mcc）：游戏开着时 Java 常驻打开 region，Restart Manager 查到
//     占用者是 java/javaw 就立刻抛 RegionFileBusyException(ByGame) 中止；杀软/同步盘的短暂占用按
//     Utils.WriteJson 同口径递增重试（约 2 秒）。写 tmp 与最终改名也同样重试。Windows 上可靠；
//     Linux/macOS 只有建议锁，Java 不加锁，查不出来。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>
/// 要替换的区域文件（或其 .mcc）正被别的进程打开，本次没有写入任何东西。
/// <see cref="ByGame"/> = true：占用者是游戏（java/javaw），立刻中止、不重试；
/// false：短暂占用（杀软扫描、同步盘、索引器）重试约 2 秒后仍未释放。
/// </summary>
public sealed class RegionFileBusyException : IOException
{
    public string FilePath { get; }

    public bool ByGame { get; }

    public RegionFileBusyException(string path, Exception? inner)
        : this(path, true, inner)
    {
    }

    public RegionFileBusyException(string path, bool byGame, Exception? inner)
        : base((byGame
            ? I18nCore.Tr("区域文件正被其它程序占用（游戏可能还开着），未写入：{path}")
            : I18nCore.Tr("区域文件暂时被其它程序占用（可能是杀毒软件或同步盘），重试后仍未释放，未写入：{path}")).Replace("{path}", path), inner)
    {
        FilePath = path;
        ByGame = byGame;
    }
}

/// <summary>
/// 查文件被哪些进程打开（Windows Restart Manager）。用来区分「游戏占用」（立刻中止）与
/// 「杀软/同步盘短暂占用」（递增重试）。查不到（非 Windows / API 失败）返回 null，按短暂占用处理。
/// </summary>
internal static class FileHolders
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, RmUniqueProcess[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RmProcessInfo[]? rgAffectedApps, ref uint lpdwRebootReasons);

    /// <summary>打开该文件的进程名（不含自己）；查不到返回 null。</summary>
    public static List<string>? Find(string path)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
        try
        {
            StringBuilder key = new StringBuilder(64);
            if (RmStartSession(out uint session, 0, key) != 0) return null;
            try
            {
                if (RmRegisterResources(session, 1, new[] { path }, 0, null, 0, null) != 0) return null;
                uint needed, count = 0, reasons = 0;
                int rc = RmGetList(session, out needed, ref count, null, ref reasons);
                List<string> names = new List<string>();
                if (rc == 0) return names;
                if (rc != 234 || needed == 0) return null; // ERROR_MORE_DATA
                RmProcessInfo[] infos = new RmProcessInfo[needed];
                count = needed;
                if (RmGetList(session, out needed, ref count, infos, ref reasons) != 0) return null;
                int self = Process.GetCurrentProcess().Id;
                for (int i = 0; i < count; i++)
                {
                    int pid = infos[i].Process.dwProcessId;
                    if (pid == self) continue;
                    string name = infos[i].strAppName ?? "";
                    try { name = Process.GetProcessById(pid).ProcessName; } catch (Exception) { }
                    names.Add(name);
                }
                return names;
            }
            finally
            {
                RmEndSession(session);
            }
        }
        catch (Exception)
        {
            return null; // DllNotFound / EntryPointNotFound 等：当作查不到
        }
    }

    /// <summary>打开它的进程里有没有游戏（java / javaw / 名字带 minecraft）。</summary>
    public static bool HeldByGame(string path)
    {
        List<string>? holders = Find(path);
        if (holders == null) return false;
        foreach (string n in holders)
        {
            string s = n.ToLowerInvariant();
            if (s == "java" || s == "javaw" || s.StartsWith("java.", StringComparison.Ordinal)
                || s.StartsWith("javaw.", StringComparison.Ordinal) || s.Contains("minecraft")) return true;
        }
        return false;
    }
}

public sealed class RegionFile : IDisposable
{
    /// <summary>扇区大小。</summary>
    public const int SectorSize = 4096;

    /// <summary>主文件里一个区块最多占的扇区数（1 字节）；超过就外置成 .mcc。</summary>
    public const int MaxInlineSectors = 255;

    /// <summary>单个区块压缩前/后的字节上限（含 .mcc），超限按坏区块处理。</summary>
    public const int MaxChunkBytes = NbtIo.MaxDecodedBytes;

    private const int HeaderSectors = 2;
    private const int ChunkCount = 1024;

    private readonly int[] _offsets = new int[ChunkCount];
    private readonly byte[] _sectorCounts = new byte[ChunkCount];
    private readonly int[] _timestamps = new int[ChunkCount];
    private readonly PendingChunk?[] _pending = new PendingChunk?[ChunkCount];

    private string _path = "";
    private int _regionX;
    private int _regionZ;
    private bool _hasCoords;
    private Func<int, int, string?>? _externalResolver;
    private FileStream? _stream;
    private bool _disposed;

    private sealed class PendingChunk
    {
        public byte[] Nbt = Array.Empty<byte>();
        public byte Compression;
        public int Timestamp;
    }

    private sealed class SaveEntry
    {
        public int Index;
        public byte[] Payload = Array.Empty<byte>();
        public byte Type;
        public int Timestamp;
        public bool External;

        /// <summary>未改动：从源文件的 <see cref="SourceOffset"/> 原样拷 SectorCount 个扇区。</summary>
        public bool Raw;
        public long SourceOffset;
        public int OffsetSectors;
        public int SectorCount;
    }

    /// <summary>当前文件路径（Save 到别的路径后会更新）。</summary>
    public string Path => _path;

    /// <summary>区域坐标是否已知（文件名是 r.X.Z.mca，或打开时显式给出）；未知时读不了外置区块。</summary>
    public bool HasCoordinates => _hasCoords;

    public int RegionX => _regionX;

    public int RegionZ => _regionZ;

    /// <summary>打开区域文件；不存在时建一个只有空头的文件。文件名认不出坐标时不再当 0,0：外置区块会报错。</summary>
    public static RegionFile Open(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("区域文件路径不能为空", nameof(path));
        RegionFile f = new RegionFile();
        f._path = System.IO.Path.GetFullPath(path);
        f._hasCoords = TryParseRegionName(System.IO.Path.GetFileName(f._path), out f._regionX, out f._regionZ);
        f.Load();
        return f;
    }

    /// <summary>
    /// 按显式区域坐标打开（文件名不是 r.X.Z.mca 时用，例如快照里的 &lt;sha&gt;.mca）。
    /// <paramref name="externalResolver"/>(chunkX, chunkZ) 返回该区块 .mcc 的实际路径（null = 没有）；
    /// 不给就在同目录找 c.X.Z.mcc。
    /// </summary>
    public static RegionFile Open(string path, int regionX, int regionZ, Func<int, int, string?>? externalResolver = null)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("区域文件路径不能为空", nameof(path));
        RegionFile f = new RegionFile();
        f._path = System.IO.Path.GetFullPath(path);
        f._regionX = regionX;
        f._regionZ = regionZ;
        f._hasCoords = true;
        f._externalResolver = externalResolver;
        f.Load();
        return f;
    }

    /// <summary>
    /// 从快照打开一个 region：rel 是清单里的相对路径（如 region/r.1.-2.mca），对象文件名是 &lt;sha&gt;.mca，
    /// 坐标从 rel 解出；外置区块按同目录的 c.X.Z.mcc 清单项找对象。只读用，不要 Save。
    /// </summary>
    public static RegionFile OpenSnapshot(SnapshotStore store, SnapshotManifest manifest, string rel)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));
        if (manifest == null) throw new ArgumentNullException(nameof(manifest));
        string norm = (rel ?? "").Replace('\\', '/');
        if (!manifest.Files.TryGetValue(norm, out SnapshotFile? sf) || sf == null || sf.Sha.Length == 0)
        {
            throw new FileNotFoundException("快照里没有 " + norm, norm); // i18n:ignore(日志)
        }
        string obj = store.ResolveObjectPath(sf.Sha);
        if (!File.Exists(obj)) throw new FileNotFoundException(I18nCore.Tr("快照内容块丢失：{path}").Replace("{path}", norm), obj);
        int slash = norm.LastIndexOf('/');
        string dir = slash < 0 ? "" : norm.Substring(0, slash + 1);
        string name = slash < 0 ? norm : norm.Substring(slash + 1);
        if (!TryParseRegionName(name, out int rx, out int rz))
        {
            throw new InvalidDataException(I18nCore.Tr("区域文件名不是 r.X.Z.mca，认不出坐标：{path}").Replace("{path}", norm));
        }
        Dictionary<string, SnapshotFile> files = manifest.Files;
        return Open(obj, rx, rz, (cx, cz) =>
        {
            string key = dir + ExternalName(cx, cz);
            if (!files.TryGetValue(key, out SnapshotFile? m) || m == null || m.Sha.Length == 0) return null;
            string p = store.ResolveObjectPath(m.Sha);
            return File.Exists(p) ? p : null;
        });
    }

    /// <summary>从 r.&lt;x&gt;.&lt;z&gt;.mca（扩展名不限）解出区域坐标；认不出返回 false（不会当 0,0）。</summary>
    public static bool TryParseRegionName(string fileName, out int regionX, out int regionZ)
    {
        regionX = 0;
        regionZ = 0;
        if (string.IsNullOrEmpty(fileName)) return false;
        string name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        string[] parts = name.Split('.');
        if (parts.Length == 3
            && parts[0] == "r"
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z))
        {
            regionX = x;
            regionZ = z;
            return true;
        }
        return false;
    }

    /// <summary>外置区块文件名 c.&lt;chunkX&gt;.&lt;chunkZ&gt;.mcc。</summary>
    public static string ExternalName(int chunkX, int chunkZ)
        => "c." + chunkX.ToString(CultureInfo.InvariantCulture) + "." + chunkZ.ToString(CultureInfo.InvariantCulture) + ".mcc";

    /// <summary>
    /// 用 FileShare.None 试开一下：游戏（java/javaw）开着立刻抛 <see cref="RegionFileBusyException"/>（ByGame=true）；
    /// 其它进程（杀软、同步盘）的短暂占用按递增间隔重试约 2 秒，仍不放才抛（ByGame=false）。
    /// 文件不存在不算占用。Windows 上可靠；类 Unix 只有建议锁，只能查出同样加锁的进程。
    /// </summary>
    public static void ThrowIfInUse(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (!File.Exists(path)) return;
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
                return;
            }
            catch (FileNotFoundException)
            {
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (IOException ex)
            {
                if (FileHolders.HeldByGame(path)) throw new RegionFileBusyException(path, true, ex);
                if (attempt >= RetryAttempts - 1) throw new RegionFileBusyException(path, false, ex);
            }
            catch (UnauthorizedAccessException)
            {
                // 只读文件 / 正在删除：多半不是短暂的，重试完原样抛出
                if (attempt >= RetryAttempts - 1) throw;
            }
            Thread.Sleep(RetryDelayMs(attempt));
        }
    }

    /// <summary>与 Utils.WriteJson 的替换重试同口径：12 次，间隔 30ms 递增到 200ms 封顶（累计约 2 秒）。</summary>
    internal const int RetryAttempts = 12;

    internal static int RetryDelayMs(int attempt) => Math.Min(200, 30 * (attempt + 1));

    /// <summary>该位置是否有区块（不校验数据是否可解压）。</summary>
    public bool HasChunk(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        return _pending[i] != null || _offsets[i] != 0;
    }

    /// <summary>压缩类型原样返回（含 0x80 外置位）；没有区块返回 0。</summary>
    public byte CompressionType(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        PendingChunk? p = _pending[i];
        if (p != null) return p.Compression;
        if (_offsets[i] == 0) return 0;
        EnsureStream();
        byte[] one = new byte[1];
        ReadAt(_stream!, (long)_offsets[i] * SectorSize + 4, one);
        return one[0];
    }

    /// <summary>读区块并解压；没有区块返回 null。数据坏了抛 InvalidDataException（只影响这一个区块）。</summary>
    public byte[]? ReadChunkRaw(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        PendingChunk? p = _pending[i];
        if (p != null) return (byte[])p.Nbt.Clone();
        if (_offsets[i] == 0) return null;

        EnsureStream();
        long fileLength = _stream!.Length;
        long pos = (long)_offsets[i] * SectorSize;
        // 按实际文件长度判越界：崩溃后文件尾未对齐时，最后一个区块的数据往往是完整的。
        if (pos + 5 > fileLength) throw new InvalidDataException("区块 " + localX + "," + localZ + " 的位置项越过文件末尾"); // i18n:ignore(日志)
        byte[] head = new byte[5];
        ReadAt(_stream, pos, head);
        int length = BinaryPrimitives.ReadInt32BigEndian(head);
        byte type = head[4];
        if (length < 1) throw new InvalidDataException("区块长度非法: " + length);
        if (length > _sectorCounts[i] * SectorSize - 4) throw new InvalidDataException("区块长度超出扇区数");

        int compression = type & 0x7F;
        if ((type & 0x80) != 0)
        {
            return Decompress(compression, ReadExternal(_regionX * 32 + localX, _regionZ * 32 + localZ));
        }
        if (pos + 4 + length > fileLength) throw new InvalidDataException("区块 " + localX + "," + localZ + " 的数据被截断"); // i18n:ignore(日志)
        byte[] payload = new byte[length - 1];
        ReadAt(_stream, pos + 5, payload);
        return Decompress(compression, payload);
    }

    /// <summary>
    /// 写一个区块；nbt 是未压缩的大端 NBT。compressionType 带 0x80 表示强制外置；
    /// 不带时压缩后超过 255 扇区也会自动外置（Save 时决定）。
    /// </summary>
    public void SetChunk(int localX, int localZ, byte[] nbt, byte compressionType = 2)
    {
        ThrowIfDisposed();
        if (nbt == null) throw new ArgumentNullException(nameof(nbt));
        int i = Index(localX, localZ);
        int compression = compressionType & 0x7F;
        if (compression != 1 && compression != 2 && compression != 3 && compression != 4)
        {
            throw new NotSupportedException("压缩类型 " + compression);
        }
        _pending[i] = new PendingChunk
        {
            Nbt = (byte[])nbt.Clone(),
            Compression = compressionType,
            Timestamp = NowSeconds(),
        };
    }

    /// <summary>
    /// 整个文件重新排扇区并原子替换；targetPath 为空表示写回当前路径。
    /// 目标被占用时抛 <see cref="RegionFileBusyException"/>；任何失败都会清掉 .tmp，待写区块保留、可以重试。
    /// </summary>
    public void Save(string? targetPath = null)
    {
        ThrowIfDisposed();
        string target = System.IO.Path.GetFullPath(string.IsNullOrEmpty(targetPath) ? _path : targetPath!);
        bool inPlace = string.Equals(target, _path, PathComparison);
        int targetX, targetZ;
        bool targetCoords;
        if (inPlace)
        {
            targetX = _regionX;
            targetZ = _regionZ;
            targetCoords = _hasCoords;
        }
        else
        {
            targetCoords = TryParseRegionName(System.IO.Path.GetFileName(target), out targetX, out targetZ);
        }
        string targetDir = System.IO.Path.GetDirectoryName(target) ?? "";

        EnsureStream();
        List<SaveEntry> entries = new List<SaveEntry>();
        // 新写的 .mcc（目标路径 → 内容）与主文件替换后要删的旧 .mcc
        List<KeyValuePair<string, byte[]>> newExternal = new List<KeyValuePair<string, byte[]>>();
        List<string> staleExternal = new List<string>();
        for (int i = 0; i < ChunkCount; i++)
        {
            int chunkX = targetX * 32 + (i & 31);
            int chunkZ = targetZ * 32 + (i >> 5);
            PendingChunk? p = _pending[i];
            if (p != null)
            {
                byte baseType = (byte)(p.Compression & 0x7F);
                byte[] payload = Compress(baseType, p.Nbt);
                bool external = (p.Compression & 0x80) != 0 || InlineSectors(payload.Length) > MaxInlineSectors;
                if (external)
                {
                    if (!targetCoords) throw new InvalidOperationException(NoCoordsMessage(target));
                    newExternal.Add(new KeyValuePair<string, byte[]>(System.IO.Path.Combine(targetDir, ExternalName(chunkX, chunkZ)), payload));
                }
                else if (targetCoords)
                {
                    staleExternal.Add(System.IO.Path.Combine(targetDir, ExternalName(chunkX, chunkZ)));
                }
                entries.Add(new SaveEntry
                {
                    Index = i,
                    Payload = payload,
                    Type = (byte)(baseType | (external ? 0x80 : 0)),
                    Timestamp = p.Timestamp,
                    External = external,
                    SectorCount = external ? 1 : InlineSectors(payload.Length),
                });
            }
            else if (_offsets[i] != 0)
            {
                // 未改动：原样拷扇区，坏了也不管（只有要改的区块才需要读得出来）。
                entries.Add(new SaveEntry
                {
                    Index = i,
                    Raw = true,
                    SourceOffset = (long)_offsets[i] * SectorSize,
                    SectorCount = _sectorCounts[i],
                    Timestamp = _timestamps[i],
                });
                if (!inPlace && TryReadType(i, out byte t) && (t & 0x80) != 0 && targetCoords)
                {
                    // 另存到别处：外置区块要跟着搬（源文件找不到就保持原样的「坏」状态）。
                    string? src = ExternalSource(_regionX * 32 + (i & 31), _regionZ * 32 + (i >> 5));
                    if (src != null && File.Exists(src))
                    {
                        newExternal.Add(new KeyValuePair<string, byte[]>(
                            System.IO.Path.Combine(targetDir, ExternalName(chunkX, chunkZ)), ReadFileCapped(src)));
                    }
                }
            }
        }

        int sector = HeaderSectors;
        foreach (SaveEntry e in entries)
        {
            e.OffsetSectors = sector;
            sector += e.SectorCount;
            if (sector > 0xFFFFFF) throw new InvalidDataException("区域文件超过 3 字节扇区偏移上限");
        }

        byte[] header = new byte[SectorSize * HeaderSectors];
        foreach (SaveEntry e in entries)
        {
            int loc = (e.OffsetSectors << 8) | e.SectorCount;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(e.Index * 4, 4), loc);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(SectorSize + e.Index * 4, 4), e.Timestamp);
        }

        if (targetDir.Length > 0) Directory.CreateDirectory(targetDir);
        List<string> temps = new List<string>();
        try
        {
            string tmp = WriteTempWithRetry(target, temps, fs => WriteMain(fs, header, entries));
            List<KeyValuePair<string, string>> placed = new List<KeyValuePair<string, string>>(); // 目标 → tmp
            foreach (KeyValuePair<string, byte[]> ext in newExternal)
            {
                byte[] data = ext.Value;
                placed.Add(new KeyValuePair<string, string>(ext.Key,
                    WriteTempWithRetry(ext.Key, temps, fs => fs.Write(data, 0, data.Length))));
            }

            CloseStream();
            ThrowIfInUse(target);
            foreach (KeyValuePair<string, byte[]> ext in newExternal) ThrowIfInUse(ext.Key);
            foreach (string stale in staleExternal) ThrowIfInUse(stale);

            // 新位置项指向的 .mcc 必须先就位，再换主文件。
            foreach (KeyValuePair<string, string> ext in placed)
            {
                MoveOverwrite(ext.Value, ext.Key);
                temps.Remove(ext.Value);
            }
            MoveOverwrite(tmp, target);
            temps.Remove(tmp);
        }
        catch
        {
            foreach (string t in temps) TryDelete(t);
            throw;
        }

        // 主文件已换好：不再外置的区块删掉旧 .mcc。删不掉也无害（位置项已不指向它）。
        foreach (string stale in staleExternal)
        {
            try { if (File.Exists(stale)) File.Delete(stale); } catch (Exception) { }
        }

        _path = target;
        _regionX = targetX;
        _regionZ = targetZ;
        _hasCoords = targetCoords;
        _externalResolver = null;
        Load();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseStream();
    }

    // ————— 内部 —————

    private static StringComparison PathComparison
        => System.IO.Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static int InlineSectors(int payloadLength)
        // 载荷 = 4 字节长度 + 1 字节压缩类型 + data，所以是 L+5 而不是 L+4。
        => (int)(((long)payloadLength + 5 + SectorSize - 1) / SectorSize);

    private static string NoCoordsMessage(string path)
        => I18nCore.Tr("区域文件名不是 r.X.Z.mca，认不出坐标：{path}").Replace("{path}", path);

    private void WriteMain(FileStream fs, byte[] header, List<SaveEntry> entries)
    {
        byte[] zeros = new byte[SectorSize];
        byte[] copy = new byte[1 << 16];
        long sourceLength = _stream!.Length;
        fs.Write(header, 0, header.Length);
        foreach (SaveEntry e in entries)
        {
            long pos = (long)e.OffsetSectors * SectorSize;
            if (fs.Position > pos) throw new InvalidOperationException("区域文件扇区分配错误");
            Pad(fs, pos - fs.Position, zeros);
            long size = (long)e.SectorCount * SectorSize;
            if (e.Raw)
            {
                long available = Math.Max(0, Math.Min(size, sourceLength - e.SourceOffset));
                _stream.Position = e.SourceOffset;
                long left = available;
                while (left > 0)
                {
                    int n = _stream.Read(copy, 0, (int)Math.Min(copy.Length, left));
                    if (n <= 0) break;
                    fs.Write(copy, 0, n);
                    left -= n;
                }
                Pad(fs, size - (available - left), zeros);
                continue;
            }
            byte[] head = new byte[5];
            BinaryPrimitives.WriteInt32BigEndian(head, e.External ? 1 : e.Payload.Length + 1);
            head[4] = e.Type;
            fs.Write(head, 0, head.Length);
            if (!e.External) fs.Write(e.Payload, 0, e.Payload.Length);
            Pad(fs, size - 5 - (e.External ? 0 : e.Payload.Length), zeros);
        }
    }

    /// <summary>
    /// 写临时文件并落盘。杀软可能在 tmp 刚建好时短暂独占，与 Utils.WriteJson 同口径：换个 tmp 名重来，
    /// 6 轮、间隔 100ms 起递增；数据错误（InvalidDataException）不重试。返回实际的 tmp 路径。
    /// </summary>
    private static string WriteTempWithRetry(string basePath, List<string> temps, Action<FileStream> write)
    {
        for (int round = 0; ; round++)
        {
            string tmp = basePath + ".tmp" + (round == 0 ? "" : round.ToString(CultureInfo.InvariantCulture));
            temps.Add(tmp);
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    write(fs);
                    fs.Flush(true);
                }
                return tmp;
            }
            catch (Exception ex) when (round < 5
                && ((ex is IOException && ex is not InvalidDataException) || ex is UnauthorizedAccessException))
            {
                TryDelete(tmp);
                temps.Remove(tmp);
                Thread.Sleep(100 + 60 * round);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    /// <summary>
    /// 原子替换（同卷 rename）：失败时目标保持旧内容、源文件还在。短暂占用按 <see cref="RetryDelayMs"/> 重试，
    /// 占用者是游戏就立刻中止。
    /// </summary>
    private static void MoveOverwrite(string source, string destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException && ex is not FileNotFoundException && ex is not DirectoryNotFoundException)
                || ex is UnauthorizedAccessException)
            {
                if (FileHolders.HeldByGame(destination)) throw new RegionFileBusyException(destination, true, ex);
                if (attempt >= RetryAttempts - 1)
                {
                    throw new IOException(I18nCore.Tr("替换文件失败（{reason}），目标未被改动（仍是旧内容）：{dst}；临时文件{state}：{src}")
                        .Replace("{reason}", ex.Message)
                        .Replace("{dst}", destination)
                        .Replace("{state}", File.Exists(source) ? I18nCore.Tr("仍在") : I18nCore.Tr("已不在"))
                        .Replace("{src}", source), ex);
                }
                Thread.Sleep(RetryDelayMs(attempt));
            }
        }
    }

    private static int Index(int localX, int localZ)
    {
        if (localX < 0 || localX > 31) throw new ArgumentOutOfRangeException(nameof(localX));
        if (localZ < 0 || localZ > 31) throw new ArgumentOutOfRangeException(nameof(localZ));
        return localX + localZ * 32;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RegionFile));
    }

    private void EnsureStream()
    {
        ThrowIfDisposed();
        _stream ??= new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    private void CloseStream()
    {
        _stream?.Dispose();
        _stream = null;
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            string? dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(_path, new byte[SectorSize * HeaderSectors]);
        }

        CloseStream();
        _stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        byte[] header = new byte[SectorSize * HeaderSectors];
        int total = 0;
        while (total < header.Length)
        {
            int n = _stream.Read(header, total, header.Length - total);
            if (n <= 0) break;
            total += n;
        }

        Array.Clear(_offsets, 0, ChunkCount);
        Array.Clear(_sectorCounts, 0, ChunkCount);
        Array.Clear(_timestamps, 0, ChunkCount);
        Array.Clear(_pending, 0, ChunkCount);
        for (int i = 0; i < ChunkCount; i++)
        {
            int loc = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(i * 4, 4));
            int offset = (loc >> 8) & 0xFFFFFF;
            int sectors = loc & 0xFF;
            if (sectors == 0 || offset < HeaderSectors) continue;
            _offsets[i] = offset;
            _sectorCounts[i] = (byte)sectors;
            _timestamps[i] = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(SectorSize + i * 4, 4));
        }
    }

    /// <summary>读磁盘上某区块的类型字节；读不到（越界）返回 false。</summary>
    private bool TryReadType(int i, out byte type)
    {
        type = 0;
        long pos = (long)_offsets[i] * SectorSize + 4;
        if (_offsets[i] == 0 || pos + 1 > _stream!.Length) return false;
        byte[] one = new byte[1];
        ReadAt(_stream, pos, one);
        type = one[0];
        return true;
    }

    /// <summary>外置区块的来源路径；坐标未知且没有解析器时返回 null。</summary>
    private string? ExternalSource(int chunkX, int chunkZ)
    {
        if (_externalResolver != null) return _externalResolver(chunkX, chunkZ);
        if (!_hasCoords) return null;
        string? dir = System.IO.Path.GetDirectoryName(_path);
        string name = ExternalName(chunkX, chunkZ);
        return string.IsNullOrEmpty(dir) ? name : System.IO.Path.Combine(dir, name);
    }

    private byte[] ReadExternal(int chunkX, int chunkZ)
    {
        if (_externalResolver == null && !_hasCoords) throw new InvalidDataException(NoCoordsMessage(_path));
        string? ext = ExternalSource(chunkX, chunkZ);
        if (ext == null || !File.Exists(ext))
        {
            throw new InvalidDataException(I18nCore.Tr("外置区块文件不存在：{path}").Replace("{path}", ext ?? ExternalName(chunkX, chunkZ)));
        }
        return ReadFileCapped(ext);
    }

    private static byte[] ReadFileCapped(string path)
    {
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length > MaxChunkBytes) throw new InvalidDataException("外置区块文件超过上限: " + path); // i18n:ignore(日志)
            byte[] data = new byte[fs.Length];
            ReadAt(fs, 0, data);
            return data;
        }
    }

    private static byte[] Compress(byte rawType, byte[] nbt)
    {
        switch (rawType & 0x7F)
        {
            case 1:
            {
                using MemoryStream ms = new MemoryStream();
                using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, true))
                {
                    gz.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            case 2:
            {
                using MemoryStream ms = new MemoryStream();
                using (ZLibStream zl = new ZLibStream(ms, CompressionLevel.Optimal, true))
                {
                    zl.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            case 3:
                return (byte[])nbt.Clone();
            case 4:
                return Lz4Block.Compress(nbt);
            default:
                throw new NotSupportedException("压缩类型 " + (rawType & 0x7F));
        }
    }

    /// <summary>解压；输出总量不超过 <see cref="MaxChunkBytes"/>，超了当坏区块（InvalidDataException）。</summary>
    private static byte[] Decompress(int compression, byte[] payload)
    {
        switch (compression)
        {
            case 1:
            {
                using MemoryStream input = new MemoryStream(payload, false);
                using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
                return NbtIo.ReadAllCapped(gz, MaxChunkBytes);
            }
            case 2:
                // 严格解码：截断的流当坏区块、允许尾部填充（与 Windows 同一实现，见 ZlibChunk）
                return ZlibChunk.Decompress(payload, 0, payload.Length, MaxChunkBytes);
            case 3:
                return payload;
            case 4:
                return Lz4Block.Decompress(payload);
            case 127:
                // 24w04a 起允许服务端用自定义压缩（载荷前带命名空间算法名）；原版不会写，模组服才会
                throw new NotSupportedException(I18nCore.Tr("区块使用自定义压缩算法（类型 127），时光机暂不支持；请改回 zlib/lz4 或用整档快照"));
            default:
                throw new InvalidDataException("未知压缩类型 " + compression);
        }
    }

    private static void ReadAt(Stream s, long position, byte[] buffer)
    {
        s.Position = position;
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) throw new InvalidDataException("区域文件越界");
            total += n;
        }
    }

    private static void Pad(Stream s, long count, byte[] zeros)
    {
        while (count > 0)
        {
            int n = (int)Math.Min(count, zeros.Length);
            s.Write(zeros, 0, n);
            count -= n;
        }
    }

    private static int NowSeconds()
        => (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
