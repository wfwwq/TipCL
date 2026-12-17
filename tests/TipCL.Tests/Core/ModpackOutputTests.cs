using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class ModpackOutputTests
{
    [Fact]
    public void DesktopExportPreservesLateDestinationAndUnrelatedPartialFile()
    {
        string previous = Utils.ROOT;
        var config = Config.CONFIG.data.Copy();
        var home = Directory.CreateTempSubdirectory("tipcl-modpack-output-");
        try
        {
            Utils.SetRoot(home.FullName);
            Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
            Config.CONFIG.Set("community_source", "official");
            var inst = new Instance(Instances.RootName());
            inst.Create();
            File.WriteAllText(Path.Combine(inst.path, "mods", "fixture.jar"), "sample");
            var target = Path.Combine(home.FullName, "output", "sample.mrpack");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var other = target + ".part";
            File.WriteAllText(other, "unrelated");
            var offline = new DownloadManager(cancel: () => true);
            bool appeared = false;
            Assert.Throws<FileExistsError>(() => ExportPack.ExportMrpack(inst, target, offline, (_, _, _) =>
            {
                if (!appeared) { File.WriteAllText(target, "another completed export"); appeared = true; }
            }));
            Assert.True(appeared);
            Assert.Equal("another completed export", File.ReadAllText(target));
            Assert.Equal("unrelated", File.ReadAllText(other));

            ExportPack.ExportMrpack(inst, target, offline); // explicit desktop overwrite of the already visible file
            using (var zip = ZipFile.OpenRead(target))
            {
                Assert.NotNull(zip.GetEntry("modrinth.index.json"));
                Assert.NotNull(zip.GetEntry("overrides/mods/fixture.jar"));
            }
            Assert.Equal("unrelated", File.ReadAllText(other));
            Assert.Equal(2, Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)!).Count());
        }
        finally { Utils.SetRoot(previous); Config.CONFIG.data = config; home.Delete(true); }
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public void FailingZipWriterCannotTruncatePriorArchive()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-export-interrupted-");
        try
        {
            var target = Path.Combine(home.FullName, "output.zip");
            File.WriteAllText(target, "prior");
            var host = new CompositionHost();
            Assert.Throws<IOException>(() => new ModpackOutput(target, overwrite: true).Write(host, host.ModpackEpoch, zip =>
            {
                zip.CreateEntry("already-started");
                throw new IOException("fixture read interrupted");
            }));
            Assert.Equal("prior", File.ReadAllText(target));
            Assert.Equal(target, Assert.Single(Directory.GetFiles(home.FullName)));
        }
        finally { home.Delete(true); }
    }
#endif
}
