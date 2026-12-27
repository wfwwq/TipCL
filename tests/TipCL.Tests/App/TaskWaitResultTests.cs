using TipCL.App.Common;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class TaskWaitResultTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("missing")]
    [InlineData("poll")]
    [InlineData("cancel-wait")]
    public async Task WaitReportsTheActualOutcomeWithoutChangingTheUnderlyingTask(string kind)
    {
        var api = InProcessApi.Instance;
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var row = await api.StartTaskAsync("test wait", async (p, _) =>
        {
            await finish.Task;
            if (kind == "failure") throw new IOException("download failed");
            p.FinishMessage = "package ready";
        });
        try
        {
            if (kind == "success" || kind == "failure") finish.SetResult();
            using var cts = new CancellationTokenSource();
            string id = kind == "missing" ? "missing-" + row.Id : row.Id;
            var wait = api.CallAsync<PyDict>("wait_task", new { task_id = id, timeout = kind == "poll" ? 0 : 4 }, cts.Token);
            if (kind == "cancel-wait")
            {
                cts.CancelAfter(100);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.False(row.Finished);
                return;
            }
            var result = (await wait.WaitAsync(TimeSpan.FromSeconds(2)))!;
            Assert.Equal(id, result.Get("task_id"));
            Assert.Equal(kind == "success", result.Get("ok"));
            Assert.Equal(kind == "success" || kind == "failure", result.Get("finished"));
            if (kind == "poll") { Assert.Equal(true, result.Get("timeout")); Assert.False(row.Finished); }
            if (kind == "failure") Assert.Equal("download failed", result.Get("message"));
            if (kind == "success") Assert.Equal("package ready", result.Get("message"));
        }
        finally
        {
            finish.TrySetResult();
            await api.CallAsync<PyDict>("wait_task", new { task_id = row.Id, timeout = 4 });
            TaskStore.Remove(row.Id);
        }
    }
}
