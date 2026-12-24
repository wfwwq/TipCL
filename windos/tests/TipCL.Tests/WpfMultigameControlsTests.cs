using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

// The inert executable is a POSIX shell fixture, not Minecraft or Java.
// Explicitly report it as skipped where that fixture cannot execute.
public sealed class LinuxLaunchFixtureTheoryAttribute : TheoryAttribute
{
    public LinuxLaunchFixtureTheoryAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Managed Linux-only inert launch-process fixture.";
    }
}

public sealed class WpfMultigameControlsTests
{
    [LinuxLaunchFixtureTheory]
    [InlineData("older-cancel")]
    [InlineData("latest-exits")]
    [InlineData("one-control")]
    [InlineData("shutdown-control")]
    public void Run(string scenario)
    {
        using var home=new TestHome(); Config.Reset();
        var prior=Java.VersionOutputHook; var oldFree=Preflight.FreeBytesHook;
        var root=new Instance(Instances.RootName());root.Create();
        var bus=new EventBus(); var api=new BackendApi(bus);
        var rpc=new RpcDispatcher(api); using var events=bus.Subscribe();
        var gameDirs=new List<string>();
        var launchIds=new List<string>();
        try
        {
            Config.CONFIG.Set("allow_multi_instance",true);
            string java=Path.Combine(home.Dir,"fixture-java");
            File.WriteAllText(java,"#!/bin/sh\nprintf '%s' \"$$\" > fixture-pid\ni=0\nwhile [ ! -f fixture-stop ] && [ \"$i\" -lt 400 ]; do sleep 0.05; i=$((i+1)); done\nexit 0\n");
            File.SetUnixFileMode(java,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            Java.VersionOutputHook = path => Path.GetFullPath(path)==Path.GetFullPath(java) ? "openjdk version \"17.0.12\"" : "";
            Preflight.FreeBytesHook = _ => 100L*1024*1024*1024;
            rpc.Call("add_offline_account",PyDict.Of("username","FixturePlayer"));
            string Launch(string name)
            {
                rpc.Call("create_instance",PyDict.Of("name",name));
                var inst=new Instance(name); gameDirs.Add(inst.path);
                const string id="1.20.4";
                string dir=Directory.CreateDirectory(Path.Combine(inst.VersionsDir(),id)).FullName;
                File.WriteAllText(Path.Combine(dir,id+".json"),"{\"id\":\"1.20.4\",\"type\":\"release\",\"mainClass\":\"fixture.Main\",\"javaVersion\":{\"majorVersion\":17},\"libraries\":[],\"arguments\":{\"jvm\":[],\"game\":[\"--gameDir\",\"${game_directory}\"]}}");
                File.WriteAllText(Path.Combine(dir,id+".jar"),"not a game");
                VersionSettings.Save(inst,id,PyDict.Of("isolation","none","java",java,"gc","none"));
                string task=Assert.IsType<string>(rpc.Call("launch_game",PyDict.Of("instance",name,"version",id,"account","FixturePlayer","username","FixturePlayer","memory_mb",1024L,"width",854L,"height",480L,"java",java,"force",true)));
                launchIds.Add(task);
                PyDict ev=WaitEvent("game_started",name,task,10);
                string pidFile=Path.Combine(inst.path,"fixture-pid");
                Assert.True(SpinWait.SpinUntil(()=>File.Exists(pidFile)&&File.ReadAllText(pidFile)==Py.Str(ev["pid"]),TimeSpan.FromSeconds(3)),"Actual owned fixture executable did not start");
                return task;
            }
            PyDict WaitEvent(string name,string instance,string task,int seconds)
            {
                var until=DateTime.UtcNow.AddSeconds(seconds);
                while(DateTime.UtcNow<until)
                {
                    if(!events.TryTake(out var ev,TimeSpan.FromMilliseconds(100)))continue;
                    var d=ev["data"] as PyDict;if(d==null)continue;
                    if(Equals(ev["event"],name)&&Equals(d.Get("instance"),instance))return d;
                    if(Equals(ev["event"],"finished")&&Equals(d.Get("task_id"),task)&&name=="game_started")
                        throw new Exception("Launch failed: "+Py.S(d.Get("message")));
                }
                throw new TimeoutException(name+" "+instance);
            }
            string a=Launch("Alpha");
            Assert.True(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
            if(scenario=="one-control")
            {
                rpc.Call("cancel_task",PyDict.Of("task_id",a));
                WaitEvent("game_exited","Alpha",a,3);
                Assert.False(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
                return;
            }
            string b=Launch("Beta");
            if(scenario=="shutdown-control")
            {
                var background=api.StartTask("fixture background",ctx=>{while(!ctx.Cancelled)Thread.Sleep(5);return null;});
                var result=Assert.IsType<PyDict>(rpc.Call("shutdown",PyDict.Of("timeout_ms",200L)));
                Assert.Empty(Assert.IsType<List<object>>(result.Get("pending")));
                Assert.True(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
                rpc.Call("wait_task",PyDict.Of("task_id",background,"timeout",5L));
                rpc.Call("cancel_task",PyDict.Of("task_id",a));WaitEvent("game_exited","Alpha",a,3);
                rpc.Call("cancel_task",PyDict.Of("task_id",b));WaitEvent("game_exited","Beta",b,3);
            }
            else if(scenario=="older-cancel")
            {
                rpc.Call("cancel_task",PyDict.Of("task_id",a));
                WaitEvent("game_exited","Alpha",a,3);
                Assert.True(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
                rpc.Call("cancel_task",PyDict.Of("task_id",b));
                WaitEvent("game_exited","Beta",b,3);
                Assert.False(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
            }
            else
            {
                File.WriteAllText(Path.Combine(gameDirs[1],"fixture-stop"),"");
                WaitEvent("game_exited","Beta",b,5);
                Assert.True(Py.Truthy(rpc.Call("is_game_running",new PyDict())),"Alpha is still running after Beta exited");
                var snap=Assert.IsType<PyDict>(rpc.Call("terracotta_snapshot",new PyDict()));
                Assert.True(Py.Truthy(snap["game_running"]));
                rpc.Call("cancel_task",PyDict.Of("task_id",a));
                WaitEvent("game_exited","Alpha",a,3);
                Assert.False(Py.Truthy(rpc.Call("is_game_running",new PyDict())));
            }
        }
        finally
        {
            foreach(var path in gameDirs) try{File.WriteAllText(Path.Combine(path,"fixture-stop"),"");}catch(IOException){}
            foreach(var task in launchIds) try{rpc.Call("wait_task",PyDict.Of("task_id",task,"timeout",5L));}catch(Exception){}
            Java.VersionOutputHook=prior;Java.ResetCaches();Preflight.FreeBytesHook=oldFree;Config.Reset();
        }
    }
}
