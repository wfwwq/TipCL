using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Archive choices only. The host retains inputs, output path, format, consent and all writes.</summary>
public sealed class ModpackExportPolicy
{
    public const string Capability = "service.modpack.export";
    public string Kind { get; }
    internal readonly struct Rule
    {
        internal readonly CompressionLevel Compression;
        internal readonly bool BundleJars;
        private readonly string[] _overrides;

        internal Rule(CompressionLevel compression, bool bundleJars, string[] overrides)
        {
            Compression = compression;
            BundleJars = bundleJars;
            _overrides = overrides;
        }

        internal bool Includes(string folder) => _overrides.Contains(folder, StringComparer.Ordinal);
    }

    private readonly Rule _mrpack, _curseforge;
    internal ModpackExportPolicy(string kind, Rule mrpack, Rule curseforge)
    {
        Kind = kind;
        _mrpack = mrpack;
        _curseforge = curseforge;
    }

    private static readonly ModpackExportPolicy Off = new("off", default, default);
    public static ModpackExportPolicy Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "modpack-export.json"),
        "b8305901878b6ff846673db8378a452ffd1e12407f5c37787240788dd7751e0d", spec => ProviderManifest.ModpackRules(spec, "publisher"), Off);
    public static ModpackExportPolicy Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    internal static ModpackExportPolicy Require(CompositionHost host)
    {
        var selected = Current(host);
        if (selected.Kind == "off")
            throw new ModpackError(I18nCore.Tr("整合包导出扩展不可用，请恢复或重新选择。"));
        return selected;
    }

    internal Rule For(string format) => format == "curseforge" ? _curseforge : _mrpack;
}

public static partial class ProviderManifest
{
    internal static ModpackExportPolicy ModpackRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "mrpack", "curseforge");
        if (spec.Get("capability") is not ModpackExportPolicy.Capability) throw Error("wrong modpack export capability");

        static ModpackExportPolicy.Rule Format(object payload)
        {
            var data = Object(payload);
            Fields(data, "compression", "overrides", "bundleJars");
            var compression = data.Get("compression") switch
            {
                "optimal" => CompressionLevel.Optimal,
                "fast" => CompressionLevel.Fastest,
                "store" => CompressionLevel.NoCompression,
                _ => throw Error("unknown archive compression")
            };
            var dirs = Items(data.Get("overrides"), 4);
            if (dirs.Any(x => x is not ("config" or "resourcepacks" or "shaderpacks" or "datapacks")) ||
                dirs.Distinct().Count() != dirs.Count || data.Get("bundleJars") is not bool bundle)
                throw Error("invalid modpack archive selection");
            return new ModpackExportPolicy.Rule(compression, bundle, dirs.Cast<string>().ToArray());
        }

        return new ModpackExportPolicy(kind, Format(spec.Get("mrpack")), Format(spec.Get("curseforge")));
    }
}
