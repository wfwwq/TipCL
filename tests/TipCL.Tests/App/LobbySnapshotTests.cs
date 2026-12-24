using System.Net;
using System.Reflection;
using System.Text;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LobbySnapshotTests
{
    [Theory]
    [InlineData("", "guest-ok")]
    [InlineData("Friends", "guest-ok")]
    [InlineData("Friends", "waiting")]
    [InlineData("Friends", "guest-ok", true)]
    public async Task GuestSnapshotRemembersTheLobbyOnlyInTheEffectiveInstance(string selected, string state, bool isolated = false)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-lobby-snapshot-").FullName;
        string previous = Utils.ROOT;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var clientField = typeof(AuthHttp).GetField("_proxied", flags)!;
        var portField = typeof(Terracotta).GetField("_port", flags)!;
        var lastField = typeof(Terracotta).GetField("_last_lobby", flags)!;
        object? oldClient = clientField.GetValue(null), oldPort = portField.GetValue(null), oldLobby = lastField.GetValue(null);
        using var fakeClient = new HttpClient(new GuestState(state));
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var api = new InProcessApi();
            await api.CallAsync<object>("create_instance", new { name = "Friends" });
            Config.CONFIG.Set("default_instance", selected);
            Config.CONFIG.Set("use_system_proxy", true);
            var root = Instances.RootDir();
            var chosen = new Instance(Instances.EffectiveDefault()).path;
            string dir = chosen;
            if (isolated)
            {
                var inst = new Instance(selected);
                dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "Pack")).FullName;
                File.WriteAllText(Path.Combine(dir, "Pack.json"), """{"id":"Pack"}""");
                VersionSettings.Save(inst, "Pack", PyDict.Of("isolation", "all"));
            }
            string file = Path.Combine(dir, Servers.GAME_FILE);
            string other = Path.Combine(selected.Length == 0 ? new Instance("Friends").path : root, Servers.GAME_FILE);
            Directory.CreateDirectory(Terracotta.InstallDir());
            // Mere installed-file markers, never executed. The only HTTP client used is an in-memory reply.
            File.WriteAllText(Terracotta.Executable(), "");
            if (OperatingSystem.IsWindows()) File.WriteAllText(Path.Combine(Terracotta.InstallDir(), "VCRUNTIME140.DLL"), "");
            clientField.SetValue(null, fakeClient); portField.SetValue(null, 1L);
            var snap = await api.CallAsync<PyDict>("terracotta_snapshot");
            Assert.Equal(state, snap!.Get("state"));
            Assert.False(File.Exists(other));
            if (isolated) Assert.False(File.Exists(Path.Combine(chosen, Servers.GAME_FILE)));
            if (state != "guest-ok") { Assert.False(File.Exists(file)); return; }
            Assert.True(File.Exists(file), "Connected guest did not acquire a lobby in the selected instance.");
            Assert.Equal("room.example.test:25570", Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(file))).Get("ip"));
            var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, stamp);
            await api.CallAsync<PyDict>("terracotta_snapshot");
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
        }
        finally
        {
            clientField.SetValue(null, oldClient); portField.SetValue(null, oldPort); lastField.SetValue(null, oldLobby);
            Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true);
        }
    }

    private sealed class GuestState(string state) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/state", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"state\":\"" + state + "\",\"url\":\"room.example.test:25570\"}", Encoding.UTF8, "application/json")
            });
        }
    }
}
