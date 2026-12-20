using System;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Services;
using Xunit;

namespace TipCL.Tests;

public sealed class LiveTaskHistoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOlderWorkerRemainsCancellableAndReceivesItsLogAndFinalEvent(bool reconcile)
    {
        using var home = new TestHome();
        var bus = new EventBus();
        using var events = bus.Subscribe();
        var api = new BackendApi(bus);
        using var release = new ManualResetEventSlim();
        string id = api.StartTask("waiting", ctx =>
        {
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            ctx.Log("late worker log");
            if (!ctx.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            ctx.Token.ThrowIfCancellationRequested();
            return null;
        });
        string prefix = Guid.NewGuid().ToString("N") + "-";
        var ids = Enumerable.Range(0, 65).Select(i => prefix + i).ToArray();
        try
        {
            Pump("task_added");
            if (reconcile) TaskStore.Reconcile(ids.Select(i => (i, "other")).ToArray(), Array.Empty<(string, bool, string)>());
            else foreach (var other in ids) TaskStore.Handle(new BridgeEvent { Event = "task_added", TaskId = other });
            Assert.NotNull(TaskStore.Get(id));
            Assert.All(ids, other => Assert.NotNull(TaskStore.Get(other)));
            foreach (string other in ids) TaskStore.Handle(new BridgeEvent { Event = "finished", TaskId = other, Success = true });
            Assert.Equal(60, TaskStore.Rows.Count(r => r.Id.StartsWith(prefix) && r.Finished));
            release.Set();
            Pump("log");
            Assert.Contains("late worker log", TaskStore.Get(id)!.Log.ToString());
            new RpcDispatcher(api).Call("cancel_task", PyDict.Of("task_id", TaskStore.Get(id)!.Id));
            Pump("finished");
            Assert.True(TaskStore.Get(id)!.Finished);
            Assert.False(TaskStore.Get(id)!.Success);
            Assert.Equal("已取消", TaskStore.Get(id)!.Status);
            Assert.True(TaskStore.Rows.Count(r => r.Finished) <= 60);
        }
        finally
        {
            release.Set();
            api.cancel_task(id);
            foreach (string other in ids.Append(id))
            {
                if (TaskStore.Get(other) == null) continue;
                TaskStore.Handle(new BridgeEvent { Event = "finished", TaskId = other });
                TaskStore.Remove(other);
            }
            bus.Unsubscribe(events);
        }

        void Pump(string expected)
        {
            while (events.TryTake(out var message, TimeSpan.FromSeconds(5)))
            {
                var data = Assert.IsType<PyDict>(message["data"]);
                if (!Equals(data.Get("task_id"), id)) continue;
                string kind = (string)message["event"];
                TaskStore.Handle(new BridgeEvent { Event = kind, TaskId = id, Title = Py.S(data.Get("title")),
                    Text = Py.S(data.Get("text")), Message = Py.S(data.Get("message")), Success = Py.Truthy(data.Get("success")) });
                if (kind == expected) return;
            }
            throw new TimeoutException("Missing worker event: " + expected);
        }
    }
}
