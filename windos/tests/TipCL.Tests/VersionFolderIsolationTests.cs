using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionFolderIsolationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsolationSwitchTargetsTheViewedFolderOrTheLegacyDefault(bool named)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var first = new Instance("default-folder");
            var viewed = new Instance("viewed-folder");
            const string id = "same-version";
            foreach (Instance instance in new[] { first, viewed })
            {
                instance.Create();
                Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), id));
                VersionSettings.Save(instance, id, PyDict.Of("isolation", "none"));
            }
            Config.CONFIG.Set("default_instance", first.name);
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            var args = PyDict.Of("version", id, "isolated", true);
            if (named) args["instance"] = viewed.name;
            rpc.Call("toggle_version_isolation", args);
            Assert.Equal(named ? "none" : "all", VersionSettings.Load(first, id)["isolation"]);
            Assert.Equal(named ? "all" : "none", VersionSettings.Load(viewed, id)["isolation"]);
            var read = PyDict.Of("version", id);
            if (named) read["instance"] = viewed.name;
            Assert.Equal("all", rpc.Call("get_version_isolation", read));
            Assert.Equal(first.name, Config.CONFIG.Get("default_instance"));
        }
        finally { Config.Reset(); }
    }
}
