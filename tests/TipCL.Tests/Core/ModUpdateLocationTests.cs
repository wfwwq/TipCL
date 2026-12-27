using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class ModUpdateLocationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpdateQueryUsesSelectedProfileManifestInsteadOfSiblings(bool fabric) => TipCL.Tests.App.TestApp.Run(() =>
    {
        using var fixture = new ImportFixture();
        const string release = "1.19.4";
        string selected = fabric ? "Museum" : release;
        ImportFixture.Write(fixture.Game, $"versions/{release}/{release}.json", """{"id":"1.19.4","libraries":[]}""");
        if (fabric)
            ImportFixture.Write(fixture.Game, "versions/Museum/Museum.json", """{"id":"Museum","inheritsFrom":"1.19.4","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.0"}]}""");
        ImportFixture.Write(fixture.Game, "versions/1.21.9-neoforge/1.21.9-neoforge.json", """{"id":"1.21.9-neoforge","libraries":[]}""");
        ImportFixture.Write(fixture.Game, $"versions/{selected}/mods/installed.jar", "PK selected");
        string? query = null;
        using var net = TestNetworkIsolation.Fake(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.Contains("/version_file/")) return new(HttpStatusCode.OK)
                { Content = new StringContent("""{"id":"installed","project_id":"sample"}""") };
            if (uri.AbsolutePath.EndsWith("/project/sample/version"))
            {
                query = Uri.UnescapeDataString(uri.Query);
                return new(HttpStatusCode.OK) { Content = new StringContent("""[{"id":"installed","files":[]}]""") };
            }
            return new(HttpStatusCode.NotFound);
        });
        InProcessApi.Instance.CallAsync<object>("check_mod_updates", new { instance = Instances.RootName(), version = selected }).GetAwaiter().GetResult();
        Assert.Contains("game_versions=[\"1.19.4\"]", query);
        if (fabric) Assert.Contains("loaders=[\"fabric\"]", query);
        else Assert.DoesNotContain("loaders=", query);
    });

    [Theory]
    [InlineData("isolated")]
    [InlineData("shared")]
    [InlineData("override")]
    [InlineData("deleted")]
    [InlineData("disabled")]
    [InlineData("replaced")]
    [InlineData("switched")]
    public void CheckAndApplyUseSameModsFolder(string mode)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-update-").FullName;
        try
        {
            var instance = new Instance("audit") { path = root };
            string version = Path.Combine(root, "versions", "fabric-test");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, "fabric-test.json"), "{}");
            File.WriteAllText(Path.Combine(version, "tipcl.json"),
                mode == "shared" ? """{"isolation":"none"}""" : """{"isolation":"all"}""");
            string shared = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string isolated = Directory.CreateDirectory(Path.Combine(version, "mods")).FullName;
            bool changed = mode is "deleted" or "disabled" or "replaced" or "switched";
            string? explicitDir = mode == "override" || changed ? Directory.CreateDirectory(Path.Combine(root, "custom")).FullName : null;
            string active = explicitDir ?? (mode == "isolated" ? isolated : shared);
            string other = mode == "shared" ? isolated : shared;
            string old = Path.Combine(active, "old.jar"), untouched = Path.Combine(other, "old.jar");
            File.WriteAllBytes(old, Encoding.ASCII.GetBytes("PK-old-version-active"));
            File.WriteAllText(untouched, "other-version");
            byte[] replacement = Encoding.ASCII.GetBytes("PK-updated-version-contents");
            string expectedLookup = "/version_file/" + Utils.Sha1File(old);
            int transfers = 0;
            using var net = TestNetworkIsolation.Fake(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith(expectedLookup, StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""{"id":"old","project_id":"mod"}""") };
                if (path.EndsWith("/project/mod/version", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""[{"id":"new","files":[{"filename":"new.jar","url":"https://fixture.invalid/new.jar","size":27}]}]""") };
                if (path == "/new.jar")
                    { ++transfers; return new(HttpStatusCode.OK) { Content = new ByteArrayContent(replacement) }; }
                return new(HttpStatusCode.NotFound);
            });
            var dm = new DownloadManager(1);
            var row = Assert.IsType<PyDict>(Assert.Single(ModUpdate.CheckUpdates(instance, dm, explicitDir, "1.20", "fabric")));
            if (changed)
            {
                string applyDir = active;
                if (mode == "deleted") File.Delete(old);
                if (mode == "disabled") File.Move(old, old + ".disabled");
                if (mode == "replaced") File.WriteAllText(old, "different installed release");
                if (mode == "switched") { applyDir = other; File.Copy(old, untouched, true); }
                Assert.Throws<RuntimeError>(() => ModUpdate.ApplyUpdate(instance, row, dm, applyDir));
                Assert.Equal(0, transfers);
                Assert.False(File.Exists(Path.Combine(applyDir, "new.jar")));
                if (mode == "replaced") Assert.Equal("different installed release", File.ReadAllText(old));
                if (mode == "disabled") Assert.True(File.Exists(old + ".disabled"));
                if (mode == "switched") Assert.Equal(File.ReadAllBytes(old), File.ReadAllBytes(untouched));
                return;
            }
            Assert.Equal("new.jar", ModUpdate.ApplyUpdate(instance, row, dm, explicitDir));
            Assert.Equal(replacement, File.ReadAllBytes(Path.Combine(active, "new.jar")));
            Assert.False(File.Exists(old));
            Assert.Equal("other-version", File.ReadAllText(untouched));
            Assert.False(File.Exists(Path.Combine(other, "new.jar")));
        }
        finally { Directory.Delete(root, true); }
    }
}
