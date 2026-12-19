using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only data the two trusted desktop renderers and source policies understand.</summary>
public static partial class ProviderManifest
{
    private static readonly string[] Routes =
        { "launch", "library", "instance", "download", "ai", "multiplayer", "tasks" };
    public static IReadOnlyList<string> Capabilities { get; } = Array.AsReadOnly(Routes.Select(r => "page." + r)
        .Concat(new[] { "slot.launch.news", "slot.download.sources", "service.download.search", "service.news",
            StartupUpdatePlan.Capability, SettingsSearchPlan.Capability, BusinessServices.Instances,
            BusinessServices.Saves, LaunchPresentation.Capability, LaunchWorkflow.Capability, CatalogExportPlan.Capability, ModpackExportPolicy.Capability,
            MarketBrowsePlan.Capability,
            CatalogFilesPlan.Capability, CatalogFavoritesPlan.Capability, LanguagePlan.Capability,
            FirstRunPlan.Capability, BusinessServices.Transfer, LoaderChoicePlan.Capability, VersionBrowsePlan.Capability, AssetOrderPlan.Capability, BackupPlan.Capability, RestorePlan.Capability,
            BusinessServices.Catalog, InstanceCopyPlan.Capability, InstanceRepairPlan.Capability, WorldImportPlan.Capability,
            WorldCopyPlan.Capability, WorldRemovalPlan.Capability, WorldDatapackPlan.Capability, WorldExportPlan.Capability, BackupRemovalPlan.Capability,
            LaunchAccountPlan.Capability, JavaRuntimePlan.Capability, CrashPlan.Capability, PlaytimeFormat.Capability, PlaytimePlan.Capability,
            GameLocationPlan.Capability, AppearancePlan.Capability, CatalogManagementPlan.Capability,
            GlobalModPlan.Capability }).ToArray());

    public static bool IsCapability(string permission) => Capabilities.Contains(permission, StringComparer.Ordinal);
    public static string Describe(string permission) => permission switch
    {
        "service.download.search" => I18nCore.Tr("提供六类内容的搜索来源、条数、排序和去重规则，不接收搜索词或接口密钥。"),
        StartupUpdatePlan.Capability => I18nCore.Tr("提供启动检查时间和版本提醒规则，不能下载、安装或绕过确认。"),
        SettingsSearchPlan.Capability => I18nCore.Tr("提供设置搜索别名、排序和定位规则，不读取你的输入或设置值。"),
        "service.news" => I18nCore.Tr("提供仅使用缓存的新闻模式，不访问网络。"),
        BusinessServices.Instances => I18nCore.Tr("提供实例排序和实例库筛选规则，不能读取目录或更改实例。"),
        BusinessServices.Saves => I18nCore.Tr("提供存档和备份的列表排序、筛选规则，不能读取或修改存档。"),
        LaunchPresentation.Capability => I18nCore.Tr("设置全屏启动的最小尺寸和预检通过提示。不能读取日志、隐藏警告或启动游戏。"),
        LaunchWorkflow.Capability => I18nCore.Tr("编排启动准备顺序，可停用 Java 自动下载、全局模组复制、自动进服及预设脚本。不接收账号、路径或指令。"),
        ModpackExportPolicy.Capability => I18nCore.Tr("提供整合包压缩和可选内容的规则，不读取文件、路径或分发许可。"),
        CatalogExportPlan.Capability => I18nCore.Tr("提供内容导出格式、命名、批量去重与目标记忆规则，不读取文件和路径。"),
        MarketBrowsePlan.Capability => I18nCore.Tr("只调整扩展市场的展示顺序。不读取搜索词、访问网络、更改来源或安装扩展。"),
        CatalogFilesPlan.Capability => I18nCore.Tr("提供目录文件筛选、排序与展示条数规则，不读取搜索词或访问下载链接。"),
        CatalogFavoritesPlan.Capability => I18nCore.Tr("提供收藏排序、旧条目展示和新条目插入规则，不读取收藏、安装或删除文件。"),
        LanguagePlan.Capability => I18nCore.Tr("提供语言排序、区域别名和预览规则，不能修改界面翻译或读取输入。"),
        FirstRunPlan.Capability => I18nCore.Tr("安排向导页面与可选内存方案；不能自动应用设置、读取目录或密钥。"),
        BusinessServices.Transfer => I18nCore.Tr("限制下载并发数和分段大小门槛，不读取地址或文件，也不能跳过校验。"),
        VersionBrowsePlan.Capability => I18nCore.Tr("筛选和排序原版版本列表，不能改变版本、下载地址或安装。"),
        BusinessServices.Catalog => I18nCore.Tr("可禁止将不存在的 Minecraft 补丁版本替换为相邻版本。不能提供版本、地址或文件。"),
        AssetOrderPlan.Capability => I18nCore.Tr("调整原版资源下载顺序，不能跳过文件、修改地址或关闭校验。"),
        LoaderChoicePlan.Capability => I18nCore.Tr("筛选并推荐已核验的加载器版本，不能指定下载地址或执行程序。"),
        BackupPlan.Capability => I18nCore.Tr("提供存档的无损压缩规则，不能读取文件或排除备份内容。"),
        RestorePlan.Capability => I18nCore.Tr("提供还原副本命名和额外检查规则，不能指定路径、授权覆盖或关闭安全备份。"),
        InstanceCopyPlan.Capability => I18nCore.Tr("选择复制版本及升级实例时附带的可选内容，不能读取文件或排除存档和配置。"),
        InstanceRepairPlan.Capability => I18nCore.Tr("选择如何查找已校验的客户端缓存，不能提供文件、下载地址或关闭安装校验。"),
        WorldImportPlan.Capability => I18nCore.Tr("提供 Java 存档识别与同名处理规则，不能读取存档、指定路径或授权替换已有世界。"),
        LaunchAccountPlan.Capability => I18nCore.Tr("按版本绑定、明确选择和历史选择等来源确定启动账号。只使用来源是否可用、是否一致，不读取名称、凭据或修改登录状态。"),
        JavaRuntimePlan.Capability => I18nCore.Tr("按来源和版本选择本机 Java，可关闭自动下载。不能指定可执行文件、命令或下载地址。"),
        CrashPlan.Capability => I18nCore.Tr("按固定的错误信号判读崩溃原因。不接收日志、模组名或路径，不能执行修复。"),
        PlaytimeFormat.Capability => I18nCore.Tr("设置游玩时长如何显示，不读取、筛选或修改原始记录。"),
        PlaytimePlan.Capability => I18nCore.Tr("按会话时长与日期筛选统计结果。不读取账号、版本名或路径，不改动原始时长记录。"),
        GameLocationPlan.Capability => I18nCore.Tr("限定可选目录类型与确认预览；不能指定路径、读取目录内容或代替你确认。"),
        AppearancePlan.Capability => I18nCore.Tr("定义背景配色、减弱动效、帧率采样间隔和主题包字段；不读取配置或文件。"),
        WorldCopyPlan.Capability => I18nCore.Tr("提供存档复制条件和自动重名规则，不能读取存档、修改用户指定的名称或替换已有存档。"),
        WorldDatapackPlan.Capability => I18nCore.Tr("决定是否使用共享数据包，拒绝覆盖同名文件。不能读取存档、指定路径或发起安装。"),
        WorldExportPlan.Capability => I18nCore.Tr("保留同名备份，不读取存档或指定导出路径。"),
        BackupRemovalPlan.Capability => I18nCore.Tr("保护已有备份。不能指定备份、读取压缩包或发起删除。"),
        WorldRemovalPlan.Capability => I18nCore.Tr("提供移到回收站前的备份保护，可阻止永久删除。不能读取存档、指定目标或发起删除。"),
        CatalogManagementPlan.Capability => I18nCore.Tr("提供已装内容排序并限制可用操作。不读取文件或路径，不能代替用户启停或删除内容。"),
        GlobalModPlan.Capability => I18nCore.Tr("只允许缩减全局模组注入范围和管理操作，不读取文件、设置目录或启用模组。"),
        _ => I18nCore.Tr("提供纯文本视图，只有你选用后才会替换默认内容。")
    };

    internal static bool HasProviders(PyDict manifest) =>
        manifest.Get("contributes") is PyDict c && c.ContainsKey("providers");

    internal static string ProviderId(string plugin) => "community." + plugin;

    private static readonly Regex Version = new Regex(@"\A(?:0|[1-9][0-9]{0,7})(?:\.(?:0|[1-9][0-9]{0,7})){2}\z");
    private static ValueError Error(string reason) => new ValueError("contributes.providers: " + reason);

    // The legacy JSON parser intentionally accepts duplicate keys. A reviewable
    // declaration must instead have one interpretation, including on older hosts.
    internal static void CheckJson(string text)
    {
        if (text.Length > 65536) throw Error("manifest too large");
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            Check(json.RootElement);
        }
        catch (JsonException) { throw Error("invalid JSON"); }

        static void Check(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
                foreach (var child in element.EnumerateArray()) Check(child);
            if (element.ValueKind != JsonValueKind.Object) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in element.EnumerateObject())
            {
                if (!seen.Add(pair.Name)) throw Error("duplicate key");
                Check(pair.Value);
            }
        }
    }

    private static void Fields(PyDict value, params string[] keys)
    {
        if (value.Keys.Any(k => !keys.Contains(k))) throw Error("unknown field");
    }

    private static string Text(object value, int max)
    {
        if (!(value is string s) || string.IsNullOrWhiteSpace(s) || s.Length > max ||
            s.Any(c => char.IsControl(c) || c == '\u2028' || c == '\u2029' ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw Error("invalid plain text");
        return s;
    }

    private static PyDict Object(object value) => value as PyDict ?? throw Error("expected object");

    private static List<object> Items(object value, int max)
    {
        if (!(value is List<object> list) || list.Count > max) throw Error("invalid or oversized list");
        return list;
    }

    private static void CheckConfig(PyDict config)
    {
        if (config.Count > 8) throw Error("too many options");
        foreach (var pair in config)
        {
            var field = Object(pair.Value);
            Fields(field, "type", "label", "description", "default");
            if (!Regex.IsMatch(pair.Key, @"\A[a-zA-Z][A-Za-z0-9_]{0,31}\z") ||
                !(field.Get("type") is "boolean") || !(field.Get("default") is bool))
                throw Error("only boolean options are supported");
            Text(field.Get("label"), 64);
            if (field.ContainsKey("description")) Text(field.Get("description"), 160);
        }
    }

    private static string[] Requirements(PyDict spec, string owner)
    {
        if (!spec.ContainsKey("requires")) return Array.Empty<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var requires = new List<string>();
        foreach (var item in Items(spec.Get("requires"), 6))
        {
            var parts = Text(item, 96).Split('@');
            if (parts.Length != 2 || !IsCapability(parts[0]) || parts[0] == owner ||
                !Version.IsMatch(parts[1]) || !seen.Add(parts[0])) throw Error("expected a unique capability@x.y.z");
            requires.Add((string)item);
        }
        return requires.ToArray();
    }

    private static PagePresentation Page(PyDict spec, PyDict config, PyDict? values)
    {
        Fields(spec, "capability", "requires", "title", "cards");
        var cards = new List<PageCard>();
        var permanent = false;
        foreach (var item in Items(spec.Get("cards"), 8))
        {
            var row = Object(item);
            Fields(row, "title", "text", "route", "when");
            var title = Text(row.Get("title"), 64);
            var text = Text(row.Get("text"), 320);
            string? route = row.ContainsKey("route") ? Text(row.Get("route"), 32) : null;
            if (route != null && !Routes.Contains(route)) throw Error("unknown route");
            if (row.ContainsKey("when"))
            {
                var key = Text(row.Get("when"), 32);
                var field = Object(config.Get(key));
                if (!(field.Get("default") is bool initial)) throw Error("expected boolean option");
                if (!(values?.Get(key) is bool value ? value : initial)) continue;
            }
            else permanent = true;
            cards.Add(new PageCard(title, text, route));
        }
        if (!permanent) throw Error("expected an unconditional card");
        return new PagePresentation(Text(spec.Get("title"), 64), cards);
    }

    internal sealed class Definition
    {
        public string Capability = "";
        public string[] Requires = Array.Empty<string>();
        public object Value = null!;
    }

    internal static List<Definition> Read(PyDict manifest, PyDict? values = null)
    {
        var result = new List<Definition>();
        var inert = manifest.Get("runtime") is "declarative";
        if (!inert && !HasProviders(manifest))
        {
            if (Py.ListOr(manifest.Get("permissions")).OfType<string>().Any(IsCapability))
                throw Error("capability without declaration");
            return result;
        }

        var id = Text(manifest.Get("id"), 54);
        if (!PluginManifest.IsValidId(id) || id.StartsWith("tipcl.", StringComparison.Ordinal) ||
            !Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9_.\-]*[a-z0-9]\z") || !Version.IsMatch(Text(manifest.Get("version"), 26)))
            throw Error("invalid community id or version");
        var contributes = Object(manifest.Get("contributes"));
        var config = new PyDict();
        if (inert)
        {
            Fields(manifest, "id", "name", "version", "author", "description", "runtime", "permissions",
                "engines", "config", "contributes");
            Fields(contributes, "providers");
            if (manifest.ContainsKey("engines")) Fields(Object(manifest.Get("engines")), "tipcl");
            foreach (var key in new[] { "name", "author", "description" })
                if (manifest.ContainsKey(key)) Text(manifest.Get(key), key == "description" ? 320 : 80);
            if (manifest.ContainsKey("config")) CheckConfig(config = Object(manifest.Get("config")));
        }
        else
        {
            if (manifest.Get("runtime", "node") is not "node" || manifest.ContainsKey("install")
                || manifest.ContainsKey("dependencies") || manifest.ContainsKey("optionalDependencies"))
                throw Error("use a reviewed isolated Node package without installation scripts or shared objects");
#if NETFRAMEWORK
            throw Error("Node providers require the isolated Avalonia host");
#endif
        }
        var grants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Items(manifest.Get("permissions"), 24))
            if (!(p is string key) || (inert && !IsCapability(key)) || !grants.Add(key))
                throw Error("invalid or duplicate permission");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in Items(contributes.Get("providers"), 8))
        {
            var spec = Object(raw);
            var key = Text(spec.Get("capability"), 48);
            if (!IsCapability(key) || !grants.Contains(key) || !seen.Add(key))
                throw Error("unknown, ungranted or duplicate capability");
            var def = new Definition { Capability = key, Requires = Requirements(spec, key) };
            if (key == StartupUpdatePlan.Capability)
            {
                if (!inert) throw Error("startup update notices require a data-only package");
                def.Value = UpdateRules(spec, "rules");
            }
            else if (key == BusinessServices.News && !spec.ContainsKey("policy"))
            {
                if (!inert) throw Error("cached news summaries require a data-only package");
                def.Value = CachedNews(spec);
            }
            else if (key == SettingsSearchPlan.Capability)
            {
                if (!inert) throw Error("settings search requires a data-only package");
                def.Value = SettingsRules(spec, "rules");
            }
            else if (key is BusinessServices.Instances or BusinessServices.Saves)
            {
                if (!inert) throw Error("library rules require a data-only package");
                def.Value = key == BusinessServices.Instances ? InstanceRules(spec, "rules") : SaveRules(spec, "rules");
                if (def.Value is SaveIndex { HasOwnPresentation: true } && (grants.Count != 1 || def.Requires.Length != 0))
                    throw Error("expected a dedicated data-only save presentation");
            }
            else if (key == LaunchPresentation.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only launch display policy");
                def.Value = LaunchDisplayRules(spec, "rules");
            }
            else if (key == LaunchWorkflow.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only launch workflow");
                def.Value = LaunchRules(spec, "rules");
            }
            else if (key == ModpackExportPolicy.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only modpack export plan");
                def.Value = ModpackRules(spec, "rules");
            }
            else if (key == CatalogExportPlan.Capability)
            {
                if (!inert) throw Error("catalog export requires a data-only package");
                def.Value = ExportRules(spec, "rules");
            }
            else if (key == CatalogFilesPlan.Capability)
            {
                if (!inert) throw Error("catalog files require a data-only package");
                def.Value = FileRules(spec, "rules");
            }
            else if (key == MarketBrowsePlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only market ranking");
                def.Value = MarketBrowseRules(spec, "rules");
            }
            else if (key == CatalogFavoritesPlan.Capability)
            {
                if (!inert) throw Error("catalog favorites require a data-only package");
                def.Value = FavoriteRules(spec, "rules");
            }
            else if (key == LanguagePlan.Capability)
            {
                if (!inert) throw Error("language rules require a data-only package");
                def.Value = LanguageRules(spec, "rules");
            }
            else if (key == FirstRunPlan.Capability)
            {
                if (!inert) throw Error("first-run rules require a data-only package");
                def.Value = FirstRunRules(spec, "rules");
            }
            else if (key == BusinessServices.Transfer)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only transfer policy");
                def.Value = TransferRules(spec, "rules");
            }
            else if (key == BusinessServices.Catalog)
            {
                Fields(spec, "capability", "requires", "fallback");
                if (!inert || grants.Count != 1 || spec.Get("fallback") is not "no-nearest-release")
                    throw Error("expected a dedicated data-only exact-base version policy");
                def.Value = CatalogIndex.ExactBase;
            }
            else if (key == VersionBrowsePlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only version browser");
                def.Value = VersionBrowseRules(spec, "rules");
            }
            else if (key == AssetOrderPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only vanilla asset policy");
                def.Value = AssetOrderRules(spec, "rules");
            }
            else if (key == LoaderChoicePlan.Capability)
            {
                if (!inert) throw Error("loader rules require a data-only package");
                def.Value = LoaderRules(spec, "rules");
            }
            else if (key == BackupPlan.Capability)
            {
                if (!inert) throw Error("saves.backup requires a data-only package");
                def.Value = BackupRules(spec, "rules");
            }
            else if (key == RestorePlan.Capability)
            {
                if (!inert) throw Error("saves.restore requires a data-only package");
                def.Value = RestoreRules(spec, "rules");
            }
            else if (key == InstanceCopyPlan.Capability)
            {
                if (!inert) throw Error("instances.copy requires a data-only package");
                def.Value = InstanceCopyRules(spec, "rules");
            }
            else if (key == InstanceRepairPlan.Capability)
            {
                if (!inert) throw Error("instances.repair requires a data-only package");
                def.Value = InstanceRepairRules(spec, "rules");
            }
            else if (key == WorldImportPlan.Capability)
            {
                if (!inert) throw Error("saves.import requires a data-only package");
                def.Value = WorldImportRules(spec, "rules");
            }
            else if (key == DownloadSearchPolicy.Capability && !spec.ContainsKey("policy"))
            {
                if (!inert) throw Error("search rules require a data-only package");
                def.Value = SearchRules(spec, "rules");
            }
            else if (key == LaunchAccountPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only launch account plan");
                def.Value = LaunchAccountRules(spec, "rules");
            }
            else if (key == JavaRuntimePlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only Java selection plan");
                def.Value = JavaRuntimeRules(spec, "rules");
            }
            else if (key == CrashPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only crash diagnosis");
                def.Value = CrashRules(spec, "rules");
            }
            else if (key == PlaytimeFormat.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only playtime format");
                def.Value = PlaytimeFormatRules(spec, "rules");
            }
            else if (key == PlaytimePlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only playtime summary");
                def.Value = PlaytimeRules(spec, "rules");
            }
            else if (key == GameLocationPlan.Capability)
            {
                if (!inert) throw Error("game-location rules require a data-only package");
                def.Value = GameLocationRules(spec, "rules");
            }
            else if (key == AppearancePlan.Capability)
            {
                if (!inert) throw Error("appearance rules require a data-only package");
                def.Value = AppearanceRules(spec, "rules");
            }
            else if (key == WorldCopyPlan.Capability)
            {
                if (!inert) throw Error("saves.copy requires a data-only package");
                def.Value = WorldCopyRules(spec, "rules");
            }
            else if (key == WorldDatapackPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only world datapack package");
                def.Value = WorldDatapackRules(spec, "rules");
            }
            else if (key == WorldExportPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only world export package");
                def.Value = WorldExportRules(spec, "rules");
            }
            else if (key == BackupRemovalPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only backup removal package");
                def.Value = BackupRemovalRules(spec, "rules");
            }
            else if (key == WorldRemovalPlan.Capability)
            {
                if (!inert) throw Error("saves.remove requires a data-only package");
                def.Value = WorldRemovalRules(spec, "rules");
            }
            else if (key == CatalogManagementPlan.Capability)
            {
                if (!inert) throw Error("installed content management requires a data-only package");
                def.Value = ManagementRules(spec, "rules");
            }
            else if (key == GlobalModPlan.Capability)
            {
                if (!inert || grants.Count != 1) throw Error("expected a dedicated data-only global mod package");
                def.Value = GlobalModRules(spec, "rules");
            }
            else if (key.StartsWith("service.", StringComparison.Ordinal))
            {
                Fields(spec, "capability", "requires", "policy");
                def.Value = (key, spec.Get("policy")) switch
                {
                    ("service.news", "cacheOnly") => new NewsPolicy(NewsMode.CacheOnly),
                    ("service.download.search", "modrinth") => new DownloadSearchPolicy(DownloadSourceChoice.Modrinth),
                    ("service.download.search", "curseforge") => new DownloadSearchPolicy(DownloadSourceChoice.CurseForge),
                    _ => throw Error("unsupported service policy")
                };
            }
            else def.Value = Page(spec, config, values);
            result.Add(def);
        }
        if (seen.Count == 0 || grants.Where(IsCapability).Any(p => !seen.Contains(p)))
            throw Error("missing capability declaration");
        return result;
    }

    // The manifest is the entire payload. No adjacent script, nested project, link,
    // executable, copied host library or package manager metadata is needed or accepted.
    internal static void CheckPackage(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Error("links are not supported");
        if (File.Exists(path))
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count != 1 || zip.Entries[0].FullName != PluginManifest.FileName ||
                zip.Entries[0].Length > 65536) throw Error("ZIP must contain just tipcl-plugin.json at its root");
            return;
        }
        var file = Path.Combine(path, PluginManifest.FileName);
        if (Directory.EnumerateFileSystemEntries(path).Take(2).Count() != 1 || !File.Exists(file) ||
            (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || new FileInfo(file).Length > 65536)
            throw Error("folder must contain only tipcl-plugin.json");
    }
}
