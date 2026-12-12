using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.IO;
namespace TipCL.Core.Plugins;
public static class PluginLauncherCatalog
{
    internal static readonly Dictionary<string, string[]> Parameters = new(StringComparer.Ordinal)
    {
        ["extension_capabilities"] = Array.Empty<string>(),
        ["get_instances"] = Array.Empty<string>(),
        ["create_instance"] = new string[] { "name" },
        ["delete_instance"] = new string[] { "name" },
        ["rename_instance"] = new string[] { "name", "new_name" },
        ["get_installed_versions"] = new string[] { "instance", "include_hidden" },
        ["get_version_rows"] = new string[] { "include_hidden", "instance" },
        ["install_game"] = new string[] { "version", "loader", "loader_version", "instance", "extra" },
        ["uninstall_version"] = new string[] { "spec" },
        ["get_installed_mod_entries"] = new string[] { "instance", "version" },
        ["enable_mod"] = new string[] { "instance", "filename", "version" },
        ["disable_mod"] = new string[] { "instance", "filename", "version" },
        ["delete_mod"] = new string[] { "instance", "filename", "version" },
        ["search_mods"] = new string[] { "query", "source", "extra" },
        ["search_modpacks"] = new string[] { "query", "source", "extra" },
        ["search_resourcepacks"] = new string[] { "query", "source", "extra" },
        ["search_shaders"] = new string[] { "query", "source", "extra" },
        ["install_mod"] = new string[] { "name", "instance", "extra" },
        ["install_resourcepack"] = new string[] { "name", "instance", "extra" },
        ["install_shader"] = new string[] { "name", "instance", "extra" },
        ["install_modpack"] = new string[] { "name", "source", "extra", "instance" },
        ["get_installed_resourcepacks"] = new string[] { "instance", "version" },
        ["get_installed_shaders"] = new string[] { "instance", "version" },
        ["delete_resourcepack"] = new string[] { "instance", "filename", "version" },
        ["delete_shader"] = new string[] { "instance", "filename", "version" },
        ["list_saves"] = new string[] { "instance", "version" },
        ["backup_save"] = new string[] { "instance", "name", "version" },
        ["list_save_backups"] = new string[] { "instance", "name", "version" },
        ["restore_save_backup"] = new string[] { "instance", "backup_name", "version", "overwrite" },
        ["delete_save_backup"] = new string[] { "instance", "backup_name", "version" },
        ["delete_save"] = new string[] { "instance", "name", "version" },
        ["get_version_settings"] = new string[] { "instance", "version" },
        ["save_version_settings"] = new string[] { "instance", "version", "data" },
        ["get_setting"] = new string[] { "key", "default" },
        ["cancel_task"] = new string[] { "task_id" },
        ["wait_task"] = new string[] { "task_id", "timeout", "cancelled" },
        ["list_loader_versions"] = new string[] { "mc_version", "loader" },
        ["list_instances"] = Array.Empty<string>(),
        ["get_instance"] = new string[] { "name" },
        ["list_versions"] = new string[] { "instance" },
        ["mods_list"] = new string[] { "instance", "version" },
        ["scan_official_versions"] = Array.Empty<string>(),
        ["launch_game"] = new string[] { "instance", "version" },
    };
    public static bool Supports(string method) => method != null && Parameters.ContainsKey(method);
    public static PyDict Capabilities()
        => PyDict.Of("sdkVersion", "2.0", "launcherMethods", Parameters.Keys.OrderBy(x => x).Cast<object>().ToList(),
            "nativeDotnetUi", false, "hostModes", new[] { "shared", "isolated" }, "migration", false,
            "lockedNpm", true, "explicitEnable", true, "confirmWrites", true,
            "crossProcessServices", false);

    internal static bool IsTaskSource(string method) => method is
        "install_game" or "install_mod" or "install_shader" or "install_resourcepack" or "install_modpack" or "backup_save";

    internal static bool Writes(string method) => IsTaskSource(method) || method is
        "create_instance" or "rename_instance" or "delete_instance" or "launch_game" or "uninstall_version"
        or "enable_mod" or "disable_mod" or "delete_mod" or "delete_resourcepack" or "delete_shader"
        or "restore_save_backup" or "delete_save_backup" or "delete_save" or "save_version_settings" or "cancel_task";

    private static bool AllowedVersionField(string key) => key is "memory_mb" or "hidden" or "isolation";
    private static bool PlainText(string value) => value.Length <= 200 && !value.Any(c =>
        char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
    private static bool Leaf(string value) => PlainText(value) && value.Length > 0 && value != "." && !value.Contains("..")
        && !value.Contains('/') && !value.Contains('\\') && !value.Contains(':') && !value.EndsWith('.') && value == value.Trim();
    private static bool ProjectId(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9_-][A-Za-z0-9._+-]{0,119}\z") && Leaf(value);
    private static bool CatalogSource(string value) => value.ToLowerInvariant() is "modrinth" or "curseforge";
    private static bool AllowedExtra(string method, string key, object value)
    {
        if (method == "install_game") return false; // loaders use the explicit top-level fields
        if (method.StartsWith("search_", StringComparison.Ordinal))
        {
            if (key is "offset" or "limit") return value is long i && i is >= 0 and <= 100;
            return key is "loader" or "mc_version" or "game_version" or "sort" or "category"
                && value is string term && ProjectId(term);
        }
        return key switch
        {
            "source" => value is string source && CatalogSource(source),
            "instance" => method == "install_modpack" && value is string target && Leaf(target),
            "id" or "file_id" => (value is long number && number > 0) || (value is string id && ProjectId(id)),
            "version" or "slug" or "version_id" or "game_version" or "mc_version" or "loader"
                => value is string text && ProjectId(text),
            _ => false
        };
    }

    // Never forward a free-form argument bag into IApi. In particular, no arbitrary
    // local paths, download URLs, command hooks, JVM flags or credential settings.
    public static void Validate(string method, PyDict args)
    {
        if (!Parameters.TryGetValue(method, out var keys)) throw new PluginRpcException("unsupported_method", method);
        static void Reject(string key) => throw new PluginRpcException("invalid_args", "Unsupported extension argument: " + key);
        foreach (var pair in args)
        {
            var (key, value) = (pair.Key, pair.Value);
            if (method == "list_loader_versions" && key == "mc") key = "mc_version";
            if (!keys.Contains(key)) Reject(key);
            if (value == null) continue;
            bool valid = key switch
            {
                "extra" => value is PyDict options && options.Count <= 12 && options.All(f => AllowedExtra(method, f.Key, f.Value)),
                "data" => value is PyDict settings && settings.Count is > 0 and <= 2 && settings.All(f => f.Key switch
                {
                    "hidden" => f.Value is bool,
                    "memory_mb" => f.Value is long mem && mem is >= 512 and <= 32768,
                    _ => false
                }),
                "key" => value is "lang" or "ui_dark" or "allow_multi_instance" or "memory_mb",
                "default" => value is bool or long || (value is string fallback && PlainText(fallback)),
                "overwrite" or "include_hidden" => value is bool,
                "timeout" => value is long limit && limit is >= 1 and <= 30,
                "query" => value is string query && PlainText(query),
                "spec" => value is string spec && spec.Split(" / ") is { Length: 1 or 2 } parts && parts.All(Leaf),
                "name" when method.StartsWith("install_", StringComparison.Ordinal)
                    => value is string project && ProjectId(project) && !File.Exists(project),
                "source" => value is string source && CatalogSource(source),
                "instance" or "version" or "loader" or "loader_version" or "mc_version" =>
                    value is string text && (text.Length == 0 || Leaf(text)),
                "name" or "filename" or "new_name" or "task_id" or "backup_name" => value is string leaf && Leaf(leaf),
                _ => false
            };
            if (!valid) Reject(key);
        }
        if (method is "get_setting" && !args.ContainsKey("key")) Reject("key");
        if (method is "wait_task" or "cancel_task" && !Py.Truthy(args.Get("task_id"))) Reject("task_id");
        if (method == "wait_task" && args.Get("timeout") == null) args["timeout"] = 10L;
        if (method is "get_version_settings" or "save_version_settings" or "install_game" && !Py.Truthy(args.Get("version")))
            Reject("version");
        if (method == "save_version_settings" && args.Get("data") == null) Reject("data");
        if (method.StartsWith("install_", StringComparison.Ordinal) && method != "install_game" && !Py.Truthy(args.Get("name")))
            Reject("name");
        if (method == "install_modpack" && args.Get("extra") is PyDict extra && extra.ContainsKey("instance") && args.ContainsKey("instance"))
            Reject("instance");
    }

    public static object PublicResult(string method, object value)
    {
        if (method == "get_setting") return value is bool or int or long or string ? value : null;
        if (method is not ("get_version_settings" or "save_version_settings")) return value;
        var result = new PyDict();
        if (value is PyDict settings)
            foreach (var pair in settings)
                if (AllowedVersionField(pair.Key) && pair.Value is null or bool or long or int or string)
                    result[pair.Key] = pair.Value;
        return result;
    }
}
