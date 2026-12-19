using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class TransferPlanTests
{
    private const string Id = "rule-transfer", Cap = "service.download.transfer";
    private const int MiB = 1 << 20;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialCancellationClosesTrackingAndAllowsTheNextCachedBatch(bool batch)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-cancel-progress-");
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(root.FullName);
            Config.Reset();
            var host = new CompositionHost();
#if WPF_CLIENT_TESTS
            using var scope = ReviewedPlan.Scope(host);
#else
            using var scope = CompositionHost.UseForTests(host);
#endif
            string dest = Path.Combine(root.FullName, "artifact.txt");
            string url = new Uri(Path.Combine(root.FullName, "unused-source.txt")).AbsoluteUri;
            byte[] cached = Enumerable.Range(1, 64).Select(value => (byte)value).ToArray();
            File.WriteAllBytes(dest, cached);
            byte[] partial = [8, 5, 3];
            File.WriteAllBytes(dest + ".part", partial);
            var cancel = new TaskCancelled();
            var manager = new DownloadManager(threads: 2, on_progress: (_, _, _) => throw cancel);
            DownloadTask[] tasks = [new(url, dest, size: cached.Length)];
            var failure = Assert.Throws<TaskCancelled>(() =>
            {
                if (batch) manager.DownloadAll(tasks);
                else manager.Download(url, dest, size: cached.Length, expand: false);
            });
            Assert.Same(cancel, failure);
            Assert.False(manager.tracker.Watching());
            Assert.Equal("fail", manager.tracker.Snapshot().phase);
            Assert.Equal(cached, File.ReadAllBytes(dest));
            Assert.Equal(partial, File.ReadAllBytes(dest + ".part"));

            manager.on_progress = null;
            Assert.True(manager.DownloadAll(tasks)); // Exact-size local cache hit; no transport is needed.
            Assert.False(manager.tracker.Watching());
            var final = manager.tracker.Snapshot();
            Assert.Equal("done", final.phase);
            Assert.Equal(1, final.files_done);
            Assert.Equal(cached.Length, final.bytes_done);
            Assert.Equal(partial, File.ReadAllBytes(dest + ".part"));
        }
        finally
        {
            Utils.SetRoot(oldRoot);
            Config.Reset();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task ReviewedTransferControlsRealInstallAndStopsRevokedBatchBeforePublication()
    {
        var root = Directory.CreateTempSubdirectory("tipcl-transfer-");
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(root.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(root.FullName, "game"));
            Config.CONFIG.Set("download_segments", 4L);
            Config.CONFIG.Set("download_source", "official");
            var host = new CompositionHost();
            bool stock = ReviewedPlan.Expected("download-transfer",
                "BB7527DF806652ED0219FDBA7F37DB6D16932F6DBDB1B15BAC0E935E63D3F37C") == "publisher";
            await using var source = new RangeSource();
            await ReviewedPlan.WithManager(host, root.FullName, async manager =>
            {
                var instance = Instances.CreateUniqueInstance("budget");
                string metadata = Path.Combine(root.FullName, "cache", "versions");
                Directory.CreateDirectory(metadata);
                async Task Client(string id, int mib, int parts)
                {
                    var client = PyDict.Of("url", source.Url(mib), "size", (long)mib * MiB, "sha1", source.Hash(mib));
                    var profile = PyDict.Of("id", id, "libraries", Py.L(), "downloads", PyDict.Of("client", client));
                    profile["__tipcl_cached_at"] = Py.Time();
                    Utils.WriteJson(Path.Combine(metadata, id + ".json"), profile);
#if WPF_CLIENT_TESTS
                    await LocalWorkflowProviderTests.AwaitTask(api => new RpcDispatcher(api).Call("install_game",
                        PyDict.Of("version", id, "instance", instance.name, "extra", PyDict.Of("skip_assets", true))));
#else
                    await InProcessApi.Instance.CallAsync<object>("install_game",
                        new { version = id, instance = instance.name, extra = new { skip_assets = true } });
#endif
                    string path = Path.Combine(instance.VersionsDir(), id, id);
                    Assert.True(File.Exists(path + ".json"));
                    Assert.Equal(source.Hash(mib), Utils.Sha1File(path + ".jar").ToLowerInvariant());
                    source.Expect(mib, parts);
                }

                await Client("stock", 8, stock ? 4 : 1);
                Config.CONFIG.Set("download_threads", 1L);
                var workers = new ConcurrentDictionary<int, bool>();
                var limited = new DownloadManager(8L, on_progress: (_, _, _) =>
                {
                    if (Thread.CurrentThread.Name == "dl") workers.TryAdd(Thread.CurrentThread.ManagedThreadId, true);
                });
                var tasks = Enumerable.Range(0, 4).Select(i => new DownloadTask(source.Url(1),
                    Path.Combine(root.FullName, "budget-" + i), source.Hash(1), MiB)).ToList();
                Assert.True(limited.DownloadAll(tasks));
                Assert.Single(workers);
                source.ExpectRequests("1 full", "1 full", "1 full", "1 full");
                Config.CONFIG.Set("download_threads", 8L);
                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(root.FullName, Id));
                await Client("small", 8, 1);
                await Client("large", 16, 2);
                string resume = Path.Combine(root.FullName, "resume.bin");
                File.WriteAllBytes(resume + ".part", source.Prefix(1024));
                new DownloadManager().Download(source.Url(8), resume, source.Hash(8), 8L * MiB, expand: false);
                Assert.Equal(source.Hash(8), Utils.Sha1File(resume).ToLowerInvariant());
                source.ExpectRequests("8 bytes=1024-");

                File.WriteAllText(resume, "known previous file");
                Assert.Throws<DownloadError>(() => new DownloadManager().Download(source.Url(8), resume,
                    new string('0', 40), 8L * MiB, expand: false));
                Assert.Equal("known previous file", File.ReadAllText(resume));
                source.ExpectRequests("8 full", "8 full");

                Config.CONFIG.Set("download_segments", 1L);
                await Client("manual", 16, 1);
                Config.CONFIG.Set("download_segments", 4L);

                // Both queued artifacts need network. Revoking while the first digest is being
                // checked must keep the old destination, send zero requests for the second,
                // and suppress retries/fallbacks of the old plan.
                string first = Path.Combine(root.FullName, "first.bin"), second = Path.Combine(root.FullName, "next.bin");
                File.WriteAllText(first, "previous");
                var tracker = new DownloadTracker();
                bool revoked = false;
                var batch = new DownloadManager(8L, tracker: tracker, on_progress: (_, _, _) =>
                {
                    if (!revoked && tracker.Snapshot().phase == "verify")
                    {
                        manager.SetEnabled(Id, false);
                        revoked = true;
                    }
                });
                Assert.Throws<DownloadError>(() => batch.DownloadAll(new[] {
                    new DownloadTask(source.Url(8), first, source.Hash(8), 8L * MiB),
                    new DownloadTask(source.Url(16), second, source.Hash(16), 16L * MiB)
                }));
                Assert.True(revoked);
                Assert.Contains(Cap, host.Pending);
                Assert.Equal("previous", File.ReadAllText(first));
                Assert.False(File.Exists(first + ".part"));
                Assert.False(File.Exists(second));
                source.Expect(8, 1);
                await Client("pending", 16, 1);
                host.Select(Cap, null);
                await Client("restored", 8, stock ? 4 : 1);
            });
        }
        finally { Utils.SetRoot(oldRoot); Config.Reset(); root.Delete(true); }
    }

    [Theory]
    [InlineData("\"files\": 1", "\"files\": 0")]
    [InlineData("\"files\": 1", "\"files\": 65")]
    [InlineData("\"files\": 1", "\"files\": 1.5")]
    [InlineData("\"segments\": 2", "\"segments\": 17")]
    [InlineData("\"splitMiB\": 16", "\"splitMiB\": 7")]
    [InlineData("\"splitMiB\": 16", "\"splitMiB\": 1025")]
    [InlineData("\"files\": 1", "\"url\": \"http://example.invalid\"")]
    [InlineData("\"files\": 1", "\"files\": 1, \"skipVerify\": true")]
    [InlineData("\"declarative\"", "\"node\"")]
    [InlineData("[\"service.download.transfer\"]", "[\"service.download.transfer\", \"service.news\"]")]
    public void AdmitsOnlyDedicatedBoundedData(string from, string to)
    {
        string text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(from, to)));
    }

    // HTTP wire observation, not a stub of DownloadManager: a real GET, per-segment GETs,
    // size/hash verification, temporary files and final publication all remain in play.
    private sealed class RangeSource : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task serving;
        private readonly ConcurrentQueue<string> seen = new();
        private readonly byte[] bytes = new byte[16 * MiB];

        internal RangeSource()
        {
            new Random(173).NextBytes(bytes);
            listener.Start();
            serving = Task.Run(Serve);
        }

        internal byte[] Prefix(int count) => bytes.Take(count).ToArray();
        internal string Url(int mib) => $"http://{listener.LocalEndpoint}/{mib}";
        internal string Hash(int mib) => Convert.ToHexString(SHA1.HashData(bytes.AsSpan(0, mib * MiB))).ToLowerInvariant();

        internal void Expect(int mib, int parts)
        {
            int step = mib * MiB / parts;
            var expected = parts == 1 ? new[] { $"{mib} full" } : Enumerable.Range(0, parts)
                .Select(i => $"{mib} bytes={step * i}-{step * (i + 1) - 1}").Append($"{mib} bytes=0-0").ToArray();
            ExpectRequests(expected);
        }

        internal void ExpectRequests(params string[] expected)
        {
            Assert.Equal(expected.OrderBy(x => x), seen.ToArray().OrderBy(x => x));
            seen.Clear();
        }

        private async Task Serve()
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string request = await reader.ReadLineAsync(stop.Token) ?? throw new EndOfStreamException();
                int mib = int.Parse(request.Split(' ')[1].TrimStart('/'));
                int size = mib * MiB, from = 0, to = size - 1;
                string range = "full";
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } line)
                    if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                    {
                        range = line.Substring(6).Trim();
                        var ends = range.Substring("bytes=".Length).Split('-');
                        from = int.Parse(ends[0]);
                        to = ends[1].Length == 0 ? size - 1 : int.Parse(ends[1]);
                    }
                seen.Enqueue(mib + " " + range);
                string status = range == "full" ? "200 OK" : $"206 Partial Content\r\nContent-Range: bytes {from}-{to}/{size}";
                var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {to - from + 1}\r\n\r\n");
                if (from == 0 && to == 0)
                {
                    await stream.WriteAsync(headers.Append(bytes[0]).ToArray(), stop.Token);
                    continue;
                }
                await stream.WriteAsync(headers, stop.Token);
                await stream.WriteAsync(bytes.AsMemory(from, to - from + 1), stop.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            try { await serving; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { listener.Stop(); stop.Dispose(); }
        }
    }
}
