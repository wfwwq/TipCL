using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class WorldDownloadCacheTests
{
    [Fact]
    public void DistinctWorldDownloadsWithTheSameFilenameUseTheirOwnBytes()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        string originalRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(home);
            using var first = new MapServer("Lake");
            using var second = new MapServer("Mesa");
            var instance = new Instance("world-cache") { path = Path.Combine(home, "instance") };
            var dm = new DownloadManager(1L);
            void Install(MapServer server, string expected)
            {
                var result = Worlds.InstallWorld(dm, PyDict.Of("url", server.Url), instance);
                Assert.Contains(expected, Py.ListOr(result.Get("files")));
                Assert.Equal(expected, File.ReadAllText(Path.Combine(instance.path, "saves", expected, "level.dat")));
            }
            Install(first, "Lake");
            Install(second, "Mesa");
            int requests = second.Requests;
            Assert.True(requests > 0);
            Install(second, "Mesa");
            Assert.Equal(requests, second.Requests);
        }
        finally { Utils.SetRoot(originalRoot); Directory.Delete(home, true); }
    }

    private sealed class MapServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly byte[] payload;
        private readonly Thread worker;
        private int requests;
        public int Requests => Volatile.Read(ref requests);
        public string Url => "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/world.zip";
        public MapServer(string world)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry(world + "/level.dat").Open()))
                writer.Write(world);
            payload = buffer.ToArray();
            listener.Start();
            worker = new Thread(Serve) { IsBackground = true };
            worker.Start();
        }
        private void Serve()
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                using (client)
                {
                    try
                    {
                        using var stream = client.GetStream();
                        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                        while (reader.ReadLine() is { Length: > 0 }) { }
                        Interlocked.Increment(ref requests);
                        byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
                        stream.Write(headers);
                        stream.Write(payload);
                    }
                    catch (IOException) { }
                }
            }
        }
        public void Dispose() { listener.Stop(); worker.Join(2000); }
    }
}
