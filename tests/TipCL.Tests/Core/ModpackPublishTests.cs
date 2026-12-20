using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class ModpackPublishTests
{
    [Fact]
    public void ExportDoesNotClaimAnotherPartialAndHonorsOverwrite()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("pack-test") { path = home };
            string config = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "config")).FullName, "settings.txt");
            File.WriteAllText(config, "original");
            string output = Path.Combine(home, "test.mrpack");
            string partial = output + ".part";
            File.WriteAllText(partial, "other export in progress");
            var options = ModpackExportOptions.Legacy();
            ModpackExport.Export(instance, output, options);
            Assert.True(File.Exists(partial));
            Assert.Equal("other export in progress", File.ReadAllText(partial));

            byte[] first = File.ReadAllBytes(output);
            File.WriteAllText(config, "updated");
            options.Overwrite = false;
            Assert.Throws<FileExistsError>(() => ModpackExport.Export(instance, output, options));
            Assert.Equal(first, File.ReadAllBytes(output));

            options.Overwrite = true;
            ModpackExport.Export(instance, output, options);
            using var zip = ZipFile.OpenRead(output);
            using var reader = new StreamReader(zip.GetEntry("overrides/config/settings.txt")!.Open());
            Assert.Equal("updated", reader.ReadToEnd());
            Assert.Equal(new[] { partial }, Directory.GetFiles(home, "*.part"));
        }
        finally { Directory.Delete(home, true); }
    }

    [Theory]
    [InlineData("mrpack", "mrpack")]
    [InlineData("curseforge", "zip")]
    public void ReexportToAnOverrideFolderKeepsOtherArchivesButNotItself(string format, string extension)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("pack-test") { path = home };
            string config = Directory.CreateDirectory(Path.Combine(home, "config")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(config, "sub")).FullName;
            string name = "profile." + extension;
            File.WriteAllText(Path.Combine(sub, name), "different source");
            string output = Path.Combine(config, name);
            var options = ModpackExportOptions.Legacy();
            options.Format = format;
            ModpackExport.Export(instance, output, options);
            var result = ModpackExport.Export(instance, output, options);
            using var archive = ZipFile.OpenRead(output);
            Assert.Null(archive.GetEntry("overrides/config/" + name));
            using var reader = new StreamReader(archive.GetEntry("overrides/config/sub/" + name)!.Open());
            Assert.Equal("different source", reader.ReadToEnd());
            Assert.Equal(1L, result["files_written"]);
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public async Task ConcurrentNoOverwriteExportsReportOnlyThePublishedWinner()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var sources = Enumerable.Range(0, 4).Select(index =>
            {
                string dir = Directory.CreateDirectory(Path.Combine(home, "source-" + index)).FullName;
                string config = Directory.CreateDirectory(Path.Combine(dir, "config")).FullName;
                File.WriteAllText(Path.Combine(config, "settings.txt"), "data " + index);
                return new Instance("pack-test") { path = dir };
            }).ToArray();
            using var start = new Barrier(sources.Length);
            string output = Path.Combine(home, "shared.mrpack");
            var jobs = sources.Select((inst, index) => Task.Factory.StartNew(() =>
            {
                var options = ModpackExportOptions.Legacy();
                options.Overwrite = false;
                if (!start.SignalAndWait(TimeSpan.FromSeconds(20))) throw new TimeoutException();
                try { ModpackExport.Export(inst, output, options); return index; }
                catch (FileExistsError) { return -1; }
                catch (IOException) when (File.Exists(output)) { return -1; }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            int winner = Assert.Single((await Task.WhenAll(jobs)).Where(n => n >= 0));
            using var zip = ZipFile.OpenRead(output);
            using var reader = new StreamReader(zip.GetEntry("overrides/config/settings.txt")!.Open());
            Assert.Equal("data " + winner, reader.ReadToEnd());
            Assert.Empty(Directory.GetFiles(home, "*.part"));
        }
        finally { Directory.Delete(home, true); }
    }
}
