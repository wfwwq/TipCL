// P2 回归:微软设备码登录的取消必须真的生效 —— 取消后轮询立刻停止,不再等令牌,也就不会写账号。
// 用本机 TCP sink 冒充 login.live.com 的令牌端点(AuthHttp 的 TIPCL_HTTP_REPLAY 会把请求重定向到它),
// 不联网、不依赖真实微软服务。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class MicrosoftAuthenticatorCancelTests
{
    [Fact]
    public void AlreadyCancelled_ThrowsBeforeAnyRequest()
    {
        using PendingTokenSink sink = new PendingTokenSink();
        string? previous = Environment.GetEnvironmentVariable("TIPCL_HTTP_REPLAY");
        Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", sink.BaseUrl);
        try
        {
            using CancellationTokenSource cts = new CancellationTokenSource();
            cts.Cancel();
            MicrosoftAuthenticator auth = new MicrosoftAuthenticator();

            Assert.Throws<OperationCanceledException>(() =>
                auth.PollToken("device-code", interval: 1L, expires_in: 60L, on_status: null!, cancel: cts.Token));

            // 取消后连一次轮询请求都不该发出去。
            Assert.Equal(0, sink.RequestCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", previous);
        }
    }

    [Fact]
    public async Task CancelledWhileWaiting_StopsImmediatelyInsteadOfPollingToTimeout()
    {
        using PendingTokenSink sink = new PendingTokenSink();
        string? previous = Environment.GetEnvironmentVariable("TIPCL_HTTP_REPLAY");
        Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", sink.BaseUrl);
        try
        {
            using CancellationTokenSource cts = new CancellationTokenSource();
            MicrosoftAuthenticator auth = new MicrosoftAuthenticator();
            Stopwatch watch = Stopwatch.StartNew();

            Task<string> polling = Task.Run(() =>
            {
                try
                {
                    auth.PollToken("device-code", interval: 1L, expires_in: 120L, on_status: null!, cancel: cts.Token);
                    return "returned-token";
                }
                catch (OperationCanceledException)
                {
                    return "cancelled";
                }
                catch (Exception ex)
                {
                    return ex.GetType().Name;
                }
            });

            // 等第一次轮询真的打出去，再取消，确保测的是「轮询中途取消」而不是「还没开始就取消」。
            Assert.True(sink.WaitForRequest(TimeSpan.FromSeconds(10)), "轮询请求没有到达本机 sink");
            cts.Cancel();

            string outcome = await polling.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("cancelled", outcome);
            // 旧实现用 Thread.Sleep 且不检查令牌，取消后要等满 expires_in 才退出；这里必须很快返回。
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"取消后退出太慢: {watch.Elapsed}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", previous);
        }
    }

    /// <summary>冒充 login.live.com 的令牌端点：永远回 authorization_pending，并记下请求次数。</summary>
    private sealed class PendingTokenSink : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _seen = new(false);
        private volatile bool _stopped;
        private int _count;

        public PendingTokenSink()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            BaseUrl = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public string BaseUrl { get; }

        public int RequestCount => Volatile.Read(ref _count);

        public bool WaitForRequest(TimeSpan timeout) => _seen.Wait(timeout);

        public void Dispose()
        {
            _stopped = true;
            try { _listener.Stop(); } catch (Exception) { }
            _seen.Dispose();
        }

        private void Loop()
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception) { return; }
                try
                {
                    using (client)
                    {
                        Handle(client);
                    }
                }
                catch (Exception)
                {
                    // 客户端被取消/断开都算正常收尾
                }
            }
        }

        private void Handle(TcpClient client)
        {
            NetworkStream stream = client.GetStream();
            List<byte> buffer = new List<byte>();
            byte[] chunk = new byte[4096];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int n = stream.Read(chunk, 0, chunk.Length);
                if (n <= 0) return;
                buffer.AddRange(chunk.AsSpan(0, n).ToArray());
                headerEnd = FindHeaderEnd(buffer);
            }
            string head = Encoding.UTF8.GetString(buffer.ToArray());
            int contentLength = 0;
            foreach (string line in head.Split("\r\n"))
            {
                int i = line.IndexOf(':');
                if (i > 0 && line.Substring(0, i).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(line.Substring(i + 1).Trim(), out contentLength);
                }
            }
            while (buffer.Count < headerEnd + contentLength)
            {
                int n = stream.Read(chunk, 0, chunk.Length);
                if (n <= 0) break;
                buffer.AddRange(chunk.AsSpan(0, n).ToArray());
            }

            Interlocked.Increment(ref _count);
            _seen.Set();

            byte[] body = Encoding.UTF8.GetBytes("{\"error\":\"authorization_pending\"}");
            string response = "HTTP/1.1 400 Bad Request\r\n"
                + "Content-Type: application/json\r\n"
                + "Content-Length: " + body.Length + "\r\n"
                + "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.UTF8.GetBytes(response);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static int FindHeaderEnd(List<byte> bytes)
        {
            for (int i = 3; i < bytes.Count; i++)
            {
                if (bytes[i - 3] == 13 && bytes[i - 2] == 10 && bytes[i - 1] == 13 && bytes[i] == 10)
                {
                    return i + 1;
                }
            }
            return -1;
        }
    }
}
