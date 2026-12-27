using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class WorldEditionImportTests
{
    [Theory]
    [InlineData("bedrock", false)]
    [InlineData("bedrock", true)]
    [InlineData("gzip-java", false)]
    [InlineData("gzip-java", true)]
    [InlineData("raw-java", false)]
    [InlineData("raw-java", true)]
    public void JavaImportDistinguishesWorldMetadataEvenWithDbDirectory(string format, bool archive)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-world-edition-").FullName;
        try
        {
            string world = Directory.CreateDirectory(Path.Combine(root, "Map")).FullName;
            string db = Directory.CreateDirectory(Path.Combine(world, "db")).FullName;
            File.WriteAllText(Path.Combine(db, "CURRENT"), "MANIFEST-000001");
            byte[] level = { 10, 0, 0, 0 };
            if (format == "bedrock") level = new byte[] { 10, 0, 0, 0, 4, 0, 0, 0, 10, 0, 0, 0 };
            if (format == "gzip-java")
            {
                using var buffer = new MemoryStream();
                using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, true)) gzip.Write(level);
                level = buffer.ToArray();
            }
            File.WriteAllBytes(Path.Combine(world, "level.dat"), level);
            string source = world;
            if (archive)
            {
                source = Path.Combine(root, "Map.zip");
                ZipFile.CreateFromDirectory(world, source, CompressionLevel.Optimal, true);
            }
#if !WPF_CLIENT_TESTS
            // File drop and the Avalonia save-manager dialog decide on this before calling the Java importer.
            Assert.Equal(format == "bedrock", archive ? BedrockWorlds.InspectArchive(source) != null : BedrockWorlds.IsBedrockDirectory(source));
#endif
            string dest = Path.Combine(root, "java-saves");
            if (format == "bedrock")
            {
                Assert.Throws<InvalidDataException>(() => SaveManager.Import(source, dest));
                Assert.False(Directory.Exists(dest) && Directory.EnumerateDirectories(dest).Any());
            }
            else
            {
                string imported = SaveManager.Import(source, dest);
                Assert.Equal(level, File.ReadAllBytes(Path.Combine(imported, "level.dat")));
                Assert.Equal("MANIFEST-000001", File.ReadAllText(Path.Combine(imported, "db", "CURRENT")));
            }
            Assert.Equal(level, File.ReadAllBytes(Path.Combine(world, "level.dat")));
        }
        finally { Directory.Delete(root, true); }
    }
}
