using System;
using System.Threading;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class BackendTaskCompletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NormalWorkerReturnDoesNotOverrideAnAcceptedCancellation(bool cancel)
    {
        using var home = new TestHome();
        var bus = new EventBus();
        using var events = bus.Subscribe();
        var api = new BackendApi(bus);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string id = api.StartTask("offline fixture", ctx =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return "worker returned";
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            if (cancel) new RpcDispatcher(api).Call("cancel_task", PyDict.Of("task_id", id));
            release.Set();
            while (events.TryTake(out var e, 5000))
            {
                var data = Py.D(e.Get("data"));
                if (Py.S(e.Get("event")) != "finished" || Py.S(data.Get("task_id")) != id) continue;
                Assert.Equal(!cancel, Py.Truthy(data.Get("success")));
                Assert.Equal(cancel ? "已取消" : "worker returned", Py.S(data.Get("message")));
                return;
            }
            throw new TimeoutException("No completion for " + id);
        }
        finally { release.Set(); bus.Unsubscribe(events); }
    }
}
