using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class CurseForgeKindFilesTests
{
    [Theory]
    [InlineData("filtered")]
    [InlineData("legacy-filtered")]
    [InlineData("ambiguous-filtered")]
    [InlineData("fallback")]
    [InlineData("absent")]
    public void SlugOnlyResourcePackListsFilesFromTheRequestedProject(string mode)
    {
        var wanted = PyDict.Of("id", 200L, "slug", "spring", "classId", 12L);
        var mod = PyDict.Of("id", 101L, "slug", "spring", "classId", 6L);
        var similar = PyDict.Of("id", 102L, "slug", "spring-remix", "classId", 12L);
        if (mode == "legacy-filtered") wanted.Remove("classId");
        int wrongRequests = 0;
        using var net = TestNetworkIsolation.Fake(req =>
        {
            var uri = req.RequestUri!;
            string path = uri.AbsolutePath;
            object data;
            if (path.EndsWith("/mods/search", StringComparison.Ordinal))
            {
                bool filtered = uri.Query.Contains("classId=12", StringComparison.Ordinal);
                data = mode switch {
                    "filtered" or "legacy-filtered" => Py.L(wanted),
                    "ambiguous-filtered" => Py.L(similar, wanted),
                    "fallback" => filtered ? Py.L() : Py.L(mod, wanted),
                    _ => filtered ? Py.L() : Py.L(mod, similar) };
            }
            else if (path.EndsWith("/files", StringComparison.Ordinal))
            {
                bool correct = path.EndsWith("/mods/200/files", StringComparison.Ordinal);
                if (!correct) ++wrongRequests;
                data = Py.L(PyDict.Of("id", 301L, "fileName", correct ? "spring-resources.zip" : "other-project.jar"));
            }
            else return new(HttpStatusCode.NotFound);
            return new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
        });
        var rows = CatalogFiles.ListProjectFiles(new DownloadManager(1),
            PyDict.Of("source", "curseforge", "slug", "spring", "kind", "resourcepack"));
        Assert.Equal(0, wrongRequests);
        Assert.Equal(mode == "absent" ? 0 : 1, rows.Count);
        if (rows.Count > 0)
            Assert.Equal("spring-resources.zip", Py.S(((PyDict)rows.Single())["filename"]));
    }
}
