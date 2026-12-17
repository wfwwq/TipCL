using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only file class and length inform compression. Every non-transient file must still be copied.</summary>
internal sealed class BackupPlan
{
    internal const string Capability = "service.saves.backup";
    private static readonly BackupPlan Rescue = new("rescue", CompressionLevel.Fastest, Array.Empty<Rule>());
    internal static readonly BackupPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "save-backup.json"),
        "f797146ea699fdfa36e46502bb2b66c2b8083a1c02a86ac99645526c0309196f", spec => ProviderManifest.BackupRules(spec, "publisher"), Rescue);
    internal static BackupPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);

    internal readonly struct Rule
    {
        internal readonly string Kind;
        internal readonly long Minimum;
        internal readonly CompressionLevel Level;
        internal Rule(string kind, long minimum, CompressionLevel level) => (Kind, Minimum, Level) = (kind, minimum, level);
    }

    internal string Kind { get; }
    private readonly CompressionLevel _default;
    private readonly Rule[] _rules;
    internal BackupPlan(string kind, CompressionLevel level, Rule[] rules) => (Kind, _default, _rules) = (kind, level, rules);

    internal CompressionLevel Compression(string category, long bytes)
    {
        foreach (var rule in _rules)
            if (category == rule.Kind && bytes >= rule.Minimum) return rule.Level;
        return _default;
    }
}

/// <summary>Cannot supply a directory, request overwrite, skip safety backup, or weaken ZIP validation.</summary>
internal sealed class RestorePlan
{
    internal const string Capability = "service.saves.restore";
    private static readonly RestorePlan Rescue = new("rescue", "Recovery", "any", true);
    internal static readonly RestorePlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "save-restore.json"),
        "02337d400eab7dc367cd31d8c142e84f74106e7d256757ecf76300388b061b89", spec => ProviderManifest.RestoreRules(spec, "publisher"), Rescue);
    internal static RestorePlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);

    internal string Kind { get; }
    private readonly string _suffix, _require;
    private readonly bool _copyOnly, _preferCopy;
    internal RestorePlan(string kind, string suffix, string require, bool copyOnly, bool preferCopy = false) =>
        (Kind, _suffix, _require, _copyOnly, _preferCopy) = (kind, suffix, require, copyOnly, preferCopy);

    internal string CopySuffix(int n) => "-" + _suffix + (n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture));

    // Community rules may restrict the original host behavior, never restore
    // overwrite when the trusted, physically removable rule is unavailable.
    internal bool AllowsOverwrite => !_copyOnly && (Kind == "publisher" ||
        (Kind == "rules" && Default.Kind == "publisher" && !Default._copyOnly));

    internal (bool Allowed, bool Suggested) OverwriteOptions
    {
        get
        {
            bool allowed = AllowsOverwrite;
            return (allowed, allowed && !_preferCopy);
        }
    }

    internal void CheckChoice(bool overwrite)
    {
        if (overwrite && !AllowsOverwrite)
            throw new SaveError(I18nCore.Tr("当前还原规则只允许恢复为副本，请取消覆盖或在扩展管理中重新选择规则。"));
    }

    internal void CheckWorld(bool looksLikeWorld, bool level)
    {
        if ((_require == "world" && !looksLikeWorld) || (_require == "level" && !level))
            throw new SaveError(I18nCore.Tr("备份不符合所选还原规则，原存档未更改。"));
    }
}

public static partial class ProviderManifest
{
    internal static BackupPlan BackupRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "compression", "rules");
        if (spec.Get("capability") is not BackupPlan.Capability) throw Error("invalid backup capability");
        static CompressionLevel Level(object name) => name switch
        {
            "optimal" => CompressionLevel.Optimal,
            "fast" => CompressionLevel.Fastest,
            "store" => CompressionLevel.NoCompression,
            _ => throw Error("invalid backup compression")
        };
        var rules = new List<BackupPlan.Rule>();
        foreach (object item in Items(spec.Get("rules"), 16))
        {
            var row = Object(item);
            Fields(row, "kind", "minBytes", "compression");
            if (row.Get("kind") is not ("region" or "media" or "archive" or "other") ||
                row.Get("minBytes") is not long size || size < 0 || size > (1L << 36))
                throw Error("invalid backup rule");
            rules.Add(new BackupPlan.Rule((string)row["kind"], size, Level(row.Get("compression"))));
        }
        return new BackupPlan(source, Level(spec.Get("compression")), rules.ToArray());
    }

    internal static RestorePlan RestoreRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "copySuffix", "require", "copyOnly", "preferCopy");
        string suffix = Text(spec.Get("copySuffix"), 16);
        if (spec.Get("capability") is not RestorePlan.Capability ||
            spec.Get("require") is not ("any" or "world" or "level") ||
            spec.Get("copyOnly") is not bool copyOnly || !suffix.All(char.IsLetterOrDigit) ||
            (spec.ContainsKey("preferCopy") && spec.Get("preferCopy") is not bool))
            throw Error("invalid restore rules");
        return new RestorePlan(source, suffix, (string)spec["require"], copyOnly, spec.Get("preferCopy") is true);
    }
}
