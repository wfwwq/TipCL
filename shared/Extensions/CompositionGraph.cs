#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>No implementation objects, plugin paths, grants or settings escape in discovery.</summary>
public sealed class CompositionEntry
{
    public string Capability { get; }
    public string Provider { get; }
    public string Version { get; }
    public bool IsDefault { get; }
    public bool IsAdapter { get; }
    public bool Selected { get; }
    public IReadOnlyList<string> Requires { get; }

    internal CompositionEntry(CompositionOffer offer, bool selected)
    {
        Capability = offer.Capability;
        Provider = offer.Provider;
        Version = offer.Version;
        IsDefault = offer.IsDefault;
        IsAdapter = offer.IsAdapter;
        Selected = selected;
        Requires = Array.AsReadOnly(offer.Requires);
    }
}

// Internal registration manifest. Only trusted host code can create an offer.
// Dependencies are capability names, optionally pinned to an exact version.
internal sealed class CompositionOffer
{
    internal readonly string Capability;
    internal readonly string Provider;
    internal readonly string Version;
    internal readonly bool IsDefault;
    internal readonly bool IsAdapter;
    internal readonly Type Contract;
    internal readonly object Value;
    internal readonly string[] Requires;
    internal readonly Dictionary<string, string?> Dependencies = new Dictionary<string, string?>(StringComparer.Ordinal);

    internal CompositionOffer(string capability, string provider, Type contract, object value,
        string version, string[]? requires, bool isDefault, bool isAdapter)
    {
        Capability = CompositionProfile.Id(capability);
        Provider = CompositionProfile.Id(provider);
        Version = CompositionProfile.Version(version);
        Contract = contract;
        Value = value ?? throw new ArgumentNullException(nameof(value));
        IsDefault = isDefault;
        IsAdapter = isAdapter;
        if (provider.StartsWith("community.", StringComparison.Ordinal) != isAdapter)
            throw new InvalidOperationException("Invalid provider namespace.");
        if ((requires?.Length ?? 0) > 32) throw new InvalidOperationException("Too many composition dependencies.");
        Requires = requires?.ToArray() ?? Array.Empty<string>();
        foreach (var item in Requires)
        {
            string key = CompositionProfile.Reference(item, out var pin);
            if (key == capability || Dependencies.ContainsKey(key))
                throw new InvalidOperationException("Self or duplicate dependency: " + key);
            Dependencies.Add(key, pin);
        }
    }

    internal bool Matches(string choice) =>
        CompositionProfile.Reference(choice, out var pin) == Provider && (pin == null || pin == Version);
}

/// <summary>
/// Pure planning: no activation, callbacks, IO or mutation of the old graph.
/// The fallback graph must itself be acyclic. A temporarily absent dependency
/// deactivates the affected offer, not unrelated branches or the user's choice.
/// </summary>
internal sealed class CompositionGraph
{
    internal readonly Dictionary<string, CompositionOffer> Active = new Dictionary<string, CompositionOffer>(StringComparer.Ordinal);
    internal readonly List<string> Order = new List<string>();
    internal IReadOnlyList<string> Pending { get; private set; } = Array.Empty<string>();

    // Evaluate the whole set as if it were selected. A headless host may not
    // have registered UI defaults yet. Probe the candidate as a graph root,
    // never as an actual default: it remains dormant in Plan until the host
    // claims its surface. Dependencies still must be present and compatible.
    internal static void ValidateAdapters(List<CompositionOffer> items, CompositionProfile profile,
        IEnumerable<CompositionOffer> additions)
    {
        var preferred = Plan(items, profile, strict: false).Active;
        foreach (var offer in additions) preferred[offer.Capability] = offer;
        var defaults = items.Where(o => o.IsDefault).ToDictionary(o => o.Capability, StringComparer.Ordinal);
        Build(preferred, defaults, strict: true);
    }

    internal static CompositionGraph Plan(List<CompositionOffer> offers, CompositionProfile profile, bool strict)
    {
        var defaults = offers.Where(o => o.IsDefault).ToDictionary(o => o.Capability, StringComparer.Ordinal);
        var choices = profile.Choices();
        var preferred = new Dictionary<string, CompositionOffer>(defaults, StringComparer.Ordinal);
        foreach (var candidate in offers)
            if (defaults.ContainsKey(candidate.Capability) && choices.TryGetValue(candidate.Capability, out var selected)
                && candidate.Matches(selected)) preferred[candidate.Capability] = candidate;

        // Committing a dormant cycle in defaults would leave us without a safe
        // last resort when an adapter is later disabled.
        var baseline = Build(defaults, defaults, strict: false);
        CompositionGraph plan;
        try
        {
            plan = choices.Count == 0 ? baseline : Build(preferred, defaults, strict);
            if (baseline.Order.Any(key => !plan.Active.ContainsKey(key)))
                throw new InvalidOperationException("A selection would remove a default capability.");
        }
        catch (InvalidOperationException) when (!strict)
        {
            // An obsolete profile must never prevent the trusted shell starting
            // or reset unrelated choices (including a busy service).
            plan = RecoverIndependentGroups(preferred, defaults, baseline);
        }

        string[] pending = choices.Where(pair => !plan.Active.TryGetValue(pair.Key, out var live) || !live.Matches(pair.Value))
            .Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        if (strict && pending.Length > 0) throw new InvalidOperationException("Provider not available: " + pending[0]);
        plan.Pending = Array.AsReadOnly(pending);
        return plan;
    }

    // Slow path for a stale on-disk combination or a dependency which changed
    // during revocation. Include fallback edges so a group is self-contained.
    private static CompositionGraph RecoverIndependentGroups(Dictionary<string, CompositionOffer> preferred,
        Dictionary<string, CompositionOffer> defaults, CompositionGraph baseline)
    {
        var neighbours = defaults.Keys.ToDictionary(k => k, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var offer in preferred.Values.Concat(defaults.Values))
            foreach (var dep in offer.Dependencies.Keys)
                if (neighbours.TryGetValue(dep, out var related))
                {
                    related.Add(offer.Capability);
                    neighbours[offer.Capability].Add(dep);
                }

        var recovered = new CompositionGraph();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in preferred.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!seen.Add(start)) continue;
            var keys = new List<string> { start };
            for (int i = 0; i < keys.Count; ++i)
                foreach (var key in neighbours[keys[i]])
                    if (seen.Add(key)) keys.Add(key);
            var group = keys.ToDictionary(k => k, k => preferred[k], StringComparer.Ordinal);
            CompositionGraph chosen;
            try
            {
                chosen = Build(group, defaults, strict: false);
                if (keys.Any(k => baseline.Active.ContainsKey(k) && !chosen.Active.ContainsKey(k))) chosen = baseline;
            }
            catch (InvalidOperationException) { chosen = baseline; }
            foreach (var key in chosen.Order.Where(group.ContainsKey))
            {
                recovered.Order.Add(key);
                recovered.Active.Add(key, chosen.Active[key]);
            }
        }
        return recovered;
    }

    private static CompositionGraph Build(Dictionary<string, CompositionOffer> preferred,
        Dictionary<string, CompositionOffer> defaults, bool strict)
    {
        var plan = new CompositionGraph();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<string>(StringComparer.Ordinal);

        bool Satisfied(CompositionOffer offer)
        {
            bool ready = true;
            foreach (var dep in offer.Dependencies)
            {
                Visit(dep.Key);
                if (!plan.Active.TryGetValue(dep.Key, out var active) || (dep.Value != null && active.Version != dep.Value))
                    ready = false;
            }
            return ready;
        }

        void Visit(string key)
        {
            if (finished.Contains(key) || !preferred.TryGetValue(key, out var current)) return;
            if (!visiting.Add(key)) throw new InvalidOperationException("Composition dependency cycle: " + key);
            if (!Satisfied(current))
            {
                if (strict) throw new InvalidOperationException("Unsatisfied composition dependency: " + key);
                if (current.IsDefault || !Satisfied(current = defaults[key])) current = null;
            }
            if (current != null)
            {
                plan.Active.Add(key, current);
                plan.Order.Add(key);
            }
            visiting.Remove(key);
            finished.Add(key);
        }

        foreach (var key in preferred.Keys.OrderBy(k => k, StringComparer.Ordinal)) Visit(key);
        return plan;
    }

    // Retire old effects in reverse order, acquire new ones dependency first.
    // An implementation consuming a replaced service needs to rebind, too.
    internal HashSet<string> ChangesFrom(CompositionGraph old)
    {
        var changed = new HashSet<string>(old.Order.Where(key => !Active.ContainsKey(key)), StringComparer.Ordinal);
        foreach (var key in Order)
        {
            var offer = Active[key];
            if (!old.Active.TryGetValue(key, out var previous) || previous != offer || offer.Dependencies.Keys.Any(changed.Contains))
                changed.Add(key);
        }
        return changed;
    }
}
