using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class WorldRegistryPersistenceTests
{
    [Theory]
    [InlineData("broken-json")]
    [InlineData("unrecognized-format")]
    public void FailureToReadDoesNotReplaceOriginalRegistryAndRetryCanRegister(string mode)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-id-registry-").FullName;
        try
        {
            string registry = Path.Combine(root,"registry.json");
            string broken = mode=="broken-json" ? "{\"ids\":{\"interrupted\":" : "{\"format\":2,\"records\":[\"not a legacy ID table\"]}";
            File.WriteAllText(registry,broken);
            string world=Directory.CreateDirectory(Path.Combine(root,"World")).FullName;
            string id=WorldId.Ensure(world,registry);
            Assert.Equal(broken,File.ReadAllText(registry));
            Assert.Equal(id,WorldId.TryRead(world));
            Utils.WriteJson(registry,PyDict.Of("ids",new PyDict(),"source","kept"));
            Assert.Equal(id,WorldId.Ensure(world,registry));
            Assert.Equal("kept", Py.S(Py.D(Utils.ReadJson(registry)).Get("source")));
            Assert.Equal(world,Py.S(Py.D(Py.D(Py.D(Utils.ReadJson(registry)).Get("ids")).Get(id)).Get("path")));
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    public void ConcurrentDistinctWorldsAllRemainRegistered()
    {
        string root=Directory.CreateTempSubdirectory("tipcl-id-overlap-").FullName;
        try
        {
            string registry=Path.Combine(root,"registry.json");
            using var start=new Barrier(8);
            var tasks=Enumerable.Range(0,8).Select(i=>Task.Factory.StartNew(()=>{
                string world=Directory.CreateDirectory(Path.Combine(root,"world"+i)).FullName;
                start.SignalAndWait();
                return (world,id:WorldId.Ensure(world,registry));
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
            Task.WaitAll(tasks);
            var all=Py.D(Py.D(Utils.ReadJson(registry)).Get("ids"));
            Assert.Equal(tasks.Length, all.Count);
            foreach(var task in tasks){var entry=task.Result;Assert.Equal(entry.world,Py.S(Py.D(all.Get(entry.id)).Get("path")));}
        }
        finally {Directory.Delete(root,true);}
    }
}
