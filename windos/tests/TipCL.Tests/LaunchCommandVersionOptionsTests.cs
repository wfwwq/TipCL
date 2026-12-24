using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class LaunchCommandVersionOptionsTests
{
    [Theory]
    [InlineData("heap")]
    [InlineData("gc")]
    [InlineData("args")]
    [InlineData("game-directory")]
    [InlineData("resolution")]
    [InlineData("default-control")]
    [InlineData("fallback")]
    [InlineData("export")]
    public void PreviewUsesTheSameVersionOptionsAsLaunch(string feature)
    {
        using var home = new TestHome();
        Config.Reset();
        var prior = Java.VersionOutputHook;
        try
        {
            string javaDir = Directory.CreateDirectory(Path.Combine(Config.CONFIG.java_dir, "fixture-jdk", "bin")).FullName;
            string java = Path.Combine(javaDir, "java.exe");
            File.WriteAllText(java, "not executable");
            Java.VersionOutputHook = _ => "openjdk version \"17.0.12\"";
            var instance = new Instance("preview-options");
            instance.Create();
            const string id = "1.20.4";
            string dir = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), id)).FullName;
            File.WriteAllText(Path.Combine(dir, id + ".json"), """
                {"id":"1.20.4","type":"release","mainClass":"fixture.Main",
                 "javaVersion":{"majorVersion":17},"libraries":[],
                 "arguments":{"jvm":[],"game":["--gameDir","${game_directory}","--width","${resolution_width}","--height","${resolution_height}"]}}
                """);
            File.WriteAllText(Path.Combine(dir, id + ".jar"), "fixture jar");
            if (feature != "default-control")
                VersionSettings.Save(instance, id, PyDict.Of("isolation", "all", "memory_mb", 3072L, "gc", "serial", "jvm_args", "-Dfixture=value",
                    "game_args", "--fixtureFlag marker", "server", "example.invalid", "port", 25570L, "window_mode", "window", "window_width", 1280L, "window_height", 720L));
            else
                VersionSettings.Save(instance, id, PyDict.Of("isolation", "none", "gc", "none"));

            var bus = new EventBus();
            using var events = bus.Subscribe();
            var rpc = new RpcDispatcher(new BackendApi(bus));
            rpc.Call("add_offline_account", PyDict.Of("username", "FixturePlayer"));
            if (feature == "fallback")
            {
                string line = Assert.IsType<string>(rpc.Call("get_launch_command", PyDict.Of("instance", instance.name, "version", id,
                    "account", "FixturePlayer", "username", "FixturePlayer", "memory_mb", 2048L)));
                Assert.Contains("--width 1280 --height 720", line);
                Assert.False(Directory.Exists(Path.Combine(dir, "mods")));
                Assert.False(Directory.Exists(Path.Combine(dir, "saves")));
                return;
            }
            if (feature == "export")
            {
                string dest = Path.Combine(home.Dir, "launch.bat");
                string task = (string)rpc.Call("export_launch_script", PyDict.Of("instance", instance.name, "version", id, "dest", dest));
                bool finished = false;
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    if (!events.TryTake(out var ev, TimeSpan.FromSeconds(1))) continue;
                    if (!Equals(ev["event"], "finished") || ev["data"] is not PyDict data || !Equals(data.Get("task_id"), task)) continue;
                    finished = true;
                    Assert.True(Py.Truthy(data.Get("success")), Py.S(data.Get("message")));
                    break;
                }
                Assert.True(finished, "Export task did not finish");
                Assert.Contains("--width 1280 --height 720", File.ReadAllText(dest));
                return;
            }
            var cmd = Assert.IsType<List<object>>(rpc.Call("build_launch_command", PyDict.Of("instance", instance.name, "version", id,
                "account", "FixturePlayer", "username", "FixturePlayer", "memory_mb", 2048L, "width", 854L, "height", 480L, "java", java)));
            string Arg(string key) { int i=cmd.IndexOf(key); Assert.True(i>=0, "Missing "+key); return (string)cmd[i+1]; }
            switch(feature)
            {
                case "heap": Assert.Contains("-Xmx3072M", cmd); Assert.DoesNotContain("-Xmx2048M", cmd); break;
                case "gc": Assert.Contains("-XX:+UseSerialGC", cmd); Assert.Contains("-Dfixture=value", cmd); break;
                case "args": Assert.Equal("marker", Arg("--fixtureFlag")); Assert.Equal("example.invalid", Arg("--server")); Assert.Equal("25570", Arg("--port")); break;
                case "game-directory": Assert.Equal(new PPath(dir).ToString(), Arg("--gameDir")); break;
                case "resolution": Assert.Equal("1280", Arg("--width")); Assert.Equal("720", Arg("--height")); break;
                case "default-control": Assert.Contains("-Xmx2048M", cmd); Assert.Equal(new PPath(instance.path).ToString(), Arg("--gameDir")); Assert.Equal("854", Arg("--width")); Assert.Equal("480", Arg("--height")); break;
            }
            // Requesting a preview must not populate isolated save/mod trees or copy global mods.
            Assert.False(Directory.Exists(Path.Combine(dir, "mods")));
            Assert.False(Directory.Exists(Path.Combine(dir, "saves")));
        }
        finally { Java.VersionOutputHook = prior; Java.ResetCaches(); Config.Reset(); }
    }
}
