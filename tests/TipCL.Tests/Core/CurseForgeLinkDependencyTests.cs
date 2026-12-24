using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CurseForgeLinkDependencyTests
{
    [Theory]
    [InlineData("required")]
    [InlineData("transitive")]
    [InlineData("optional")]
    [InlineData("none")]
    public void ExactFileLinksInstallOnlyRequiredDependencies(string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-cf-link-deps-").FullName;
        try
        {
            var inst = new Instance("test") { path = home };
            string mods = Path.Combine(home, "versions", "selected", "mods");
            using var archive = new MemoryStream();
            using (var jar = new ZipArchive(archive, ZipArchiveMode.Create, true))
            using (var marker = new StreamWriter(jar.CreateEntry("fixture").Open())) marker.Write("test");
            byte[] bytes = archive.ToArray();
            PyDict Edge(long id, long relation) => PyDict.Of("modId", id, "relationType", relation);
            PyDict FileRow(long id, string name, params object[] deps) => PyDict.Of("id", id + 9000, "modId", id,
                "fileName", name + ".jar", "downloadUrl", "https://fixture.invalid/" + name + ".jar",
                "fileLength", bytes.LongLength, "dependencies", Py.L(deps));
            var primary = mode == "none" ? FileRow(101, "spring") : FileRow(101, "spring", Edge(102, mode == "optional" ? 2 : 3));
            var library = mode == "transitive" ? FileRow(102, "library", Edge(103, 3), Edge(101, 3)) : FileRow(102, "library");
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith(".jar", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                object? data = path.EndsWith("/mods/search", StringComparison.Ordinal) ? Py.L(PyDict.Of("id", 101L, "name", "Spring", "slug", "spring", "classId", 6L))
                    : path.EndsWith("/mods/101/files/9101", StringComparison.Ordinal) ? primary
                    : path.EndsWith("/mods/102", StringComparison.Ordinal) ? PyDict.Of("id", 102L, "name", "Library", "latestFiles", Py.L(library))
                    : path.EndsWith("/mods/103", StringComparison.Ordinal) ? PyDict.Of("id", 103L, "name", "Nested", "latestFiles", Py.L(FileRow(103, "nested"))) : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            var result = Mods.InstallModFromSource(new DownloadManager(1), "https://www.curseforge.com/minecraft/mc-mods/spring/files/9101", inst, mods_dir: mods);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(mods, "spring.jar")));
            bool required = mode == "required" || mode == "transitive";
            Assert.Equal(required, File.Exists(Path.Combine(mods, "library.jar")));
            Assert.Equal(mode == "transitive", File.Exists(Path.Combine(mods, "nested.jar")));
            if (required) Assert.Contains("Library", Py.ListOr(result.Get("dependencies")));
            Assert.False(File.Exists(Path.Combine(home, "mods", "library.jar")));
        }
        finally { Directory.Delete(home, true); }
    }
}
