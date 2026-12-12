// 世界级互斥（时光机）：同一个世界目录上的「启动前拍基线 / 退出后整理时间线 / 回滚写回 / 手动拍快照 / GC」必须串行。
// 否则：后台 EndSession 还在哈希 region 时回滚已在改写它；BeginSession 的 GC 删掉 EndSession 刚复制、清单还没落盘的对象；
// 两个 BlockStateTable 实例同时往 states.idx 追加导致方块编号错位。
//
// 约定：
//   · 同步代码里用；同一线程可重入（Apply 内部再拍快照 / 再分析不会自己死锁）。
//   · 句柄不绑线程：可以在 A 线程拿到、用 <see cref="Adopt"/> 转给 B 线程（游戏退出的那一刻同步占住世界，
//     后台整理线程接手），任意线程 Dispose 都能释放。
//   · 不要在 UI 线程上 Acquire（会卡界面）；UI 只用 IsBusy / BusyPurpose / Changed 展示状态。
//   · key = 世界目录的真实路径（大小写不敏感）。<see cref="RealPath"/> 会尽力解析 junction / 符号链接（版本隔离=mods 时
//     versions/&lt;id&gt;/saves 指向实例 saves），同一个物理世界走两条路径也是同一把锁。
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TipCL.Core.Launcher.Rollback;

public static class WorldLocks
{
    private sealed class Entry
    {
        public readonly object Gate = new object();
        public Thread? Owner;      // 当前持有线程（只在持有 Gate 时改）
        public volatile int Depth; // 重入深度（只在持有 Gate 时改）
        public int Waiters;        // 排队中的人数（只用于清理字典，_mapLock 保护）
        public volatile string Purpose = "";
        public FileStream? Marker;  // 世界目录 tipcl/tm.lock 的独占句柄（跨进程互斥；进程退出时系统自动释放）
    }

    private static readonly object _mapLock = new object();
    private static readonly Dictionary<string, Entry> _map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>某个世界的忙碌状态变化（参数是规范化后的世界目录）。在加锁 / 解锁的线程上触发，UI 自行切回界面线程。</summary>
    public static event Action<string>? Changed;

    public static string Key(string worldDir) => RealPath(worldDir ?? "").TrimEnd('\\', '/');

    /// <summary>按世界加锁（可重入）。timeout 为 null 时一直等；超时抛 <see cref="TimeoutException"/>，消息里带当前占用者的用途。</summary>
    public static IDisposable Acquire(string worldDir, string purpose, TimeSpan? timeout = null)
    {
        if (TryAcquire(worldDir, purpose, timeout ?? Timeout.InfiniteTimeSpan, out IDisposable? handle) && handle != null)
        {
            return handle;
        }
        string busy = BusyPurpose(worldDir);
        throw new TimeoutException(I18nCore.Tr("这个世界正在忙：{purpose}，请稍后再试").Replace("{purpose}", busy.Length > 0 ? busy : I18nCore.Tr("时光机处理中")));
    }

    public static bool TryAcquire(string worldDir, string purpose, TimeSpan timeout, out IDisposable? handle)
    {
        if (string.IsNullOrWhiteSpace(worldDir)) throw new ArgumentException(nameof(worldDir));
        handle = null;
        string key = Key(worldDir);
        bool infiniteWait = timeout == Timeout.InfiniteTimeSpan || timeout.TotalMilliseconds < 0;
        DateTime until = infiniteWait ? DateTime.MaxValue : DateTime.UtcNow + timeout;
        while (true)
        {
            TimeSpan left = infiniteWait ? Timeout.InfiniteTimeSpan : until - DateTime.UtcNow;
            if (!infiniteWait && left < TimeSpan.Zero) left = TimeSpan.Zero;
            if (!TryAcquireLocal(key, purpose, left, out Releaser? local, out Entry? entry, out bool first) || local == null)
            {
                return false;
            }
            if (!first)
            {
                handle = local;
                return true;
            }
            // 进程内拿到了；再看磁盘标记 —— 另一个启动器进程可能正占着这个世界
            try
            {
                if (ClaimMarker(key, entry!, purpose ?? ""))
                {
                    handle = local;
                    Raise(key);
                    return true;
                }
            }
            catch
            {
                local.Dispose(raise: false);
                throw;
            }
            local.Dispose(raise: false);
            if (!infiniteWait && DateTime.UtcNow >= until)
            {
                return false;
            }
            TimeSpan nap = TimeSpan.FromMilliseconds(300);
            if (!infiniteWait && until - DateTime.UtcNow < nap) nap = until - DateTime.UtcNow;
            if (nap > TimeSpan.Zero) Thread.Sleep(nap);
        }
    }

    private static bool TryAcquireLocal(string key, string purpose, TimeSpan timeout, out Releaser? handle, out Entry? entryOut, out bool first)
    {
        handle = null;
        first = false;
        Entry entry;
        lock (_mapLock)
        {
            if (!_map.TryGetValue(key, out entry!))
            {
                entry = new Entry();
                _map[key] = entry;
            }
            entry.Waiters++;
        }
        entryOut = entry;
        bool taken = false;
        try
        {
            Thread me = Thread.CurrentThread;
            bool infinite = timeout == Timeout.InfiniteTimeSpan || timeout.TotalMilliseconds < 0;
            DateTime deadline = infinite ? DateTime.MaxValue : DateTime.UtcNow + timeout;
            lock (entry.Gate)
            {
                while (entry.Depth > 0 && !ReferenceEquals(entry.Owner, me))
                {
                    if (infinite)
                    {
                        Monitor.Wait(entry.Gate);
                        continue;
                    }
                    TimeSpan left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero) break;
                    Monitor.Wait(entry.Gate, left);
                }
                if (entry.Depth == 0 || ReferenceEquals(entry.Owner, me))
                {
                    entry.Owner = me;
                    entry.Depth++;
                    first = entry.Depth == 1;
                    if (first)
                    {
                        entry.Purpose = purpose ?? "";
                    }
                    taken = true;
                }
            }
        }
        finally
        {
            lock (_mapLock)
            {
                entry.Waiters--;
            }
        }
        if (!taken)
        {
            return false;
        }
        handle = new Releaser(key, entry);
        return true;
    }

    /// <summary>
    /// 把别的线程拿到的锁转给当前线程（之后当前线程的嵌套 Acquire 可重入）。
    /// 对本类发出的句柄（含 <see cref="Combine"/> 的组合句柄）有效，其它对象忽略。
    /// </summary>
    public static void Adopt(IDisposable? handle)
    {
        if (handle is Releaser r)
        {
            r.Adopt();
        }
        else if (handle is Group g)
        {
            g.Adopt();
        }
    }

    /// <summary>
    /// 把刚拿到的锁变成「已预留、无主」（RC-08）：锁仍然占着，但没有任何线程算持有者 —— 包括拿锁的这个线程，
    /// 它之后再 Acquire 也要排队；只有 <see cref="Adopt"/> 能认领。用于「同步占住、交给后台线程接手」的交接期，
    /// 防止交接期间本线程上的插件钩子 / 线程池复用被当成重入放行。只对第一层持有生效（嵌套重入的句柄不动）。
    /// </summary>
    public static void Detach(IDisposable? handle)
    {
        if (handle is Releaser r)
        {
            r.Detach();
        }
        else if (handle is Group g)
        {
            g.Detach();
        }
    }

    /// <summary>把多个句柄合成一个（Dispose 时倒序释放，Adopt 时全部转给当前线程）。</summary>
    public static IDisposable Combine(IEnumerable<IDisposable> handles) => new Group(new List<IDisposable>(handles));

    /// <summary>是否有人正占着这个世界（本进程，或另一个启动器进程留下的有效磁盘标记）。只读状态，不加锁。</summary>
    public static bool IsBusy(string worldDir)
    {
        string key = Key(worldDir);
        lock (_mapLock)
        {
            if (_map.TryGetValue(key, out Entry? e) && e.Depth > 0) return true;
        }
        return ForeignMarker(key) != null;
    }

    /// <summary>当前占用者的用途（如「整理上一局的时间线」「回滚写回」）；空闲时为空串。</summary>
    public static string BusyPurpose(string worldDir)
    {
        string key = Key(worldDir);
        lock (_mapLock)
        {
            if (_map.TryGetValue(key, out Entry? e) && e.Depth > 0) return e.Purpose;
        }
        MarkerInfo? foreign = ForeignMarker(key);
        if (foreign == null) return "";
        string p = foreign.Purpose.Length > 0 ? foreign.Purpose : I18nCore.Tr("时光机处理中");
        return p + I18nCore.Tr("（另一个启动器）");
    }

    private static void Raise(string key)
    {
        try
        {
            Changed?.Invoke(key);
        }
        catch (Exception)
        {
            // 订阅方出错不能影响加锁语义
        }
    }

    private sealed class Releaser : IDisposable
    {
        private readonly string _key;
        private readonly Entry _entry;
        private int _done;

        public Releaser(string key, Entry entry)
        {
            _key = key;
            _entry = entry;
        }

        public void Adopt()
        {
            if (Volatile.Read(ref _done) != 0) return;
            lock (_entry.Gate)
            {
                if (_entry.Depth > 0) _entry.Owner = Thread.CurrentThread;
            }
        }

        public void Detach()
        {
            if (Volatile.Read(ref _done) != 0) return;
            lock (_entry.Gate)
            {
                if (_entry.Depth == 1 && ReferenceEquals(_entry.Owner, Thread.CurrentThread)) _entry.Owner = null;
            }
        }

        public void Dispose() => Dispose(raise: true);

        public void Dispose(bool raise)
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
            {
                return;
            }
            bool last;
            FileStream? marker = null;
            lock (_entry.Gate)
            {
                _entry.Depth--;
                last = _entry.Depth <= 0;
                if (last)
                {
                    _entry.Depth = 0;
                    _entry.Owner = null;
                    _entry.Purpose = "";
                    marker = _entry.Marker;
                    _entry.Marker = null;
                    // 关闭跨进程句柄后再唤醒本地下一位，避免旧持有者删掉新持有者的 busy 标记。
                    ReleaseMarker(_key, marker);
                    marker = null;
                    Monitor.PulseAll(_entry.Gate);
                }
            }
            if (last)
            {
                ReleaseMarker(_key, marker);
                lock (_mapLock)
                {
                    if (_entry.Depth == 0 && _entry.Waiters == 0 && _map.TryGetValue(_key, out Entry? cur) && ReferenceEquals(cur, _entry))
                    {
                        _map.Remove(_key);
                    }
                }
                if (raise) Raise(_key);
            }
        }
    }

    private sealed class Group : IDisposable
    {
        private readonly List<IDisposable> _items;
        private int _done;

        public Group(List<IDisposable> items) => _items = items;

        public void Adopt()
        {
            foreach (IDisposable h in _items) WorldLocks.Adopt(h);
        }

        public void Detach()
        {
            foreach (IDisposable h in _items) WorldLocks.Detach(h);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                try { _items[i].Dispose(); } catch (Exception) { }
            }
        }
    }

    // ————— 跨进程：独占打开的锁文件 + 一个用途说明文件 —————
    // 锁文件被另一个进程以 FileShare.None 打开着 = 那个进程正占着这个世界；进程退出（含崩溃）时句柄自动关闭，不会留下死锁。
    // 放在世界目录之外（<游戏目录>/backups/timemachine/.locks/），不影响复制 / 打包 / 移动世界目录。
    // 目标尚不存在也预留同一个路径；锁目录不可写时拒绝操作，不能无锁继续写世界。

    private sealed class MarkerInfo
    {
        public string Purpose = "";
        public int Pid;
    }

    /// <summary>某个世界的跨进程锁文件路径（诊断 / 测试用：另一个进程以 FileShare.None 打开它即表示正占着这个世界）。</summary>
    public static string LockFilePath(string worldDir)
    {
        MarkerPaths(Key(worldDir), out _, out string lockPath, out _);
        return lockPath;
    }

    private static void MarkerPaths(string key, out string dir, out string lockPath, out string infoPath)
    {
        string? parent = Path.GetDirectoryName(key);
        string? game = parent != null && string.Equals(Path.GetFileName(parent), "saves", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)
            : null;
        dir = game != null
            ? Path.Combine(game, "backups", ".tipcl-locks")
            : Path.Combine(parent ?? key, ".tipcl-locks");
        string name;
        using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
        {
            byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToLowerInvariant()));
            name = BitConverter.ToString(h, 0, 8).Replace("-", "").ToLowerInvariant();
        }
        lockPath = Path.Combine(dir, name + ".lock");
        infoPath = Path.Combine(dir, name + ".busy");
    }

    private static bool IsSharingViolation(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        // Windows: ERROR_SHARING_VIOLATION(32) / ERROR_LOCK_VIOLATION(33)；Unix：EWOULDBLOCK(11 Linux / 35 macOS)
        return code == 32 || code == 33 || (!IsWindows && (code == 11 || code == 35));
    }

    private static bool ClaimMarker(string key, Entry entry, string purpose)
    {
        try
        {
            MarkerPaths(key, out string dir, out string lockPath, out string infoPath);
            // An imported world must not redirect the lock or busy record to another file.
            string? parent = Path.GetDirectoryName(dir);
            if (parent != null) SaveSafety.RejectLink(parent);
            SaveSafety.RejectLink(dir);
            SaveSafety.RejectLink(lockPath);
            SaveSafety.RejectLink(infoPath);
            Directory.CreateDirectory(dir);
            FileStream fs;
            int attempt = 0;
            while (true)
            {
                try
                {
                    fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    break;
                }
                catch (IOException ex) when (IsSharingViolation(ex))
                {
                    // RC-10：别的进程（旧版启动器查忙时会独占试开一下）可能只是瞬间占用：短暂重试几次再认输
                    if (++attempt >= 4) return false; // 另一个进程占着
                    Thread.Sleep(15 * attempt);
                }
            }
            lock (entry.Gate)
            {
                entry.Marker = fs;
            }
            try
            {
                string text = "pid=" + CurrentPid + "\nstart=" + CurrentStartTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "\npurpose=" + purpose.Replace('\n', ' ') + "\nworld=" + key + "\ntime=" + DateTime.UtcNow.ToString("o") + "\n";
                string pending = infoPath + "." + Guid.NewGuid().ToString("N");
                SaveSafety.WriteDurable(pending, new UTF8Encoding(false).GetBytes(text));
                try { File.Move(pending, infoPath, overwrite: true); }
                finally { try { File.Delete(pending); } catch (IOException) { } }
            }
            catch (Exception)
            {
            }
            return true;
        }
        catch (Exception ex)
        {
            throw new IOException("Cannot acquire world lock: " + key, ex);
        }
    }

    private static void ReleaseMarker(string key, FileStream? marker)
    {
        if (marker == null) return;
        try
        {
            MarkerPaths(key, out _, out string lockPath, out string infoPath);
            try { File.Delete(infoPath); } catch (Exception) { }
            marker.Dispose();
            // RC-09：Unix 上不删锁文件。先关句柄再 unlink 时，另一个进程可能恰好在这中间打开并 flock 了旧 inode，
            // 删掉后第三个进程新建同名文件也能锁上 —— 两个持有者。锁文件留着无害（下次直接复用）。
            // Windows 上别人开着时删不掉（共享冲突），不存在这个问题，删掉保持目录干净。
            if (IsWindows)
            {
                try { File.Delete(lockPath); } catch (Exception) { }
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 另一个进程正占着这个世界时返回它留下的说明；否则 null。
    /// RC-10：不再独占试开锁文件来探测（会挤掉正在零等待占锁的那一方），改看占用者写的说明文件：
    /// 说明文件在、写它的进程（pid + 启动时间）还活着、不是本进程 = 忙。旧格式说明（没有启动时间）才退回试开锁文件。
    /// </summary>
    private static MarkerInfo? ForeignMarker(string key)
    {
        try
        {
            MarkerPaths(key, out _, out string lockPath, out string infoPath);
            if (!File.Exists(infoPath)) return null;
            MarkerInfo info = new MarkerInfo();
            long start = -1;
            try
            {
                using FileStream fs = new FileStream(infoPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using StreamReader r = new StreamReader(fs, Encoding.UTF8);
                string? line;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.StartsWith("purpose=", StringComparison.Ordinal)) info.Purpose = line.Substring(8);
                    else if (line.StartsWith("pid=", StringComparison.Ordinal)) int.TryParse(line.Substring(4), out info.Pid);
                    else if (line.StartsWith("start=", StringComparison.Ordinal))
                    {
                        if (!long.TryParse(line.Substring(6), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out start)) start = -1;
                    }
                }
            }
            catch (Exception)
            {
                return null; // 说明文件刚被删 / 读不了
            }
            if (info.Pid == CurrentPid) return null; // 本进程自己的（进程内状态已经判过）
            if (start >= 0)
            {
                return IsProcessAlive(info.Pid, start) ? info : null;
            }
            // 旧格式（别的版本写的）：按以前的办法试开锁文件
            if (!File.Exists(lockPath)) return null;
            try
            {
                using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
                return null; // 能独占打开 = 没人持有（残留文件）
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
            }
            return info;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int _currentPid;

    internal static int CurrentPid
    {
        get
        {
            if (_currentPid == 0)
            {
                try
                {
                    using System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess();
                    _currentPid = p.Id;
                }
                catch (Exception)
                {
                    _currentPid = -1;
                }
            }
            return _currentPid;
        }
    }

    private static long _currentStart = -1;

    /// <summary>本进程启动时间（UTC ticks；读不到为 0），和 pid 一起识别「同一个进程」（防 pid 复用）。</summary>
    internal static long CurrentStartTicks
    {
        get
        {
            if (_currentStart < 0)
            {
                try
                {
                    using System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess();
                    _currentStart = p.StartTime.ToUniversalTime().Ticks;
                }
                catch (Exception)
                {
                    _currentStart = 0;
                }
            }
            return _currentStart;
        }
    }

    /// <summary>pid 对应的进程是否还活着（startTicks 非 0 时还要求启动时间一致，防 pid 复用）。查不了（权限）时按活着处理。</summary>
    internal static bool IsProcessAlive(int pid, long startTicks)
    {
        if (pid <= 0) return false;
        try
        {
            using System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(pid);
            try
            {
                if (p.HasExited) return false;
            }
            catch (Exception)
            {
                return true;
            }
            if (startTicks == 0) return true;
            try
            {
                return Math.Abs(p.StartTime.ToUniversalTime().Ticks - startTicks) < TimeSpan.TicksPerSecond * 2;
            }
            catch (Exception)
            {
                return true;
            }
        }
        catch (ArgumentException)
        {
            return false; // 没有这个进程
        }
        catch (Exception)
        {
            return true;
        }
    }

    // ————— 真实路径（junction / 符号链接） —————

    private static readonly object _realLock = new object();
    private static readonly Dictionary<string, KeyValuePair<string, int>> _realCache = new Dictionary<string, KeyValuePair<string, int>>(StringComparer.OrdinalIgnoreCase);
    private const int RealCacheMs = 30000;

    private static bool IsWindows => Path.DirectorySeparatorChar == '\\';

    /// <summary>
    /// 尽力求一个路径的真实位置：解析路径本身及各级父目录上的 junction / 符号链接。
    /// 路径不存在时解析最长的已存在前缀再拼上剩下的部分；任何失败都退回 <see cref="Path.GetFullPath(string)"/>。
    /// 时光机所有「按世界定位」的入口（锁、快照仓库）都用它，保证同一物理世界只有一个身份。
    /// </summary>
    public static string RealPath(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(string.IsNullOrEmpty(path) ? "." : path);
        }
        catch (Exception)
        {
            return path ?? "";
        }
        string trimmed = full.Length > 3 ? full.TrimEnd('\\', '/') : full;
        int now = Environment.TickCount;
        lock (_realLock)
        {
            if (_realCache.TryGetValue(trimmed, out KeyValuePair<string, int> hit) && unchecked(now - hit.Value) < RealCacheMs)
            {
                return hit.Key;
            }
        }
        string? resolved = null;
        try
        {
            // 从自己往上找第一个存在的祖先，解析它，再拼回不存在的尾巴
            string probe = trimmed;
            string tail = "";
            for (int guard = 0; guard < 64 && !string.IsNullOrEmpty(probe); guard++)
            {
                if (Directory.Exists(probe) || File.Exists(probe))
                {
                    string? real = IsWindows ? FinalPathWindows(probe) : FinalPathUnix(probe);
                    if (real != null)
                    {
                        resolved = tail.Length == 0 ? real : Path.Combine(real, tail);
                    }
                    break;
                }
                string? parent = Path.GetDirectoryName(probe);
                string name = Path.GetFileName(probe);
                if (string.IsNullOrEmpty(parent) || parent == probe) break;
                tail = tail.Length == 0 ? name : Path.Combine(name, tail);
                probe = parent;
            }
        }
        catch (Exception)
        {
            resolved = null;
        }
        string result = resolved ?? trimmed;
        if (result.Length > 3) result = result.TrimEnd('\\', '/');
        lock (_realLock)
        {
            if (_realCache.Count > 512) _realCache.Clear();
            _realCache[trimmed] = new KeyValuePair<string, int>(result, now);
        }
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

    private static string? FinalPathWindows(string path)
    {
        const uint shareAll = 0x1 | 0x2 | 0x4;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        using SafeFileHandle h = CreateFileW(path, 0, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (h.IsInvalid) return null;
        StringBuilder sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0) return null;
        if (n >= sb.Capacity)
        {
            sb = new StringBuilder((int)n + 1);
            n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) return null;
        }
        string s = sb.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s.Substring(8);
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s.Substring(4);
        return s;
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "realpath")]
    private static extern IntPtr realpath(string path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void free(IntPtr p);

    private static string? FinalPathUnix(string path)
    {
        IntPtr p = realpath(path, IntPtr.Zero);
        if (p == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringAnsi(p);
        }
        finally
        {
            free(p);
        }
    }
}
