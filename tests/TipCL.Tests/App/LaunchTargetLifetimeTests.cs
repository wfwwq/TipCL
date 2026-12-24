using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LaunchTargetLifetimeTests
{
    [Theory]
    [InlineData("build_launch_command")]
    [InlineData("export_launch_script")]
    [InlineData("launch_game")]
    public async Task DeletedTargetDoesNotFallBackToTheRootsMatchingVersion(string method)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-launch-target-").FullName;
        string old = Utils.ROOT;
        var previousProbe = Java.VersionOutputHook;
        string? task = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            var api = new InProcessApi();
            const string version = "SharedId", name = "Removed";
            var root = new Instance("");
            root.Create();
            await api.CallAsync<object>("create_instance", new { name });
            string gone = new Instance(name).path;
            await api.CallAsync<object>("delete_instance", new { name });
            Assert.False(Directory.Exists(gone));
            string dir = Directory.CreateDirectory(Path.Combine(root.VersionsDir(), version)).FullName;
            File.WriteAllText(Path.Combine(dir, version + ".json"), """{"id":"SharedId","type":"release","javaVersion":{"majorVersion":17},"mainClass":"Fixture","libraries":[]}""");
            File.WriteAllBytes(Path.Combine(dir, version + ".jar"), Array.Empty<byte>());
            string java = Path.Combine(home, "fixture-java");
            File.WriteAllText(java, "");
            Java.VersionOutputHook = path => path == java ? "openjdk version \"17\"" : "";
            // No account exists on the launch branch: even the old code cannot start a game.
            if (method != "launch_game")
                await api.CallAsync<object>("add_offline_account", new { username = "Fixture", skin = "default" });
            string dest = Path.Combine(home, "launch.sh");
            File.WriteAllText(dest, "previous authorized script");
            var args = new { version, instance = name, java, dest, force = true };
            string missing = I18nCore.Tr("实例已移除或名称无效。");
            if (method == "build_launch_command")
            {
                var error = await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<List<object>>(method, args));
                Assert.Contains(missing, error.Message);
            }
            else
            {
                task = method == "launch_game"
                    ? Py.S((await api.CallAsync<PyDict>(method, args))?.Get("task_id") ?? "")
                    : await api.CallAsync<string>(method, args);
                await api.CallAsync<PyDict>("wait_task", new { task_id = task, timeout = 10 });
                var row = TaskStore.Get(task!);
                Assert.NotNull(row);
                Assert.False(row.Success);
                Assert.Contains(missing, row.Status);
            }
            Assert.Equal("previous authorized script", File.ReadAllText(dest));
            Assert.False(Directory.Exists(gone));
        }
        finally
        {
            if (task != null) TaskStore.Remove(task);
            Java.VersionOutputHook = previousProbe;
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    }
}
