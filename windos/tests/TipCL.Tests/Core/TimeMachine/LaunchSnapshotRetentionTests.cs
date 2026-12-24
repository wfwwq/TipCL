using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class LaunchSnapshotRetentionTests
{
    [Theory]
    [InlineData("base")]
    [InlineData("head")]
    public void ShortSuccessiveSessionsPreserveEachLaunchBoundary(string prefix)
    {
        string previous = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-launch-snapshots-").FullName;
        try
        {
            Utils.SetRoot(root); Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            var instance = new Instance("fixture") { path = root };
            string world = Directory.CreateDirectory(Path.Combine(root, "saves", "River")).FullName;
            string file = Path.Combine(world, "level.dat");
            for (int n = 0; n < 3; n++)
            {
                // Different lengths bypass the ordinary incremental hash cache; the issue is manifest identity.
                File.WriteAllBytes(file, new byte[5+n*2]);
                Assert.Equal(1,RollbackService.BeginSession(instance,root));
                File.WriteAllBytes(file, new byte[6+n*2]);
                RollbackService.EndSession(instance,root);
            }
            var store = RollbackService.StoreFor(root,"River");
            int start=prefix=="base"?5:6;
            var snapshots=store.ListManifests().Where(m=>m.Id.StartsWith(prefix+"-", StringComparison.Ordinal)).ToList();
            Assert.Equal(3,snapshots.Count);
            Assert.Equal(new long[]{start,start+2,start+4},snapshots.Select(m=>m.Files["level.dat"].Size).OrderBy(x=>x).ToArray());
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(root,true); }
    }
}
