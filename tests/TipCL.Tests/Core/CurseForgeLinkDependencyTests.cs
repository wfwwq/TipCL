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

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true, true)]
    public void PastedProjectAndFileLinksUseTheChosenGameAndLoader(bool exactFile, bool explicitTarget, bool similarResultFirst = false)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-link-compat-").FullName;
        try
        {
            var inst = new Instance("test") { path = home };
            string mods = Path.Combine(home, "versions", "selected", "mods");
            using var archive = new MemoryStream();
            using (var jar = new ZipArchive(archive, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(jar.CreateEntry("fixture").Open())) writer.Write("test");
            byte[] bytes = archive.ToArray();
            PyDict Row(long id, string name, string game, string loader, params object[] deps) =>
                PyDict.Of("id", id, "fileName", name + ".jar", "downloadUrl", "https://fixture.invalid/" + name + ".jar",
                    "fileLength", bytes.LongLength, "gameVersions", Py.L(game, loader), "dependencies", Py.L(deps));
            var dep = PyDict.Of("modId", 102L, "relationType", 3L);
            var pinned = Row(9101, "pinned", "1.21", "Fabric", dep);
            var project = PyDict.Of("id", 101L, "slug", "spring", "name", "Spring", "classId", 6L, "latestFiles",
                Py.L(Row(9100, "old", "1.20", "Forge", dep), Row(9102, "unrelated-loader", "1.21", "Forge", dep), pinned));
            var other = PyDict.Of("id", 103L, "slug", "spring-remix", "name", "Spring Remix", "classId", 6L,
                "latestFiles", Py.L(Row(9301, "wrong-project", "1.21", "Fabric")));
            var library = PyDict.Of("id", 102L, "latestFiles", Py.L(Row(9200, "old-dep", "1.20", "Forge"),
                Row(9202, "unrelated-dep", "1.21", "Forge"), Row(9201, "selected-dep", "1.21", "Fabric")));
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith(".jar", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                object? data = path.EndsWith("/mods/search", StringComparison.Ordinal) ? (similarResultFirst ? Py.L(other, project) : Py.L(project))
                    : path.EndsWith("/mods/103", StringComparison.Ordinal) ? other
                    : path.EndsWith("/mods/101/files/9101", StringComparison.Ordinal) ? pinned
                    : path.EndsWith("/mods/101", StringComparison.Ordinal) ? project
                    : path.EndsWith("/mods/102", StringComparison.Ordinal) ? library : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            string url = "https://www.curseforge.com/minecraft/mc-mods/spring" + (exactFile ? "/files/9101" : "");
            Mods.InstallModFromSource(new DownloadManager(1), url, inst, explicitTarget ? "1.21" : null,
                explicitTarget ? "fabric" : null, mods_dir: mods);
            Assert.True(File.Exists(Path.Combine(mods, (exactFile || explicitTarget ? "pinned" : "old") + ".jar")));
            Assert.True(File.Exists(Path.Combine(mods, explicitTarget ? "selected-dep.jar" : "old-dep.jar")));
            Assert.Equal(2, Directory.GetFiles(mods).Length);
        }
        finally { Directory.Delete(home, true); }
    }
}
