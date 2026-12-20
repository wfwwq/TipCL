using System;
using System.IO;
using System.IO.Compression;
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
}
