using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class JavaVendorRepairTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledInstallKeepsPreviouslyPublishedRuntime(bool force)
    {
        using var home = new IsolatedJavaHome();
        string target = Path.Combine(Config.CONFIG.java_dir, "microsoft-21-x64");
        string exe = Path.Combine(target, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        void PublishFixture()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, "existing runtime");
            File.WriteAllText(Path.Combine(target, "runtime.meta.json"), "existing metadata");
        }
        if (force) PublishFixture();
        var cancelled = new DownloadManager(cancel: () => true);
        Assert.Throws<DownloadError>(() => Java.InstallJavaVendor(cancelled, 21, "microsoft",
            (_, _, _) => { if (!force) PublishFixture(); }, force: force, arch: "x64"));
        Assert.Equal("existing runtime", File.ReadAllText(exe));
        Assert.Equal("existing metadata", File.ReadAllText(Path.Combine(target, "runtime.meta.json")));
        Assert.Equal(exe, Java.InstallJavaVendor(cancelled, 21, "microsoft", arch: "x64"));
    }

    [Fact]
    public void IncompleteCachedArchiveLeavesOldRuntimeAndAllowsRetry()
    {
        using var home = new IsolatedJavaHome();
        var oldHook = Java.VersionOutputHook;
        string dir = Config.CONFIG.java_dir;
        string target = Path.Combine(dir, "adoptium-21-x64");
        string binary = OperatingSystem.IsWindows() ? "java.exe" : "java";
        string entry = "jdk/Contents/Home/bin/" + binary;
        string exe = Path.Combine(target, entry.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "old runtime");
        string archive = target + (OperatingSystem.IsWindows() ? ".zip" : ".tar.gz");
        void Cache(string name) => CacheFixture(archive, name, "new fixture");
        try
        {
            Java.VersionOutputHook = _ => "openjdk version \"21\"";
            var offline = new DownloadManager(cancel: () => true);
            Cache("jdk/README");
            Assert.Throws<DownloadError>(() => Java.InstallAdoptium(offline, 21, force: true, arch: "x64"));
            Assert.Equal("old runtime", File.ReadAllText(exe));
            foreach (string version in new[] { "unusable", "openjdk version \"17\"" })
            {
                Java.VersionOutputHook = _ => version;
                Cache(entry);
                Assert.Throws<DownloadError>(() => Java.InstallAdoptium(offline, 21, force: true, arch: "x64"));
                Assert.Equal("old runtime", File.ReadAllText(exe));
            }
            Java.VersionOutputHook = _ => "openjdk version \"21\"";
            Cache(entry);
            string result = Java.InstallAdoptium(offline, 21, force: true, arch: "x64");
            Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(result));
            Assert.Equal("new fixture", File.ReadAllText(result));
            Assert.False(File.Exists(archive));
            Assert.Empty(Directory.GetDirectories(dir, ".tipcl-java-install-*"));
        }
        finally { Java.VersionOutputHook = oldHook; }
    }

    [Theory]
    [InlineData("forge", 21, "17", "21")]
    [InlineData("neoforge", 21, "unknown", "25")]
    [InlineData("forge-legacy", 8, "17", "8")]
    [InlineData("game", 21, "17", "21")]
    [InlineData("ensure-game", 21, "17", "21")]
    [InlineData("game", 21, "unknown", "25")]
    [InlineData("game", 21, "25", "21")]
    [InlineData("game", 17, "25", "21")]
    [InlineData("prefer", 21, "21", "25")]
    public void RuntimeSelectionUsesRunnableMajorNotOldMetadata(string entry, int required, string stale, string working)
    {
        using var home = new IsolatedJavaHome();
        string root = Config.CONFIG.java_dir;
        var previous = Java.VersionOutputHook;
        string Fixture(string folder, int label, string observed)
        {
            string dir = Path.Combine(root, folder);
            string exe = Path.Combine(dir, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, observed);
            Utils.WriteJson(Path.Combine(dir, "runtime.meta.json"), PyDict.Of("major", (long)label));
            return Path.GetFullPath(exe);
        }
        try
        {
            Fixture("aa-stale", required, stale);
            string expected = Fixture("bb-working", 7, working);
            Java.VersionOutputHook = path => path.StartsWith(root, StringComparison.Ordinal)
                ? "openjdk version \"" + File.ReadAllText(path) + "\"" : "";
            var offline = new DownloadManager(cancel: () => true);
            var manifest = PyDict.Of("id", "1.21.5", "javaVersion", PyDict.Of("majorVersion", (long)required));
            string selected = entry == "prefer" ? Java.PickJavaForVersion(manifest, expected)
                : entry == "game" ? Java.PickJavaForVersion(manifest)
                : entry == "ensure-game" ? Java.EnsureJavaForVersion(manifest, offline)
                : Java.JavaForInstaller(entry, offline, minMajor: required);
            Assert.Equal(expected, Path.GetFullPath(selected));
        }
        finally { Java.VersionOutputHook = previous; }
    }

    [Theory]
    [InlineData("game", false)]
    [InlineData("installer", false)]
    [InlineData("legacy-installer", false)]
    [InlineData("game", true)]
    [InlineData("installer", true)]
    public void MissingOrWrongManagedJavaIsRepairedBeforeUse(string route, bool fresh)
    {
        using var home = new IsolatedJavaHome();
        var previous = Java.VersionOutputHook;
        int required = route == "legacy-installer" ? 8 : 21;
        string dir = Config.CONFIG.java_dir;
        string target = Path.Combine(dir, $"adoptium-{required}-{Utils.ARCH}");
        string binary = OperatingSystem.IsWindows() ? "java.exe" : "java";
        string entry = "jdk/Contents/Home/bin/" + binary;
        string exe = Path.Combine(target, entry.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        // A fresh but wrong package must not be published for execution. On
        // repair an existing JDK must survive any failure.
        if (!fresh)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllText(exe, "17");
        }
        string archive = target + (OperatingSystem.IsWindows() ? ".zip" : ".tar.gz");
        try
        {
            Java.VersionOutputHook = path => path.StartsWith(dir, StringComparison.Ordinal) && File.Exists(path)
                ? "openjdk version \"" + File.ReadAllText(path) + "\"" : "";
            var offline = new DownloadManager(cancel: () => true);
            var manifest = PyDict.Of("id", "1.21.5", "javaVersion", PyDict.Of("majorVersion", (long)required));
            string Choose() => route == "game" ? Java.EnsureJavaForVersion(manifest, offline)
                : Java.JavaForInstaller(route == "legacy-installer" ? "forge-legacy" : "neoforge", offline, minMajor: required);
            CacheFixture(archive, entry, "17");
            Assert.Throws<DownloadError>(() => Choose());
            if (fresh) Assert.False(Directory.Exists(target));
            else Assert.Equal("17", File.ReadAllText(exe));
            CacheFixture(archive, entry, required.ToString());
            Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(Choose()));
            Assert.Equal((long)required, Java.GetJavaMajor(exe));
            Assert.Empty(Directory.GetDirectories(dir, ".tipcl-java-install-*"));
        }
        finally { Java.VersionOutputHook = previous; }
    }

    private static void CacheFixture(string archive, string entry, string contents)
    {
        using var file = File.Create(archive);
        byte[] bytes = Encoding.ASCII.GetBytes(contents);
        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Create);
            using var output = zip.CreateEntry(entry).Open();
            output.Write(bytes);
        }
        else
        {
            using var gzip = new GZipStream(file, CompressionMode.Compress);
            using var tar = new TarWriter(gzip);
            using var data = new MemoryStream(bytes);
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, entry) { DataStream = data });
        }
    }

    private sealed class IsolatedJavaHome : IDisposable
    {
        private readonly string previous = Utils.ROOT;
        private readonly string temp = Directory.CreateTempSubdirectory("tipcl-java-repair-").FullName;
        public IsolatedJavaHome() { Utils.SetRoot(temp); Config.Reset(); Java.ResetCaches(); }
        public void Dispose()
        {
            Utils.SetRoot(previous); Config.Reset(); Java.ResetCaches();
            Directory.Delete(temp, true);
        }
    }
}
