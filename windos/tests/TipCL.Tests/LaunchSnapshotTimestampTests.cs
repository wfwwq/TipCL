using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests;

public class LaunchSnapshotTimestampTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaunchBaselineCapturesSameLengthEditsWithinTheSameSecond(bool legacyManifest)
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-launch-file-cache-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string level = Path.Combine(world, "level.dat");
            byte[] before = { 10, 0, 0, 1, 0, 1, 110, 1, 0 };
            byte[] after = { 10, 0, 0, 1, 0, 1, 110, 2, 0 };
            var second = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.WriteAllBytes(level, before);
            File.SetLastWriteTimeUtc(level, second.AddMilliseconds(100));
            string first = SaveManager.SnapshotNow(game, "World");
            var store = RollbackService.StoreFor(game, "World");
            if (legacyManifest)
            {
                string manifest = Path.Combine(store.SessionsDir, first + ".json");
                var json = (PyDict)Utils.ReadJson(manifest);
                ((PyDict)((PyDict)json.Get("files")).Get("level.dat")).Remove("mtime_ticks");
                Utils.WriteJson(manifest, json);
            }
            File.WriteAllBytes(level, after);
            File.SetLastWriteTimeUtc(level, second.AddMilliseconds(800));
            var instance = new Instance("timestamp") { path = game };
            Assert.Equal(1, RollbackService.BeginSession(instance, game));

            var latest = Assert.Single(store.ListManifests().Where(m => m.Id.StartsWith("base-", StringComparison.Ordinal)));
            Assert.Equal(after, File.ReadAllBytes(store.ResolveObjectPath(latest.Files["level.dat"].Sha)));
            Assert.Equal(before, File.ReadAllBytes(store.ResolveObjectPath(store.LoadManifest(first)!.Files["level.dat"].Sha)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", previousHome);
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(game, true);
        }
    }
}
