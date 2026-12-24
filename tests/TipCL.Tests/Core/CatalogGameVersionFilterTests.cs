using System.Linq;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class CatalogGameVersionFilterTests
{
    [Theory]
    [InlineData("", "new.jar,old.jar")]
    [InlineData("1.21.1", "new.jar")]
    [InlineData(null, "old.jar")]
    public void FilePickerSeparatesOnlineFilterFromInstallDestination(string? filter, string expected)
    {
        var extra = PyDict.Of("source", "curseforge", "id", 321L, "api_key", "fixture",
            "version", filter == null ? "1.20.1" : "My Pack");
        if (filter != null) extra["game_version"] = filter;
        using var fake = TestNetworkIsolation.Fake(request =>
        {
            const string newer = "{\"id\":2,\"fileName\":\"new.jar\"}";
            const string older = "{\"id\":1,\"fileName\":\"old.jar\"}";
            string query = request.RequestUri!.Query;
            string files = !query.Contains("gameVersion=") ? newer + "," + older
                : query.Contains("gameVersion=1.21.1") ? newer : query.Contains("gameVersion=1.20.1") ? older : "";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[" + files + "]}") };
        });
        var rows = CatalogFiles.ListProjectFiles(new DownloadManager(1), extra);
        Assert.Equal(expected.Split(','), rows.Select(r => Py.S(Py.D(r).Get("filename"))).ToArray());
    }
}
