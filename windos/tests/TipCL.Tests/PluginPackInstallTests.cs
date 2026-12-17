using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginPackInstallTests : IDisposable
{
    private const string Caller = "pack-proposer";
    private readonly TestHome home = new();
    private readonly PyDict original = Config.CONFIG.data.Copy();
    private readonly Func<PluginDirs> previous = PluginAttachments.Dirs;
    private readonly EventBus bus = new();
    private readonly BackendApi api;
    private readonly PluginManager manager;
    private readonly string folder;
    private readonly Action<string, string> hook = PluginHooks.OnError;

    public PluginPackInstallTests()
    {
        Config.CONFIG.Set("instances_dir", Directory.CreateDirectory(Path.Combine(home.Dir, "game")).FullName);
        var dirs = new PluginDirs(home.Dir);
        folder = Directory.CreateDirectory(dirs.DataDir(Caller)).FullName;
        string dir = Directory.CreateDirectory(dirs.PluginDir(Caller)).FullName;
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            """{"id":"pack-proposer","name":"test","version":"1.0.0","runtime":"node","main":"main.js","permissions":["launcher"]}""");
        File.WriteAllText(Path.Combine(dir, "main.js"), "");
        api = new BackendApi(bus);
        manager = new PluginManager(api, bus, dirs);
        manager.Discover();
        manager.State.Update(Caller, r => { r.Enabled = true; r.GrantedPermissions.Add("launcher"); });
        manager.Require(Caller).State = "running";
    }

    public void Dispose()
    {
        manager.Shutdown(TimeSpan.FromSeconds(1));
        PluginAttachments.Dirs = previous;
        PluginHooks.OnError = hook;
        Config.CONFIG.Update(original);
        home.Dispose();
    }

    private object Invoke(PyDict args) => manager.Api.Invoke(Caller, "launcher.call", PyDict.Of("method", "install_modpack", "kwargs", args));

    private async Task<object> Approve(PyDict args, Action<string> whileOpen, bool reply = true)
    {
        using var observer = bus.Subscribe();
        using var ui = bus.Subscribe();
        try
        {
            var task = Task.Run(() => Invoke(args));
            Assert.True(ui.TryTake(out var ev, 5000));
            Assert.Equal("plugins.ui_request", ev["event"]);
            var eventData = Assert.IsType<PyDict>(ev["data"]);
            try { whileOpen(Py.S(eventData["text"])); }
            finally { Assert.True(manager.Reply(Py.S(eventData["request_id"]), reply)); }
            return await task;
        }
        finally { bus.Unsubscribe(ui); bus.Unsubscribe(observer); }
    }

    private void NoTask()
    {
        var rows = api.list_tasks();
        Assert.Empty(Py.ListOr(rows["running"]));
        Assert.Empty(Py.ListOr(rows["finished"]));
    }

    [Fact]
    public async Task OnlyAnExplicitReleaseCanRunAndItCannotChangeDuringApproval()
    {
        await using var source = new LoaderInventoryTests.Replay(url => url.EndsWith("/version", StringComparison.Ordinal)
            ? """[{"id":"replacement","files":[{"url":"https://example.invalid/other.mrpack","filename":"other.mrpack"}]}]"""
            : """{"project_type":"modpack","title":"test"}""");
        var options = PyDict.Of("instance", Instances.RootName(), "slug", "fixed");
        var args = PyDict.Of("name", "test", "source", "Modrinth", "extra", options);
        Assert.Equal("invalid_args", Assert.Throws<PluginRpcException>(() => Invoke(args)).Code);
        options["version_id"] = "locked";
        Assert.Throws<PluginRpcException>(() => manager.Api.LauncherCall("install_modpack", null, args));
        Assert.Throws<PluginRpcException>(() => Invoke(args)); // No UI subscriber.
        await Assert.ThrowsAsync<PluginRpcException>(() => Approve(args, _ => { }, reply: false));
        await Assert.ThrowsAsync<PluginRpcException>(() => Approve(args, _ =>
            manager.State.Update(Caller, r => r.GrantedPermissions.Clear())));
        manager.State.Update(Caller, r => r.GrantedPermissions.Add("launcher"));
        NoTask();
        Assert.Empty(source.Requests);
        object id = await Approve(args, text =>
        {
            Assert.Contains("locked", text);
            options["version_id"] = "replacement";
            options["slug"] = "changed";
        });
        var result = api.wait_task(id, 15L);
        Assert.False(Py.Truthy(result.Get("ok")));
        Assert.Contains("locked", Py.S(result.Get("message")));
        Assert.Equal(2, source.Requests.Count);
        Assert.All(source.Requests, url => Assert.Contains("/fixed", url));
    }

    [Fact]
    public async Task ClientRequiresOwnedNonLinkArchiveAndUnchangedMemberAndDigest()
    {
        await using var source = new LoaderInventoryTests.Replay(_ => null);
        string file = Path.Combine(folder, "game.zip");
        using var jar = new MemoryStream();
        using (var client = new ZipArchive(jar, ZipArchiveMode.Create, leaveOpen: true))
        using (var manifest = new StreamWriter(client.CreateEntry("META-INF/MANIFEST.MF").Open()))
            manifest.Write("Manifest-Version: 1.0\r\n\r\n");
        byte[] clientJar = jar.ToArray();
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("versions/A/A.json").Open()))
                writer.Write("""{"id":"A","mainClass":"net.minecraft.client.main.Main","libraries":[]}""");
            using var entry = zip.CreateEntry("versions/A/A.jar").Open();
            entry.Write(clientJar);
        }
        string member = Assert.Single(FullClientArchive.Probe(file)).Member;
        var extra = PyDict.Of("path", "game.zip", "client_member", "missing");
        var args = PyDict.Of("source", "本地", "name", "new-game", "extra", extra);
        Assert.Equal("invalid_args", Assert.Throws<PluginRpcException>(() => Invoke(args)).Code);
        extra["client_member"] = member;
        foreach (var name in new[] { "../game.zip", "..\\game.zip", file })
        {
            extra["path"] = name;
            Assert.Equal("invalid_args", Assert.Throws<PluginRpcException>(() => Invoke(args)).Code);
        }
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(folder, "link.zip"), file);
            extra["path"] = "link.zip";
            Assert.Equal("invalid_args", Assert.Throws<PluginRpcException>(() => Invoke(args)).Code);
        }
        extra["path"] = "game.zip";
        byte[] originalBytes = File.ReadAllBytes(file);
        string hash = Utils.Sha256File(file);
        await Assert.ThrowsAsync<PluginRpcException>(() => Approve(args, text =>
        {
            Assert.Contains(member, text);
            Assert.Contains(hash, text);
            File.AppendAllText(file, "changed");
        }));
        NoTask();
        Assert.False(Directory.Exists(Path.Combine(Instances.RootDir(), "new-game")));
        File.WriteAllBytes(file, originalBytes);
        object task = await Approve(args, text =>
        {
            Assert.Contains("new-game", text);
            extra["client_member"] = "other";
            args["name"] = "other";
        });
        var result = api.wait_task(task, 15L);
        Assert.True(Py.Truthy(result.Get("ok")), Py.S(result.Get("message")));
        string version = Path.Combine(Instances.RootDir(), "new-game", "versions", "A");
        Assert.True(File.Exists(Path.Combine(version, "A.json")));
        Assert.Equal(clientJar, File.ReadAllBytes(Path.Combine(version, "A.jar")));
        Assert.False(Directory.Exists(Path.Combine(Instances.RootDir(), "other")));
        Assert.Empty(source.Requests);
    }
}
