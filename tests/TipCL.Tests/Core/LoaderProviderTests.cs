using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if !WPF_CLIENT_TESTS
using TipCL.Core.Launcher.Ai;
#endif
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
            var fromAi = await AiVersions("Forge");
            Assert.Equal("available", fromAi.Get("status"));
            Assert.Equal("1.20.1-47.2.5", fromAi.Get("recommended"));
            Assert.Equal(rows.Select(row => row["id"]), Py.ListOr(fromAi.Get("versions")));
            int calls = source.Requests.Count;
            Assert.Throws<InstallError>(() => installer.InstallFabric(Mc, "0.17.0"));
            Assert.Single(source.Requests.Skip(calls));
            const string selected = "fabric-loader-0.15.11-1.20.1";
            Assert.Equal(selected, GameInstall.InstallGame(installer, Mc, "fabric", extra0: extras));
            string marker = Path.Combine(instance.VersionsDir(), selected, selected + ".json");
            Assert.Contains("net.fabricmc:fabric-loader:0.15.11", File.ReadAllText(marker));
            Assert.Contains(source.Requests, u => u.EndsWith("/0.15.11/profile/json", StringComparison.Ordinal));

            var ticket = LoaderMeta.Resolve(installer.dm, Mc, "Fabric");
            Assert.Equal("0.15.11", ticket.Id);
            int beforeProfile = source.Requests.Count;
            Assert.Equal(selected, ticket.Install(installer));
            Assert.Equal(beforeProfile + 1, source.Requests.Count);
            Assert.EndsWith("/0.15.11/profile/json", source.Requests.Last());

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
            Assert.Throws<InstallError>(() => ticket.Install(installer));
            Assert.Equal("previous marker", File.ReadAllText(marker));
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
    [InlineData("valid")]
    [InlineData("permission")]
    [InlineData("payload")]
    [InlineData("safe")]
#if !WPF_CLIENT_TESTS
    [InlineData("receipt")]
#endif
    public async Task ColdSelectionRechecksTheInstalledPackageAndGrants(string state)
    {
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        string root = home.Dir;
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
#else
        string root = Directory.CreateTempSubdirectory("tipcl-loader-cold-").FullName;
#endif
        try
        {
            string profile = Path.Combine(root, "composition.json");
            var dirs = new PluginDirs(root);
            var first = new CompositionHost(profile);
#if WPF_CLIENT_TESTS
            using (ReviewedPlan.Scope(first))
            using (var bundle = new DefaultServiceBundle(first))
            {
                var manager = new PluginManager(null, null, dirs);
                try
                {
                    ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(root, Id));
                    if (state == "permission") manager.State.Update(Id, row => row.GrantedPermissions.Clear());
                }
                finally { manager.Shutdown(TimeSpan.FromSeconds(1)); }
            }
#else
            using (CompositionHost.UseForTests(first))
            using (var bundle = new DefaultServiceBundle(first))
            using (var manager = new PluginHost(dirs))
            {
                ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(root, Id));
                if (state == "permission") manager.StateStore.Update(Id, row => row.GrantedPermissions.Clear());
                if (state == "receipt") manager.StateStore.Update(Id, row => row.ContentHash = "invalid");
            }
#endif
            if (state == "payload") File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            byte[] snapshot = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile, safeMode: state == "safe");
#if WPF_CLIENT_TESTS
            using var scope = ReviewedPlan.Scope(cold);
            using var defaults = new DefaultServiceBundle(cold);
            var plugins = new PluginManager(null, null, dirs);
            try
            {
                plugins.Discover();
#else
            using var scope = CompositionHost.UseForTests(cold);
            using var defaults = new DefaultServiceBundle(cold);
            using var plugins = new PluginHost(dirs);
            {
#endif
                plugins.LoadEnabled();
                await using var source = new Replay(ReplayProfile);
                Assert.Equal(snapshot, File.ReadAllBytes(profile));
                if (state is "permission" or "payload" or "receipt")
                {
                    Assert.Contains(Cap, cold.Pending);
                    await Assert.ThrowsAsync<InstallError>(() => Query("forge"));
                    Assert.Empty(source.Requests);
                    return;
                }
                if (state == "safe")
                {
                    Assert.Same(LoaderChoicePlan.Default, LoaderChoicePlan.Current(cold));
                    Assert.Equal(3, (await Query("forge")).Count);
                    return;
                }
                Assert.Equal("community." + Id, cold.Provider(Cap));
                Assert.Equal("1.20.1-47.2.5", (await Query("forge"))[0]["id"]);
#if WPF_CLIENT_TESTS
                plugins.Market.Uninstall(Id, false);
#else
                plugins.Uninstall(Id, false);
#endif
                Assert.Contains(Cap, cold.Pending);
                await Assert.ThrowsAsync<InstallError>(() => Query("forge"));
                Assert.Single(source.Requests);
            }
#if WPF_CLIENT_TESTS
            finally { plugins.Shutdown(TimeSpan.FromSeconds(1)); }
#endif
        }
        finally
        {
#if WPF_CLIENT_TESTS
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
#else
            Directory.Delete(root, true);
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

    [Fact]
    public async Task SingleRootInstallCreatesARealChildAndNeverReinterpretsAStaleName()
    {
        var temp = Directory.CreateTempSubdirectory("tipcl-actual-target-");
        var original = Config.CONFIG.data.Copy();
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(temp.FullName, "game")).FullName;
            Config.CONFIG.Set("instances_dir", root);
            string rootMeta = Path.Combine(root, ".instance.json");
            File.WriteAllText(rootMeta, """{"name":"game","notes":"keep existing root"}""");
            string sentinel = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "fresh")).FullName, "keep.txt");
            File.WriteAllText(sentinel, "unregistered folder");
            Assert.True(Instances.SingleRootMode());
            Assert.True(new Instance("fresh").is_root); // Existing read semantics are not changed.
            await using var source = new Replay(_ => "[]");
#if WPF_CLIENT_TESTS
            var api = new BackendApi(new EventBus());
            var bridge = new RpcDispatcher(api);
            string name = Assert.IsType<string>(bridge.Call("create_instance", PyDict.Of("name", "fresh", "unique", true)));
            Assert.Throws<InstanceError>(() => api.create_instance("fresh"));
            Assert.Null(api.create_instance("exact"));
            Assert.False(new Instance("exact").is_root);
#else
            var api = TipCL.App.Common.InProcessApi.Instance;
            var result = await api.CallAsync<PyDict>("create_instance", new { name = "fresh" });
            string name = Assert.IsType<string>(result!["name"]);
#endif
            Assert.Equal("fresh-2", name);
            var created = GameInstall.InstallTarget(name);
            Assert.False(created.is_root);
            Assert.Equal(Path.Combine(root, name), created.path);
            Assert.Equal(name, created.Meta().Get("name"));
            Assert.True(GameInstall.InstallTarget(Instances.RootName()).is_root);
            var beforeRemoval = Modpack.CaptureTarget(name, "");
            Assert.Throws<InstanceError>(() => GameInstall.RecheckTarget(created, Mc));
            Assert.Throws<ModpackError>(() => Modpack.CaptureTarget(name, 12));
            Directory.Delete(created.path, true);
            Assert.Throws<InstanceError>(() => GameInstall.RecheckTarget(beforeRemoval));
#if WPF_CLIENT_TESTS
            Assert.Throws<InstanceError>(() => api.install_modpack("pack", "Modrinth", PyDict.Of("instance", name)));
            Assert.Throws<InstanceError>(() => api.install_game(Mc, "fabric", "0.15.11", name));
#else
            await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<object>("install_modpack",
                new { name = "pack", extra = new { instance = name } }));
            await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<object>("install_game",
                new { instance = name, version = Mc, loader = "fabric", loader_version = "0.15.11" }));
#endif
            Assert.Empty(source.Requests);
            Assert.False(Directory.Exists(created.path));
            Assert.False(File.Exists(Path.Combine(root, "fresh", ".instance.json")));
            Assert.Equal("unregistered folder", File.ReadAllText(sentinel));
            Assert.Equal("""{"name":"game","notes":"keep existing root"}""", File.ReadAllText(rootMeta));
            Assert.False(Directory.Exists(Path.Combine(root, "versions")));
        }
        finally
        {
            Config.CONFIG.Update(original);
            temp.Delete(true);
        }
    }

    [Theory]
    [InlineData("forge", "broken")]
    [InlineData("neoforge", "broken")]
    [InlineData("forge", "sha256")]
    [InlineData("neoforge", "sha1")]
    public async Task MavenPinRequiresThePublisherDigestBeforeEvenInspectingAnInstaller(string family, string integrity)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-maven-pin-");
        string previous = Utils.ROOT;
        var original = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(root.FullName);
            var instance = Prepare(root.FullName);
            const string forge = "1.20.1-47.2.5", neo = "47.1.2";
            string id = family == "forge" ? forge : neo;
            string publisher = family == "forge" ? "https://maven.minecraftforge.net/net/minecraftforge/forge"
                : "https://maven.neoforged.net/releases/net/neoforged/neoforge";
            string artifact = $"{publisher}/{id}/{family}-{id}-installer.jar";
            byte[] inert = InertArchive("no-executable.txt");
            await using var source = new Replay(url =>
            {
                if (url.Contains("/forge/minecraft/")) return Forge;
                if (url.EndsWith("/maven-metadata.xml", StringComparison.Ordinal)) return Maven(neo);
                if (url == artifact + ".sha256") return integrity switch
                {
                    "sha1" => null,
                    "broken" => "not a digest",
                    _ => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(inert))
                };
                return url == artifact + ".sha1" ? Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(inert)) : null;
            }, url => url == artifact ? inert : null);
            var installer = new Installer(instance);
            var error = Assert.Throws<InstallError>(() => GameInstall.InstallGame(installer, Mc, family, id));
            string listing = family == "forge" ? "https://bmclapi2.bangbang93.com/forge/minecraft/" + Mc
                : publisher + "/maven-metadata.xml";
            var expected = new System.Collections.Generic.List<(string Url, string Range)> { (listing, ""), (artifact + ".sha256", "") };
            if (integrity == "broken")
                Assert.Contains("摘要", error.Message);
            else
            {
                if (integrity == "sha1") expected.Add((artifact + ".sha1", ""));
                expected.Add((artifact, "bytes=0-0"));
                expected.Add((artifact, ""));
                Assert.Contains("安装包无效", error.Message);
            }
            Assert.Equal(expected, source.Calls);
            Assert.Single(Directory.GetDirectories(instance.VersionsDir()));
        }
        finally
        {
            Config.CONFIG.Update(original);
            Utils.SetRoot(previous);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("quilt", true)]
    [InlineData("quilt", false)]
    [InlineData("fabric", false)]
    public async Task KnotPinsRejectCrossFamilyArtifactEvenWithMatchingParentAndProfileId(string family, bool valid)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-knot-pin-");
        var original = Config.CONFIG.data.Copy();
        try
        {
            var instance = Prepare(root.FullName);
            const string fabric = "net.fabricmc:fabric-loader:", quilt = "org.quiltmc:quilt-loader:";
            string expected = family == "quilt" ? quilt : fabric;
            string alternate = family == "quilt" ? fabric : quilt;
            string coordinate = (valid ? expected : alternate) + "0.15.11";
            string jar = Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath(coordinate));
            Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
            File.WriteAllText(jar, LoaderBytes);
            string id = family + "-loader-0.15.11-1.20.1";
            await using var source = new Replay(url => !url.EndsWith("/profile/json", StringComparison.Ordinal)
                ? Fabric : $$"""
                    {"id":"{{id}}","inheritsFrom":"1.20.1",
                     "libraries":[{"name":"{{coordinate}}","size":{{LoaderBytes.Length}}}]}
                    """);
            var installer = new Installer(instance);
            string Install() => GameInstall.InstallGame(installer, Mc, family, "0.15.11");
            string marker = Path.Combine(instance.VersionsDir(), id, id + ".json");
            if (valid)
            {
                Assert.Equal(id, Install());
                Assert.Contains(coordinate, File.ReadAllText(marker));
            }
            else
            {
                Assert.Throws<InstallError>(Install);
                Assert.False(File.Exists(marker));
            }
            Assert.Equal(2, source.Requests.Count);
        }
        finally { Config.CONFIG.Update(original); root.Delete(true); }
    }

    private static byte[] InertArchive(string entry)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        using (var file = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open())
            file.Write(new byte[2048]); // Not Java bytecode. No subprocess is launched by these tests.
        return data.ToArray();
    }

    [Theory]
    [InlineData("optifine", "HD_U_I6_pre1", "1.20.1-OptiFine_HD_U_I6_pre1")]
    [InlineData("liteloader", "1.20.1-SNAPSHOT", "1.20.1-LiteLoader-1.20.1-SNAPSHOT")]
    public async Task LegacyLoadsOnlyTheSelectedEntryAndChecksItsJarBeforePublication(string family, string build, string id)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-legacy-choice-");
        var original = Config.CONFIG.data.Copy();
        try
        {
            bool valid = false;
            var instance = Prepare(root.FullName);
            string wrapper = Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath("net.minecraft:launchwrapper:1.12"));
            Directory.CreateDirectory(Path.GetDirectoryName(wrapper)!);
            File.WriteAllBytes(wrapper, InertArchive("net/minecraft/launchwrapper/Launch.class"));
            await using var source = new Replay(url =>
                url.EndsWith("/liteloader/list", StringComparison.Ordinal)
                    ? """{"versions":{"1.20.1":{"artefacts":{"com.mumfrey:liteloader":{"latest":{"version":"1.20.1-SNAPSHOT"}}}}}}"""
                    : url.EndsWith("/optifine/1.20.1", StringComparison.Ordinal)
                        ? """[{"type":"HD_U","patch":"I6_pre1","mcversion":"1.20.1"}]""" : null,
                url => url.EndsWith("/HD_U/I6_pre1", StringComparison.Ordinal)
                    ? InertArchive(valid ? "optifine/OptiFineTweaker.class" : "unrelated.txt")
                    : url.EndsWith("/liteloader-1.20.1-SNAPSHOT.jar", StringComparison.Ordinal)
                        ? InertArchive(valid ? "com/mumfrey/liteloader/launch/LiteLoaderTweaker.class" : "unrelated.txt") : null);
            var installer = new Installer(instance);
            string Install() => GameInstall.InstallGame(installer, Mc, family, build, PyDict.Of("skip_assets", true));
            Assert.Throws<InstallError>(() => Install());
            Assert.False(instance.HasVersion(id));
            Assert.Empty(Directory.GetFiles(instance.LibrariesDir(), ".loader-*", SearchOption.AllDirectories));
            valid = true;
            Assert.Equal(id, Install());
            Assert.True(instance.IsVersionComplete(id));
            string meta = family == "liteloader" ? Liteloader.BMCL + "/liteloader/list" : Optifine.BMCL + "/optifine/" + Mc;
            string jar = family == "liteloader" ? Liteloader.BMCL + "/maven/com/mumfrey/liteloader/" + build + "/liteloader-" + build + ".jar"
                : meta + "/HD_U/I6_pre1";
            // Unknown sizes get one range probe. A plain 200 response deliberately exercises the single-stream fallback.
            var expected = new[] { (meta, ""), (jar, "bytes=0-0"), (jar, "") };
            Assert.Equal(expected.Concat(expected), source.Calls);
        }
        finally
        {
            Config.CONFIG.Update(original);
            root.Delete(true);
        }
    }

    [Fact]
    public async Task InvalidOptiFineAddonDoesNotReplaceExistingIsolatedMod()
    {
        var root = Directory.CreateTempSubdirectory("tipcl-optifine-mod-");
        try
        {
            await using var source = new Replay(_ => """[{"type":"HD_U","patch":"I6_pre1","mcversion":"1.20.1"}]""",
                url => url.EndsWith("/HD_U/I6_pre1", StringComparison.Ordinal) ? InertArchive("wrong.txt") : null);
            string file = Path.Combine(root.FullName, "OptiFine_1.20.1_HD_U_I6_pre1.jar");
            File.WriteAllText(file, "previous");
            Assert.Throws<InstallError>(() => Optifine.InstallAsMod(new Installer(new Instance("unused")),
                Mc, root.FullName, "HD_U", "I6_pre1"));
            Assert.Equal("previous", File.ReadAllText(file));
            Assert.Equal(file, Assert.Single(Directory.GetFiles(root.FullName)));
            const string meta = Optifine.BMCL + "/optifine/1.20.1", jar = meta + "/HD_U/I6_pre1";
            Assert.Equal(new[] { (meta, ""), (jar, "bytes=0-0"), (jar, "") }, source.Calls);
        }
        finally { root.Delete(true); }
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
            Assert.Equal(instance.path, GameInstall.RecheckTarget(instance, id).path);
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

#if WPF_CLIENT_TESTS
    [Fact]
    public async Task PluginInstallRequiresIdentityAndConfirmationThenPublishesTheExactBuild()
    {
        const string caller = "test-installer";
        using var home = new TestHome();
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var original = Config.CONFIG.data.Copy();
        var bus = new EventBus();
        var dirs = new PluginDirs(home.Dir);
        var api = new BackendApi(bus);
        var manager = new PluginManager(api, bus, dirs);
        try
        {
            await using var source = new Replay(ReplayProfile);
            var instance = Prepare(home.Dir);
            Config.CONFIG.Set("skip_assets", true);
            Config.CONFIG.Set("default_isolation", "none");
            string dir = Directory.CreateDirectory(dirs.PluginDir(caller)).FullName;
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
                """{"id":"test-installer","name":"test","version":"1.0.0","runtime":"node","main":"main.js","permissions":["launcher"]}""");
            File.WriteAllText(Path.Combine(dir, "main.js"), "");
            manager.Discover();
            manager.State.Update(caller, r => { r.Enabled = true; r.GrantedPermissions.Add("launcher"); });
            manager.Require(caller).State = "running";
            var args = PyDict.Of("instance", instance.name, "version", Mc, "loader", "fabric", "loader_version", "0.15.11");
            object Call() => manager.Api.Invoke(caller, "launcher.call", PyDict.Of("method", "install_game", "kwargs", args));
            Assert.Throws<PluginRpcException>(() => manager.Api.LauncherCall("install_game", null, args));
            Assert.Throws<PluginRpcException>(() => Call()); // no UI listeners
            args["extra"] = PyDict.Of("loader_version", "0.17.0");
            Assert.Throws<PluginRpcException>(() => Call());
            args["extra"] = null;
            Assert.Empty(source.Requests);

            using var observer = bus.Subscribe();
            using var ui = bus.Subscribe();
            async Task<object> Respond(Action change)
            {
                var call = Task.Run(Call);
                Assert.True(ui.TryTake(out var ev, 5000));
                var request = Assert.IsType<PyDict>(ev["data"]);
                change();
                Assert.True(manager.Reply(Py.S(request["request_id"]), true));
                Assert.Equal("plugins.ui_request", ev["event"]);
                Assert.Contains("0.15.11", Py.S(request["text"]));
                return await call;
            }

            await Assert.ThrowsAsync<PluginRpcException>(() => Respond(() =>
                manager.State.Update(caller, r => r.GrantedPermissions.Clear())));
            Assert.Empty(source.Requests);
            manager.State.Update(caller, r => r.GrantedPermissions.Add("launcher"));
            var task = await Respond(() => args["loader_version"] = "0.17.0");
            var result = api.wait_task(task, 15L);
            Assert.True(Py.Truthy(result.Get("ok")), Py.S(result.Get("message")));
            Assert.True(instance.HasVersion("fabric-loader-0.15.11-1.20.1"));
            Assert.False(instance.HasVersion("fabric-loader-0.17.0-1.20.1"));
            bus.Unsubscribe(ui);
            bus.Unsubscribe(observer);
        }
        finally
        {
            Config.CONFIG.Update(original);
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
        }
    }
#else
    [Fact]
    public async Task DevToolsResolvesBeforeCreatingAndPassesTheSameTicketToItsWorker()
    {
        using var extension = ExtensionScope.Use(typeof(ModDevOps).Assembly);
        using var env = new ModDevEnv();
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var plugins = new PluginHost(new PluginDirs(env.Dir));
        ReviewedPlan.Install(plugins, host, Id, Cap, ReviewedPlan.Package(env.Dir, Id));
        await using var source = new Replay(url => url.EndsWith("/profile/json", StringComparison.Ordinal)
            ? ReplayProfile(url).Replace("fabric-loader:0.15.11", "fabric-loader:0.17.0") : Fabric);
        var args = PyDict.Of("mc_version", Mc, "loader", "fabric", "loader_version", "0.17.0");
        var before = Instances.ListInstances();
        Assert.Throws<InstallError>(() => ModDevOps.CreateTestInstance(args));
        Assert.Equal(before, Instances.ListInstances());
        Assert.Single(source.Requests);

        args["loader_version"] = "";
        var result = ModDevOps.CreateTestInstance(args);
        var instance = new Instance(result.Get("instance"));
        env.Track(instance);
        var task = await ModDevTasks.StatusAsync(Py.S(result.Get("task_id")), 40, 15);
        Assert.Equal("0.15.11", result.Get("loader_version"));
        Assert.Equal("0.15.11", instance.Meta().Get("dev_loader_version"));
        Assert.Equal("failed", task.Get("state"));
        Assert.Empty(instance.InstalledIds());
        Assert.Equal(3, source.Requests.Count);
        Assert.EndsWith("/0.15.11/profile/json", source.Requests.Last());
    }

    [Fact]
    public async Task InstallApiReturnsActualVersionForFollowUpMods()
    {
        var root = Directory.CreateTempSubdirectory("tipcl-loader-api-");
        var original = Config.CONFIG.data.Copy();
        try
        {
            await using var source = new Replay(ReplayProfile);
            var instance = Prepare(root.FullName);
            const string id = "fabric-loader-0.15.11-1.20.1";
            VersionSettings.SetIsolation(instance, id, "all");
            var result = await TipCL.App.Common.InProcessApi.Instance.CallAsync<PyDict>("install_game", new
            {
                instance = instance.name, version = Mc, loader = "Fabric", loader_version = "0.15.11"
            });
            Assert.Equal(id, result!["version_id"]);
            Assert.Equal(Path.Combine(instance.VersionsDir(), id, "mods"), VersionSettings.ModsDir(instance, result["version_id"]));
            Assert.True(instance.HasVersion(id));
        }
        finally
        {
            Config.CONFIG.Update(original);
            root.Delete(true);
        }
    }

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
