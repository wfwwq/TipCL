using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only trusted pages and explicit, optional presets. A package never sees a user's
/// directory, credentials or choices; hidden pages cannot submit settings.</summary>
public sealed class FirstRunPlan
{
    public const string Capability = "service.first.run";
    public string Kind { get; }
    public bool Available => Kind != "off";
    private readonly string[] _initial, _revisit;
    public IReadOnlyList<(int Memory, string Isolation)> Presets { get; }

    internal FirstRunPlan(string kind, string[] initial, string[] revisit, (int, string)[] presets)
    {
        Kind = kind;
        _initial = initial;
        _revisit = revisit;
        Presets = Array.AsReadOnly(presets);
    }

    private static readonly FirstRunPlan Off = new("off", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<(int, string)>());
    internal static readonly FirstRunPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "first-run.json"),
        "259c99ff32b841ba5c8be34e999fd4c3c4c6c008d4ca75951c87c5656bcbdebb", spec => ProviderManifest.FirstRunRules(spec, "publisher"), Off);

    public static FirstRunPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    public string[] Steps(bool initial, bool supportsImport) =>
        (initial ? _initial : _revisit).Where(step => supportsImport || step != "import").ToArray();

    public static string Label(string step) => step switch
    {
        "directory" => I18nCore.Tr("游戏目录") + " · " + I18nCore.Tr("文件下载源"),
        "runtime" => I18nCore.Tr("默认内存") + " · " + I18nCore.Tr("新版本默认隔离"),
        "import" => I18nCore.Tr("从其他启动器导入"),
        "ai" => I18nCore.Tr("AI 模型与 API Key（可以先留空）"),
        "tips" => I18nCore.Tr("提示"),
        _ => throw new ArgumentException(nameof(step))
    };

    public static string Hint(string step) => I18nCore.Tr(step switch
    {
        "overview" => "这些以后都能在设置里改；不想现在弄就点「跳过向导」。",
        "directory" => "版本都会装在这个目录里；下载源决定从哪儿拉文件。",
        "runtime" => "这两项只影响以后新建的版本，已经装好的不受影响。",
        "import" => "可直接接入旧启动器的实例，也可只复制模组与世界；这一步可以跳过。",
        "ai" => "想用自己的 AI 就填这两格；不想弄就留空，不影响后面的步骤。",
        "tips" => "最后几句，都是容易错过的地方。",
        _ => throw new ArgumentException(nameof(step))
    });

    public Dictionary<string, object> Settings(bool initial, string source, int memory, string isolation)
    {
        var steps = initial ? _initial : _revisit;
        var data = new Dictionary<string, object> { ["first_run"] = false };
        if (steps.Contains("directory")) data["download_source"] = source;
        if (steps.Contains("runtime"))
        {
            data["default_memory_mb"] = memory;
            data["default_isolation"] = isolation;
        }
        return data;
    }

    // Revocation is different from pressing Skip: do not mark onboarding complete in that case.
    public async Task<bool?> DecisionAsync(CompositionHost host, Task<bool> clicked, Task? closed = null)
    {
        var stale = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(string key) { if (key == Capability) stale.TrySetResult(true); }
        host.Changed += Changed;
        try
        {
            if (!Available || !ReferenceEquals(this, Current(host))) return null;
            var winner = await Task.WhenAny(clicked, closed ?? clicked, stale.Task);
            if (stale.Task.IsCompleted || !ReferenceEquals(this, Current(host))) return null;
            return winner == clicked && await clicked;
        }
        finally { host.Changed -= Changed; }
    }
}

public static partial class ProviderManifest
{
    internal static FirstRunPlan FirstRunRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "initial", "revisit", "presets");
        string[] Steps(string name)
        {
            var steps = Items(spec.Get(name), 5).Select(value => Text(value, 12)).ToArray();
            if (steps.Distinct().Count() != steps.Length ||
                !steps.Any(id => id is "runtime" or "directory") ||
                steps.Any(id => id is not ("directory" or "runtime" or "import" or "ai" or "tips")))
                throw Error("invalid onboarding steps");
            return steps;
        }

        var presets = new List<(int, string)>();
        foreach (var option in Items(spec.Get("presets"), 3))
        {
            var preset = Object(option);
            Fields(preset, "memory", "isolation");
            var isolation = Text(preset.Get("isolation"), 8);
            if (!(preset.Get("memory") is long memory) || memory < 512 || memory > 32768 ||
                memory % 256 != 0 || isolation is not ("all" or "mods" or "saves" or "none") ||
                presets.Contains(((int)memory, isolation)))
                throw Error("invalid onboarding preset");
            presets.Add(((int)memory, isolation));
        }
        return new FirstRunPlan(source, Steps("initial"), Steps("revisit"), presets.ToArray());
    }
}
