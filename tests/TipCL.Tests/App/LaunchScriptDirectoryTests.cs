using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LaunchScriptDirectoryTests
{
    [Theory]
    [InlineData("none", false)]
    [InlineData("all", false)]
    [InlineData("all", true)]
    [InlineData("none", true)]
    [InlineData("mods", true)]
    [InlineData("saves", false)]
    [InlineData("external", true)]
    [InlineData("external", false)]
    public async Task ExportUsesTheVersionsActualGameDirectory(string isolation, bool script)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-export-dir-").FullName;
        string previous = Utils.ROOT;
        var oldProbe = Java.VersionOutputHook;
        string? taskId = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            const string version = "MyPack";
            var inst = new Instance();
            string? linkedGame = null;
            if (isolation == "external")
            {
                string source = Directory.CreateDirectory(Path.Combine(home, "other-launcher")).FullName;
                linkedGame = Directory.CreateDirectory(Path.Combine(source, "profile")).FullName;
                var link = PyDict.Of("id", Guid.NewGuid().ToString("N"), "version", version,
                    "root", source, "game_dir", linkedGame, "launcher", "Fixture");
                Utils.WriteJson(Path.Combine(home, "external-instances.json"), PyDict.Of("Linked", link));
                inst = new Instance("Linked");
            }
            string dir = Path.Combine(inst.VersionsDir(), version);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, version + ".json"),
                """{"id":"MyPack","type":"release","javaVersion":{"majorVersion":17},"mainClass":"Fixture.Main","libraries":[],"arguments":{"game":["--gameDir","${game_directory}"],"jvm":[]}}""");
            File.WriteAllBytes(Path.Combine(dir, version + ".jar"), Array.Empty<byte>());
            if (!inst.IsExternal)
                VersionSettings.Save(inst, version, PyDict.Of("isolation", isolation));
            string expected = linkedGame ?? (isolation == "none" ? inst.path : dir);
            string java = Path.Combine(home, "fake-java");
            File.WriteAllText(java, "");
            Java.VersionOutputHook = p => p == java ? "openjdk version \"17\"" : "";
            var api = new InProcessApi();
            await api.CallAsync<object>("add_offline_account", new { username = "Fixture", skin = "default" });
            string dest = Path.Combine(home, "launch.sh");
            var args = new { instance = inst.name, version, java, dest };
            if (script)
            {
                taskId = await api.CallAsync<string>("export_launch_script", args);
                await api.CallAsync<PyDict>("wait_task", new { task_id = taskId, timeout = 15 });
                Assert.True(TaskStore.Get(taskId!)?.Success is true, TaskStore.Get(taskId!)?.Status);
                string cd = File.ReadAllLines(dest).Single(line => line.StartsWith("cd ", StringComparison.Ordinal));
                string quoted = "'" + expected.Replace("'", "'\\''") + "'";
                Assert.Contains(cd, new[] { $"cd {expected} || exit 1", $"cd {quoted} || exit 1" });
            }
            else
            {
                var cmd = await api.CallAsync<List<object>>("build_launch_command", args);
                int option = cmd!.IndexOf("--gameDir");
                Assert.True(option >= 0);
                Assert.Equal(expected, cmd[option + 1]);
            }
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
