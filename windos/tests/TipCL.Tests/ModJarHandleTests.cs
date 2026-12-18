using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests;

public class ModJarHandleTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InspectionReleasesTheJarBeforeReturning(bool validArchive)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-jar-handle-").FullName;
        string jar = Path.Combine(root, "fixture.jar");
        try
        {
            if (validArchive)
            {
                using var archive = ZipFile.Open(jar, ZipArchiveMode.Create);
                using var writer = new StreamWriter(archive.CreateEntry("fabric.mod.json").Open());
                writer.Write("{\"schemaVersion\":1,\"id\":\"test_fixture\",\"version\":\"1.0.0\"}");
            }
            else File.WriteAllText(jar, "not a ZIP");

            PyDict result = Conflict.InspectJar(jar);
            if (validArchive)
            {
                Assert.Equal("test_fixture", result["id"]);
                Assert.Null(result.Get("error"));
            }
            else Assert.NotNull(result.Get("error"));

            // Open rather than delete so this also detects a leaked FileStream on Linux.
            using var exclusive = new FileStream(jar, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.Length > 0);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
