using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LaunchCommandOptionsTests
{
    [Theory]
    [InlineData(false, "heap")]
    [InlineData(true, "heap")]
    [InlineData(false, "gc-and-jvm")]
    [InlineData(true, "gc-and-jvm")]
    [InlineData(false, "game-args")]
    [InlineData(true, "game-args")]
    [InlineData(false, "java-version")]
    [InlineData(true, "java-version")]
    [InlineData(false, "java-caller")]
    [InlineData(true, "java-caller")]
    [InlineData(false, "java-instance")]
    [InlineData(true, "java-instance")]
    [InlineData(false, "resolution")]
    [InlineData(true, "resolution")]
    public async Task SavedOptionsAppearInBothCommandOutputs(bool script, string option)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-command-options-").FullName;
        string previous = Utils.ROOT;
        var oldProbe = Java.VersionOutputHook;
        string? taskId = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            var inst = new Instance("");
            const string version = "Options";
            string dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), version)).FullName;
            File.WriteAllText(Path.Combine(dir, version + ".json"), """{"id":"Options","type":"release","javaVersion":{"majorVersion":17},"mainClass":"Fixture","libraries":[],"arguments":{"game":["--width","${resolution_width}","--height","${resolution_height}"],"jvm":[]}}""");
            File.WriteAllBytes(Path.Combine(dir, version + ".jar"), Array.Empty<byte>());
            VersionSettings.Save(inst, version, PyDict.Of("memory_mb", 5376, "gc", "serial", "jvm_args", "-Dtipcl.fixture=1",
                "game_args", "--saved-option saved-value", "window_width", 1111, "window_height", 777, "isolation", "mods"));
            string callerJava = Path.Combine(home, "caller-java");
            string savedJava = Path.Combine(home, "saved-java");
            File.WriteAllText(callerJava, "");
            File.WriteAllText(savedJava, "");
            Java.VersionOutputHook = path => path == callerJava || path == savedJava ? "openjdk version \"17\"" : "";
            if (option == "java-version")
                VersionSettings.Save(inst, version, PyDict.Of("java", savedJava));
            if (option is "java-caller" or "java-instance")
                inst.SetJavaPref(savedJava);
            string java = option == "java-instance" ? "" : callerJava;
            var api = new InProcessApi();
            await api.CallAsync<object>("add_offline_account", new { username = "Fixture", skin = "default" });
            string dest = Path.Combine(home, "launch.sh");
            var args = new { version, instance = inst.name, java, dest, memory_mb = 2048, width = 854, height = 480, extra_game_args = new[] { "--caller-arg" } };
            List<string> cmd;
            if (script)
            {
                taskId = await api.CallAsync<string>("export_launch_script", args);
                await api.CallAsync<PyDict>("wait_task", new { task_id = taskId, timeout = 10 });
                Assert.True(TaskStore.Get(taskId!)?.Success is true, TaskStore.Get(taskId!)?.Status);
                string line = File.ReadLines(dest).Single(l => l.StartsWith("exec ", StringComparison.Ordinal));
                cmd = ArgSplit.ShlexSplit(line[5..]);
            }
            else
                cmd = (await api.CallAsync<List<object>>("build_launch_command", args))!.Select(Py.S).ToList();

            if (option.StartsWith("java-", StringComparison.Ordinal))
                Assert.Equal(option == "java-caller" ? callerJava : savedJava, cmd[0]);
            else if (option == "heap")
                Assert.Equal("-Xmx5376M", cmd.Single(a => a.StartsWith("-Xmx", StringComparison.Ordinal)));
            else if (option == "gc-and-jvm")
            {
                Assert.Contains("-XX:+UseSerialGC", cmd);
                Assert.Contains("-Dtipcl.fixture=1", cmd);
            }
            else if (option == "game-args")
            {
                Assert.Contains("--caller-arg", cmd);
                Assert.Contains("--saved-option", cmd);
                Assert.Equal("saved-value", cmd[cmd.IndexOf("--saved-option") + 1]);
            }
            else
            {
                Assert.Equal("1111", cmd[cmd.IndexOf("--width") + 1]);
                Assert.Equal("777", cmd[cmd.IndexOf("--height") + 1]);
            }
            Assert.False(Directory.Exists(Path.Combine(dir, "saves")));
        }
        finally
        {
            if (taskId != null) TaskStore.Remove(taskId);
            Java.VersionOutputHook = oldProbe;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    }
}
