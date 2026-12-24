using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CurseForgeInstallFileTests
{
    [Theory]
    [InlineData(true, true, "online")]
    [InlineData(false, true, "online")]
    [InlineData(true, false, "online")]
    [InlineData(false, false, "online")]
    [InlineData(true, true, "cancel")]
    [InlineData(false, true, "cancel")]
    [InlineData(true, true, "mirror")]
    [InlineData(false, true, "offline")]
    public void InstallingASelectedFilePublishesItsBytesOrKeepsThePreviousArchive(bool mod, bool sha1, string mode)
    {
        static byte[] Archive(byte marker)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var entry = zip.CreateEntry("version.txt", CompressionLevel.NoCompression).Open()) entry.WriteByte(marker);
            return stream.ToArray();
        }

        string root = Directory.CreateTempSubdirectory("tipcl-cf-install-").FullName;
        try
        {
            string folder = mod ? "mods" : "resourcepacks";
            string name = mod ? "fixture.jar" : "fixture.zip";
            string dest = Path.Combine(Directory.CreateDirectory(Path.Combine(root, folder)).FullName, name);
            byte[] old = Archive(1), selected = Archive(2);
            Assert.Equal(old.Length, selected.Length);
            File.WriteAllBytes(dest, old);
            var file = PyDict.Of("id", 2001L, "fileName", name, "downloadUrl", "https://fixture.invalid/" + name,
                "fileLength", (long)selected.Length, "hashes", sha1
                    ? Py.L(PyDict.Of("algo", 1L, "value", Convert.ToHexString(SHA1.HashData(selected))))
                    : Py.L());
            var detail = PyDict.Of("data", PyDict.Of("id", 101L, "name", "demo", "latestFiles", Py.L(file)));
            var inst = new Instance("fixture") { path = root };
            int transfers = 0;
            using var net = TestNetworkIsolation.Fake(request =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/mods/101", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(detail)) };
                if (mode == "offline" || (mode == "mirror" && request.RequestUri.Host == "fixture.invalid"))
                    return new(HttpStatusCode.NotFound);
                transfers++;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(selected) };
            });
            void Install()
            {
                Action<string, long, long>? progress = mode == "cancel" ? (_, _, _) => throw new TaskCancelled() : null;
                if (mod) Mods.InstallCurseforgeMod(new DownloadManager(1), 101L, inst, "1.20.1", "forge", on_progress: progress, file_id: 2001L);
                else Mods.InstallCfContent(new DownloadManager(1), 101L, inst, folder, "1.20.1", on_progress: progress, file_id: 2001L);
            }
            if (mode == "cancel" || mode == "offline")
            {
                var error = Record.Exception(Install);
                Assert.True(File.Exists(dest), "A failed transfer must not delete a previously installed release");
                Assert.Equal(old, File.ReadAllBytes(dest));
                if (mode == "cancel") Assert.IsType<TaskCancelled>(error);
                else Assert.NotNull(error);
                Assert.Equal(0, transfers);
            }
            else
            {
                Install();
                Assert.Equal(selected, File.ReadAllBytes(dest));
                Install();
                Assert.Equal(sha1 ? 1 : 2, transfers);
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
