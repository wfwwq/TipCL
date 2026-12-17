using System;
using System.Collections.Generic;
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

namespace TipCL.Tests.Core;

// service.download.transfer: real HTTP batches, not a stub of DownloadManager.
[Collection(GlobalStateCollection.Name)]
public sealed class TransferSwitchTests : IDisposable
{
    private const string Cap = "service.download.transfer";
    private const string Adapter = "community.test.serial";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-transfer-switch-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private static string Profile(string provider) =>
        "{\"schema\":1,\"layers\":[{\"id\":\"user\",\"select\":{\"" + Cap + "\":\"" + provider + "\"}}]}";

    private async Task<int> Batch(Source source, string label)
    {
        string target = Directory.CreateDirectory(Path.Combine(_home, label)).FullName;
        var tasks = Enumerable.Range(0, 3).Select(i => new DownloadTask(source.Url,
            Path.Combine(target, "file" + i), Source.Hash, Source.Body.Length)).ToList();
        Assert.True(new DownloadManager(8L).DownloadAll(tasks));
        foreach (var task in tasks)
            Assert.Equal(Source.Body, File.ReadAllBytes(task.Dest));
        return source.MaxLive;
    }

    [Fact]
    public async Task AdapterLimitsRealBatchConcurrencyThenRevertsAndSafeModeIgnoresIt()
    {
        string previous = Utils.ROOT;
        string profile = Path.Combine(_home, "composition.json");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            Config.CONFIG.Set("download_threads", 8L);
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            using var source = new Source();

            // A/B: the default overlaps file transfers; the adapter serializes them.
            Assert.Equal("tipcl.download", host.Provider(Cap));
            source.Reset(2);
            Assert.True(await Batch(source, "default") >= 2);

            using var adapter = host.RegisterAdapter<TransferPlan>(Cap, Adapter,
                new TransferPlan("rules", 1, 1, 8), "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));
            source.Reset(1);
            Assert.Equal(1, await Batch(source, "serial"));

            // F: a batch holds the lease; related switches wait for it to finish.
            bool attempted = false;
            var progress = new DownloadManager(8L, on_progress: (_, _, _) =>
            {
                if (attempted) return;
                attempted = true;
                Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                host.Select("service.news", "tipcl.news.cached");
            });
            string folder = Directory.CreateDirectory(Path.Combine(_home, "lease")).FullName;
            source.Reset(1);
            Assert.True(progress.DownloadAll(Enumerable.Range(0, 2).Select(i =>
                new DownloadTask(source.Url, Path.Combine(folder, "lease" + i), Source.Hash, Source.Body.Length))));
            Assert.True(attempted);
            Assert.Equal(Adapter, host.Provider(Cap));

            // C: clearing the choice restores the default plan and unrelated settings stay.
            host.Select(Cap, null);
            Assert.Equal("tipcl.download", host.Provider(Cap));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
            Assert.Equal(8L, Py.Int(Config.CONFIG.Get("download_threads")));
            source.Reset(2);
            Assert.True(await Batch(source, "restored") >= 2);

            // E: a selected provider that disappears degrades to the single stream
            // fallback and still completes real batches without crashing.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            Assert.Equal("single", TransferPlan.Current(host).Kind);
            source.Reset(1);
            Assert.Equal(1, await Batch(source, "pending"));
            Assert.Equal(8L, Py.Int(Config.CONFIG.Get("download_threads")));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile(Adapter + "@1.0.0");
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<TransferPlan>(Cap, Adapter,
                new TransferPlan("rules", 1, 1, 8), "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.download", safe.Provider(Cap));
            Assert.Same(TransferPlan.Standard, TransferPlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            source.Reset(2);
            Assert.True(await Batch(source, "safe") >= 2);
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }

    private sealed class Source : IDisposable
    {
        internal static readonly byte[] Body = Enumerable.Range(0, 4096).Select(i => (byte)(i * 31)).ToArray();
        internal static readonly string Hash = Convert.ToHexString(SHA1.HashData(Body)).ToLowerInvariant();

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;
        private int _arrived;
        private int _live, _max, _expected = 1;
        private readonly ManualResetEventSlim _release = new(false);
        private readonly object _gate = new();

        internal Source()
        {
            _listener.Start();
            _serving = Task.Run(Serve);
        }

        internal string Url => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/file";
        internal int MaxLive => Volatile.Read(ref _max);

        internal void Reset(int expected)
        {
            var settle = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref _live) != 0 && settle.Elapsed < TimeSpan.FromSeconds(2)) Thread.Sleep(5);
            lock (_gate)
            {
                _arrived = 0;
                _live = _max = 0;
                _expected = expected;
                _release.Reset();
            }
        }

        private async Task Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => Reply(client));
            }
        }

        private async Task Reply(TcpClient client)
        {
            try
            {
                using (client)
                {
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                    await reader.ReadLineAsync(_stop.Token);
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
                    lock (_gate)
                    {
                        if (++_arrived >= _expected) _release.Set();
                    }
                    int live = Interlocked.Increment(ref _live);
                    InterlockedMax(ref _max, live);
                    _release.Wait(TimeSpan.FromSeconds(5));
                    var header = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: " + Body.Length + "\r\n\r\n");
                    await stream.WriteAsync(header, _stop.Token);
                    await stream.WriteAsync(Body, _stop.Token);
                    Interlocked.Decrement(ref _live);
                }
            }
            catch (Exception) { }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while ((current = Volatile.Read(ref target)) < value &&
                   Interlocked.CompareExchange(ref target, value, current) != current) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _serving.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }
            _listener.Stop();
            _release.Dispose();
            _stop.Dispose();
        }
    }
}
