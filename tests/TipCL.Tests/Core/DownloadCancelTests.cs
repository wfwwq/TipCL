// P1「取消」:下载必须能在取消后**当场**停住,而不是等文件下完再记「已完成」。
//
// 审计结论是 Api 侧起任务时 new DownloadManager() 没带 cancel/token —— 取消按钮只把 CTS 置位,
// 下载循环看不见它,任务最后还被标成成功。修法分两层:
//   1) Api.StartDetached / MakeDm 把令牌一路传进 DownloadManager(见 Api.cs);
//   2) DownloadManager 自己也认令牌:读循环的取消判定是 cancel() || Token.IsCancellationRequested,
//      并且令牌进了 Net.Request —— 只传 Token 的调用方同样能打断下载。
// 两条用例分别钉「阻塞在 HTTP 读上」与「正文还在匀速灌入」这两种现场:
// 取消后 Download 必须秒级返回「用户取消」,目标文件不落盘(半截 .part 保留无妨)。
//
// 用本机 TcpListener 手写 HTTP(与 AiRetryTests 的假网关同一套路,免 HttpListener 的 URL ACL)。
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class DownloadCancelTests : IDisposable
{
    private const int ChunkBytes = 64 * 1024;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-dl-cancel-" + Guid.NewGuid().ToString("N"));

    public DownloadCancelTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationAtVerificationPreservesExistingDestination(bool cancel)
    {
        string dest = Path.Combine(_dir, "package.bin");
        byte[] before = Encoding.ASCII.GetBytes("previous installed package");
        byte[] after = Encoding.ASCII.GetBytes("replacement package bytes");
        File.WriteAllBytes(dest, before);
        using var cts = new CancellationTokenSource();
        var tracker = new DownloadTracker();
        var dm = new DownloadManager(tracker: tracker, token: cts.Token, on_progress: (_, _, _) =>
        {
            if (cancel && tracker.Snapshot().phase == "verify") cts.Cancel();
        });
        using var net = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(after) });
        void Download() => dm.Download("https://fixture.invalid/package.bin", dest, size: after.Length,
            force: true, expand: false);
        if (cancel) Assert.Contains("用户取消", Assert.Throws<DownloadError>(Download).Message);
        else Download();
        Assert.Equal(cancel ? before : after, File.ReadAllBytes(dest));
    }

    [Fact]
    public void AlreadyCancelledDownloadDoesNotReportACacheHit()
    {
        string dest = Path.Combine(_dir, "cached.bin");
        byte[] bytes = Encoding.ASCII.GetBytes("previous cached package");
        File.WriteAllBytes(dest, bytes);
        var dm = new DownloadManager(token: new CancellationToken(canceled: true));
        Assert.Contains("用户取消", Assert.Throws<DownloadError>(() =>
            dm.Download("https://fixture.invalid/cached.bin", dest, size: bytes.Length, expand: false)).Message);
        Assert.Equal(bytes, File.ReadAllBytes(dest));
    }

    [Fact]
    public void CancelledDownload_InterruptsHttpRead_AndReportsUserCancel()
    {
        // 声称 16 MiB,实际只发 64 KiB 就停住:客户端会一直卡在 Read 上,只有取消能把它叫醒。
        using HangingDownloadServer server = new HangingDownloadServer(16 * 1024 * 1024, ChunkBytes);
        string dest = Path.Combine(_dir, "client.jar");
        using CancellationTokenSource cts = new CancellationTokenSource();

        // 故意不传 cancel 回调:令牌本身就是取消的唯一来源(这正是 Api 修复后的用法)。
        DownloadManager dm = new DownloadManager(threads: 1, token: cts.Token);
        Exception? error = null;
        Task download = Task.Run(() =>
        {
            try
            {
                dm.Download(server.Url, dest);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });

        Assert.True(server.WaitForFirstChunk(TimeSpan.FromSeconds(15)), "假服务器没收到下载请求,用例前提不成立");
        cts.Cancel();

        // 令牌没进 NetResponse 的话这里会一直等到读超时(几百秒),15 秒的等待就是那条断言的守门人
        Assert.True(download.Wait(TimeSpan.FromSeconds(15)), "取消后 Download 没有返回 —— 读没有看令牌");
        Assert.NotNull(error);
        Assert.Contains("用户取消", error!.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(dest), "取消的下载不该把目标文件当成完整产物留下");
    }

    [Fact]
    public void CancelledDownload_StopsWhileChunksAreStillFlowing()
    {
        // 服务端匀速发 8 MiB(每 16 KiB 停 2 ms);等它灌过 2 MiB 再取消。
        // 这时读一直有数据、不会阻塞,取消能停下来靠的是读循环里的逐块判定。
        using SlowStreamServer server = new SlowStreamServer(
            total: 8 * 1024 * 1024, chunk: 16 * 1024, delayMs: 2, readyAfterBytes: 2 * 1024 * 1024);
        string dest = Path.Combine(_dir, "slow.jar");
        using CancellationTokenSource cts = new CancellationTokenSource();
        DownloadManager dm = new DownloadManager(threads: 1, token: cts.Token);

        Exception? error = null;
        Task download = Task.Run(() =>
        {
            try
            {
                dm.Download(server.Url, dest);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });

        Assert.True(server.WaitUntilStreaming(TimeSpan.FromSeconds(15)), "下载没有真正开始灌数据,用例前提不成立");
        cts.Cancel();

        Assert.True(download.Wait(TimeSpan.FromSeconds(15)), "取消后 Download 没有返回");
        Assert.NotNull(error);
        Assert.Contains("用户取消", error!.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(dest), "取消的下载不该把目标文件当成完整产物留下");
    }

    /// <summary>
    /// 假下载源:先按 Content-Length 声明一个大文件,发一小段后挂住连接(不写也不关)。
    /// 客户端此时阻塞在 HTTP 读上 —— 只有取消(令牌打断 ReadAsync)才能结束它。
    /// </summary>
    private sealed class HangingDownloadServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly long _declaredSize;
        private readonly int _sendBytes;
        private readonly ManualResetEventSlim _firstChunk = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _release = new ManualResetEventSlim(false);
        private readonly Thread _accept;

        public string Url { get; }

        public HangingDownloadServer(long declaredSize, int sendBytes)
        {
            _declaredSize = declaredSize;
            _sendBytes = sendBytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/client.jar";
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "fake-dl-hang" };
            _accept.Start();
        }

        public bool WaitForFirstChunk(TimeSpan timeout) => _firstChunk.Wait(timeout);

        private void AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }
                StartWorker(client, "fake-dl-hang-conn");
            }
        }

        private void StartWorker(TcpClient client, string name)
        {
            Thread worker = new Thread(() => Serve(client)) { IsBackground = true, Name = name };
            worker.Start();
        }

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    string head = ReadHeaders(stream);
                    WriteHead(stream, _declaredSize);
                    if (head.Contains("Range:", StringComparison.OrdinalIgnoreCase))
                    {
                        return;   // 分段探测:回 200 让 DownloadManager 退回单连接
                    }
                    byte[] chunk = new byte[_sendBytes];
                    stream.Write(chunk, 0, chunk.Length);
                    stream.Flush();
                    _firstChunk.Set();
                    // 挂住:不写也不关,客户端只能靠取消脱身
                    _release.Wait(TimeSpan.FromSeconds(60));
                }
                catch (Exception)
                {
                }
            }
        }

        private static void WriteHead(NetworkStream stream, long length)
        {
            byte[] head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n" +
                "Content-Length: " + length + "\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Flush();
        }

        public void Dispose()
        {
            _release.Set();
            try
            {
                _listener.Stop();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// 假下载源:匀速发完声明长度(每块之间停一下),读不会阻塞 ——
    /// 用来验证取消是在读循环里被看见的,而不是靠底层读超时/阻塞中断。
    /// </summary>
    private sealed class SlowStreamServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly int _total;
        private readonly int _chunk;
        private readonly int _delayMs;
        private readonly int _readyAfterBytes;
        private readonly ManualResetEventSlim _streaming = new ManualResetEventSlim(false);
        private readonly Thread _accept;

        public string Url { get; }

        public SlowStreamServer(int total, int chunk, int delayMs, int readyAfterBytes)
        {
            _total = total;
            _chunk = chunk;
            _delayMs = delayMs;
            _readyAfterBytes = readyAfterBytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/slow.jar";
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "fake-dl-slow" };
            _accept.Start();
        }

        /// <summary>等到正文已经发出 readyAfterBytes 字节(客户端一定在读正文,而不是还在握手上)。</summary>
        public bool WaitUntilStreaming(TimeSpan timeout) => _streaming.Wait(timeout);

        private void AcceptLoop()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }
                Thread worker = new Thread(() => Serve(client)) { IsBackground = true, Name = "fake-dl-slow-conn" };
                worker.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    string head = ReadHeaders(stream);
                    byte[] header = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Length: " + _total + "\r\nConnection: close\r\n\r\n");
                    stream.Write(header, 0, header.Length);
                    if (head.Contains("Range:", StringComparison.OrdinalIgnoreCase))
                    {
                        return;   // 分段探测:回 200 即退回单连接,不用发正文
                    }
                    byte[] buffer = new byte[_chunk];
                    int sent = 0;
                    while (sent < _total)
                    {
                        int n = Math.Min(_chunk, _total - sent);
                        stream.Write(buffer, 0, n);
                        stream.Flush();
                        sent += n;
                        if (sent >= _readyAfterBytes)
                        {
                            _streaming.Set();
                        }
                        Thread.Sleep(_delayMs);
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _listener.Stop();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>读到空行为止(假服务器只需要看清请求里有没有 Range)。</summary>
    internal static string ReadHeaders(Stream stream)
    {
        StringBuilder sb = new StringBuilder();
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0)
            {
                break;
            }
            sb.Append((char)b);
            int n = sb.Length;
            if (n >= 4 && sb[n - 4] == '\r' && sb[n - 3] == '\n' && sb[n - 2] == '\r' && sb[n - 1] == '\n')
            {
                break;
            }
        }
        return sb.ToString();
    }
}
