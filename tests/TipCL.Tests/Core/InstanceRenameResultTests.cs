using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class InstanceRenameResultTests
{
    [Fact]
    public void FailedMetadataWriteKeepsTheFolderSelectionAndInstanceHandle()
    {
        string temp = Directory.CreateTempSubdirectory().FullName;
        string oldRoot = Utils.ROOT;
        var config = Config.CONFIG;
        object oldFolder = config.Get("instances_dir");
        object oldSelection = config.Get("default_instance");
        try
        {
            Utils.SetRoot(temp);
            string parent = Directory.CreateDirectory(Path.Combine(temp, "instances")).FullName;
            string original = Directory.CreateDirectory(Path.Combine(parent, "Original")).FullName;
            string renamed = Path.Combine(parent, "Renamed");
            string marker = Path.Combine(original, ".instance.json");
            File.WriteAllText(marker, "{}");
            File.WriteAllText(Path.Combine(original, "fixture.txt"), "contents");
            config.Set("instances_dir", parent);
            config.Set("default_instance", "Original");
            config.Save();
            var instance = new Instance("Original");
            Assert.Equal(original, instance.path);
            File.Delete(marker);
            Directory.CreateDirectory(marker); // A broken metadata destination cannot be replaced by a JSON file.

            Assert.NotNull(Record.Exception(() => instance.Rename("Renamed")));
            Assert.True(Directory.Exists(original));
            Assert.False(Directory.Exists(renamed));
            Assert.Equal("contents", File.ReadAllText(Path.Combine(original, "fixture.txt")));
            Assert.Equal("Original", instance.name);
            Assert.Equal(original, instance.path);
            Assert.Equal("Original", config.Get("default_instance"));
            Assert.Equal("Original", new LauncherConfig().Get("default_instance"));

            Directory.Delete(marker);
            File.WriteAllText(marker, "{\"tag\":\"keep\"}");
            instance.Rename("Renamed");
            Assert.False(Directory.Exists(original));
            Assert.Equal("contents", File.ReadAllText(Path.Combine(renamed, "fixture.txt")));
            Assert.Equal(renamed, instance.path);
            Assert.Equal("Renamed", instance.name);
            Assert.Equal("Renamed", instance.Meta().Get("name"));
            Assert.Equal("keep", instance.Meta().Get("tag"));
            Assert.Equal("Renamed", new LauncherConfig().Get("default_instance"));
        }
        finally
        {
            Utils.SetRoot(oldRoot);
            config.Set("instances_dir", oldFolder);
            config.Set("default_instance", oldSelection);
            Directory.Delete(temp, recursive: true);
        }
    }
}
