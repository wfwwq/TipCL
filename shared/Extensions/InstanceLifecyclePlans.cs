using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Selection is limited to optional content. A provider cannot select a path or discard a world.</summary>
internal sealed class InstanceCopyPlan
{
    internal const string Capability = "service.instances.copy";
    private static readonly InstanceCopyPlan Rescue = new("rescue", Array.Empty<string>(), Array.Empty<string>());
    internal static readonly InstanceCopyPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "instance-copy.json"),
        "78ee68014b33db9a91ccf5b936294afcb6280f677db24b570c006a16c96c4975", spec => ProviderManifest.InstanceCopyRules(spec, "publisher"), Rescue);
    internal static InstanceCopyPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);

    internal string Kind { get; }
    private readonly string[] _exclude, _carry;
    internal InstanceCopyPlan(string kind, string[] exclude, string[] carry) => (Kind, _exclude, _carry) = (kind, exclude, carry);

    internal void RequireAvailable()
    {
        if (Kind == "rescue") throw new VersionOpError(I18nCore.Tr("当前复制规则不可用，请在扩展管理中恢复或重新选择。"));
    }

    internal bool IncludeFolder(string name) => !_exclude.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal string[] UpgradeContents()
    {
        RequireAvailable();
        var items = new List<string> { "config", "saves" };
        foreach (string category in _carry)
        {
            switch (category)
            {
                case "options": items.AddRange(new[] { "options.txt", "optionsof.txt", "optionsshaders.txt" }); break;
                case "servers": items.AddRange(new[] { "servers.dat", "servers.json" }); break;
                default: items.Add(category); break;
            }
        }
        return items.ToArray();
    }
}

/// <summary>Only the launcher can resolve local files, validate artifacts, or invoke the normal installer.</summary>
internal sealed class InstanceRepairPlan
{
    internal const string Capability = "service.instances.repair";
    private static readonly InstanceRepairPlan Rescue = new("rescue", "disabled", 0);
    internal static readonly InstanceRepairPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "instance-repair.json"),
        "cbbb841e7b32c3ec2b45218de62b81798583e0f0341cd32c401ae85fcbe909dc", spec => ProviderManifest.InstanceRepairRules(spec, "publisher"), Rescue);
    internal static InstanceRepairPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);

    internal string Kind { get; }
    internal string Client { get; }
    internal int Limit { get; }
    internal InstanceRepairPlan(string kind, string client, int limit) => (Kind, Client, Limit) = (kind, client, limit);
}

public static partial class ProviderManifest
{
    internal static InstanceCopyPlan InstanceCopyRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "excludeFolders", "upgradeExtras");
        if (spec.Get("capability") is not InstanceCopyPlan.Capability) throw Error("invalid copy capability");
        static string[] Categories(object list, params string[] allowed)
        {
            var items = Items(list, allowed.Length).Select(item => Text(item, 32)).ToArray();
            if (items.Distinct().Count() != items.Length || items.Any(item => !allowed.Contains(item)))
                throw Error("invalid copy category");
            return items;
        }
        return new InstanceCopyPlan(source,
            Categories(spec.Get("excludeFolders"), "logs", "crash-reports", "screenshots", "backups", "server-resource-packs"),
            Categories(spec.Get("upgradeExtras"), "resourcepacks", "shaderpacks", "options", "servers"));
    }

    internal static InstanceRepairPlan InstanceRepairRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "client", "maxCandidates");
        if (spec.Get("capability") is not InstanceRepairPlan.Capability ||
            spec.Get("client") is not ("installer" or "preferLocal" or "requireLocal") ||
            spec.Get("maxCandidates") is not long limit || limit < 0 || limit > 32 ||
            (limit == 0) != (spec.Get("client") is "installer"))
            throw Error("invalid client repair rules");
        return new InstanceRepairPlan(source, (string)spec["client"], (int)limit);
    }
}
