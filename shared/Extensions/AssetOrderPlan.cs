using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// The declaration only chooses a sort. Host-controlled metadata, asset identity,
// mirrors, destinations, checksums, required content and legacy copies stay in Installer.
internal sealed class AssetOrderPlan
{
    internal const string Capability = "service.install.assets";
    internal string Kind { get; }
    private readonly string order;
    internal AssetOrderPlan(string kind, string order) => (Kind, this.order) = (kind, order);
    private static readonly AssetOrderPlan Rescue = new("hash", "hash");
    internal static readonly AssetOrderPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "asset-order.json"),
        "a873d2069b95d450b431ef0509dc70e9288bc1a710afacb0f8c88b960999ec5d", spec => ProviderManifest.AssetOrderRules(spec, "publisher"), Rescue);
    internal static AssetOrderPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Rescue);

    internal IEnumerable<DownloadTask> Arrange(IEnumerable<DownloadTask> required) => order switch
    {
        "small-first" => required.OrderBy(task => task.Size ?? long.MaxValue),
        "hash" => required.OrderBy(task => task.Sha1, StringComparer.Ordinal),
        _ => required
    };
}

public static partial class ProviderManifest
{
    internal static AssetOrderPlan AssetOrderRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "order");
        string order = Text(spec.Get("order"), 16);
        if (order is not ("manifest" or "hash" or "small-first")) throw Error("invalid asset ordering");
        return new AssetOrderPlan(kind, order);
    }
}
