using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class TempPackDownloadTests
{
    [Theory]
    [InlineData(".zip", false)]
    [InlineData(".mrpack", false)]
    [InlineData(".zip", true)]
    [InlineData(".mrpack", true)]
    public void CancelledRemoteImportsReleaseTheirTemporaryArchive(string ext, bool afterPublish)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            archive.CreateEntry("config/inert.txt");
        using var net = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(bytes.ToArray()) });
        using var cts = new CancellationTokenSource();
        string? path = null;
        bool existed = false;
        var tracker = new DownloadTracker();
        var dm = new DownloadManager(tracker: tracker, token: cts.Token, on_progress: (_, _, _) =>
        {
            var state = tracker.Snapshot();
            if (state.phase != (afterPublish ? "done" : "verify")) return;
            path = Path.Combine(Path.GetTempPath(), Path.GetFileName(state.filename));
            existed = File.Exists(afterPublish ? path : path + ".part");
            if (afterPublish) throw new TaskCancelled();
            cts.Cancel();
        });

        try
        {
            void Import() => Modpack.InstallAuto(dm, "https://example.invalid/" + Guid.NewGuid().ToString("N") + ext, new Instance());
            if (afterPublish) Assert.Throws<TaskCancelled>(Import);
            else Assert.Contains("用户取消", Assert.Throws<DownloadError>(Import).Message);
            Assert.True(existed);
            Assert.Equal(ext, Path.GetExtension(path));
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".part"));
        }
        finally
        {
            if (path != null) { File.Delete(path); File.Delete(path + ".part"); }
        }
    }
}
