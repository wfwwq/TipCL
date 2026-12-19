using System.IO;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class VersionIsolationInheritanceTests
{
    [Theory]
    [InlineData("", "", "saves")]
    [InlineData("none", "none", "none")]
    [InlineData("mods", "mods", "mods")]
    [InlineData("legacy-mode", "none", "none")]
    public Task SettingsEditsPreserveIsolationInheritanceAndExplicitOverrides(string initial, string choice, string effective)
        => TestApp.RunAsync(async () =>
        {
            string previous = Utils.ROOT;
            string home = Directory.CreateTempSubdirectory("tipcl-isolation-test-").FullName;
            Utils.SetRoot(home);
            Config.Reset();
            try
            {
                Config.CONFIG.Set("default_isolation", "all");
                var instance = new Instance("version-isolation-test");
                instance.Create();
                const string version = "fixture";
                string directory = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), version)).FullName;
                File.WriteAllText(Path.Combine(directory, version + ".json"), "{\"id\":\"fixture\",\"type\":\"release\"}");
                string settings = VersionSettings._file(instance, version);
                if (initial.Length > 0) Utils.WriteJson(settings, PyDict.Of("isolation", initial));
                var api = InProcessApi.Instance;
                var edit = await api.CallAsync<PyDict>("get_version_settings", new { instance = instance.name, version, for_edit = true });
                Assert.Equal(choice, edit!.Get("isolation"));
                var saved = await api.CallAsync<PyDict>("save_version_settings", new { instance = instance.name, version, data = new { memory_mb = 6144 } });
                Assert.Equal(initial.Length == 0 ? "all" : choice, saved!.Get("isolation"));
                Assert.Equal(initial, Py.S(((PyDict)Utils.ReadJson(settings)).Get("isolation")));
                await api.CallAsync<PyDict>("save_settings", new { data = new { default_isolation = "saves" } });
                var loaded = await api.CallAsync<PyDict>("get_version_settings", new { instance = instance.name, version });
                Assert.Equal(effective, loaded!.Get("isolation"));
                Assert.Equal(6144, Py.Int(loaded.Get("memory_mb")));
                await api.CallAsync<PyDict>("save_version_settings", new { instance = instance.name, version, data = new { isolation = "" } });
                Assert.False(((PyDict)Utils.ReadJson(settings)).ContainsKey("isolation"));
                Assert.Equal("saves", VersionSettings.Load(instance, version).Get("isolation"));
            }
            finally
            {
                Utils.SetRoot(previous);
                Config.Reset();
                Directory.Delete(home, recursive: true);
            }
        });
}
