using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class CatalogDatapackWorldTests
{
    [Theory]
    [InlineData("World",true)]
    [InlineData("Moved",false)]
    [InlineData("",true)]
    public void DownloadTaskHonorsTheSelectedWorld(string save,bool expectedSuccess)
    {
        using var home=new TestHome();Config.Reset();
        var instance=Instances.CreateUniqueInstance("pack-scope");
        const string version="iso", leaf="example.zip";
        string selected=Directory.CreateDirectory(Path.Combine(instance.VersionsDir(),version)).FullName;
        File.WriteAllText(Path.Combine(selected, version+".json"),"""{"id":"iso"}""");
        VersionSettings.Save(instance,version,PyDict.Of("isolation","all"));
        string sharedWorld=Directory.CreateDirectory(Path.Combine(instance.path,"saves","World")).FullName;
        string selectedWorld=Directory.CreateDirectory(Path.Combine(selected,"saves","World")).FullName;
        string input=Path.Combine(home.Dir,leaf);
        using(var zip=ZipFile.Open(input,ZipArchiveMode.Create))zip.CreateEntry("pack.mcmeta");
        var rpc=new RpcDispatcher(new BackendApi(new EventBus()));
        var extra=PyDict.Of("instance",instance.name,"path",input,"version",version,"save",save);
        object id=rpc.Call("install_datapack",PyDict.Of("name",leaf,"instance",instance.name,"extra",extra));
        var result=Assert.IsType<PyDict>(rpc.Call("wait_task",PyDict.Of("task_id",id,"timeout",5L)));
        Assert.Equal(true,result.Get("ok")); // A failed optional world copy does not discard the staged package.
        if (!expectedSuccess)
        {
            string message=Assert.IsType<string>(result.Get("message"));
            Assert.Contains(save,message);
            Assert.Contains("未装进存档",message);
        }
        var expected=File.ReadAllBytes(input);
        Assert.Equal(expected,File.ReadAllBytes(Path.Combine(selected,"datapacks",leaf)));
        Assert.False(Directory.Exists(Path.Combine(sharedWorld,"datapacks")));
        Assert.False(Directory.Exists(Path.Combine(selected,"saves","Moved")));
        if(save=="World")Assert.Equal(expected,File.ReadAllBytes(Path.Combine(selectedWorld,"datapacks",leaf)));
        else Assert.False(Directory.Exists(Path.Combine(selectedWorld,"datapacks")));
    }
}
