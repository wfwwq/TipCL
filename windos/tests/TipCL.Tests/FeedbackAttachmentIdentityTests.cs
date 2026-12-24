using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class FeedbackAttachmentIdentityTests
{
    [Fact]
    public void RepeatedSameBasenameAttachmentsKeepTheirOwnBytes()
    {
        using var home = new TestHome();
        var api = new RpcDispatcher(new BackendApi(new EventBus()));
        string[] paths = Enumerable.Range(0, 6).Select(i =>
            Assert.IsType<string>(api.Call("stash_upload", PyDict.Of("name","latest.log","data",Convert.ToBase64String(new[]{(byte)i}))))).ToArray();
        Assert.Equal(6, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("latest.log",Path.GetFileName(paths[0]));
        for(int i=0;i<paths.Length;i++) Assert.Equal(new[]{(byte)i},File.ReadAllBytes(paths[i]));
    }

    [Fact]
    public async Task ConcurrentStashesNeverReplaceExistingOrNewAttachmentBytes()
    {
        using var home = new TestHome();
        string original=Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir,"uploads")).FullName,"latest.log");
        File.WriteAllText(original,"keep");
        var api = new RpcDispatcher(new BackendApi(new EventBus()));
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(1,8).Select(async i =>
        {
            await start.Task;
            return Assert.IsType<string>(api.Call("stash_upload",PyDict.Of("name","latest.log","data",Convert.ToBase64String(new[]{(byte)i}))));
        }).ToArray();
        start.SetResult(true);
        var paths=await Task.WhenAll(tasks);
        Assert.Equal(8, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for(int i=0;i<paths.Length;i++) Assert.Equal(new[]{(byte)(i+1)},File.ReadAllBytes(paths[i]));
        Assert.Equal("keep",File.ReadAllText(original));
    }

    [Fact]
    public void InvalidAndEmptyPayloadsRemainRejected()
    {
        using var home=new TestHome();
        var api=new RpcDispatcher(new BackendApi(new EventBus()));
        Assert.Throws<ValueError>(()=>api.Call("stash_upload",PyDict.Of("name","invalid.log","data","not base64!")));
        Assert.Throws<ValueError>(()=>api.Call("stash_upload",PyDict.Of("name","empty.log","data","")));
        Assert.False(Directory.Exists(Path.Combine(home.Dir,"uploads")));
    }
}
