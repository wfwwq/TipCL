using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogExportLifetimeTests
{
    [Theory]
    [InlineData("export_content")]
    [InlineData("export_contents")]
    public async Task DeletedCatalogProfileCannotExportItsSharedNeighbor(string method)
    {
        using var fixture = new ImportFixture();
        Config.CONFIG.Set("default_isolation", "none");
        var inst = new Instance(Instances.RootName());
        string profile = ImportFixture.Version, file = "same.zip";
        var settings = VersionSettings.Load(inst, profile);
        settings["isolation"] = "all";
        VersionSettings.Save(inst, profile, settings);
        ImportFixture.Write(fixture.Game, "resourcepacks/" + file, "other shared file");
        ImportFixture.Write(fixture.Game, $"versions/{profile}/resourcepacks/{file}", "selected file");
        string output = Path.Combine(fixture.Dir, "export");
        var args = new { instance = Instances.RootName(), kind = "resourcepack", version = profile, name = file, names = new[] { file }, dest_dir = output };
        await InProcessApi.Instance.CallAsync<object>(method, args);
        Assert.Equal("selected file", File.ReadAllText(Path.Combine(output, file)));
        Directory.Delete(output, true);
        Directory.Delete(Path.Combine(fixture.Game, "versions", profile), true);

        var error = await Record.ExceptionAsync(() => InProcessApi.Instance.CallAsync<object>(method, args));
        string wrong = Path.Combine(output, file);
        Assert.False(File.Exists(wrong), File.Exists(wrong) ? "Wrong source exported: " + File.ReadAllText(wrong) : null);
        Assert.IsType<InstanceError>(error);
        Assert.False(Directory.Exists(output));
        Assert.Equal("other shared file", File.ReadAllText(Path.Combine(fixture.Game, "resourcepacks", file)));
    }
}
