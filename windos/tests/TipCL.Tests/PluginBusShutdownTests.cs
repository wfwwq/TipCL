using System;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginBusShutdownTests
{
    [Fact]
    public void ClosingAnIdleManagerReleasesOnlyItsOwnEventBridge()
    {
        using var home = new TestHome();
        var bus = new EventBus();
        var other = bus.Subscribe();
        var mgr = new PluginManager(null, bus, new PluginDirs(home.Dir));
        mgr.Market.FetchJson = _ => PyDict.Of("schema", 1, "plugins", new System.Collections.Generic.List<object>());
        try
        {
            mgr.StartAll();
            Assert.Equal(2, bus.SubscriberCount);
            mgr.Shutdown(TimeSpan.FromSeconds(1));
            Assert.True(SpinWait.SpinUntil(() => bus.SubscriberCount == 1, TimeSpan.FromSeconds(2)),
                "The idle event bridge still waits on the launcher's bus after shutdown.");
            mgr.StartAll();
            Assert.Equal(1, bus.SubscriberCount);
            bus.Emit("ordinary.after-shutdown",new PyDict());
            bool received = false;
            while (other.TryTake(out var row)) if (Equals(row.Get("event"), "ordinary.after-shutdown")) received = true;
            Assert.True(received);
        }
        finally
        {
            mgr.Shutdown(TimeSpan.FromSeconds(1));
            bus.Unsubscribe(other);
            other.Dispose();
        }
    }
}
