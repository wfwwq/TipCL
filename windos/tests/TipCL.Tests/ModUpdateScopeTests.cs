using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class ModUpdateScopeTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CheckAndApplyUseOnlyTheRequestedModDirectory(bool isolated, bool fabric, bool inherited = false)
    {
        using var home = new TestHome();
        Config.Reset();
        var instance = Instances.CreateUniqueInstance("scope-probe");
        const string profile = "selected", leaf = "old.jar";
        string selected = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), profile)).FullName;
        File.WriteAllText(Path.Combine(selected, profile + ".json"),
            fabric ? """{"id":"selected","inheritsFrom":"1.21","mainClass":"net.fabricmc.loader.Main"}"""
                   : """{"id":"selected","inheritsFrom":"1.21","mainClass":"net.minecraft.client.main.Main"}""");
        if (inherited)
        {
            string parent = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), "loader-parent")).FullName;
            File.WriteAllText(Path.Combine(parent, "loader-parent.json"), """{"id":"loader-parent","inheritsFrom":"1.21","mainClass":"net.fabricmc.loader.Main"}""");
            File.WriteAllText(Path.Combine(selected, profile + ".json"), """{"id":"selected","inheritsFrom":"loader-parent"}""");
        }
        VersionSettings.Save(instance, profile, PyDict.Of("isolation", "all"));
        string rootMods = Directory.CreateDirectory(Path.Combine(instance.path, "mods")).FullName;
        string privateMods = Directory.CreateDirectory(Path.Combine(selected, "mods")).FullName;
        string original = Path.Combine(isolated ? privateMods : rootMods, leaf);
        string neighbor = Path.Combine(isolated ? rootMods : privateMods, leaf);
        static void MakeJar(string path, string marker)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("marker.txt").Open());
            writer.Write(marker);
        }
        MakeJar(original, "selected"); MakeJar(neighbor, "neighbor");
        byte[] untouched = File.ReadAllBytes(neighbor);
        string digest = Utils.Sha1File(original);
        string updateFile = Path.Combine(home.Dir, "download.jar");
        MakeJar(updateFile, "updated fixture");
        byte[] next = File.ReadAllBytes(updateFile);
        bool lookedUp = false, usedFilter = false;
        await using var replay = new CatalogHttpReplay(url =>
        {
            if (url.EndsWith("/version_file/" + digest, StringComparison.OrdinalIgnoreCase))
            {
                lookedUp = true;
                return Encoding.UTF8.GetBytes("""{"project_id":"one","id":"old","version_number":"1"}""");
            }
            if (url.Contains("/project/one/version"))
            {
                string query = Uri.UnescapeDataString(url);
                usedFilter = query.Contains("1.21") && (fabric ? query.Contains("fabric") : !query.Contains("loaders="));
                var file = PyDict.Of("primary",true,"filename","new.jar","size",(long)next.Length,
                    "url","https://fixture.invalid/new.jar");
                return Encoding.UTF8.GetBytes(PyJson.Dumps(Py.L(PyDict.Of("id","new","version_number","2","files",Py.L(file)))));
            }
            return url.EndsWith("/new.jar") ? next : Encoding.UTF8.GetBytes("{}");
        });
        var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
        var request = PyDict.Of("instance",instance.name);
        if (isolated) request["version"] = profile;
        var row = Assert.IsType<PyDict>(Assert.Single(Py.ListOr(rpc.Call("check_mod_updates",request))));
        Assert.True(lookedUp);
        if (isolated) Assert.True(usedFilter);
        request["row"] = row;
        Assert.Equal("new.jar",rpc.Call("apply_mod_update",request));
        Assert.Equal(next,File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(original)!, "new.jar")));
        Assert.False(File.Exists(original));
        Assert.Equal(untouched,File.ReadAllBytes(neighbor));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(neighbor)!, "new.jar")));
    }

    [Fact]
    public async Task ADeletedProfileDoesNotSendItsUpdateIntoTheSharedDirectory()
    {
        using var home = new TestHome(); Config.Reset();
        var instance = Instances.CreateUniqueInstance("scope-gone");
        string mods = Directory.CreateDirectory(Path.Combine(instance.path, "mods")).FullName;
        string neighbor = Path.Combine(mods,"old.jar"); File.WriteAllText(neighbor,"shared");
        string updateFile = Path.Combine(home.Dir, "replacement.jar");
        using (var zip = ZipFile.Open(updateFile, ZipArchiveMode.Create)) zip.CreateEntry("marker.txt");
        byte[] bytes = File.ReadAllBytes(updateFile);
        int requests = 0;
        await using var replay = new CatalogHttpReplay(_ => { requests++; return bytes; });
        var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
        var row = PyDict.Of("filename","old.jar","filename_new","new.jar","url","https://fixture.invalid/new.jar","size",(long)bytes.Length);
        Assert.ThrowsAny<Exception>(() => rpc.Call("apply_mod_update", PyDict.Of("instance",instance.name,"version","gone","row",row)));
        Assert.Equal(0,requests);
        Assert.Equal("shared",File.ReadAllText(neighbor));
        Assert.False(File.Exists(Path.Combine(mods,"new.jar")));
    }
}
