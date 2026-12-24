using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Tests;

// Exercise the built-in offline-replay transport. Return only fixture bytes on loopback.
internal sealed class CatalogHttpReplay : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly string previous = Environment.GetEnvironmentVariable("TIPCL_HTTP_REPLAY");
    private readonly Task worker;

    public CatalogHttpReplay(Func<string, byte[]> respond)
    {
        listener.Start();
        Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port);
        worker = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                const string header = "X-TipCL-Replay-Url:";
                string line, url = "";
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token)))
                    if (line.StartsWith(header, StringComparison.OrdinalIgnoreCase)) url = line.Substring(header.Length).Trim();
                byte[] body = respond(url);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n"), stop.Token);
                await stream.WriteAsync(body, stop.Token);
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", previous);
        stop.Cancel();
        try { await worker; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { listener.Stop(); stop.Dispose(); }
    }
}
