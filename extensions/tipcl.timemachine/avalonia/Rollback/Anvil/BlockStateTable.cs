// 方块状态规范化与全局 intern 表（§5.3）。
// 规范化字符串形如 minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]，
// 属性按键名序数排序。diff / 聚类 / 时间线都只比较 int。
//
// 持久化（states.idx）：每行一个规范串，id = 「第几个不重复的非空行」。时间线里存的就是这个 id，所以：
//   · 按文件路径进程内只有一个实例（Load 走静态缓存），两个实例同时从 N 分配会把同一个编号给两种方块；
//   · 追加写入失败直接抛错（内存里也不登记），调用方据此中止落盘时间线；
//   · 断电半行：最后一行没有换行符 = 写到一半的行，读取时忽略它（它的 Intern 从未返回，没人用过这个编号），
//     写入端追加前先把它截掉——两端规则一致，已经存在的编号永远不变；
//   · 追加时独占写（FileShare.Read）并先把别的进程新追加的行读进来，再决定要不要写；
//   · 每次追加 Flush 到系统；落盘时间线前 <see cref="SyncPath"/> 再 fsync 一次（时间线引用的编号一定已经在盘上）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TipCL.Core.Launcher.Rollback.Anvil;

public sealed class BlockStateTable
{
    private readonly List<string> _states = new List<string>();
    private readonly Dictionary<string, int> _ids = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly string? _persistPath;
    private readonly object _lock = new object();

    /// <summary>已解析到的文件字节数（总是停在某个换行符之后）。</summary>
    private long _knownLength;

    /// <summary>已写进系统缓存、还没 fsync。</summary>
    private bool _dirty;

    public BlockStateTable()
    {
    }

    private BlockStateTable(string path)
    {
        _persistPath = path;
    }

    /// <summary>持久化文件（内存表为 null）。</summary>
    public string? PersistPath => _persistPath;

    public int Count { get { lock (_lock) return _states.Count; } }

    /// <summary>空气的 id：任何「没有方块」都归到它。</summary>
    public int Air => Intern("minecraft:air");

    /// <summary>
    /// 规范化名字 → id；已有就返回旧 id。带持久化的表在新状态落不了盘时抛 <see cref="IOException"/>（内存里不登记），
    /// 不能拿一个下次启动会变的编号去写时间线。
    /// </summary>
    public int Intern(string canonical)
    {
        if (string.IsNullOrEmpty(canonical)) canonical = "minecraft:air";
        lock (_lock)
        {
            if (_ids.TryGetValue(canonical, out int id)) return id;
            if (_persistPath == null)
            {
                return AddLocked(canonical);
            }
            return AppendLocked(canonical);
        }
    }

    private int AddLocked(string canonical)
    {
        int id = _states.Count;
        _states.Add(canonical);
        _ids[canonical] = id;
        return id;
    }

    /// <summary>只查不改；没有返回 -1。</summary>
    public int TryGet(string canonical)
    {
        lock (_lock) return _ids.TryGetValue(canonical ?? "", out int id) ? id : -1;
    }

    public string Get(int id)
    {
        lock (_lock)
        {
            if (id >= 0 && id < _states.Count) return _states[id];
        }
        // 可能是别的进程刚追加的编号：补读一次尾巴再查
        if (_persistPath != null && id >= 0)
        {
            Refresh();
            lock (_lock)
            {
                if (id < _states.Count) return _states[id];
            }
        }
        return "minecraft:air";
    }

    /// <summary>去掉属性后的方块名，例如 minecraft:oak_stairs。</summary>
    public string NameOf(int id)
    {
        string s = Get(id);
        int i = s.IndexOf('[');
        return i < 0 ? s : s.Substring(0, i);
    }

    /// <summary>该状态的属性串（不含方括号与名字），没有属性返回空串。</summary>
    public string PropertiesOf(int id)
    {
        string s = Get(id);
        int i = s.IndexOf('[');
        return i < 0 ? "" : s.Substring(i + 1).TrimEnd(']');
    }

    // ————— 持久化 —————

    private static readonly object _cacheLock = new object();
    private static readonly Dictionary<string, BlockStateTable> _cache = new Dictionary<string, BlockStateTable>(PathComparer);
    private static readonly Dictionary<string, List<string>> _seeds = new Dictionary<string, List<string>>(PathComparer);

    private static StringComparer PathComparer => Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string CacheKey(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }

    /// <summary>
    /// 登记「这个 states.idx 还不存在时从哪些旧文件接着编号」（仓库迁移：世界名目录 → world-id 目录、旧游戏目录 → 真实目录）。
    /// 只记在内存里、不碰磁盘；第一次 Load 时按顺序取第一个存在的，首次追加或 <see cref="Sync"/>（落盘时间线前）时
    /// 把整张表写进新文件 —— 主仓库里有明细就一定有与之对应的 states.idx，不再依赖「这次从哪个入口打开」选到的旧文件。
    /// </summary>
    public static void RegisterSeeds(string path, IEnumerable<string> seedPaths)
    {
        List<string> list = new List<string>(seedPaths ?? Array.Empty<string>());
        if (list.Count == 0) return;
        lock (_cacheLock)
        {
            _seeds[CacheKey(path)] = list;
        }
    }

    /// <summary>
    /// 带持久化文件的表。同一路径进程内只有一个实例（缓存），返回前会补读别的进程新追加的行。
    /// 文件不存在时不创建（只读查看不写盘），第一次分配新编号时才建。
    /// </summary>
    public static BlockStateTable Load(string path)
    {
        string key = CacheKey(path);
        BlockStateTable? t;
        bool created = false;
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(key, out t))
            {
                t = new BlockStateTable(key);
                _cache[key] = t;
                created = true;
                _seeds.TryGetValue(key, out List<string>? seeds);
                t.InitialLoad(seeds);
            }
        }
        if (!created) t.Refresh();
        return t;
    }

    /// <summary>
    /// 不走缓存、单独打开一张持久化表（相当于「另一个进程」看到的那张表）。只给测试 / 诊断用；
    /// 正常代码一律用 <see cref="Load"/>，同一进程里两张表各自分配编号正是 states.idx 错位的根源。
    /// </summary>
    public static BlockStateTable OpenUncached(string path)
    {
        BlockStateTable t = new BlockStateTable(CacheKey(path));
        List<string>? seeds;
        lock (_cacheLock)
        {
            _seeds.TryGetValue(CacheKey(path), out seeds);
        }
        t.InitialLoad(seeds);
        return t;
    }

    /// <summary>把某个持久化表已追加的行 fsync 到磁盘（表没加载过 / 没有未落盘的行就什么也不做）。失败抛错。</summary>
    public static void SyncPath(string path)
    {
        BlockStateTable? t;
        lock (_cacheLock)
        {
            _cache.TryGetValue(CacheKey(path), out t);
        }
        t?.Sync();
    }

    /// <summary>
    /// 把内存里的编号稳稳落到 states.idx 上并 fsync：已追加没 fsync 的行、以及文件缺失 / 比内存短的部分
    /// （从旧目录 states.idx 接着编号还没写出、文件被删或截断）都补写进去（RC-02：以前没有新追加时直接返回，
    /// 一局没出现新方块时明细按内存编号写进主仓库却没有 states.idx，换个入口打开编号整体错位）。
    /// 文件与内存分叉时抛 <see cref="InvalidDataException"/>，写不进去抛 IOException —— 调用方据此不落盘时间线。
    /// </summary>
    public void Sync()
    {
        if (_persistPath == null) return;
        lock (_lock)
        {
            if (!_dirty)
            {
                if (_states.Count == 0) return;
                FileInfo fi = new FileInfo(_persistPath);
                // 文件在、而且至少有内存认得的那么长：内存里每个编号都已在盘上（Refresh 只读完整行）
                if (_knownLength > 0 && fi.Exists && fi.Length >= _knownLength) return;
            }
            Exception? last = null;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using (FileStream fs = OpenForWrite())
                    {
                        if (fs.Length != _knownLength || _knownLength == 0 && _states.Count > 0)
                        {
                            ReconcileLocked(ReadFrom(fs, 0), fs);
                        }
                        fs.Flush(true);
                    }
                    _dirty = false;
                    return;
                }
                catch (InvalidDataException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    last = ex;
                    if (ex is UnauthorizedAccessException && attempt >= 2) break;
                    Thread.Sleep(25 + 25 * Math.Min(attempt, 6));
                }
            }
            throw new IOException("方块状态表落盘失败: " + _persistPath + ": " + last?.Message, last); // i18n:ignore(日志)
        }
    }

    private void InitialLoad(List<string>? seeds)
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_persistPath))
                {
                    byte[] data = ReadAll(_persistPath!);
                    _knownLength = Parse(data, 0, _states, _ids);
                    return;
                }
                if (seeds == null) return;
                foreach (string seed in seeds)
                {
                    if (!File.Exists(seed)) continue;
                    // 旧文件只用来接着编号；新文件等第一次追加时整张写出去（_knownLength=0）
                    Parse(ReadAll(seed), 0, _states, _ids);
                    return;
                }
            }
            catch (Exception)
            {
                // 读不出来就当空表；追加时会重新对账，对不上会抛错而不是静默错位
            }
        }
    }

    /// <summary>只读补读：文件长了就把新增的完整行读进来（不写盘、不截断）。</summary>
    private void Refresh()
    {
        try
        {
            if (_persistPath == null) return;
            FileInfo fi = new FileInfo(_persistPath);
            if (!fi.Exists) return;
            lock (_lock)
            {
                if (fi.Length <= _knownLength) return;
                byte[] data = ReadAll(_persistPath);
                ReconcileLocked(data, write: null);
            }
        }
        catch (Exception)
        {
        }
    }

    private static byte[] ReadAll(string path)
    {
        using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadFrom(fs, 0);
    }

    private static byte[] ReadFrom(FileStream fs, long offset)
    {
        long len = fs.Length - offset;
        if (len <= 0) return Array.Empty<byte>();
        byte[] buf = new byte[len];
        fs.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n <= 0) break;
            read += n;
        }
        if (read < buf.Length) Array.Resize(ref buf, read);
        return buf;
    }

    /// <summary>
    /// 解析完整行（以 \n 结尾）到 list/ids，返回最后一个换行符之后的偏移；末尾没有换行的半行忽略。
    /// 规则与旧版一致：空行、重复行不占编号；行尾 \r 去掉；文件头 UTF-8 BOM 去掉。
    /// </summary>
    private static long Parse(byte[] data, long baseOffset, List<string> list, Dictionary<string, int> ids)
    {
        int start = 0;
        if (baseOffset == 0 && data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) start = 3;
        int lineStart = start;
        long consumed = baseOffset;
        for (int i = start; i < data.Length; i++)
        {
            if (data[i] != (byte)'\n') continue;
            int end = i;
            if (end > lineStart && data[end - 1] == (byte)'\r') end--;
            if (end > lineStart)
            {
                string line = Encoding.UTF8.GetString(data, lineStart, end - lineStart);
                if (!ids.ContainsKey(line))
                {
                    ids[line] = list.Count;
                    list.Add(line);
                }
            }
            lineStart = i + 1;
            consumed = baseOffset + i + 1;
        }
        return consumed;
    }

    /// <summary>
    /// 把磁盘内容（data = 整个文件）与内存对账：
    ///   内存是文件的前缀 → 把文件多出来的行读进来（别的进程追加的）；
    ///   文件是内存的前缀 → write 不为空时把缺的行补写进去（文件被删 / 从旧文件接着编号还没写出）；
    ///   互不为前缀 → 编号已经分叉，抛错（不能再分配任何编号）。
    /// 末尾半行：write 不为空时截掉。
    /// </summary>
    private void ReconcileLocked(byte[] data, FileStream? write)
    {
        List<string> file = new List<string>();
        Dictionary<string, int> fileIds = new Dictionary<string, int>(StringComparer.Ordinal);
        long complete = Parse(data, 0, file, fileIds);
        int common = Math.Min(file.Count, _states.Count);
        for (int i = 0; i < common; i++)
        {
            if (!string.Equals(file[i], _states[i], StringComparison.Ordinal))
            {
                throw new InvalidDataException("states.idx 与内存里的方块编号不一致（第 " + i + " 项），拒绝继续分配编号: " + _persistPath); // i18n:ignore(日志)
            }
        }
        if (write != null && complete < data.Length)
        {
            write.SetLength(complete); // 断电留下的半行：它的 Intern 从未返回，截掉不影响任何已用编号
        }
        for (int i = _states.Count; i < file.Count; i++)
        {
            _ids[file[i]] = _states.Count;
            _states.Add(file[i]);
        }
        if (write != null && file.Count < _states.Count)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = file.Count; i < _states.Count; i++) sb.Append(_states[i]).Append('\n');
            byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
            write.Seek(complete, SeekOrigin.Begin);
            write.Write(bytes, 0, bytes.Length);
            write.Flush();
            complete += bytes.Length;
            _dirty = true;
        }
        _knownLength = write != null ? complete : Math.Max(_knownLength, complete);
    }

    private FileStream OpenForWrite()
    {
        string? dir = Path.GetDirectoryName(_persistPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Windows：FileShare.Read = 别的进程能读不能写 —— 追加期间这就是跨进程的写互斥。
        // Unix：.NET 只有 FileShare.None 才加排他 flock（其余是共享锁，挡不住另一个写者），所以用 None。
        FileShare share = Path.DirectorySeparatorChar == '\\' ? FileShare.Read : FileShare.None;
        return new FileStream(_persistPath!, FileMode.OpenOrCreate, FileAccess.ReadWrite, share);
    }

    private int AppendLocked(string canonical)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using FileStream fs = OpenForWrite();
                if (fs.Length != _knownLength || _knownLength == 0 && _states.Count > 0)
                {
                    // 别的进程追加过 / 文件被删或截断 / 半行 / 从旧文件接着编号还没写出：整份对一次账
                    ReconcileLocked(ReadFrom(fs, 0), fs);
                    if (_ids.TryGetValue(canonical, out int existing)) return existing;
                }
                byte[] line = Encoding.UTF8.GetBytes(canonical + "\n");
                fs.Seek(_knownLength, SeekOrigin.Begin);
                fs.Write(line, 0, line.Length);
                fs.Flush();
                _knownLength += line.Length;
                _dirty = true;
                return AddLocked(canonical);
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 共享冲突（另一个进程正在追加 / 杀软短暂占用）：稍等重试；权限问题重试几次就放弃
                last = ex;
                if (ex is UnauthorizedAccessException && attempt >= 2) break;
                Thread.Sleep(25 + 25 * Math.Min(attempt, 6));
            }
        }
        throw new IOException("方块状态表写入失败，本次不落盘时间线: " + _persistPath + ": " + last?.Message, last); // i18n:ignore(日志)
    }

    /// <summary>
    /// 进程内共享表（兜底用）：只有没传 table 的旧调用点会用到，多世界时它是「最后一次 TableFor 的那个世界」。
    /// 新代码一律显式传 <see cref="Load"/> / RollbackService.TableFor 拿到的表。
    /// </summary>
    public static BlockStateTable Shared { get; private set; } = new BlockStateTable();

    public static void UseShared(BlockStateTable table) => Shared = table ?? new BlockStateTable();

    /// <summary>把「名字 + 排序后的属性」拼成规范串。属性值里不会出现 ']' / ','，Minecraft 保证。</summary>
    public static string Canonical(string name, IEnumerable<KeyValuePair<string, string>>? properties)
    {
        if (string.IsNullOrEmpty(name)) name = "minecraft:air";
        if (properties == null) return name;
        List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>(properties);
        if (list.Count == 0) return name;
        list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        StringBuilder sb = new StringBuilder(name);
        sb.Append('[');
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(list[i].Key).Append('=').Append(list[i].Value);
        }
        sb.Append(']');
        return sb.ToString();
    }
}
