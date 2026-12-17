using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class NewsPolicyTests
{
    const string Id = "rule-news", Cap = "service.news";

    // A real loopback transport for BOTH hosts (including the WPF RPC dispatcher).
    // HTTP 404 is intentional: unlike 5xx it doesn't trigger transport retries.
    private sealed class Feed : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;
        private readonly string[] _saved = (string[])News.URLS.Clone();
        public readonly ConcurrentQueue<string> Requests = new();
        public volatile string? Success;
        public Feed()
        {
            _listener.Start();
            var root = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
            News.URLS[0] = root + "/primary";
            News.URLS[1] = root + "/legacy";
            _serve = Serve();
        }

        private async Task Serve()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII);
                    var request = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                    string path = request!.Split(' ')[1];
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false))) { }
                    Requests.Enqueue(path);
                    bool ok = path == Success;
                    string body = ok ? "{\"entries\":[{\"title\":\"wire " + path + "\"}]}" : "{}";
                    var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ok ? "200 OK" : "404 Not Found") +
                        "\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
                    await stream.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }
        public void Dispose()
        {
            Array.Copy(_saved, News.URLS, _saved.Length);
            _stop.Cancel();
            try { _serve.GetAwaiter().GetResult(); }
            finally { _listener.Stop(); _stop.Dispose(); }
        }
    }

    [Fact]
    public async Task CachedAndFreshBridgesHonorColdNewsSelectionWithoutMutatingTheFeed()
    {
        using var feed = new Feed();
        string previous = Utils.ROOT;
        var home = Directory.CreateTempSubdirectory("tipcl-news-rules-");
        try
        {
            Utils.SetRoot(home.FullName);
            string profile = Path.Combine(home.FullName, "composition.json");
            var first = new CompositionHost(profile);
            bool publisher = ReviewedPlan.Expected("news", "2975C484E5D7436E762FB34DA6C8D0C0313EC3E19D0055995CD8B9DA98B7EE0B") == "publisher";
            await ReviewedPlan.WithManager(first, home.FullName, manager =>
            {
                Assert.Equal(publisher ? "publisher" : "fallback", NewsPolicy.Current(first).Kind);
                ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(home.FullName, Id));
                return Task.CompletedTask;
            });
            byte[] selection = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile);
            await ReviewedPlan.WithManager(cold, home.FullName, async manager =>
            {
#if WPF_CLIENT_TESTS
                manager.Discover();
                // These bridge methods need no account/session state. Full backend startup would warm a login domain.
                var rpc = new RpcDispatcher(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(BackendApi)));
                Task<List<object>> Call(string method) => Task.FromResult(Assert.IsType<List<object>>(rpc.Call(method, new PyDict())));
#else
                async Task<List<object>> Call(string method) => Assert.IsType<List<object>>(await
                    TipCL.App.Common.InProcessApi.Instance.CallAsync<List<object>>(method));
#endif
                manager.LoadEnabled();
                Assert.Equal(selection, File.ReadAllBytes(profile));
                Assert.Equal("community." + Id, cold.Provider(Cap));
                static object Row(string version, string title) => PyDict.Of("title", title, "version", version);
                string[] all = { "first", "duplicate", "next", "last" }, summary = { "first", "next" };
                Directory.CreateDirectory(Path.GetDirectoryName(News.CACHE)!);
                Utils.WriteJson(News.CACHE, Py.L(Row("v1", all[0]), Row("V1", all[1]), Row("v2", all[2]), Row("v3", all[3])));
                byte[] bytes = File.ReadAllBytes(News.CACHE);
                async Task<string[]> Titles(string method) => (await Call(method)).Select(x => Py.S(Py.D(x).Get("title"))).ToArray();
                Assert.Equal(summary, await Titles("cached_news"));
                Assert.Equal(summary, await Titles("fetch_news"));
                manager.SetEnabled(Id, false);
                Assert.Contains(Cap, cold.Pending);
                Assert.Equal("fallback", NewsPolicy.Current(cold).Kind);
                Assert.Equal(all, await Titles("cached_news"));
                Assert.Equal(all, await Titles("fetch_news"));
                Assert.Empty(feed.Requests);
                Assert.Equal(bytes, File.ReadAllBytes(News.CACHE));

                cold.Select(Cap, null);
                Assert.Equal(all, await Titles("fetch_news")); // both sources return real HTTP 404, or neither is enabled
                Assert.Equal(publisher ? new[] { "/primary", "/legacy" } : Array.Empty<string>(), feed.Requests.ToArray());
                Assert.Equal(bytes, File.ReadAllBytes(News.CACHE));
                if (!publisher) return;
                feed.Requests.Clear();
                feed.Success = "/legacy";
                Assert.Equal(new[] { "wire /legacy" }, await Titles("fetch_news"));
                Assert.Equal(new[] { "/primary", "/legacy" }, feed.Requests.ToArray());
                Assert.Equal(new[] { "wire /legacy" }, await Titles("cached_news"));
                feed.Requests.Clear();
                feed.Success = "/primary";
                Assert.Equal(new[] { "wire /primary" }, await Titles("fetch_news"));
                Assert.Equal(new[] { "/primary" }, feed.Requests.ToArray());
            });
        }
        finally { Utils.SetRoot(previous); home.Delete(true); }
    }
}
