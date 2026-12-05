// 伴生模组注入（路线 B §3）：只做判定与拼参数，不碰 LaunchFlow / LaunchCore。
// LaunchFlow 在组装 JVM 参数时调用 Probe + MergeInto 即可；卸载 = 不加参数。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Launcher.Rollback.Companion;

public sealed class CompanionIndexEntry
{
    public string Mc = "";
    public string Loader = "fabric";
    public string Version = "";
    public string Url = "";
    public string Sha256 = "";
    public string MinLoader = "0.12.0";

    public string FileName => "tipcl-companion-" + Mc + "-" + Version + ".jar";

    public string ResolvePath(string home)
        => Path.Combine(home ?? "", "runtime", "companion", FileName);
}

/// <summary>&lt;TIPCL_HOME&gt;/runtime/companion/companion-index.json。</summary>
public sealed class CompanionIndex
{
    public string Path = "";
    public bool Available;
    public string Reason = "";
    public List<CompanionIndexEntry> Entries = new List<CompanionIndexEntry>();

    public static string IndexPath(string? home = null)
        => System.IO.Path.Combine(home ?? Utils.ResolveRoot(), "runtime", "companion", "companion-index.json");

    public static CompanionIndex Load(string? home = null)
    {
        CompanionIndex index = new CompanionIndex { Path = IndexPath(home) };
        try
        {
            if (!File.Exists(index.Path))
            {
                index.Reason = "没有 companion-index.json: " + index.Path;
                return index;
            }
            if (Utils.ReadJson(index.Path) is not PyDict d)
            {
                index.Reason = "companion-index.json 不是对象";
                return index;
            }
            IEnumerable<object>? raw = null;
            if (d.Get("entries") is IEnumerable<object> list) raw = list;
            else if (d.Get("entries") is PyDict map) raw = map.Values;
            else if (d.Get("mods") is IEnumerable<object> mods) raw = mods;
            if (raw == null)
            {
                // 允许直接写一个对象 {mc,loader,version,...}
                raw = new List<object> { d };
            }
            foreach (object o in raw)
            {
                if (o is not PyDict e) continue;
                CompanionIndexEntry entry = new CompanionIndexEntry
                {
                    Mc = Py.Str(Py.Or(e.Get("mc"), e.Get("minecraft"), "")),
                    Loader = Py.Str(Py.Or(e.Get("loader"), "fabric")),
                    Version = Py.Str(Py.Or(e.Get("version"), e.Get("mod_version"), "")),
                    Url = Py.Str(Py.Or(e.Get("url"), "")),
                    Sha256 = Py.Str(Py.Or(e.Get("sha256"), "")),
                    MinLoader = Py.Str(Py.Or(e.Get("minLoader"), e.Get("min_loader"), "0.12.0")),
                };
                if (entry.Mc.Length == 0 && entry.Version.Length == 0) continue;
                index.Entries.Add(entry);
            }
            index.Available = index.Entries.Count > 0;
            if (!index.Available) index.Reason = "companion-index.json 里没有可用条目";
            return index;
        }
        catch (Exception ex)
        {
            index.Available = false;
            index.Reason = "companion-index.json 读取失败: " + ex.Message;
            return index;
        }
    }

    public CompanionIndexEntry? Find(string mc, string loader = "fabric")
    {
        if (string.IsNullOrEmpty(mc)) return null;
        foreach (CompanionIndexEntry e in Entries)
        {
            if (string.Equals(e.Mc, mc, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(e.Loader) || string.Equals(e.Loader, loader, StringComparison.OrdinalIgnoreCase)))
                return e;
        }
        return null;
    }
}

public sealed class CompanionProbe
{
    public bool CanInject;
    public string Reason = "";
    public string? LoaderVersion;
    public string? McVersion;
    public string? JarPath;
    public CompanionIndexEntry? Entry;

    /// <summary>识别出的加载器：fabric / quilt / forge / neoforge / vanilla。</summary>
    public string Loader = "";

    /// <summary>注入用的系统属性名：Fabric 是 fabric.addMods，Quilt 是 loader.addMods。</summary>
    public string AddModsProperty = CompanionInjector.FabricAddModsProperty;

    public static CompanionProbe No(string reason) => new CompanionProbe { CanInject = false, Reason = reason };
    public static CompanionProbe Yes(string reason) => new CompanionProbe { CanInject = true, Reason = reason };
}

public static class CompanionInjector
{
    public const string MinLoaderVersion = "0.12.0";
    public const string CompanionModId = "tipcl-companion";

    public const string FabricAddModsProperty = "fabric.addMods";
    public const string QuiltAddModsProperty = "loader.addMods";

    /// <summary>
    /// Quilt Loader 下限。Quilt 通过内置的 Fabric 兼容层直接加载 Fabric 模组，
    /// 伴生模组声明了 fabricloader &gt;= 0.15.0，较新的 Quilt Loader 才提供这一档兼容版本；
    /// 这里取保守值，偏低的版本给出明确提示而不是让游戏启动时报依赖错误。
    /// </summary>
    public const string MinQuiltLoaderVersion = "0.26.0";

    /// <summary>判断这个实例 + 这个世界能不能注入伴生模组（B §3.2 四条全满足）。</summary>
    public static CompanionProbe Probe(Instance instance, PyDict? versionJson, WorldRef world, string? home = null)
    {
        home ??= Utils.ResolveRoot();
        world ??= new WorldRef();
        if (versionJson == null) return CompanionProbe.No("读不到版本信息");

        string kind = LoaderKind(versionJson);
        if (kind == "forge" || kind == "neoforge")
        {
            CompanionProbe unsupported = CompanionProbe.No(I18nCore.Tr("{loader} 实例暂无伴生模组，时光机改用快照比对识别操作（精度为整次游玩）")
                .Replace("{loader}", kind == "forge" ? "Forge" : "NeoForge"));
            unsupported.Loader = kind;
            return unsupported;
        }
        if (kind != "fabric" && kind != "quilt")
        {
            CompanionProbe vanilla = CompanionProbe.No(I18nCore.Tr("实例不是 Fabric / Quilt 加载器，时光机改用快照比对识别操作"));
            vanilla.Loader = kind;
            return vanilla;
        }
        bool quilt = kind == "quilt";
        string loaderName = quilt ? "Quilt Loader" : "Fabric Loader";

        string? loader = quilt ? QuiltLoaderVersion(versionJson) : FabricLoaderVersion(versionJson);
        if (string.IsNullOrEmpty(loader)) return CompanionProbe.No("读不到 " + loaderName + " 版本");
        string minimum = quilt ? MinQuiltLoaderVersion : MinLoaderVersion;
        if (!VersionAtLeast(loader, minimum))
            return CompanionProbe.No(loaderName + " " + loader + " 低于 " + minimum + "，不支持注入伴生模组");

        string? mc = McVersionOf(versionJson);
        if (string.IsNullOrEmpty(mc)) return CompanionProbe.No("读不到 Minecraft 版本");

        CompanionIndex index = CompanionIndex.Load(home);
        if (!index.Available) return CompanionProbe.No(index.Reason);
        // Quilt 先找专门的 quilt 条目，没有就用 Fabric 版（Quilt 能直接加载 Fabric 模组）
        CompanionIndexEntry? entry = quilt ? (index.Find(mc, "quilt") ?? index.Find(mc, "fabric")) : index.Find(mc);
        if (entry == null) return CompanionProbe.No("没有 MC " + mc + " 的伴生模组");
        // 条目的 minLoader 指 Fabric Loader 版本；Quilt 用的是 Fabric 版条目时不按它比
        bool entryForThisLoader = string.IsNullOrEmpty(entry.Loader) || string.Equals(entry.Loader, kind, StringComparison.OrdinalIgnoreCase);
        if (entryForThisLoader && !VersionAtLeast(loader, entry.MinLoader))
            return CompanionProbe.No(loaderName + " " + loader + " 低于伴生模组要求的 " + entry.MinLoader);

        string jar = entry.ResolvePath(home);
        if (!File.Exists(jar)) return CompanionProbe.No("伴生模组 jar 不存在（等待下载）: " + jar);

        if (!RollbackOptions.FromConfig().Enabled) return CompanionProbe.No("时光机未开启");

        string worldDir = SnapshotDiffSource.ResolveWorldDir(world);
        if (worldDir.Length > 0 && Directory.Exists(worldDir))
        {
            string cfgPath = Path.Combine(worldDir, "tipcl", "companion.json");
            if (File.Exists(cfgPath))
            {
                try
                {
                    if (Utils.ReadJson(cfgPath) is PyDict cfg && cfg.Get("enabled") is not null && !Py.Truthy(cfg.Get("enabled")))
                        return CompanionProbe.No("这个世界关闭了精确记录（tipcl/companion.json: enabled=false）");
                }
                catch (Exception)
                {
                    // 配置坏了不阻止注入：模组自己会用默认值。
                }
            }
        }

        if (instance != null && !string.IsNullOrEmpty(instance.path))
        {
            string mods = Path.Combine(instance.path, "mods");
            if (Directory.Exists(mods))
            {
                foreach (string file in Directory.EnumerateFiles(mods, "*.jar"))
                {
                    string name = Path.GetFileName(file).ToLowerInvariant();
                    if (name.Contains(CompanionModId) || (name.Contains("tipcl") && name.Contains("companion")))
                        return CompanionProbe.No("实例 mods 里已经手动安装了同 id 的模组: " + Path.GetFileName(file));
                }
            }
        }

        return new CompanionProbe
        {
            CanInject = true,
            Reason = "可注入（MC " + mc + "，" + loaderName + " " + loader + "）",
            LoaderVersion = loader,
            McVersion = mc,
            JarPath = jar,
            Entry = entry,
            Loader = kind,
            AddModsProperty = quilt ? QuiltAddModsProperty : FabricAddModsProperty,
        };
    }

    /// <summary>注入用的 JVM 参数。addMods 多值用平台路径分隔符（Windows ';'）。Quilt 传 property = loader.addMods。</summary>
    public static List<string> JvmArgs(string jarPath, string sessionId, string? journalDir = null, string property = FabricAddModsProperty)
    {
        List<string> args = new List<string> { "-D" + property + "=" + jarPath };
        if (!string.IsNullOrEmpty(sessionId)) args.Add("-Dtipcl.session=" + sessionId);
        if (!string.IsNullOrEmpty(journalDir)) args.Add("-Dtipcl.journal=" + journalDir);
        return args;
    }

    /// <summary>
    /// 把注入参数并进已有的 JVM 参数表：addMods 追加而不是覆盖，
    /// tipcl.session / tipcl.journal 替换旧值。
    /// </summary>
    public static void MergeInto(List<string> jvmArgs, string jarPath, string sessionId, string? journalDir = null, string property = FabricAddModsProperty)
    {
        if (jvmArgs == null) return;
        MergeAddMods(jvmArgs, jarPath, "-D" + property + "=");
        SetProperty(jvmArgs, "-Dtipcl.session=", sessionId);
        if (!string.IsNullOrEmpty(journalDir)) SetProperty(jvmArgs, "-Dtipcl.journal=", journalDir);
    }

    public static string MergeAddMods(string? existingValue, string jarPath)
    {
        string separator = Path.PathSeparator.ToString();
        string value = existingValue ?? "";
        if (value.Length == 0) return jarPath;
        foreach (string part in value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part.Trim(), jarPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return value;
        }
        return value + separator + jarPath;
    }

    private static void MergeAddMods(List<string> jvmArgs, string jarPath, string prefix)
    {
        for (int i = 0; i < jvmArgs.Count; i++)
        {
            if (!jvmArgs[i].StartsWith(prefix, StringComparison.Ordinal)) continue;
            string merged = MergeAddMods(jvmArgs[i].Substring(prefix.Length), jarPath);
            jvmArgs[i] = prefix + merged;
            return;
        }
        jvmArgs.Add(prefix + jarPath);
    }

    private static void SetProperty(List<string> jvmArgs, string prefix, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        for (int i = 0; i < jvmArgs.Count; i++)
        {
            if (jvmArgs[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                jvmArgs[i] = prefix + value;
                return;
            }
        }
        jvmArgs.Add(prefix + value);
    }

    /// <summary>
    /// 识别加载器：quilt / fabric / neoforge / forge / vanilla。
    /// Quilt 版本 json 里通常也带 Fabric 的 intermediary 等库，所以先认 Quilt。
    /// </summary>
    public static string LoaderKind(PyDict? versionJson)
    {
        if (versionJson == null) return "";
        if (IsQuilt(versionJson)) return "quilt";
        if (IsFabric(versionJson)) return "fabric";
        string mainClass = Py.Str(Py.Or(versionJson.Get("mainClass"), ""));
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        bool neo = id.IndexOf("neoforge", StringComparison.OrdinalIgnoreCase) >= 0;
        bool forge = mainClass.IndexOf("cpw.mods", StringComparison.OrdinalIgnoreCase) >= 0
            || mainClass.IndexOf("minecraftforge", StringComparison.OrdinalIgnoreCase) >= 0
            || id.IndexOf("forge", StringComparison.OrdinalIgnoreCase) >= 0;
        if (versionJson.Get("libraries") is IEnumerable<object> libs)
        {
            foreach (object o in libs)
            {
                if (o is not PyDict lib) continue;
                string name = Py.Str(Py.Or(lib.Get("name"), ""));
                if (name.StartsWith("net.neoforged", StringComparison.OrdinalIgnoreCase)) neo = true;
                else if (name.StartsWith("net.minecraftforge:forge", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("net.minecraftforge:fmlloader", StringComparison.OrdinalIgnoreCase)) forge = true;
            }
        }
        if (neo) return "neoforge";
        if (forge) return "forge";
        return "vanilla";
    }

    public static bool IsQuilt(PyDict? versionJson)
    {
        if (versionJson == null) return false;
        string mainClass = Py.Str(Py.Or(versionJson.Get("mainClass"), ""));
        if (mainClass.StartsWith("org.quiltmc.", StringComparison.OrdinalIgnoreCase)) return true;
        if (versionJson.Get("libraries") is IEnumerable<object> libs)
        {
            foreach (object o in libs)
            {
                if (o is PyDict lib && Py.Str(Py.Or(lib.Get("name"), "")).StartsWith("org.quiltmc:quilt-loader", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        return id.IndexOf("quilt-loader", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>从 libraries（org.quiltmc:quilt-loader:x）或版本 id（quilt-loader-x-mc）里取 Quilt Loader 版本。</summary>
    public static string? QuiltLoaderVersion(PyDict? versionJson)
    {
        if (versionJson == null) return null;
        if (versionJson.Get("libraries") is IEnumerable<object> libs)
        {
            foreach (object o in libs)
            {
                if (o is not PyDict lib) continue;
                string name = Py.Str(Py.Or(lib.Get("name"), ""));
                if (!name.StartsWith("org.quiltmc:quilt-loader:", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = name.Split(':');
                if (parts.Length >= 3 && parts[2].Length > 0) return parts[2];
            }
        }
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        Match match = Regex.Match(id, @"quilt-loader-([0-9][0-9A-Za-z\.\+\-]*?)-[0-9]", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static bool IsFabric(PyDict? versionJson)
    {
        if (versionJson == null) return false;
        string mainClass = Py.Str(Py.Or(versionJson.Get("mainClass"), ""));
        if (mainClass.IndexOf("fabric", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (versionJson.Get("libraries") is IEnumerable<object> libs)
        {
            foreach (object o in libs)
            {
                if (o is PyDict lib && Py.Str(Py.Or(lib.Get("name"), "")).StartsWith("net.fabricmc:fabric-loader", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        return id.IndexOf("fabric-loader", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>从 libraries 或版本 id 里取 Fabric Loader 版本。</summary>
    public static string? FabricLoaderVersion(PyDict? versionJson)
    {
        if (versionJson == null) return null;
        if (versionJson.Get("libraries") is IEnumerable<object> libs)
        {
            foreach (object o in libs)
            {
                if (o is not PyDict lib) continue;
                string name = Py.Str(Py.Or(lib.Get("name"), ""));
                if (!name.StartsWith("net.fabricmc:fabric-loader:", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = name.Split(':');
                if (parts.Length >= 3 && parts[2].Length > 0) return parts[2];
            }
        }
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        Match match = Regex.Match(id, @"fabric-loader-([0-9][0-9A-Za-z\.\+\-]*)-", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Fabric 版本目录的 inheritsFrom 才是 Minecraft 版本；没有就看 id / clientVersion。</summary>
    public static string? McVersionOf(PyDict? versionJson)
    {
        if (versionJson == null) return null;
        string inherits = Py.Str(Py.Or(versionJson.Get("inheritsFrom"), ""));
        if (inherits.Length > 0) return inherits;
        string client = Py.Str(Py.Or(versionJson.Get("clientVersion"), ""));
        if (client.Length > 0) return client;
        string id = Py.Str(Py.Or(versionJson.Get("id"), ""));
        if (Regex.IsMatch(id, @"^[0-9]+\.[0-9]+(\.[0-9]+)?$")) return id;
        // 加载器版本自身可能带连字符（如 Quilt 0.26.4-beta.1），所以按「结尾像 MC 版本号」取，不行再退回首个连字符之后
        Match match = Regex.Match(id, @"^(?:fabric|quilt)-loader-.+?-([0-9]+\.[0-9]+(?:\.[0-9]+)?(?:-(?:pre|rc)[0-9]+)?|[0-9]{2}w[0-9]{2}[a-z])$", RegexOptions.IgnoreCase);
        if (!match.Success) match = Regex.Match(id, @"^(?:fabric|quilt)-loader-[0-9][^-]*-(.+)$", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>版本号 ≥ 最小值（按点分数字比，忽略 -beta / +build 后缀）。</summary>
    public static bool VersionAtLeast(string? version, string minimum)
    {
        int[] a = ParseVersion(version);
        int[] b = ParseVersion(minimum);
        int n = Math.Max(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < a.Length ? a[i] : 0;
            int y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return true;
    }

    private static int[] ParseVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return Array.Empty<int>();
        string head = version.Split('-', '+')[0];
        List<int> parts = new List<int>();
        foreach (string part in head.Split('.'))
        {
            parts.Add(int.TryParse(part, out int v) ? v : 0);
        }
        return parts.ToArray();
    }
}
