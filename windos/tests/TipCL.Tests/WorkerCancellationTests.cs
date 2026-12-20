using System.Collections.Generic;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class WorkerCancellationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedCancellationSkipsTheOperationAndFinishesOnce(bool cancel)
    {
        int calls = 0;
        var finished = new List<PyDict>();
        var worker = new BackendWorker("queued", _ => { calls++; return "done"; },
            (kind, data) => { if (kind == "finished") finished.Add(data); });
        if (cancel) worker.cancel();
        worker.Start();
        Assert.True(worker.Join(5));
        Assert.Equal(cancel ? 0 : 1, calls);
        var final = Assert.Single(finished);
        Assert.Equal(!cancel, final["success"]);
        Assert.Equal(cancel ? "已取消" : "done", final["message"]);
    }
}
