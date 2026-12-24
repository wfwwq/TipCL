using TipCL.App.Common;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class GameDirectoryPathTests
{
    [Theory]
    [InlineData("~Workshop")]
    [InlineData("games")]
    public async Task RelativeNamesRemainUnderTheLauncherRoot(string name)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-gamedir-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            var api = new InProcessApi();
            string expected = Path.Combine(root, name);
            Assert.Equal(expected, await api.CallAsync<string>("set_game_dir", new { path = name }));
            Assert.True(Directory.Exists(expected));
            var reopened = new LauncherConfig();
            Assert.Equal(name, reopened.Get("instances_dir"));
            Assert.Equal(expected, reopened.instances_dir);
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, recursive: true);
        }
    }
}
