using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class ContentExportPublicationTests
{
    [Fact]
    public void FailedFolderExportLeavesNoIncompleteArchiveAndKeepsOtherExports()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var inst = new Instance("resource-export") { path = home };
            string pack = Directory.CreateDirectory(Path.Combine(home, "resourcepacks", "Workshop")).FullName;
            string settings = Path.Combine(pack, "pack.mcmeta");
            File.WriteAllText(settings, "pack metadata");
            string dest = Directory.CreateDirectory(Path.Combine(home, "out")).FullName;
            string previous = Path.Combine(dest, "Workshop.zip");
            File.WriteAllText(previous, "previous export");
            using (File.Open(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.ThrowsAny<IOException>(() => ContentExport.ExportOne(inst, "resourcepack", "Workshop", dest));
            Assert.Equal(new[] { previous }, Directory.GetFiles(dest));
            Assert.Equal("previous export", File.ReadAllText(previous));

            string result = ContentExport.ExportOne(inst, "resourcepack", "Workshop", dest);
            Assert.Equal(Path.Combine(dest, "Workshop (2).zip"), result);
            using var zip = ZipFile.OpenRead(result);
            using var reader = new StreamReader(zip.GetEntry("pack.mcmeta")!.Open());
            Assert.Equal("pack metadata", reader.ReadToEnd());
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void ExportingIntoTheSourceFolderIsRefusedWithoutAnArchive()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var inst = new Instance("resource-export") { path = home };
            string pack = Directory.CreateDirectory(Path.Combine(home, "resourcepacks", "Workshop")).FullName;
            string file = Path.Combine(pack, "pack.mcmeta");
            File.WriteAllText(file, "normal");
            Assert.Throws<ExportError>(() => ContentExport.ExportOne(inst, "resourcepack", "Workshop", pack));
            Assert.Equal(new[] { file }, Directory.GetFiles(pack));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public async Task SimultaneousFileExportsKeepEachPayloadAndNumberedName()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string dest = Directory.CreateDirectory(Path.Combine(home, "exports")).FullName;
            using var start = new Barrier(4);
            var jobs = Enumerable.Range(0, 4).Select(number =>
            {
                string source = Directory.CreateDirectory(Path.Combine(home, "source-" + number)).FullName;
                var inst = new Instance("resource-export") { path = source };
                string mod = Path.Combine(Directory.CreateDirectory(Path.Combine(source, "mods")).FullName, "fixture.jar");
                File.WriteAllText(mod, "payload " + number);
                return Task.Factory.StartNew(() =>
                {
                    if (!start.SignalAndWait(TimeSpan.FromSeconds(20))) throw new TimeoutException();
                    return ContentExport.ExportOne(inst, "mod", "fixture.jar", dest);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }).ToArray();
            string[] paths = await Task.WhenAll(jobs);
            Assert.Equal(paths.Length, paths.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(paths.Length, Directory.GetFiles(dest).Length);
            for (int n = 0; n < paths.Length; n++) Assert.Equal("payload " + n, File.ReadAllText(paths[n]));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void RelativeFolderExportStillReturnsTheAbsoluteArchivePath()
    {
        string child = "content-export-" + Guid.NewGuid().ToString("N");
        string root = Directory.CreateDirectory(Path.Combine(Utils.ROOT, child)).FullName;
        try
        {
            var inst = new Instance("resource-export") { path = root };
            string pack = Directory.CreateDirectory(Path.Combine(root, "resourcepacks", "Workshop")).FullName;
            File.WriteAllText(Path.Combine(pack, "pack.mcmeta"), "normal");
            string output = ContentExport.ExportOne(inst, "resourcepack", "Workshop", Path.Combine(child, "out"));
            Assert.Equal(Path.Combine(root, "out", "Workshop.zip"), output);
        }
        finally { Directory.Delete(root, true); }
    }
}
