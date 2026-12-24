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

public class ModrinthSelectedFileTests
{
    [Theory]
    [InlineData(true, true, "sha1")]
    [InlineData(false, true, "sha512")]
    [InlineData(true, false, "sha512")]
    [InlineData(false, false, "sha1")]
    public void InstallUsesVersionFileDigestAndOnlyReusesMatchingBytes(bool mod, bool selectById, string algorithm)
    {
        static byte[] Archive(byte marker)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry("version.txt", CompressionLevel.NoCompression).Open())
                entry.WriteByte(marker);
            return stream.ToArray();
        }

        string root = Directory.CreateTempSubdirectory("tipcl-modrinth-file-").FullName;
        try
        {
            var instance = new Instance("fixture") { path = root };
            string folder = mod ? "mods" : "resourcepacks";
            string name = mod ? "fixture.jar" : "fixture.zip";
            string path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, folder)).FullName, name);
            byte[] old = Archive(1), selected = Archive(2);
            Assert.Equal(old.Length, selected.Length);
            File.WriteAllBytes(path, old);
            string hash = Convert.ToHexString(algorithm == "sha1" ? SHA1.HashData(selected) : SHA512.HashData(selected));
            var file = PyDict.Of("filename", name, "url", "https://fixture.invalid/" + name,
                "primary", true, "size", (long)selected.Length, "hashes", PyDict.Of(algorithm, hash));
            var version = PyDict.Of("id", "selected", "version_number", "2", "files", Py.L(file), "loaders", Py.L("fabric"));
            int transfers = 0;
            using var net = TestNetworkIsolation.Fake(request =>
            {
                string target = request.RequestUri!.AbsolutePath;
                if (target.EndsWith("/" + name, StringComparison.Ordinal))
                {
                    transfers++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(selected) };
                }
                object? metadata = target.EndsWith("/version/selected") ? version :
                    target.EndsWith("/project/demo/version") ? Py.L(version) : null;
                return metadata == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(metadata)) };
            });
            void Install()
            {
                string? id = selectById ? "selected" : null;
                if (mod) Mods.InstallModrinthMod(new DownloadManager(1), "demo", instance, "1.20.1", "fabric", version_id: id);
                else Mods.InstallModrinthContent(new DownloadManager(1), "demo", instance, folder, "1.20.1", version_id: id);
            }
            Install();
            Assert.Equal(selected, File.ReadAllBytes(path));
            Install();
            Assert.Equal(1, transfers);
        }
        finally { Directory.Delete(root, true); }
    }
}
