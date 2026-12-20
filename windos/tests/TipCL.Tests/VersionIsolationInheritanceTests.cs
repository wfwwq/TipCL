using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionIsolationInheritanceTests
{
    [Theory]
    [InlineData("", "", "saves")]
    [InlineData("none", "none", "none")]
    [InlineData("mods", "mods", "mods")]
    [InlineData("legacy-mode", "none", "none")]
    public void EditingOtherSettingsPreservesVersionIsolation(string stored, string editor, string effective)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            Config.CONFIG.Set("default_isolation", "all");
            var instance = new Instance("fixture");
            instance.Create();
            const string version = "v1";
            string path = VersionSettings._file(instance, version);
            Utils.WriteJson(path, stored.Length == 0 ? new PyDict() : PyDict.Of("isolation", stored));
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            PyDict Call(string method, params object[] extra)
            {
                var args = PyDict.Of("instance", instance.name, "version", version);
                args.Update(PyDict.Of(extra));
                return Assert.IsType<PyDict>(rpc.Call(method, args));
            }
            PyDict Stored() => Assert.IsType<PyDict>(Utils.ReadJson(path));
            Call("save_version_settings", "data", PyDict.Of("memory_mb", 6144));
            Assert.Equal(stored, Py.S(Stored().Get("isolation")));
            Assert.Equal(editor, Call("get_version_settings", "for_edit", true).Get("isolation"));
            Config.CONFIG.Set("default_isolation", "saves");
            Assert.Equal(effective, Call("get_version_settings").Get("isolation"));
            Assert.Equal(6144L, Py.Int(Stored().Get("memory_mb")));
            Call("save_version_settings", "data", PyDict.Of("isolation", ""));
            Assert.False(Stored().ContainsKey("isolation"));
            Assert.Equal("saves", Call("get_version_settings").Get("isolation"));
        }
        finally { Config.Reset(); }
    }
}
