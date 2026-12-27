using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class VersionManagementScopeTests
{
    [Theory]
    [InlineData("get_version_settings")]
    [InlineData("save_version_settings")]
    [InlineData("get_version_isolation")]
    [InlineData("set_version_isolation")]
    [InlineData("toggle_version_isolation")]
    [InlineData("rename_version")]
    [InlineData("copy_version")]
    [InlineData("hide_version")]
    public async Task VersionActionsCannotFollowARemovedInstanceToItsNamesakeRootProfile(string method)
    {
        using var fixture = new ImportFixture();
        var api = InProcessApi.Instance;
        const string instance = "Removed", version = ImportFixture.Version, newId = "Copy";
        await api.CallAsync<object>("create_instance", new { name = instance });
        await api.CallAsync<object>("delete_instance", new { name = instance });
        string folder = Path.Combine(fixture.Game, "versions", version);
        string metadata = Path.Combine(folder, VersionSettings.FILE_NAME);
        const string untouched = """{"memory_mb":2048,"hidden":false,"isolation":"none"}""";
        File.WriteAllText(metadata, untouched);
        var error = await Record.ExceptionAsync(() => api.CallAsync<object>(method, new
        {
            instance, version, new_id = newId, data = new { memory_mb = 8192 }, hidden = true, mode = "saves", isolated = true,
        }));
        Assert.True(File.Exists(Path.Combine(folder, version + ".json")), "The root profile was moved.");
        Assert.False(Directory.Exists(Path.Combine(fixture.Game, "versions", newId)));
        Assert.Equal(untouched, File.ReadAllText(metadata));
        Assert.IsType<InstanceError>(error);
        Assert.False(Directory.Exists(Path.Combine(fixture.Game, instance)));
    }
}
