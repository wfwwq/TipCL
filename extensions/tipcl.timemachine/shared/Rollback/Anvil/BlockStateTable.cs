// 方块状态规范化与全局 intern 表（§5.3）。
// 规范化字符串形如 minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]，
// 属性按键名序数排序。diff / 聚类 / 时间线都只比较 int。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TipCL.Core.Launcher.Rollback.Anvil;

public sealed class BlockStateTable
{
    private readonly List<string> _states = new List<string>();
    private readonly Dictionary<string, int> _ids = new Dictionary<string, int>(StringComparer.Ordinal);
    private string? _persistPath;
    private readonly object _lock = new object();

    public int Count { get { lock (_lock) return _states.Count; } }

    /// <summary>空气的 id：任何「没有方块」都归到它。</summary>
    public int Air => Intern("minecraft:air");

    /// <summary>规范化名字 → id；已有就返回旧 id。</summary>
    public int Intern(string canonical)
    {
        if (string.IsNullOrEmpty(canonical)) canonical = "minecraft:air";
        lock (_lock)
        {
            if (_ids.TryGetValue(canonical, out int id)) return id;
            id = _states.Count;
            _states.Add(canonical);
            _ids[canonical] = id;
            if (_persistPath != null)
            {
                try
                {
                    using FileStream fs = new FileStream(_persistPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    byte[] line = Encoding.UTF8.GetBytes(canonical + "\n");
                    fs.Write(line, 0, line.Length);
                }
                catch (Exception)
                {
                    // 落盘失败不影响本次会话的 intern；下次启动会重新编号。
                }
            }
            return id;
        }
    }

    /// <summary>只查不改；没有返回 -1。</summary>
    public int TryGet(string canonical)
    {
        lock (_lock) return _ids.TryGetValue(canonical ?? "", out int id) ? id : -1;
    }

    public string Get(int id)
    {
        lock (_lock) return id >= 0 && id < _states.Count ? _states[id] : "minecraft:air";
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

    /// <summary>建一张带持久化文件名的表；文件不存在就新建，存在就按行恢复 id。</summary>
    public static BlockStateTable Load(string path)
    {
        BlockStateTable t = new BlockStateTable();
        t._persistPath = path;
        try
        {
            if (File.Exists(path))
            {
                foreach (string line in File.ReadLines(path))
                {
                    if (line.Length == 0) continue;
                    if (!t._ids.ContainsKey(line))
                    {
                        t._ids[line] = t._states.Count;
                        t._states.Add(line);
                    }
                }
            }
            else
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, "");
            }
        }
        catch (Exception)
        {
        }
        return t;
    }

    /// <summary>进程内共享表（时间线里存的就是它分配的 id）。</summary>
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
