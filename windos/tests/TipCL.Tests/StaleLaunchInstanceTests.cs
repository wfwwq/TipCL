using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class StaleLaunchInstanceTests
{
    [Fact]
    public void LaunchWorkerRejectsRemovedNamedInstanceBeforeCheckingTheRoot()
    {
        using var home = new TestHome();
        Config.Reset();
        var prior = Preflight.FreeBytesHook;
        try
        {
            Config.CONFIG.Set("allow_multi_instance", true);
            var root = new Instance(Instances.RootName());
            root.Create();
            var bus = new EventBus();
            using var events = bus.Subscribe();
            var api = new BackendApi(bus);
            var rpc = new RpcDispatcher(api);
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            string dir = Directory.CreateDirectory(Path.Combine(root.VersionsDir(), "same-version")).FullName;
            File.WriteAllText(Path.Combine(dir, "same-version.json"), "{\"id\":\"same-version\"}");
            rpc.Call("delete_instance", PyDict.Of("name", viewed.name));
            string checkedPath = null;
            // The forced disk-space failure prevents all Java/game execution even on the red baseline.
            Preflight.FreeBytesHook = p => { checkedPath = p; return 0L; };
            string task = (string)rpc.Call("launch_game", PyDict.Of("instance", viewed.name, "version", "same-version",
                "account", "", "username", "", "memory_mb", 0L, "width", 854L, "height", 480L, "force", false));
            bool finished = false;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (!events.TryTake(out var ev, TimeSpan.FromSeconds(1))) continue;
                if (!Equals(ev["event"], "finished") || ev["data"] is not PyDict data || !Equals(data.Get("task_id"), task)) continue;
                finished = true;
                Assert.False(Py.Truthy(data.Get("success")));
                Assert.Contains("viewed", Py.S(data.Get("message")));
                break;
            }
            Assert.True(finished, "Launch task did not finish");
            Assert.Null(checkedPath);
            Assert.True(root.HasVersion("same-version"));
            Assert.False(Directory.Exists(viewed.path));
        }
        finally { Preflight.FreeBytesHook = prior; Config.Reset(); }
    }
}
