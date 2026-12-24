using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class ManualSnapshotCaptureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuccessiveCapturesRemainIndependentlyReadableWithTheirOwnBytes(bool verifyIdentity)
    {
        string previous = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-manual-history-").FullName;
        try
        {
            Utils.SetRoot(root); Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string world = Directory.CreateDirectory(Path.Combine(root, "saves", "River")).FullName;
            string level = Path.Combine(world, "level.dat");
            DateTime stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var captures = new List<string>();
            for (byte i = 0; i < 4; i++)
            {
                File.WriteAllBytes(level, new byte[] {10, 0, 0, i});
                File.SetLastWriteTimeUtc(level, stamp);
                captures.Add(SaveManager.SnapshotNow(root, "River"));
            }
            if (verifyIdentity) { Assert.Equal(captures.Count, new HashSet<string>(captures).Count); return; }
            var store = RollbackService.StoreFor(root, "River");
            for (int i = captures.Count - 1; i >= 0; i--)
            {
                var manifest = store.LoadManifest(captures[i]);
                Assert.NotNull(manifest);
                Assert.Equal(new byte[] {10, 0, 0, (byte)i}, File.ReadAllBytes(store.ResolveObjectPath(manifest!.Files["level.dat"].Sha)));
            }
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(root,true); }
    }
}
