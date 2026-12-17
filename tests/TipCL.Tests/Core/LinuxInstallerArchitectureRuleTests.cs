using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LinuxInstallerArchitectureRuleTests
{
    [Fact]
    public async Task InstallerDownloadsTheMatchingLinuxArchitectureAliasOnly()
    {
        if (!OperatingSystem.IsLinux()) return;
        string alias = Utils.ARCH switch { "x64" => "x86_64", "x86" => "i686", "arm64" => "aarch64", _ => "" };
        Assert.NotEmpty(alias);
        string otherArch = Utils.ARCH == "arm64" ? "amd64" : "aarch64";
        var home = Directory.CreateTempSubdirectory("tipcl-library-arch-");
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
            Config.CONFIG.Set("shared_libraries", false);
            const string origin = "https://libraries.minecraft.net/fixture/";
            const string name = "fixture:alias-native:1";
            const string body = "inert platform library bytes";
            string digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

            PyDict Rule(string action, string architecture) =>
                PyDict.Of("action", action, "os", PyDict.Of("name", "linux", "arch", architecture));

            PyDict Library(string artifact, params object[] rules) =>
                PyDict.Of("name", "fixture:" + artifact + ":1", "rules", Py.L(rules), "downloads",
                    PyDict.Of("artifact", PyDict.Of("url", origin + artifact + ".jar",
                        "sha1", digest, "size", (long)body.Length)));

            var allowed = Library("alias-native", Rule("allow", alias));
            var wrong = Library("wrong-arch", Rule("allow", otherArch));
            var wildcard = Library("unknown", Rule("allow", ".*"));
            var denied = Library("ordered-deny", Rule("allow", alias), Rule("disallow", Utils.ARCH));
            string url = origin + "alias-native.jar";

            var instance = Instances.CreateUniqueInstance("LinuxArch");
            await using var replay = new LoaderInventoryTests.Replay(request => request == url ? body : null);
            new Installer(instance, new DownloadManager(1L))._install_libraries(
                PyDict.Of("libraries", Py.L(allowed, wrong, wildcard, denied)), "1.20.1");
            Assert.Equal(url, Assert.Single(replay.Requests));
            Assert.Equal(digest, Utils.Sha1File(Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath(name))).ToLowerInvariant());
            foreach (string suffix in new[] { "wrong-arch", "unknown", "ordered-deny" })
                Assert.False(File.Exists(Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath("fixture:" + suffix + ":1"))));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); home.Delete(true); }
    }
}
