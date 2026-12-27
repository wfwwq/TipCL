using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class StaleContentProfileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportRefusesADeletedProfileBeforeWritingSharedBytes(bool batch)
    {
        using var home = new TestHome(); Config.Reset(); Config.CONFIG.data["default_isolation"] = "none";
        var instance = Instances.CreateUniqueInstance("export-scope");
        string mods = Directory.CreateDirectory(Path.Combine(instance.path, "mods")).FullName;
        File.WriteAllText(Path.Combine(mods, "same.jar"), "shared");
        string output = Path.Combine(home.Dir, "export");
        var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
        var args = PyDict.Of("instance", instance.name, "kind", "mod", "dest_dir", output, "version", "gone");
        if (batch) args["names"] = Py.L("same.jar"); else args["name"] = "same.jar";
        string method = batch ? "export_contents" : "export_content";
        Assert.ThrowsAny<Exception>(() => rpc.Call(method, args));
        Assert.False(Directory.Exists(output));
        args["version"] = "";
        rpc.Call(method, args);
        Assert.Equal("shared", File.ReadAllText(Path.Combine(output, "same.jar")));
    }

    [Theory]
    [InlineData("delete_mod", "mods", "same.jar")]
    [InlineData("disable_mod", "mods", "same.jar")]
    [InlineData("enable_mod", "mods", "same.jar.disabled")]
    [InlineData("delete_resourcepack", "resourcepacks", "same.zip")]
    [InlineData("delete_shader", "shaderpacks", "same.zip")]
    [InlineData("delete_datapack", "datapacks", "same.zip")]
    public void RetiredProfileCannotChangeItsSharedNeighbor(string operation, string folder, string name)
    {
        using var home = new TestHome(); Config.Reset(); Config.CONFIG.data["default_isolation"] = "none";
        var instance = Instances.CreateUniqueInstance("scope");
        string dir = Directory.CreateDirectory(Path.Combine(instance.path,folder)).FullName;
        string file = Path.Combine(dir,name);
        File.WriteAllText(file,"shared neighbor");
        var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
        var args = PyDict.Of("instance",instance.name,"filename",name,"version","removed");
        Assert.ThrowsAny<Exception>(() => rpc.Call(operation,args));
        Assert.Equal("shared neighbor",File.ReadAllText(file));
        Assert.Single(Directory.EnumerateFiles(dir));
        Assert.False(Directory.Exists(Path.Combine(instance.VersionsDir(),"removed")));
        args["version"] = "";
        rpc.Call(operation,args);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData("install_mod","mods","target.jar")]
    [InlineData("install_resourcepack","resourcepacks","target.zip")]
    [InlineData("install_shader","shaderpacks","target.zip")]
    [InlineData("install_datapack","datapacks","target.zip")]
    public void QueuedLocalInstallRefusesMissingProfileBeforeAnyDestinationWrite(string method,string folder,string name)
    {
        using var home = new TestHome(); Config.Reset(); Config.CONFIG.data["default_isolation"] = "none";
        var instance = Instances.CreateUniqueInstance("scope");
        var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
        string source=Path.Combine(home.Dir,name);
        using(var zip=ZipFile.Open(source,ZipArchiveMode.Create)) zip.CreateEntry("fixture.txt");
        PyDict extra=PyDict.Of("path",source,"name",name,"instance",instance.name,"version","gone");
        var args=PyDict.Of("instance",instance.name,"name",name,"extra",extra);
        PyDict Run()
        {
            object id=rpc.Call(method,args);
            return Assert.IsType<PyDict>(rpc.Call("wait_task",PyDict.Of("task_id",id,"timeout",5L)));
        }
        Assert.Equal(false,Run().Get("ok"));
        string target=Path.Combine(instance.path,folder,name);
        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(Path.Combine(instance.VersionsDir(),"gone")));
        extra["version"]="";
        Assert.Equal(true,Run().Get("ok"));
        Assert.Equal(File.ReadAllBytes(source),File.ReadAllBytes(target));
    }
}
