using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Models;
using TipCL.Services;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionIsolationInheritanceTests
{
    [Theory]
    [InlineData("", "", "saves")]
    [InlineData("none", "none", "none")]
    [InlineData("mods", "mods", "mods")]
    [InlineData("legacy-mode", "none", "none")]
    public async Task PartialVersionEditsPreserveInheritedAndExplicitIsolation(string stored, string editChoice, string effective)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            Config.CONFIG.Set("default_isolation", "all");
            Config.CONFIG.Save();
            const string instanceName = "isolation-fixture", version = "fixture";
            var instance = new Instance(instanceName);
            instance.Create();
            string directory = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), version)).FullName;
            File.WriteAllText(Path.Combine(directory, version + ".json"), "{\"id\":\"fixture\",\"type\":\"release\"}");
            string settings = VersionSettings._file(instance, version);
            Utils.WriteJson(settings, stored.Length == 0 ? PyDict.Of("jvm_args", "-Xms256m")
                : PyDict.Of("isolation", stored, "jvm_args", "-Xms256m"));
            string StoredIsolation() => Py.S(Assert.IsType<PyDict>(Utils.ReadJson(settings)).Get("isolation"));

            var bus = new EventBus();
            using var server = new BridgeServer(new BackendApi(bus), bus);
            using var client = new BridgeClient(new Uri($"http://127.0.0.1:{server.Start()}"), server.Token);
            var save = await client.CallAsync<VersionSettingsDto>("save_version_settings",
                new { instance = instanceName, version, data = new { memory_mb = 6144 } });
            Assert.Equal(stored, StoredIsolation());
            Assert.Equal(stored.Length == 0 ? "all" : editChoice, save?.Isolation);
            var edit = await client.CallAsync<VersionSettingsDto>("get_version_settings",
                new { instance = instanceName, version, for_edit = true });
            Assert.Equal(editChoice, edit?.Isolation);
            await client.CallAsync<object>("hide_version", new { instance = instanceName, version, hidden = true });
            Assert.Equal(stored, StoredIsolation());
            await client.CallAsync<object>("apply_crash_action", new
            {
                action = new { id = "reset_jvm_args" }, report = new { instance = instanceName, version },
            });
            Assert.Equal(stored, StoredIsolation());
            Assert.Equal("", Py.S(Assert.IsType<PyDict>(Utils.ReadJson(settings)).Get("jvm_args")));

            await client.CallAsync<object>("save_settings", new { data = new { default_isolation = "saves" } });
            Config.Reset();
            var loaded = await client.CallAsync<VersionSettingsDto>("get_version_settings", new { instance = instanceName, version });
            Assert.Equal(effective, loaded?.Isolation);
            Assert.Equal(6144, loaded?.MemoryMb);
            await client.CallAsync<object>("save_version_settings", new { instance = instanceName, version, data = new { isolation = "" } });
            Assert.False(Assert.IsType<PyDict>(Utils.ReadJson(settings)).ContainsKey("isolation"));
            Assert.Equal("saves", VersionSettings.Load(instance, version).Get("isolation"));
        }
        finally { Config.Reset(); }
    }
}
