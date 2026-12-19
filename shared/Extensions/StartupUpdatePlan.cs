using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Time windows and release notices only. The host retains update validation,
/// user consent and all network, download and restart operations.</summary>
public sealed class StartupUpdatePlan
{
    public const string Capability = "service.update.notice";
    public string Kind { get; }
    private readonly int?[] _hours;
    private readonly (string When, string Show)[] _rules;

    internal StartupUpdatePlan(string kind, int?[] hours, (string, string)[] rules)
    {
        Kind = kind;
        _hours = hours;
        _rules = rules;
    }

    internal static readonly StartupUpdatePlan Off = new("off", new int?[24], Array.Empty<(string, string)>());
    internal static readonly StartupUpdatePlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "update-notice.json"),
        "34697d0b796ec04460f19c9dbc5b3812774838889ad0b1be62ca1936708cca6a", spec => ProviderManifest.UpdateRules(spec, "publisher"), Off);

    public static StartupUpdatePlan Current(CompositionHost host) =>
        host.SafeMode ? Off : host.ResolveKeepingPending(Capability, Default, Off);

    public int? DelaySeconds(int localHour) => _hours[localHour];

    // Called only after the normal update checker accepts a newer release.
    public string Notice(string version)
    {
        // Build metadata may contain hyphens without making the release a preview.
        var release = SemVer.TryParse(version);
        bool preview = release == null ? version.Contains("-") : release.Pre.Length != 0;
        foreach (var rule in _rules)
        {
            if (rule.When == "any" || rule.When == "preview" && preview ||
                rule.When == "major" && Updater._parse(version)[0] > Updater._parse(AppInfo.APP_VERSION)[0])
                return rule.Show;
        }
        return "skip";
    }

    internal static async Task RunAsync(CompositionHost host, Task startup, Func<bool> enabled,
        Func<Task<(string Version, string Notes)>> check, Action<string> toast,
        Func<string, string, Task<bool>> confirm, Func<Task> start)
    {
        if (host.SafeMode || !enabled()) return;
        // Both GUIs can show before reviewed providers have finished loading.
        // Never fetch under an implicit default while a saved choice is pending.
        if (host.Pending.Contains(Capability))
        {
            await startup;
            if (!enabled()) return;
        }
        int stale = 0;
        void Changed(string key) { if (key == Capability) Interlocked.Exchange(ref stale, 1); }
        host.Changed += Changed;
        try
        {
            var plan = Current(host);
            if (plan.DelaySeconds(DateTime.Now.Hour) is not int delay) return;
            bool Active() => Volatile.Read(ref stale) == 0 && enabled() && ReferenceEquals(plan, Current(host));
            await Task.Delay(TimeSpan.FromSeconds(delay));
            if (!Active()) return;
            var release = await check();
            if (string.IsNullOrEmpty(release.Version) || !Active()) return;
            switch (plan.Notice(release.Version))
            {
                case "toast":
                    toast(release.Version);
                    break;
                case "confirm":
                    if (await confirm(release.Version, release.Notes) && Active()) await start();
                    break;
            }
        }
        finally { host.Changed -= Changed; }
    }
}

public static partial class ProviderManifest
{
    internal static StartupUpdatePlan UpdateRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schedule", "rules");
        var hours = new int?[24];
        foreach (var value in Items(spec.Get("schedule"), 24))
        {
            var window = Object(value);
            Fields(window, "from", "until", "delaySeconds");
            if (!(window.Get("from") is long from) || !(window.Get("until") is long until) ||
                !(window.Get("delaySeconds") is long delay) || from < 0 || from >= until || until > 24 ||
                delay < 0 || delay > 300) throw Error("invalid update window");
            for (int i = (int)from; i < until; ++i)
            {
                if (hours[i] != null) throw Error("overlapping update windows");
                hours[i] = (int)delay;
            }
        }
        var rules = new List<(string, string)>();
        foreach (var value in Items(spec.Get("rules"), 8))
        {
            var rule = Object(value);
            Fields(rule, "when", "show");
            var when = Text(rule.Get("when"), 16);
            var show = Text(rule.Get("show"), 16);
            if (when is not ("any" or "preview" or "major") || show is not ("confirm" or "toast" or "skip"))
                throw Error("unsupported update rule");
            rules.Add((when, show));
        }
        if (!hours.Any(h => h != null) || rules.Count == 0) throw Error("empty update plan");
        return new StartupUpdatePlan(source, hours, rules.ToArray());
    }
}
