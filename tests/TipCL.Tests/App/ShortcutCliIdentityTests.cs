using TipCL.App.Common.Launch;
using TipCL.App.Session;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ShortcutCliIdentityTests
{
    [Theory]
    [InlineData("launch")]
    [InlineData("run")]
    public void CommandWordsAreValidVersionNames(string version)
    {
        var parsed = CommandLine.Parse(Shortcut.LaunchArgs("MyInstance", version));
        Assert.Empty(parsed.Error);
        Assert.Equal(version, parsed.Version);
    }

    [Fact]
    public void OnlyRegisteredManagedSiblingsAreInstances()
    {
        string previous = Utils.ROOT;
        string home = Directory.CreateTempSubdirectory("tipcl-shortcut-instances-").FullName;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string game = Config.CONFIG.instances_dir;
            string ordinary = Path.Combine(game, "unused");
            Directory.CreateDirectory(ordinary);
            Assert.NotNull(InstancesApi.FindInstance(Instances.RootName()));
            Assert.Null(InstancesApi.FindInstance("unused"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(ordinary));
            File.WriteAllText(Path.Combine(ordinary, ".instance.json"), "{}");
            Assert.Equal(ordinary, InstancesApi.FindInstance("unused").path);
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    }
}
