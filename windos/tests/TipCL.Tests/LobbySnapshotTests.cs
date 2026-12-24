using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class LobbySnapshotTests
{
    [Theory]
    [InlineData("", "guest-ok")]
    [InlineData("Friends", "guest-ok")]
    [InlineData("Friends", "waiting")]
    public void GuestSnapshotRemembersTheLobbyOnlyInTheEffectiveInstance(string selected, string state)
    {
        using var home = new TestHome();
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var clientField = typeof(AuthHttp).GetField("_proxied", flags)!;
        var portField = typeof(Terracotta).GetField("_port", flags)!;
        var lastField = typeof(Terracotta).GetField("_last_lobby", flags)!;
        object? oldClient = clientField.GetValue(null), oldPort = portField.GetValue(null), oldLobby = lastField.GetValue(null);
        using var fakeClient = new HttpClient(new GuestState(state));
        try
        {
            Config.Reset();
            var root = new Instance(Instances.RootName()); root.Create();
            var api = new RpcDispatcher(new BackendApi(new EventBus()));
            api.Call("create_instance", PyDict.Of("name", "Friends"));
            Config.CONFIG.Set("default_instance", selected);
            Config.CONFIG.Set("use_system_proxy", true);
            var chosen = new Instance(Instances.EffectiveDefault()).path;
            string file = Path.Combine(chosen, Servers.GAME_FILE);
            string other = Path.Combine(selected.Length == 0 ? new Instance("Friends").path : root.path, Servers.GAME_FILE);
            Assert.NotEqual(file, other);
            Directory.CreateDirectory(Terracotta.InstallDir());
            // Inert installed-file markers only. All HTTP is served by the in-memory test handler.
            File.WriteAllText(Terracotta.Executable(), "");
            if (Utils.IS_WINDOWS) File.WriteAllText(Path.Combine(Terracotta.InstallDir(), "VCRUNTIME140.DLL"), "");
            clientField.SetValue(null, fakeClient); portField.SetValue(null, 1L);
            var snap = Assert.IsType<PyDict>(api.Call("terracotta_snapshot", new PyDict()));
            Assert.Equal(state, snap.Get("state"));
            Assert.False(File.Exists(other));
            if (state != "guest-ok") { Assert.False(File.Exists(file)); return; }
            Assert.True(File.Exists(file), "Connected guest did not acquire a lobby in the selected instance.");
            Assert.Equal("room.example.test:25570", Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(file))).Get("ip"));
            var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(file, stamp);
            api.Call("terracotta_snapshot", new PyDict());
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
        }
        finally
        {
            clientField.SetValue(null, oldClient); portField.SetValue(null, oldPort); lastField.SetValue(null, oldLobby);
            Config.Reset();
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
