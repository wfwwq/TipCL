using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class PlaytimeHistoryTests
{
    [Theory]
    [InlineData("exit")]
    [InlineData("clear-version")]
    [InlineData("clear-instance")]
    [InlineData("list")]
    public void AnInterruptedHistoryIsNotReplacedWithAnEmptyOne(string action)
    {
        using var home=new TestHome();Config.Reset();
        try
        {
            var api=new RpcDispatcher(new BackendApi(new EventBus()));
            Playtime.RecordSession("Older","1.0",7200);
            string path=Path.Combine(home.Dir,Playtime.PLAYTIME_FILE);
            byte[] complete=File.ReadAllBytes(path);
            byte[] interrupted=complete.Take(complete.Length-2).ToArray();
            File.WriteAllBytes(path,interrupted);
            void Attempt()
            {
                if(action=="exit")
                {
                    var tracker=new PlaytimeTracker("Newer","1.1");
                    tracker.Start();
                    typeof(PlaytimeTracker).GetField("_started",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(tracker,Py.Time()-120);
                    tracker.Stop();
                }
                else if(action=="list") api.Call("get_all_playtime",new PyDict());
                else api.Call("clear_playtime",PyDict.Of("instance","Newer","version",action=="clear-version"?"1.1":""));
            }
            var error=Record.Exception(Attempt);
            Assert.Equal(interrupted,File.ReadAllBytes(path));
            Assert.NotNull(error);
            File.WriteAllBytes(path,complete);
            Attempt();
            var rows=Assert.IsType<PyDict>(api.Call("get_all_playtime",new PyDict()));
            Assert.Equal(7200L,Assert.IsType<PyDict>(rows.Get("Older")).Get("total"));
            Assert.Equal(action=="exit",rows.ContainsKey("Newer"));
        }
        finally{Config.Reset();}
    }

    [Fact]
    public void FirstRunCanStartHistoryAndExplicitResetStillWorks()
    {
        using var home=new TestHome();Config.Reset();
        try
        {
            var api=new RpcDispatcher(new BackendApi(new EventBus()));
            Assert.Equal(0L,api.Call("get_total_playtime",new PyDict()));
            Playtime.RecordSession("One","1.0",60);
            Assert.Equal(60L,api.Call("get_total_playtime",new PyDict()));
            api.Call("clear_playtime",PyDict.Of("instance","","version",""));
            Assert.Equal(0L,api.Call("get_total_playtime",new PyDict()));
        }
        finally{Config.Reset();}
    }
}
