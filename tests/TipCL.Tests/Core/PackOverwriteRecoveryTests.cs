using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class PackOverwriteRecoveryTests
{
    [Theory]
    [InlineData("plain")]
    [InlineData("plain-twice")]
    [InlineData("plain-blocked")]
    [InlineData("plain-fresh")]
    [InlineData("curseforge")]
    [InlineData("mrpack")]
    [InlineData("mrpack-isolated")]
    public void OverwrittenGameDataCanBeRecoveredAfterPackImport(string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-pack-copy-").FullName;
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(Path.Combine(home, "home"));
            var inst = new Instance("target") { path = Path.Combine(home, "game") };
            Directory.CreateDirectory(inst.path);
            string pack = Directory.CreateDirectory(Path.Combine(home, "pack")).FullName;
            bool mr = mode.StartsWith("mrpack", StringComparison.Ordinal);
            bool cf = mode == "curseforge";
            bool isolated = mode.EndsWith("-isolated", StringComparison.Ordinal);
            const string id = "offline-copy-fixture";
            if (mr || cf)
            {
                var json = PyDict.Of("id", id, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
                string cache = Directory.CreateDirectory(Path.Combine(Utils.ROOT, "cache", "versions")).FullName;
                Utils.WriteJson(Path.Combine(cache, id + ".json"), json);
                string embedded = Directory.CreateDirectory(Path.Combine(pack, "overrides", "versions", id)).FullName;
                Utils.WriteJson(Path.Combine(embedded, id + ".json"), json);
                string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
                File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
                if (mr) Utils.WriteJson(Path.Combine(pack, "modrinth.index.json"), PyDict.Of("dependencies", PyDict.Of("minecraft", id), "files", Py.L()));
                else Utils.WriteJson(Path.Combine(pack, "manifest.json"), PyDict.Of("manifestType", "minecraftModpack", "overrides", "overrides",
                    "minecraft", PyDict.Of("version", id, "modLoaders", Py.L(PyDict.Of("id", "fabric-0.16.9", "primary", true))), "files", Py.L()));
            }
            using var offline = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                object? body = path.EndsWith("/versions/loader/" + id, StringComparison.Ordinal)
                    ? Py.L(PyDict.Of("loader", PyDict.Of("version", "0.16.9", "stable", true)))
                    : path.EndsWith("/" + id + "/0.16.9/profile/json", StringComparison.Ordinal)
                        ? PyDict.Of("id", "fabric-loader-0.16.9-" + id, "inheritsFrom", id, "jar", "seed", "libraries", Py.L()) : null;
                return body == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(body)) };
            });
            string src = mr || cf ? Path.Combine(pack, "overrides") : pack;
            string target = isolated ? Path.Combine(inst.VersionsDir(), id) : inst.path;
            string incoming = Path.Combine(Directory.CreateDirectory(Path.Combine(src, "config")).FullName, "settings.txt");
            File.WriteAllText(incoming, "first");
            File.WriteAllText(Path.Combine(src, "config", "fresh.txt"), "new");
            string current = Path.Combine(Directory.CreateDirectory(Path.Combine(target, "config")).FullName, "settings.txt");
            if (mode != "plain-fresh") File.WriteAllText(current, "original");
            string backups = Path.Combine(inst.path, ".backup");
            void Import() => Modpack.InstallAuto(new DownloadManager(1), pack, inst, isolate: isolated);
            bool freshBeforeRetry = false;
            if (mode == "plain-blocked")
            {
                File.WriteAllText(backups, "obstruction");
                Assert.ThrowsAny<IOException>(Import);
                Assert.Equal("original", File.ReadAllText(current));
                freshBeforeRetry = File.Exists(Path.Combine(target, "config", "fresh.txt"));
                File.Delete(backups);
            }
            Import();
            Assert.Equal("first", File.ReadAllText(current));
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "config", "fresh.txt")));
            if (mode == "plain-fresh")
            {
                Assert.False(Directory.Exists(backups));
                return;
            }
            Assert.True(Directory.Exists(backups));
            string old = Assert.Single(Directory.GetFiles(backups, "settings.txt", SearchOption.AllDirectories));
            string expectedSuffix = isolated ? Path.Combine("versions", id, "config", "settings.txt") : Path.Combine("config", "settings.txt");
            Assert.EndsWith(expectedSuffix, old);
            Assert.Equal("original", File.ReadAllText(old));
            Assert.Equal(freshBeforeRetry ? 1 : 0, Directory.GetFiles(backups, "fresh.txt", SearchOption.AllDirectories).Length);
            if (mode == "plain-twice")
            {
                File.WriteAllText(incoming, "second");
                Import();
                Assert.Equal("second", File.ReadAllText(current));
                Assert.Equal(new[] { "first", "original" }, Directory.GetFiles(backups, "settings.txt", SearchOption.AllDirectories)
                    .Select(File.ReadAllText).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            }
        }
        finally { Utils.SetRoot(oldRoot); Directory.Delete(home, true); }
    }
}
