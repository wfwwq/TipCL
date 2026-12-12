using System;
using Xunit;
using TipCL.Core;
using TipCL.Core.Plugins;

namespace TipCL.Tests.Core;

public class ProviderManifestTests
{
    private const string Page = """
        {"id":"reading-desk","runtime":"declarative","version":"1.0.0","permissions":["slot.launch.news"],
        "contributes":{"providers":[{"capability":"slot.launch.news","title":"Today",
        "cards":[{"title":"Read","text":"Open your library","route":"library"}]}]}}
        """;

    [Fact]
    public void DataOnlyNeverAcquiresSystemOrASecondIdentity()
    {
        var m = PluginManifest.Parse(Page);
        Assert.True(m.IsDeclarative && m.HasProviders);
        Assert.False(m.IsNode || m.IsDotnet);
        Assert.Equal(new[] { "slot.launch.news" }, m.Permissions);
        Assert.Empty(m.Main);
        Assert.Empty(m.UiContributions);
        Assert.False(m.NpmInstall);
    }

    [Theory]
    [InlineData("page.account")]
    [InlineData("page.settings")]
    [InlineData("page.plugins")]
    [InlineData("slot.launch.unknown")]
    [InlineData("service.auth")]
    [InlineData("service.news")]
    [InlineData("service.download.search")]
    public void ProtectedUnknownOrWrongShapeRefused(string capability) =>
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Page.Replace("slot.launch.news", capability)));

    [Theory]
    [InlineData("\"main\":\"main.js\"")]
    [InlineData("\"client\":\"web/index.html\"")]
    [InlineData("\"icon\":\"image.png\"")]
    [InlineData("\"install\":{\"npm\":true}")]
    [InlineData("\"assembly\":\"assembly.dll\"")]
    [InlineData("\"id\":\"second\"")]
    [InlineData("\"config\":{\"note\":{\"type\":\"string\"}}")]
    [InlineData("\"dependencies\":{\"other\":\"*\"}")]
    public void NoCodeMetadataOrDuplicateFields(string extra) =>
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Page.Insert(1, extra + ",")));

    [Theory]
    [InlineData("reading-desk", "tipcl.mcp")]
    [InlineData("library", "plugins")]
    [InlineData("library", "https://example.invalid/")]
    [InlineData("\"title\":\"Today\"", "\"provider\":\"community.other\"")]
    [InlineData("\"title\":\"Today\"", "\"title\":\"Today\",\"requires\":[\"service.news@*\"]")]
    [InlineData("\"title\":\"Today\"", "\"title\":\"Today\",\"requires\":[\"slot.launch.news@1.0.0\"]")]
    [InlineData("\"text\":", "\"command\":")]
    [InlineData("[\"slot.launch.news\"]", "[\"ui\"]")]
    [InlineData("[\"slot.launch.news\"]", "[\"slot.launch.news\",\"system\"]")]
    [InlineData("[\"slot.launch.news\"]", "[\"slot.launch.news\",\"service.news\"]")]
    [InlineData("\"library\"", "\"library\",\"when\":\"missing\"")]
    public void RefusesInvalidIdentityRoutesDependenciesAndGrants(string old, string replacement) =>
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Page.Replace(old, replacement)));

    [Fact]
    public void ReviewedNodeStillRequiresSystemAndSignedOffCapabilities()
    {
        var node = PluginManifest.Parse(Page.Replace("\"declarative\"", "\"node\",\"main\":\"index.js\""));
        Assert.True(node.IsNode && node.HasProviders);
        Assert.Contains("system", node.Permissions);
        Assert.Contains("slot.launch.news", node.Permissions);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(Page.Replace("\"declarative\"", "\"dotnet\",\"assembly\":\"a.dll\",\"entryType\":\"A\"")));
    }
}
