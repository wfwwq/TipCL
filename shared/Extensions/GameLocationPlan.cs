using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only the user can name a destination. A package may narrow admissible
/// destinations and order the details in the trusted confirmation dialog.</summary>
public sealed class GameLocationPlan
{
    public const string Capability = "service.game.location";
    public string Kind { get; }
    public bool Available => Kind != "off";
    private readonly bool _relative, _create;
    private readonly string[] _details;

    internal GameLocationPlan(string kind, bool relative, bool create, string[] details)
    {
        Kind = kind;
        _relative = relative;
        _create = create;
        _details = details;
    }

    private static readonly GameLocationPlan Off = new("off", false, false, Array.Empty<string>());
    internal static readonly GameLocationPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "game-location.json"),
        "ad480e79be1624638d118323b450792533312d46ccf2a6fe92d5df503583b867", spec => ProviderManifest.GameLocationRules(spec, "publisher"), Off);

    public static GameLocationPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    // No directory scans, probes or configuration reads. The picker may preview a path
    // that does not yet exist and the user can decline without creating anything.
    internal (string Stored, string Full, bool Exists) Resolve(string requested)
    {
        if (!Available) throw new InstanceError(I18nCore.Tr("区块不可用"));
        if (string.IsNullOrWhiteSpace(requested)) throw new InstanceError(I18nCore.Tr("游戏目录无效"));
        if (requested == "~" || requested.StartsWith("~/", StringComparison.Ordinal) ||
            requested.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home)) throw new InstanceError(I18nCore.Tr("游戏目录无效"));
            requested = home + requested.Substring(1);
        }
        var path = new PPath(requested);
        if (!_relative && !path.IsAbsolute) throw new InstanceError(I18nCore.Tr("请使用绝对路径"));
        string full = PPath.Abs(path.IsAbsolute ? path.ToString() : PPath.Join(Utils.ROOT, requested));
        bool exists = Directory.Exists(full);
        if (!exists && (!_create || File.Exists(full)))
            throw new InstanceError(I18nCore.Tr("游戏目录无效") + ": " + full);
        string stored = path.IsAbsolute ? path.ToString() : requested;
        // The legacy config loader interprets this old relative key as a request to migrate.
        if (Py.Strip(stored) == "instances") stored = full;
        return (stored, full, exists);
    }

    public string Preview(string requested, string current, bool libraries, bool assets)
    {
        var target = Resolve(requested);
        string shared = PPath.Join(Utils.ROOT, "shared");
        string heading = target.Exists ? I18nCore.Tr("游戏目录") : I18nCore.Tr("创建") + " · " + I18nCore.Tr("游戏目录");
        var rows = new List<string> { heading + ": " + target.Full };
        foreach (string item in _details)
        {
            rows.Add(item switch
            {
                "current" => "← " + current,
                "versions" => "versions: " + PPath.Join(target.Full, "versions"),
                "libraries" => "libraries: " + PPath.Join(libraries ? shared : target.Full, "libraries"),
                "assets" => "assets: " + PPath.Join(assets ? shared : target.Full, "assets"),
                _ => throw new ArgumentException(nameof(item))
            });
        }
        return string.Join(Environment.NewLine, rows);
    }

    // Called only by the commit path. Existing-only plans never recreate a vanished directory.
    internal string Prepare(string requested)
    {
        var target = Resolve(requested);
        try
        {
            if (!target.Exists) Directory.CreateDirectory(target.Full);
            string probe = Path.Combine(target.Full, ".tipcl-write-" + Guid.NewGuid().ToString("N"));
            using var output = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            output.WriteByte(1);
            output.Flush();
            return target.Stored;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new InstanceError(Py.Fmt(I18nCore.Tr("游戏目录不可写: {0}"), target.Full) + "\n" + Py.ExcStr(ex));
        }
    }
}

public static partial class ProviderManifest
{
    internal static GameLocationPlan GameLocationRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "relative", "create", "details");
        var details = Items(spec.Get("details"), 4).Select(value => Text(value, 12)).ToArray();
        if (!(spec.Get("relative") is bool relative) || !(spec.Get("create") is bool create) ||
            details.Distinct().Count() != details.Length ||
            details.Any(id => id is not ("current" or "versions" or "libraries" or "assets")))
            throw Error("invalid game location rules");
        return new GameLocationPlan(source, relative, create, details);
    }
}
