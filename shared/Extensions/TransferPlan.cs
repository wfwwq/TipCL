using System;
using System.IO;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Budgets can only narrow the user's settings. The downloader alone handles URL,
// authentication, resume offsets, checksums, cancellation and destination paths.
internal sealed class TransferPlan
{
    internal string Kind { get; }
    private readonly int files, segments;
    internal long SplitAt { get; }

    internal TransferPlan(string kind, int files, int segments, int splitMiB) =>
        (Kind, this.files, this.segments, SplitAt) = (kind, files, segments, (long)splitMiB << 20);

    internal static readonly TransferPlan Rescue = new("single", 1, 1, 8);
    internal static readonly TransferPlan Standard = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "download-transfer.json"),
        "bb7527df806652ed0219fdba7f37db6d16932f6dbdb1b15bac0e935e63d3f37c", spec => ProviderManifest.TransferRules(spec, "publisher"), Rescue);
    internal static TransferPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(BusinessServices.Transfer, Standard, Rescue);
    // The legacy serial preset narrows only file workers, not an individual file's ranges.
    internal TransferPlan SerialFiles() => this == Rescue ? Rescue : new("serial", 1, segments, (int)(SplitAt >> 20));
    internal int WorkerCount(int configured, int count) => Math.Max(1, Math.Min(files, Math.Min(configured, count)));
    internal int BatchWorkers(int requested, int count)
    {
        // Some consumers request their own budget (e.g. 2, or a historical 8).
        // Never let that or a package raise the user's saved concurrency limit.
        long userLimit;
        try { userLimit = Py.Int(Config.CONFIG.Get("download_threads", 8L)); }
        catch (PyException) { userLimit = 1; }
        return WorkerCount((int)Math.Max(1L, Math.Min(requested, userLimit)), count);
    }
    internal int Segments(int configured) => Math.Max(1, Math.Min(segments, configured));
}

public static partial class ProviderManifest
{
    internal static TransferPlan TransferRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "files", "segments", "splitMiB");
        int Limit(string field, int min, int max) =>
            spec.Get(field) is long n && n >= min && n <= max ? (int)n : throw Error("invalid transfer " + field);
        return new TransferPlan(kind, Limit("files", 1, 64), Limit("segments", 1, 16), Limit("splitMiB", 8, 1024));
    }
}

// One batch and every worker it starts use the same snapshot. Disposal/renewal
// of a receipt invalidates it even if the original default is later reselected.
internal sealed class TransferRun
{
    internal TransferPlan Plan { get; }
    private readonly CompositionHost host;
    private readonly long epoch;
    internal TransferRun(CompositionHost host, TransferPlan plan, long epoch) =>
        (this.host, Plan, this.epoch) = (host, plan, epoch);
    internal void Check()
    {
        if (host.TransferEpoch != epoch) throw new TransferChanged();
    }
    internal void Publish(CancellationToken cancellation, string part, string destination) =>
        host.PublishTransfer(this, cancellation, part, destination);
}

internal sealed class TransferChanged : DownloadError
{
    internal TransferChanged() : base(I18nCore.Tr("下载规则已变化，请重试。")) { }
}
