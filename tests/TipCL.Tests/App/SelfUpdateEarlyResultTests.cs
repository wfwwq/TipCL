using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using TipCL.App.Common;
using Xunit;

namespace TipCL.Tests.App;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class SelfUpdateEarlyResultTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsTheMatchingFailureExactlyOnceOnEitherSideOfTheStartReceipt(bool early) => TestApp.RunAsync(async () =>
    {
        var api = new CompletingApi(early);
        var messages = new List<string>();
        await SelfUpdate.StartAsync(api, (_, body, kind) => { Assert.Equal(ToastKind.Error, kind); messages.Add(body); });
        if (!early) api.Finish();
        var wait = DateTime.UtcNow.AddSeconds(3);
        while (messages.Count == 0 && DateTime.UtcNow < wait)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Assert.Equal("this update failed", Assert.Single(messages));
        api.Finish();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(messages);
    });

    // Use the real UI event stream; only the ordering of the start reply is controlled.
    private sealed class CompletingApi(bool early) : IApi
    {
        private readonly string id = Guid.NewGuid().ToString("N");
        public event Action<ApiEvent>? BridgeEvent
        {
            add => InProcessApi.Instance.BridgeEvent += value;
            remove => InProcessApi.Instance.BridgeEvent -= value;
        }
        public void RaiseEvent(ApiEvent ev) => InProcessApi.Instance.RaiseEvent(ev);
        public void Finish() => RaiseEvent(new ApiEvent { Event = "finished", TaskId = id, Message = "this update failed" });
        public Task<T?> TryCallAsync<T>(string method, T? fallback = default, object? args = null, CancellationToken ct = default)
        {
            Assert.Equal("start_self_update", method);
            RaiseEvent(new ApiEvent { Event = "finished", TaskId = Guid.NewGuid().ToString("N"), Message = "different task" });
            if (early) Finish();
            return Task.FromResult(id is T value ? value : fallback);
        }
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TaskRow> StartTaskAsync(string title, Func<TaskProgress, CancellationToken, Task> work, CancellationToken ct = default) => throw new NotSupportedException();
        public bool CancelTask(string taskId) => false;
    }
}
