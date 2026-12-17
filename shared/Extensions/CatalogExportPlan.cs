using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only the output shape is replaceable. No file, path, destination or write authority goes to a provider.</summary>
public sealed class CatalogExportPlan
{
    public const string Capability = "service.catalog.export";
    public string Kind { get; }
    public bool Available => Kind != "off";
    internal bool Remember { get; }
    private readonly bool _once;
    private readonly string _collision;
    private readonly Dictionary<string, (bool Zip, string Prefix)> _files;

    internal CatalogExportPlan(string kind, bool remember, bool once, string collision,
        Dictionary<string, (bool, string)> files)
    {
        Kind = kind;
        Remember = remember;
        _once = once;
        _collision = collision;
        _files = files;
    }

    private static readonly CatalogExportPlan Off = new("off", false, false, "", new());
    public static CatalogExportPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-export.json"),
        "c24d08de5bb0c29e674b8ba40c09ae55f717f94535735f16aeefe4af7dcffad1",
        spec => ProviderManifest.ExportRules(spec, "publisher"), Off);

    public static CatalogExportPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    internal static CatalogExportPlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new ExportError(I18nCore.Tr("导出扩展不可用，请在扩展系统中恢复或重新选择。"));
        return plan;
    }

    internal IEnumerable<object> Batch(IEnumerable<object> names) => _once ? names.Distinct() : names;

    internal (bool Zip, string Name) Choose(string kind, string name, bool directory)
    {
        var rule = _files[kind];
        bool zip = directory || rule.Zip;
        return (zip, rule.Prefix + name + (zip ? ".zip" : ""));
    }

    internal string Numbered(string name, int index)
    {
        string suffix = new[] { ".jar.disabled", ".zip.disabled", ".tar.gz" }
            .FirstOrDefault(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) ?? new PPath(name).Suffix;
        return name.Insert(name.Length - suffix.Length, _collision.Replace("{n}", index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}

public static partial class ProviderManifest
{
    internal static CatalogExportPlan ExportRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "rememberDestination", "duplicates", "collision", "files");
        if (spec.Get("rememberDestination") is not bool remember || spec.Get("duplicates") is not ("keep" or "once") ||
            spec.Get("collision") is not string collision || !Regex.IsMatch(collision, @"\A[ _(-]{1,4}\{n\}[ _)-]{0,4}\z"))
            throw Error("invalid export options");

        var files = Object(spec.Get("files"));
        var rules = new Dictionary<string, (bool, string)>(StringComparer.Ordinal);
        string[] kinds = { "mod", "datapack", "resourcepack", "shader", "world" };
        Fields(files, kinds);
        foreach (string kind in kinds)
        {
            var row = Object(files.Get(kind));
            Fields(row, "as", "prefix");
            if (row.Get("as") is not ("zip" or "copy") || kind == "world" && row.Get("as") is not "zip")
                throw Error("invalid export format");
            string prefix = row.ContainsKey("prefix") ? Text(row.Get("prefix"), 24) : "";
            if (!Regex.IsMatch(prefix, @"\A[A-Za-z0-9_-]*\z")) throw Error("invalid export prefix");
            rules.Add(kind, (row.Get("as") is "zip", prefix));
        }
        return new CatalogExportPlan(source, remember, spec.Get("duplicates") is "once", collision, rules);
    }
}
