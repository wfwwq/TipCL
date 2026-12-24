using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class RenamedWorldSnapshotTests
{
    [Theory]
    [InlineData("renamed-original")]
    [InlineData("different-occupant")]
    [InlineData("true-copy")]
    public void SnapshotKeepsRegisteredHistoryWithTheOriginalWorld(string kind)
    {
        string previous = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-rename-history-").FullName;
        try
        {
            Utils.SetRoot(root); Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string old = Directory.CreateDirectory(Path.Combine(root, "saves", "River")).FullName;
            string current = Path.Combine(root, "saves", "Cedar");
            File.WriteAllBytes(Path.Combine(old, "level.dat"), new byte[]{10,0,0,0});
            string first = SaveManager.SnapshotNow(root, "River");
            string originalId = WorldId.TryRead(old)!;
            var original = RollbackService.StoreFor(root,"River");
            if (kind == "true-copy")
            {
                Directory.CreateDirectory(current);
                File.Copy(Path.Combine(old,"level.dat"), Path.Combine(current,"level.dat"));
                Assert.True(WorldId.Write(current,originalId));
            }
            else
            {
                if (kind == "renamed-original") SaveManager.Rename(root,"River","Cedar");
                else Directory.Move(old,current);
                Directory.CreateDirectory(old);
                File.WriteAllBytes(Path.Combine(old, "level.dat"), new byte[]{10,0,0,0});
                Assert.True(WorldId.Write(old, kind == "renamed-original" ? originalId : Guid.NewGuid().ToString("D")));
            }
            SaveManager.SnapshotNow(root,"Cedar");
            var after = RollbackService.StoreFor(root,"Cedar");
            if (kind == "true-copy")
            {
                Assert.NotEqual(originalId, WorldId.TryRead(current));
                Assert.NotEqual(original.Root, after.Root);
                Assert.Equal(originalId, WorldId.TryRead(old));
            }
            else
            {
                Assert.Equal(originalId, WorldId.TryRead(current));
                Assert.Equal(original.Root, after.Root);
                Assert.NotNull(after.LoadManifest(first));
            }
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(root,true); }
    }
}
