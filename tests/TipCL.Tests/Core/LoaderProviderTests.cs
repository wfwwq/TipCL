using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using static TipCL.Tests.Core.LoaderInventoryTests;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LoaderProviderTests
{
    private const string Id = "rule-loader", Cap = LoaderChoicePlan.Capability, Mc = "1.20.1";
    private const string Forge = """
        [{"version":"1.20.1-47.5.1"},{"version":"1.20.1-47.3.0"},{"version":"1.20.1-47.2.5"}]
        """;
    private const string Fabric = """
        [{"loader":{"version":"0.17.0","stable":true}},{"loader":{"version":"0.16.2","stable":true}},
         {"loader":{"version":"0.15.11","stable":true}}]
        """;

    private const string LoaderBytes = "inert loader";

    private static string ReplayProfile(string url)
    {
        if (url.Contains("/forge/minecraft/")) return Forge;
        if (!url.EndsWith("/profile/json", StringComparison.Ordinal)) return Fabric;
        string version = url.Split('/')[^3];
        return $$"""
            {"id":"fabric-loader-{{version}}-1.20.1","inheritsFrom":"1.20.1",
             "libraries":[{"name":"net.fabricmc:fabric-loader:{{version}}","size":{{LoaderBytes.Length}}}]}
            """;
    }

    private static Instance Prepare(string root)
    {
        Config.CONFIG.Set("instances_dir", Path.Combine(root, "game"));
        Config.CONFIG.Set("shared_libraries", false);
        var instance = new Instance("loader-case");
        instance.Create();
        string parent = Path.Combine(instance.VersionsDir(), Mc, Mc);
        Directory.CreateDirectory(Path.GetDirectoryName(parent)!);
        File.WriteAllText(parent + ".json", """{"id":"1.20.1","libraries":[]}""");
        File.WriteAllText(parent + ".jar", "inert base");
        foreach (string version in new[] { "0.17.0", "0.16.2", "0.15.11" })
        {
            string path = Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath("net.fabricmc:fabric-loader:" + version));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, LoaderBytes);
        }
        return instance;
    }

    [Fact]
    public async Task ReviewedPackageControlsBothPickerAndPublishedVersionEvenWithoutPublisher()
    {
        var host = new CompositionHost();
        using var defaults = new DefaultServiceBundle(host);
        var stock = LoaderChoicePlan.Current(host);
        bool automatic = ReviewedPlan.Expected("loader-choice",
            "AB4AAFF38377775AD9799D3F7E746537D4937B4CEAE89ADF0F697117B39D2EC1") == "publisher";
        Assert.Equal(automatic ? "publisher" : "manual", stock.Kind);
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        using var scope = ReviewedPlan.Scope(host);
        string root = home.Dir;
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var plugins = new PluginManager(null, null, new PluginDirs(root));
#else
        var home = Directory.CreateTempSubdirectory("tipcl-loader-");
        using var scope = CompositionHost.UseForTests(host);
        string root = home.FullName;
        var plugins = new PluginHost(new PluginDirs(root));
#endif
        var original = Config.CONFIG.data.Copy();
        try
        {
            await using var source = new Replay(ReplayProfile);
            var rows = await Query("forge", recommend: true);
            Assert.Equal(3, rows.Count);
            Assert.Equal("1.20.1-47.5.1", rows[0]["id"]);
            Assert.Equal(automatic, (bool)rows[0]["recommended"]);
            var instance = Prepare(root);
            var installer = new Installer(instance);
            var extras = PyDict.Of("skip_assets", true);
            if (automatic)
                Assert.Equal("fabric-loader-0.17.0-1.20.1", GameInstall.InstallGame(installer, Mc, "fabric", extra0: extras));
            else
                Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, "fabric", extra0: extras));
            // Even with an absent/corrupt official file, an admitted explicit version remains usable.
            Assert.Equal("fabric-loader-0.16.2-1.20.1", GameInstall.InstallGame(installer, Mc, "fabric", "0.16.2", extras));
            ReviewedPlan.Install(plugins, host, Id, Cap, ReviewedPlan.Package(root, Id));
            Assert.Equal("rules", LoaderChoicePlan.Current(host).Kind);
            rows = await Query("forge", recommend: true);
            Assert.Equal(new[] { "1.20.1-47.2.5", "1.20.1-47.3.0" }, rows.Select(r => r["id"]));
            Assert.Equal(new[] { true, false }, rows.Select(r => (bool)r["recommended"]));
            int calls = source.Requests.Count;
            Assert.Throws<InstallError>(() => installer.InstallFabric(Mc, "0.17.0"));
            Assert.Single(source.Requests.Skip(calls));
            const string selected = "fabric-loader-0.15.11-1.20.1";
            Assert.Equal(selected, GameInstall.InstallGame(installer, Mc, "fabric", extra0: extras));
            string marker = Path.Combine(instance.VersionsDir(), selected, selected + ".json");
            Assert.Contains("net.fabricmc:fabric-loader:0.15.11", File.ReadAllText(marker));
            Assert.Contains(source.Requests, u => u.EndsWith("/0.15.11/profile/json", StringComparison.Ordinal));

            // Revocation is allowed even during an active lease. Never publish a stale result.
            File.WriteAllText(marker, "previous marker");
            var interrupted = new Installer(instance, on_progress: (message, _, _) =>
            {
                if (message == "已跳过资源文件校验") plugins.SetEnabled(Id, false);
            });
            Assert.Throws<InstallError>(() => GameInstall.InstallGame(interrupted, Mc, "fabric", extra0: extras));
            Assert.Equal("previous marker", File.ReadAllText(marker));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(marker)!, ".loader-*"));
            Assert.Contains(Cap, host.Pending);
            calls = source.Requests.Count;
            await Assert.ThrowsAsync<InstallError>(() => Query("fabric"));
            Assert.Equal(calls, source.Requests.Count);
            host.Select(Cap, null);
            Assert.Same(stock, LoaderChoicePlan.Current(host));
            Assert.Equal(3, (await Query("forge")).Count);
        }
        finally
        {
            Config.CONFIG.Update(original);
#if WPF_CLIENT_TESTS
            plugins.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
#else
            plugins.Dispose();
            home.Delete(true);
#endif
        }
    }

    [Theory]
    [InlineData("\"sources\": 2", "\"sources\": 2.5")]
    [InlineData("\"sources\": 2", "\"sources\": 4")]
    [InlineData("\"preview\": 20", "\"preview\": 0")]
    [InlineData("\"preview\": 20", "\"preview\": 81")]
    [InlineData("\"forge\"", "\"custom\"")]
    [InlineData("\"forge\"", "\"quilt\"")]
    [InlineData("\"1.20.1-47.2.5\"", "\"1.20.1-47.3.0\"")]
    [InlineData("\"1.20.1-47.2.5\"", "\"../outside.jar\"")]
    [InlineData("\"1.20.1-47.2.5\"", "\"https://example.invalid/a\"")]
    [InlineData("\"sources\": 2", "\"execute\": \"java\"")]
    [InlineData("\"sources\": 2", "\"url\": \"https://example.invalid\"")]
    [InlineData("\"first\"", "\"latest\"")]
    public void OnlyBoundedMetadataRulesAreAdmitted(string from, string to)
    {
        string text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(from, to)));
    }

    [Fact]
    public async Task MismatchedLocksAndUnsupportedCombinationsDoNotInstallAnotherVersion()
    {
        await using var source = new Replay(_ => """
            [{"version":"1.20.1-47.2.5-a"},{"version":"1.20.1-47.2.5-b"}]
            """);
        var installer = new Installer(new Instance("unused"));
        Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, "fabric", "1",
            PyDict.Of("loader_version", "2")));
        Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, "fabric",
            extra0: PyDict.Of("optifine", true)));
        Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, "unknown"));
        Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, loader_version: "1"));
        Assert.Empty(source.Requests);
        Assert.Throws<InstallError>(() => installer.InstallForge(Mc, "47.2.5"));
        Assert.Throws<InstallError>(() => installer.InstallForge(Mc, "1.20.2-47.2.5-a"));
        Assert.Equal(2, source.Requests.Count);
        Assert.All(source.Requests, u => Assert.Contains("/forge/minecraft/", u));
    }

    [Fact]
    public async Task ProfileCannotReplaceTheChosenArtifactOrParent()
    {
        await using var source = new Replay(url => url.EndsWith("/profile/json", StringComparison.Ordinal)
            ? ReplayProfile(url).Replace("fabric-loader:0.15.11", "fabric-loader:0.17.0") : Fabric);
        var installer = new Installer(new Instance("unused"));
        Assert.Throws<InstallError>(() => installer.InstallFabric(Mc, "0.15.11"));
        Assert.Equal(2, source.Requests.Count);
    }

    private static string Pack(string root, string format, string pin)
    {
        string id = "fabric-loader-" + pin + "-" + Mc;
        string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        if (format == "mrpack")
            File.WriteAllText(Path.Combine(source, "modrinth.index.json"), $$"""
                {"name":"test","versionId":"pack-3","dependencies":{"minecraft":"1.20.1",
                 "fabric-loader":"{{pin}}"},"files":[]}
                """);
        if (format == "curse")
            File.WriteAllText(Path.Combine(source, "manifest.json"), $$"""
                {"manifestType":"minecraftModpack","minecraft":{"version":"1.20.1",
                 "modLoaders":[{"id":"fabric-{{pin}}","primary":true}]},"overrides":"overrides","files":[]}
                """);
        string overrides = format == "plain" ? source : Path.Combine(source, "overrides");
        string folder = Directory.CreateDirectory(Path.Combine(overrides, "versions", id)).FullName;
        File.WriteAllText(Path.Combine(folder, id + ".json"),
            PyJson.Dumps(PyDict.Of("id", id, "inheritsFrom", Mc, "test_override", true)));
        File.WriteAllText(Path.Combine(overrides, "options.txt"), "expected");
        return source;
    }

    [Theory]
    [InlineData("mrpack")]
    [InlineData("curse")]
    [InlineData("plain")]
    public async Task PackCannotInstallLatestOrCreateInstanceIfPinnedBuildIsUnavailable(string format)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-loader-pin-");
        try
        {
            await using var source = new Replay(ReplayProfile);
            var target = new Instance("unavailable") { path = Path.Combine(root.FullName, "untouched") };
            string pack = Pack(root.FullName, format, "0.15.11-beta.99");
            var error = Assert.ThrowsAny<InstallError>(() => format == "mrpack"
                ? Modpack.InstallMrpack(new DownloadManager(), pack, target)
                : Modpack.InstallCfZip(new DownloadManager(), pack, target));
            Assert.False(Modpack.PackRetryWorthwhile(error));
            Assert.Contains("0.15.11-beta.99", error.Message);
            Assert.False(Directory.Exists(target.path));
            Assert.EndsWith("/versions/loader/1.20.1", Assert.Single(source.Requests));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("mrpack")]
    [InlineData("curse")]
    [InlineData("plain")]
    public async Task ImportedPackKeepsItsLockAndCannotOverwriteTheAdmittedMarker(string format)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-loader-import-");
        var original = Config.CONFIG.data.Copy();
        try
        {
            await using var source = new Replay(ReplayProfile);
            var instance = Prepare(root.FullName);
            string pack = Pack(root.FullName, format, "0.15.11");
            var result = format == "mrpack" ? Modpack.InstallMrpack(new DownloadManager(), pack, instance)
                : Modpack.InstallCfZip(new DownloadManager(), pack, instance);
            const string id = "fabric-loader-0.15.11-1.20.1";
            Assert.Equal(id, result["version_id"]);
            Assert.Equal("expected", File.ReadAllText(Path.Combine(instance.path, "options.txt")));
            string installed = File.ReadAllText(Path.Combine(instance.VersionsDir(), id, id + ".json"));
            Assert.Contains("net.fabricmc:fabric-loader:0.15.11", installed);
            Assert.DoesNotContain("test_override", installed);
            Assert.Equal(2, source.Requests.Count);
        }
        finally
        {
            Config.CONFIG.Update(original);
            root.Delete(true);
        }
    }

    [Fact]
    public async Task MissingModrinthReleaseDoesNotResolveAnotherMrpack()
    {
        await using var source = new Replay(url => url.EndsWith("/version", StringComparison.Ordinal)
            ? """[{"id":"other","files":[{"url":"https://example.invalid/other.mrpack","filename":"other.mrpack"}]}]"""
            : """{"project_type":"modpack","title":"test"}""");
        Assert.Throws<ModpackError>(() => Modpack.InstallMrpackBySlug(new DownloadManager(), "test",
            new Instance("unused"), version_id: "locked"));
        Assert.Equal(2, source.Requests.Count);
        Assert.DoesNotContain(source.Requests, url => url.EndsWith(".mrpack", StringComparison.Ordinal));
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public void AtomicPublicationChecksOnlyTheOriginalCapabilityAndCancellation()
    {
        var dir = Directory.CreateTempSubdirectory("tipcl-loader-commit-");
        try
        {
            var host = new CompositionHost();
            var defaults = new DefaultServiceBundle(host);
            var stock = LoaderChoicePlan.Current(host);
            long epoch = host.LoaderEpoch;
            string staged = Path.Combine(dir.FullName, "staged"), target = Path.Combine(dir.FullName, "target.json");
            string other = Path.Combine(dir.FullName, "other.json");
            File.WriteAllText(other, "unchanged");
            host.Select(BusinessServices.Transfer, "tipcl.download.serial");
            File.WriteAllText(staged, "created");
            host.CommitIfCurrent(stock, epoch, default, staged, target);
            Assert.Equal("created", File.ReadAllText(target));
            File.WriteAllText(staged, "replaced");
            host.CommitIfCurrent(stock, epoch, default, staged, target);
            Assert.Equal("replaced", File.ReadAllText(target));
            File.WriteAllText(staged, "denied");
            Assert.Throws<TaskCancelled>(() => host.CommitIfCurrent(stock, epoch, new CancellationToken(true), staged, target));
            Assert.Throws<InvalidOperationException>(() => host.CommitIfCurrent(stock, epoch, default, staged,
                Path.Combine(dir.FullName, "other", "target.json")));
            defaults.Dispose();
            using var restarted = new DefaultServiceBundle(host);
            Assert.Same(stock, LoaderChoicePlan.Current(host));
            Assert.Throws<InstallError>(() => host.CommitIfCurrent(stock, epoch, default, staged, target));
            Assert.Equal("denied", File.ReadAllText(staged));
            Assert.Equal("replaced", File.ReadAllText(target));
            Assert.Equal("unchanged", File.ReadAllText(other));
        }
        finally { dir.Delete(true); }
    }
#endif
}
