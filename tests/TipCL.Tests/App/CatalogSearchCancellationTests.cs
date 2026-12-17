using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogSearchCancellationTests
{
    private sealed class ControlledReply : HttpMessageHandler
    {
        internal readonly TaskCompletionSource<CancellationToken> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Missing synthetic catalog URI.");
            if (!uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected synthetic catalog route.");

            string query = Uri.UnescapeDataString(uri.Query);
            bool held = query.Contains("qzz-cancel-held", StringComparison.Ordinal);
            if (held)
            {
                Entered.TrySetResult(token);
                // Return an inert reply after cancellation, like a transport racing a late reply.
                await Release.Task.ConfigureAwait(false);
            }
            else if (!query.Contains("qzz-cache-baseline", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected synthetic catalog query.");

            string slug = held ? "late-result" : "cached-result";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent("{\"hits\":[{\"slug\":\"" + slug +
                    "\",\"title\":\"" + slug + "\",\"author\":\"sample\",\"downloads\":1}]}")
            };
        }
    }

    [Fact]
    public async Task CancelledCatalogSearchCancelsItsTransportAndKeepsLastAcceptedCache()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var defaults = new DefaultServiceBundle(host);
        Assert.True(DownloadSearchPolicy.Current(host).Available);
        using var reply = new ControlledReply();
        using var synthetic = new CatalogHttpScope(reply);
        using var cancellation = new CancellationTokenSource();
        var field = typeof(InProcessApi).GetField("CatalogCache", BindingFlags.Static | BindingFlags.NonPublic);
        var cache = Assert.IsType<ConcurrentDictionary<string, List<object>>>(field?.GetValue(null));
        cache.TryGetValue("mod", out var previous);
        Task<List<object>?>? pending = null;
        try
        {
            var api = InProcessApi.Instance;
            var accepted = Assert.IsType<List<object>>(await api.CallAsync<List<object>>("search_mods",
                new { query = "qzz-cache-baseline", source = "Modrinth" }));
            Assert.Equal("cached-result", Assert.IsType<PyDict>(Assert.Single(accepted))["slug"]);
            Assert.Same(accepted, cache["mod"]);

            var search = api.CallAsync<List<object>>("search_mods",
                new { query = "qzz-cancel-held", source = "Modrinth" }, cancellation.Token);
            pending = search;
            var transportToken = await reply.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            Assert.True(transportToken.IsCancellationRequested);
            reply.Release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Same(accepted, cache["mod"]);
        }
        finally
        {
            reply.Release.TrySetResult();
            try
            {
                if (pending != null) await pending.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (previous != null) cache["mod"] = previous;
                else cache.TryRemove("mod", out _);
            }
        }
    }
}
