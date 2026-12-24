using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class MojangRuntimePublicationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FailedSecondFileCannotPublishHalfARuntime(bool repair, bool missingSource)
    {
        const string component = "java-runtime-fixture";
        const string url = "https://runtime.invalid/";
        string binary = OperatingSystem.IsWindows() ? "java.exe" : "java";
        string javaEntry = "Contents/Home/bin/" + binary;
        string root = Directory.CreateTempSubdirectory("tipcl-mojang-").FullName;
        string previous = Utils.ROOT;
        var probe = Java.VersionOutputHook;
        try
        {
            Utils.SetRoot(root); Config.Reset(); Java.ResetCaches();
            Java.VersionOutputHook = _ => "openjdk version \"21\"";
            string dir = Path.Combine(Config.CONFIG.java_dir, component + "-" + Java.PLATFORM_KEY);
            string exe = Path.Combine(dir, javaEntry.Replace('/', Path.DirectorySeparatorChar));
            string module = Path.Combine(dir, "Contents", "Home", "lib", "modules");
            void Write(string path, string bytes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, bytes);
            }
            if (repair) { Write(exe, "old java"); Write(module, "old modules"); }
            var index = new Dictionary<string, object>
            {
                [Java.PLATFORM_KEY] = new Dictionary<string, object>
                {
                    [component] = new[] { new { version = new { name = "21-fixture" }, manifest = new { url = url + "manifest" } } }
                }
            };
            string cache = Path.Combine(root, "cache");
            Write(Path.Combine(cache, "java_runtime_manifest.json"), JsonSerializer.Serialize(index));
            Write(Path.Combine(cache, "java_runtime_manifest.meta"),
                JsonSerializer.Serialize(new { fetched_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));
            object Entry(string name, string data) => new { type = "file", downloads = new { raw = new { url = url + name, size = data.Length, sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(data))).ToLowerInvariant() } } };
            string Manifest(bool incomplete) => JsonSerializer.Serialize(new { files = new Dictionary<string, object>
            {
                [javaEntry] = Entry("java", "new java"),
                ["Contents/Home/lib/modules"] = incomplete ? new { type = "file" } : Entry("modules", "new modules")
            }});
            bool fail = true;
            int moduleRequests = 0;
            using var fake = TestNetworkIsolation.Fake(request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (request.RequestUri?.Host != "runtime.invalid") throw new InvalidOperationException("unexpected runtime service");
                if (path == "/modules") System.Threading.Interlocked.Increment(ref moduleRequests);
                if (path == "/modules" && fail) return new HttpResponseMessage(HttpStatusCode.NotFound);
                string body = path switch { "/manifest" => Manifest(fail && missingSource), "/java" => "new java", "/modules" => "new modules", _ => throw new InvalidOperationException(path) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
            });
            Assert.Throws<DownloadError>(() => Java.InstallMojangRuntime(new DownloadManager(1), component, force: repair));
            if (repair)
            {
                Assert.Equal("old java", File.ReadAllText(exe));
                Assert.Equal("old modules", File.ReadAllText(module));
            }
            else Assert.False(Directory.Exists(dir));
            fail = false;
            int failedRequests = moduleRequests;
            string result = Java.InstallMojangRuntime(new DownloadManager(1), component, force: repair);
            Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(result));
            Assert.True(moduleRequests > failedRequests);
            Assert.Equal("new java", File.ReadAllText(exe));
            Assert.Equal("new modules", File.ReadAllText(module));
            Assert.True(File.Exists(Path.Combine(dir, "runtime.meta.json")));
            Assert.Empty(Directory.GetDirectories(Config.CONFIG.java_dir, ".tipcl-java-install-*"));
        }
        finally
        {
            Java.VersionOutputHook = probe; Utils.SetRoot(previous); Config.Reset(); Java.ResetCaches();
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void LaunchRepairsStaleComponentOrFallsBackBeforePublishing(bool installed, bool correctPackage)
    {
        const string component = "java-runtime-test";
        string entry = "Contents/Home/bin/" + (OperatingSystem.IsWindows() ? "java.exe" : "java");
        string root = Directory.CreateTempSubdirectory("tipcl-mojang-exec-").FullName;
        string previous = Utils.ROOT;
        var probe = Java.VersionOutputHook;
        try
        {
            Utils.SetRoot(root); Config.Reset(); Java.ResetCaches();
            string dir = Path.Combine(Config.CONFIG.java_dir, component + "-" + Java.PLATFORM_KEY);
            string exe = Path.Combine(dir, entry.Replace('/', Path.DirectorySeparatorChar));
            void Write(string path, string value)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, value);
            }
            if (installed) Write(exe, "17-old");
            Java.VersionOutputHook = path => path.StartsWith(root, StringComparison.Ordinal) && File.Exists(path)
                ? "openjdk version \"" + File.ReadAllText(path) + "\"" : "";
            const string host = "https://runtime.invalid/";
            var index = new Dictionary<string, object> { [Java.PLATFORM_KEY] = new Dictionary<string, object>
            {
                [component] = new[] { new { version = new { name = "21-test" }, manifest = new { url = host + "manifest" } } }
            }};
            string cache = Path.Combine(root, "cache");
            Write(Path.Combine(cache, "java_runtime_manifest.json"), JsonSerializer.Serialize(index));
            Write(Path.Combine(cache, "java_runtime_manifest.meta"),
                JsonSerializer.Serialize(new { fetched_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }));
            string body = correctPackage ? "21-new" : "17-wrong";
            string manifest = JsonSerializer.Serialize(new { files = new Dictionary<string, object>
            {
                [entry] = new { type = "file", downloads = new { raw = new { url = host + "java", size = body.Length, sha1 = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes(body))).ToLowerInvariant() } } }
            }});
            using var fake = TestNetworkIsolation.Fake(request =>
            {
                string payload = request.RequestUri?.AbsoluteUri switch
                {
                    host + "manifest" => manifest,
                    host + "java" => body,
                    _ => throw new InvalidOperationException("unexpected runtime service")
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(payload)) };
            });
            var version = PyDict.Of("id", "1.21.5", "arguments", PyDict.Of("game", Py.L(), "jvm", Py.L()),
                "javaVersion", PyDict.Of("component", component, "majorVersion", 21L));
            bool fallback = false;
            void Progress(string note, long _, long __)
            {
                if (note.Contains("Adoptium", StringComparison.Ordinal))
                {
                    fallback = true;
                    throw new OperationCanceledException(); // User cancels the fallback transfer.
                }
            }
            string Resolve() => Java.ResolveLaunchJava(version, dm: new DownloadManager(1), on_progress: Progress);
            if (correctPackage)
            {
                Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(Resolve()));
                Assert.Equal(body, File.ReadAllText(exe));
                Assert.Equal(21L, Java.GetJavaMajor(exe));
                Assert.False(fallback);
            }
            else
            {
                Assert.Throws<OperationCanceledException>(() => Resolve());
                Assert.True(fallback);
                if (installed) Assert.Equal("17-old", File.ReadAllText(exe));
                else Assert.False(Directory.Exists(dir));
            }
            Assert.Empty(Directory.GetDirectories(Config.CONFIG.java_dir, ".tipcl-java-install-*"));
        }
        finally
        {
            Java.VersionOutputHook = probe; Utils.SetRoot(previous); Config.Reset(); Java.ResetCaches();
            Directory.Delete(root, true);
        }
    }
}
