// 时光机 · 方块状态规范化与全局 intern 表（设计稿 §5.3、§4「Anvil/BlockState.cs」）。
//
// 区块 palette 里的一项是 {Name: "minecraft:oak_door", Properties: {facing: "east", ...}}，Properties 的键顺序
// 在不同版本/不同写入者之间不保证一致。这里把它规范化成一个字符串：
//     Name + "[" + 按键名（序数比较）排序的 key=value，用逗号连接 + "]"，没有属性时不带方括号
// 例如 minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]。
// 规范化字符串再在 BlockStateTable 里 intern 成 int，diff / 聚类只比较整数；id 0 固定是 minecraft:air，
// 段缺失、调色板外的格子都按 0 处理。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>方块状态字符串的规范化、解析与 palette 项互转。</summary>
public static class BlockState
{
    public const string Air = "minecraft:air";

    /// <summary>palette 项 → 规范化字符串。缺 Name 视为损坏数据。</summary>
    public static string Canonical(NbtCompound paletteEntry)
    {
        if (paletteEntry == null)
        {
            throw new ArgumentNullException(nameof(paletteEntry));
        }
        string? name = paletteEntry.GetString("Name");
        if (name == null)
        {
            throw new InvalidDataException("方块调色板项缺少 Name 字段");
        }
        NbtCompound? props = paletteEntry.Get<NbtCompound>("Properties");
        if (props == null || props.Count == 0)
        {
            return name;
        }
        List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>(props.Count);
        foreach (KeyValuePair<string, NbtTag> e in props)
        {
            string value = e.Value is NbtString s ? s.Value : e.Value.ToString();
            pairs.Add(new KeyValuePair<string, string>(e.Key, value));
        }
        return Canonical(name, pairs);
    }

    /// <summary>名字 + 任意顺序的属性 → 规范化字符串。</summary>
    public static string Canonical(string name, IEnumerable<KeyValuePair<string, string>>? properties)
    {
        if (properties == null)
        {
            return name;
        }
        List<KeyValuePair<string, string>> sorted = new List<KeyValuePair<string, string>>(properties);
        if (sorted.Count == 0)
        {
            return name;
        }
        sorted.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        StringBuilder sb = new StringBuilder(name.Length + sorted.Count * 12);
        sb.Append(name).Append('[');
        for (int i = 0; i < sorted.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }
            sb.Append(sorted[i].Key).Append('=').Append(sorted[i].Value);
        }
        return sb.Append(']').ToString();
    }

    /// <summary>把任意属性顺序的状态字符串整理成规范形式。</summary>
    public static string Normalize(string state)
    {
        (string name, SortedDictionary<string, string> props) = Parse(state);
        return Canonical(name, props);
    }

    /// <summary>
    /// 解析状态字符串为 (名字, 属性)。属性按键名序数排序，方便噪声规则按属性判断。
    /// 格式不对（有 "[" 没有结尾 "]"、属性没有 "="）抛 FormatException。
    /// </summary>
    public static (string Name, SortedDictionary<string, string> Props) Parse(string state)
    {
        if (state == null)
        {
            throw new ArgumentNullException(nameof(state));
        }
        SortedDictionary<string, string> props = new SortedDictionary<string, string>(StringComparer.Ordinal);
        int open = state.IndexOf('[');
        if (open < 0)
        {
            return (state, props);
        }
        if (!state.EndsWith("]", StringComparison.Ordinal))
        {
            throw new FormatException("方块状态缺少结尾的 ]：" + state);
        }
        string name = state.Substring(0, open);
        string body = state.Substring(open + 1, state.Length - open - 2);
        if (body.Length == 0)
        {
            return (name, props);
        }
        foreach (string part in body.Split(','))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
            {
                throw new FormatException("方块状态属性格式不对（应为 key=value）：" + state);
            }
            props[part.Substring(0, eq)] = part.Substring(eq + 1);
        }
        return (name, props);
    }

    /// <summary>状态字符串 → palette 项 {Name, Properties}（属性按规范顺序写）。</summary>
    public static NbtCompound ToNbt(string state)
    {
        (string name, SortedDictionary<string, string> props) = Parse(state);
        NbtCompound entry = new NbtCompound();
        entry["Name"] = new NbtString(name);
        if (props.Count == 0)
        {
            return entry;
        }
        NbtCompound p = new NbtCompound();
        foreach (KeyValuePair<string, string> kv in props)
        {
            p[kv.Key] = new NbtString(kv.Value);
        }
        entry["Properties"] = p;
        return entry;
    }
}

/// <summary>
/// 进程级方块状态 intern 表（线程安全）。同一个规范化字符串永远对应同一个 id；
/// id 只在本进程内有效，不要落盘（落盘请存字符串）。id 0 固定为 minecraft:air。
/// </summary>
public static class BlockStateTable
{
    public const int AirId = 0;

    private static readonly object _lock = new object();
    private static readonly ConcurrentDictionary<string, int> _ids = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
    private static readonly List<string> _names = new List<string>();

    static BlockStateTable()
    {
        _names.Add(BlockState.Air);
        _ids[BlockState.Air] = AirId;
    }

    /// <summary>已登记的状态数（含 air）。</summary>
    public static int Count
    {
        get
        {
            lock (_lock)
            {
                return _names.Count;
            }
        }
    }

    /// <summary>任意属性顺序的状态字符串 → id；没见过就登记一个新 id。</summary>
    public static int GetId(string state)
    {
        if (state == null)
        {
            throw new ArgumentNullException(nameof(state));
        }
        if (_ids.TryGetValue(state, out int id))
        {
            return id;
        }
        string canonical = BlockState.Normalize(state);
        lock (_lock)
        {
            if (!_ids.TryGetValue(canonical, out id))
            {
                id = _names.Count;
                _names.Add(canonical);
                _ids[canonical] = id;
            }
            _ids[state] = id;
            return id;
        }
    }

    /// <summary>palette 项 → id。</summary>
    public static int GetId(NbtCompound paletteEntry) => GetId(BlockState.Canonical(paletteEntry));

    /// <summary>id → 规范化字符串；未登记的 id 抛 ArgumentOutOfRangeException。</summary>
    public static string GetName(int id)
    {
        lock (_lock)
        {
            if (id < 0 || id >= _names.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(id), id, "未登记的方块状态 id");
            }
            return _names[id];
        }
    }
}
