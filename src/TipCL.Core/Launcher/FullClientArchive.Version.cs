using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static partial class FullClientArchive
{
    private static readonly Regex Reserved = new Regex(
        @"^(?:con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Segment(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.EndsWith(".", StringComparison.Ordinal)
            || name.EndsWith(" ", StringComparison.Ordinal) || Reserved.IsMatch(name)
            || name.IndexOfAny("\\/:*?\"<>|".ToCharArray()) >= 0 || name.Any(char.IsControl))
            throw new InvalidDataException(Text("非法文件名：", "Invalid name: ") + name);
        return name;
    }

    private static string ValidatePath(string path)
    {
        if (path.Length > 4096 || path.Count(c => c == '/') > 128) throw TooLarge();
        foreach (string part in path.Split('/')) Segment(part);
        return path;
    }

    private static PyDict Only(PyDict d, params string[] keys)
    {
        var result = new PyDict();
        foreach (string key in keys)
            if (d.Get(key) != null) result[key] = d[key];
        return result;
    }

    private static string StringValue(object value) => value as string ?? throw new InvalidDataException("JSON: string");
    private static PyDict ObjectValue(object value) => value as PyDict ?? throw new InvalidDataException("JSON: object");
    private static List<object> ArrayValue(object value) => value as List<object> ?? throw new InvalidDataException("JSON: array");

    // A later, explicitly requested Repair may use these URLs. Do not persist
    // credentials, arbitrary mirrors or local URLs from an imported client.
    private static readonly HashSet<string> RepairHosts = new HashSet<string>(Names)
    {
        "piston-data.mojang.com", "piston-meta.mojang.com", "launcher.mojang.com",
        "launchermeta.mojang.com", "libraries.minecraft.net", "resources.download.minecraft.net",
        "maven.fabricmc.net", "maven.quiltmc.org", "maven.minecraftforge.net",
        "maven.neoforged.net", "repo.maven.apache.org", "repo1.maven.org"
    };

    private static PyDict Artifact(object raw)
    {
        PyDict d = Only(ObjectValue(raw), "path", "url", "sha1", "size", "totalSize", "id");
        if (d.Has("id")) Segment(StringValue(d["id"]));
        if (d.Has("path")) d["path"] = ValidatePath(StringValue(d["path"]).Replace('\\', '/'));
        if (d.Has("url") && (!Uri.TryCreate(StringValue(d["url"]), UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
            || url.Query.Length != 0 || url.Fragment.Length != 0 || !RepairHosts.Contains(url.Host))) d.Remove("url");
        return d;
    }

    private static PyDict Library(PyDict source)
    {
        var lib = Only(source, "name", "rules", "clientreq", "natives", "extract", "sha1", "size");
        string name = StringValue(lib["name"]);
        string[] pieces = name.Split(':');
        if (pieces.Length < 3 || pieces.Length > 4 || name.Contains(";")) throw new InvalidDataException("Maven: " + name);
        foreach (string piece in pieces) Segment(piece);
        ValidatePath(Utils.MavenArtifactPath(name));
        if (lib.Has("natives"))
            foreach (var pair in ObjectValue(lib["natives"])) Segment(StringValue(pair.Value));
        if (source.Has("url")) lib["url"] = Artifact(source).Get("url", "");
        if (source.Has("downloads"))
        {
            var raw = ObjectValue(source["downloads"]);
            var downloads = new PyDict();
            if (raw.Has("artifact")) downloads["artifact"] = Artifact(raw["artifact"]);
            if (raw.Has("classifiers"))
            {
                var classifiers = new PyDict();
                foreach (var pair in ObjectValue(raw["classifiers"])) classifiers[Segment(pair.Key)] = Artifact(pair.Value);
                downloads["classifiers"] = classifiers;
            }
            lib["downloads"] = downloads;
        }
        return lib;
    }

    private static IEnumerable<string> Tokens(List<object> args)
    {
        foreach (object arg in args)
        {
            object value = arg is PyDict d ? d["value"] : arg;
            if (value is List<object> items)
                foreach (object item in items) yield return StringValue(item);
            else yield return StringValue(value);
        }
    }

    private static void CheckArgs(IEnumerable<string> args)
    {
        string previous = "";
        foreach (string token in args)
        {
            string s = token.Trim().ToLowerInvariant();
            bool credential = previous is "--accesstoken" or "--session" or "--username" or "--uuid" or "--xuid" or "--clientid";
            if (s.StartsWith("@", StringComparison.Ordinal) || s.StartsWith("-javaagent", StringComparison.Ordinal)
                || s.StartsWith("-agent", StringComparison.Ordinal) || s.StartsWith("-xx:on", StringComparison.Ordinal)
                || s == "-jar" || token.Any(char.IsControl) || (credential && !s.StartsWith("${", StringComparison.Ordinal))
                || (previous == "--gamedir" && s != "${game_directory}")
                || (previous is "-cp" or "-classpath" or "--class-path" && s != "${classpath}"))
                throw new InvalidDataException(Text("不支持自定义代理、账号或启动路径参数。", "Custom agent, account or launch path arguments are not supported."));
            previous = s;
        }
    }

    // Never import launcher preferences, hooks, processors or arbitrary top-level
    // fields. Retain the actual loader, library rules and launch metadata, not a
    // loader guessed from the ZIP name and then installed from a “latest” feed.
    private static PyDict CleanVersion(PyDict raw, string version)
    {
        if (Names.Equals(version, "tipcl") || version.Contains(";") || version != version.Trim())
            throw new InvalidDataException(version);
        var result = Only(raw, "inheritsFrom", "jar", "type", "time", "releaseTime", "mainClass",
            "assets", "javaVersion", "clientVersion", "minecraftArguments", "arguments");
        Segment(StringValue(raw["id"]));
        result["id"] = version;
        foreach (string key in new[] { "inheritsFrom", "jar", "assets" })
            if (result.Has(key)) Segment(StringValue(result[key]));
        if (result.Has("mainClass"))
        {
            if (!Regex.IsMatch(StringValue(result["mainClass"]), @"^[a-zA-Z_$][\w$]*(\.[\w$]+)+\z"))
                throw new InvalidDataException("mainClass");
        }
        else if (!result.Has("inheritsFrom")) throw new InvalidDataException("mainClass / inheritsFrom");
        if (result.Has("arguments"))
        {
            var args = Only(ObjectValue(result["arguments"]), "jvm", "game");
            foreach (var pair in args) CheckArgs(Tokens(ArrayValue(pair.Value)));
            result["arguments"] = args;
        }
        if (result.Has("minecraftArguments"))
            CheckArgs(ArgSplit.ShlexSplit(StringValue(result["minecraftArguments"]), escape: false));
        if (raw.Has("downloads") && ObjectValue(raw["downloads"]).Get("client") is PyDict client)
            result["downloads"] = PyDict.Of("client", Artifact(client));
        if (raw.Has("assetIndex"))
        {
            PyDict index = Artifact(raw["assetIndex"]);
            if (!index.Has("id")) throw new InvalidDataException("assetIndex.id");
            result["assetIndex"] = index;
        }
        if (raw.Has("libraries"))
            result["libraries"] = ArrayValue(raw["libraries"]).Select(x => (object)Library(ObjectValue(x))).ToList();
        return result;
    }

    internal static string LoaderOf(PyDict? json)
    {
        if (json == null) return "";
        string data = Py.S(json.Get("mainClass")) + "\n" +
            string.Join("\n", Installer.Libs(json).Select(lib => Py.S(lib["name"])));
        if (data.Contains("net.neoforged")) return "NeoForge";
        if (data.Contains("org.quiltmc")) return "Quilt";
        if (data.Contains("net.fabricmc")) return "Fabric";
        if (data.Contains("net.minecraftforge") || data.Contains("cpw.mods.")) return "Forge";
        if (data.Contains("optifine")) return "OptiFine";
        if (data.Contains("liteloader")) return "LiteLoader";
        return "";
    }

    internal static string MinecraftOf(PyDict d)
    {
        foreach (string field in new[] { "clientVersion", "inheritsFrom", "jar", "id" })
            if (d.Get(field) is string text && Manifest.LooksLikeMinecraftVersion(text)) return text;
        if (d.Get("arguments") is PyDict args && args["game"] is List<object> game)
        {
            int i = game.IndexOf("--fml.mcVersion");
            if (i >= 0 && i + 1 < game.Count && game[i + 1] is string mc) return mc;
        }
        foreach (var lib in Installer.Libs(d))
        {
            string name = Py.S(lib["name"]);
            if (name.StartsWith("net.fabricmc:intermediary:", StringComparison.Ordinal)
                || name.StartsWith("net.minecraftforge:forge:", StringComparison.Ordinal))
                return name.Split(':')[2].Split('-')[0];
        }
        return "";
    }
}
