// Net 重试/取消回归(audit: Net.cs ReadTimeout 被当成可重试错误 + 读阻塞期间取消不生效)。
//
// 为什么补:Net.Request 旧实现用两个 catch 分支,第二个把第一个特意排除的 ReadTimeout 又捞回去重试;
// 而 HttpClient 的读超时抛的是 TaskCanceledException(OperationCanceledException 的子类),
// 与用户取消同型,只靠异常类型分不开。这里用注入的 HttpMessageHandler(仓库既有的
// HttpHandlerHook 注入点)钉住三件事:
//   1 读超时仍按策略重试,但最多 2 次(Retries 调到 10 也不会等 10 个 90s);
//   2 用户取消立刻抛出,一次都不重试;
//   3 取消令牌真的传到了响应体读取循环(ReadAsync 被立刻打断,不用等满 ReadTimeout)。
//
// 全部走假 handler,不联网;测试结束还原 hook 与 Net 的共享 HttpClient。
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class NetRetryCancelTests
{
    private const string Url = "https://net-retry.invalid/probe";

    /// <summary>读超时:Retries 再大也只能重试 MAX_READ_TIMEOUT_RETRIES 次,且类型必须是 ReadTimeout。</summary>
    [Fact]
    public void ReadTimeout_IsRetriedButCapped()
    {
        HangingHandler handler = new HangingHandler();
        using NetHandlerHook hook = new NetHandlerHook(handler);

        NetError err = Assert.Throws<NetError>(() => Net.Request(Url, new Net.RequestOptions
        {
            ConnectTimeout = 0.4,
            ReadTimeout = 0.4,
            Retries = 10,
        }));

        Assert.Equal("ReadTimeout", err.PyType);
        // 首次 + 最多 2 次读超时重试;Retries=10 也不能把上限放大
        Assert.Equal(3, handler.Attempts);
    }

    /// <summary>用户取消:立刻抛出 OperationCanceledException,不重试、不等满 ReadTimeout。</summary>
    [Fact]
    public void UserCancel_ThrowsImmediatelyWithoutRetry()
    {
        HangingHandler handler = new HangingHandler();
        using NetHandlerHook hook = new NetHandlerHook(handler);
        using CancellationTokenSource cts = new CancellationTokenSource();
        cts.CancelAfter(200);
        Stopwatch sw = Stopwatch.StartNew();

        Assert.ThrowsAny<OperationCanceledException>(() => Net.Request(Url, new Net.RequestOptions
        {
            ConnectTimeout = 10,
            ReadTimeout = 10,
            Retries = 5,
            Token = cts.Token,
        }));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"取消耗时 {sw.Elapsed.TotalSeconds:F1}s,疑似在重试");
        Assert.Equal(1, handler.Attempts);
    }

    /// <summary>取消令牌要一路传到响应体读取循环:读阻塞时取消能立刻打断,而不是等读超时。</summary>
    [Fact]
    public void CancelToken_ReachesBodyReadLoop()
    {
        using HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream()),
        };
        using NetHandlerHook hook = new NetHandlerHook(new FixedResponseHandler(response));
        using CancellationTokenSource cts = new CancellationTokenSource();
        using NetResponse resp = Net.Request(Url, new Net.RequestOptions
        {
            ConnectTimeout = 10,
            ReadTimeout = 10,
            Token = cts.Token,
        });
        cts.CancelAfter(200);
        Stopwatch sw = Stopwatch.StartNew();

        Assert.ThrowsAny<OperationCanceledException>(() => resp.Content());

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"读阻塞取消耗时 {sw.Elapsed.TotalSeconds:F1}s,疑似没走到 ReadAsync 的取消");
    }

    /// <summary>把 Net 通道的共享 HttpClient 换成假 handler;Dispose 时还原注入点并重建客户端。</summary>
    private sealed class NetHandlerHook : IDisposable
    {
        private readonly Func<HttpMessageHandler, string, HttpMessageHandler>? _previous;

        public NetHandlerHook(HttpMessageHandler handler)
        {
            _previous = HttpHandlerHook.Wrap;
            HttpHandlerHook.Wrap = (inner, channel) => channel == HttpHandlerHook.ChannelNet ? handler : inner;
            Net.ResetClients();
        }

        public void Dispose()
        {
            HttpHandlerHook.Wrap = _previous;
            Net.ResetClients();
        }
    }

    /// <summary>模拟一直等不到响应头/超时:HttpClient 的令牌一取消就抛 TaskCanceledException。</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class FixedResponseHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage _response;

        public FixedResponseHandler(HttpResponseMessage response) => _response = response;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _response.RequestMessage ??= request;
            return Task.FromResult(_response);
        }
    }

    /// <summary>响应体永远不返回数据,只等取消令牌 —— 模拟读阻塞。</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Stall(cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => new ValueTask<int>(Stall(cancellationToken));

        private static async Task<int> Stall(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }
    }
}
