using System.Net;
using System.Text.Json;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.Core;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogNumericIdTests
{
    [Theory]
    [InlineData(727L)]
    [InlineData(9007199254740993L)]
    public async Task CurseForgeProjectAndFileIdsStayIntegralThroughFileListing(long id)
    {
        using var fixture = new ImportFixture();
        var fromJson = JsonSerializer.Deserialize<CatalogItem>($$"""{"Id":{{id}}}""")!;
        string expected = $"/mods/{id}/files";
        var seen = new List<string>();
        using var fake = TestNetworkIsolation.Fake(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            seen.Add(path);
            return path.EndsWith(expected, StringComparison.Ordinal)
                ? new(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":9007199254740993,"fileName":"fixture.zip","gameVersions":["1.20"]}]}""") }
                : new(HttpStatusCode.NotFound);
        });
        var files = await InProcessApi.Instance.CallAsync<List<CatalogFile>>("list_catalog_files",
            new { extra = new { source = "CurseForge", id = fromJson.IdValue, kind = "resourcepack" } });
        Assert.Contains(seen, path => path.EndsWith(expected, StringComparison.Ordinal));
        var selected = Assert.Single(files!);
        Assert.Equal(9007199254740993L, Assert.IsType<long>(selected.IdValue));
        Assert.Equal("9007199254740993", Py.Str(selected.IdValue));
    }
}
