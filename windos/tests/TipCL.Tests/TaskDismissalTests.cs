using System;
using System.Reflection;
using TipCL.Services;
using Xunit;

namespace TipCL.Tests;

public sealed class TaskDismissalTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClearedRowStaysDismissedOnReconnectAndAReusedLiveIdStillWorks(bool clearAll)
    {
        string id = Guid.NewGuid().ToString("N");
        string neighbor = id + "-other";
        try
        {
            TaskStore.Handle(new BridgeEvent { Event = "task_added", TaskId = id });
            Assert.False(TaskStore.Remove(id));
            TaskStore.Handle(new BridgeEvent { Event = "finished", TaskId = id, Success = true });
            if (clearAll) TaskStore.ClearFinished(); else Assert.True(TaskStore.Remove(id));
            TaskStore.Reconcile(Array.Empty<(string, string)>(), new[] { (id, true, "old"), (neighbor, true, "separate") });
            Assert.Null(TaskStore.Get(id));
            Assert.True(TaskStore.Get(neighbor)!.Finished);

            if (clearAll) TaskStore.Handle(new BridgeEvent { Event = "task_added", TaskId = id });
            else TaskStore.Reconcile(new[] { (id, "new") }, Array.Empty<(string, bool, string)>());
            Assert.False(TaskStore.Get(id)!.Finished);
            TaskStore.Handle(new BridgeEvent { Event = "finished", TaskId = id, Message = "new result" });
            Assert.Equal("new result", TaskStore.Get(id)!.Status);
        }
        finally
        {
            foreach (var item in new[] { id, neighbor })
            {
                TaskStore.Handle(new BridgeEvent { Event = "finished", TaskId = item });
                TaskStore.Remove(item);
            }
        }
    }

    [Fact]
    public void PendingCancelDisablesTheActionButFinishedRowsCanAlwaysBeCleared()
    {
        var row = new TaskRow();
        var pending = typeof(TaskRow).GetProperty("CancelRequested", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var usable = typeof(TaskRow).GetProperty("CanCancelOrClear", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.NotNull(pending);
        Assert.NotNull(usable);
        bool Enabled() => (bool)usable.GetValue(row)!;
        Assert.True(Enabled());
        pending.SetValue(row, true);
        Assert.False(Enabled());
        pending.SetValue(row, false);
        Assert.True(Enabled());
        pending.SetValue(row, true);
        row.Finished = true;
        Assert.True(Enabled());
    }
}
