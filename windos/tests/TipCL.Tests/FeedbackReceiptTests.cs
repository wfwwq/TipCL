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

public sealed class FeedbackReceiptTests
{
    [Theory]
    [InlineData("blocked")]
    [InlineData("saved")]
    [InlineData("rejected")]
    [InlineData("no-consent")]
    public void AcceptedReceiptIsNotARejectedSubmissionWhenHistoryCannotWrite(string scenario)
    {
        using var home = new TestHome(); Config.Reset();
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var proxied=typeof(AuthHttp).GetField("_proxied",flags)!;
        var direct=typeof(AuthHttp).GetField("_direct",flags)!;
        object oldProxied=proxied.GetValue(null),oldDirect=direct.GetValue(null);
        var handler=new ReceiptHandler(scenario=="rejected");
        using var client=new HttpClient(handler);
        try
        {
            proxied.SetValue(null,client);direct.SetValue(null,client);
            Config.CONFIG.Set("feedback_url","http://127.0.0.1:1");
            Config.CONFIG.Set("device_id","synthetic-device");
            Config.CONFIG.Set("feedback_consent",scenario!="no-consent");
            Config.CONFIG.Set("use_system_proxy",true);
            string file=Feedback.HISTORY_FILE;
            if(scenario=="blocked") Directory.CreateDirectory(file);
            var rpc=new RpcDispatcher(new BackendApi(new EventBus()));
            var args=PyDict.Of("category","other","title","Fixture title","body","Fixture body","include_sysinfo",false);
            if(scenario=="rejected"||scenario=="no-consent")
            {
                Assert.Throws<FeedbackError>(()=>rpc.Call("submit_feedback",args));
                Assert.Equal(scenario=="no-consent"?0:1,handler.Calls);
                Assert.False(File.Exists(file));
                return;
            }
            PyDict receipt=Assert.IsType<PyDict>(rpc.Call("submit_feedback",args));
            Assert.Equal(1,handler.Calls);
            Assert.Equal(true,receipt.Get("ok"));
            Assert.Equal("fixture-receipt",receipt.Get("id"));
            if(scenario=="blocked")
            {
                Assert.True(Directory.Exists(file));
                Assert.Contains("Accepted",Py.S(receipt.Get("message")));
                Assert.NotEqual("Accepted",receipt.Get("message"));
            }
            else
            {
                Assert.Equal("Accepted",receipt.Get("message"));
                var row=Assert.IsType<PyDict>(Assert.Single(Feedback.History()));
                Assert.Equal("fixture-receipt",row.Get("id"));
            }
        }
        finally { proxied.SetValue(null,oldProxied);direct.SetValue(null,oldDirect);Config.Reset(); }
    }

    private sealed class ReceiptHandler(bool rejected) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post,request.Method);
            Assert.Equal("/api/v1/feedback",request.RequestUri!.AbsolutePath);
            var payload=Assert.IsType<PyDict>(PyJson.Loads(await request.Content!.ReadAsStringAsync(token)));
            Assert.Equal("synthetic-device",payload.Get("device_id"));
            Assert.Equal("Fixture title",payload.Get("title"));
            Assert.Equal("Fixture body",payload.Get("body"));
            Assert.False(payload.ContainsKey("sysinfo"));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content=new StringContent(rejected?"{\"ok\":false,\"error\":\"Rejected\"}":"{\"ok\":true,\"id\":\"fixture-receipt\",\"message\":\"Accepted\"}",Encoding.UTF8,"application/json")
            };
        }
    }
}
