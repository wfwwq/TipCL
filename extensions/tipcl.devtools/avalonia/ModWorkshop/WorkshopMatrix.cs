// AI-workshop：受支持的「加载器 × MC 版本」表。
//
// 为什么要钉一张表而不是「查最新」：
//   · 构建要三样版本同时对上（加载器 / 构建插件 / Java），任何一样漂了就是一次 15 分钟的死等；
//   · 表里每一个组合都对应官方 MDK 的写法，模板里只填变量，不猜版本；
//   · 不在表里的组合直接拒绝并列出可用项 —— 比「试了再说」对用户诚实。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher.Ai;

/// <summary>受支持组合表（纯数据，无 IO）。</summary>
public static class WorkshopMatrix
{
    /// <summary>加载器别名 → 规范名。</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fabric"] = "fabric",
        ["fabric-loader"] = "fabric",
        ["forge"] = "forge",
        ["minecraftforge"] = "forge",
        ["neoforge"] = "neoforge",
        ["neo"] = "neoforge",
    };

    public static readonly IReadOnlyList<WorkshopCombo> All = new List<WorkshopCombo>
    {
        // Fabric：Loom 1.7 起要 Gradle 8.6+；1.16.5 还停在 Loom 0.12 + Gradle 7.6。
        new("fabric", "1.21.1", "0.16.9", 21, "8.10", "1.7-SNAPSHOT"),
        new("fabric", "1.20.4", "0.16.9", 17, "8.8", "1.7-SNAPSHOT"),
        new("fabric", "1.20.1", "0.16.9", 17, "8.8", "1.7-SNAPSHOT"),
        new("fabric", "1.19.2", "0.16.9", 17, "8.8", "1.7-SNAPSHOT"),
        new("fabric", "1.18.2", "0.16.9", 17, "8.8", "1.7-SNAPSHOT"),
        new("fabric", "1.16.5", "0.16.9", 8, "7.6.4", "0.12-SNAPSHOT"),
        // Forge：1.20.1 是最后一个 FG6 时代；1.16.5 仍要 FG3 + Java 8。
        new("forge", "1.20.1", "47.3.0", 17, "8.8", "[6.0,6.2)"),
        new("forge", "1.19.2", "43.3.5", 17, "8.8", "[6.0,6.2)"),
        new("forge", "1.18.2", "40.2.21", 17, "7.6.4", "[6.0,6.2)"),
        new("forge", "1.16.5", "36.2.39", 8, "7.6.4", "[3.0,3.2)"),
        // NeoForge：ModDevGradle 2.x，1.20.2 起才有 NeoForge 本体。
        new("neoforge", "1.21.1", "21.1.80", 21, "8.10", "2.0.78"),
        new("neoforge", "1.20.6", "20.6.119", 21, "8.8", "2.0.78"),
        new("neoforge", "1.20.4", "20.4.237", 17, "8.8", "2.0.78"),
    };

    public static IReadOnlyList<string> Loaders { get; } = new[] { "fabric", "forge", "neoforge" };

    /// <summary>把用户/模型给的名字规范化；不认识返回 null。</summary>
    public static string? NormalizeLoader(string loader)
    {
        string key = (loader ?? "").Trim().ToLowerInvariant();
        return Aliases.TryGetValue(key, out string? name) ? name : null;
    }

    /// <summary>精确查一个组合（加载器名大小写与别名都认）。</summary>
    public static WorkshopCombo? Find(string loader, string mc)
    {
        string? name = NormalizeLoader(loader);
        string want = (mc ?? "").Trim();
        if (name == null || want.Length == 0)
        {
            return null;
        }
        return All.FirstOrDefault(c => c.Loader == name && c.Mc == want);
    }

    public static IReadOnlyList<string> VersionsFor(string loader)
    {
        string? name = NormalizeLoader(loader);
        if (name == null)
        {
            return Array.Empty<string>();
        }
        return All.Where(c => c.Loader == name).Select(c => c.Mc).ToList();
    }

    /// <summary>给模型看的一行清单（也用于拒绝时列出可用项）。</summary>
    public static string Describe()
    {
        return string.Join("; ", Loaders.Select(l => l + ": " + string.Join(" / ", VersionsFor(l))));
    }
}
