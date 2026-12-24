using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class InterruptedWorldIdentityTests
{
    [Fact]
    public void InterruptedIdentityPublicationKeepsTheNextSnapshotInTheOriginalHistory()
    {
        string previous = Utils.ROOT,root = Directory.CreateTempSubdirectory("tipcl-world-id-recovery-").FullName;
        try
        {
            Utils.SetRoot(root); Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string world=Directory.CreateDirectory(Path.Combine(root,"saves","Map")).FullName;
            File.WriteAllBytes(Path.Combine(world,"level.dat"),new byte[]{10,0,0,0});
            string first=SaveManager.SnapshotNow(root,"Map"),id=WorldId.TryRead(world)!;
            string canonical=WorldId.FilePath(world),pending=canonical+".tmp";
            File.Move(canonical,pending);
            string? preview = WorldId.TryRead(world); // Preview must not publish the temporary file.
            Assert.False(File.Exists(canonical));
            SaveManager.SnapshotNow(root,"Map");
            Assert.Equal(id,File.ReadAllText(canonical).Trim());
            Assert.NotNull(RollbackService.StoreFor(root,"Map").LoadManifest(first));
            Assert.Equal(id,preview);
        }
        finally{Utils.SetRoot(previous);Config.Reset();Directory.Delete(root,true);}
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicationUsesOnlyItsOwnStagingFile(bool valid)
    {
        string world=Directory.CreateTempSubdirectory("tipcl-world-id-stage-").FullName;
        try
        {
            string canonical=WorldId.FilePath(world),pending=canonical+".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(canonical)!);
            string recovery=valid?Guid.NewGuid().ToString("D"):"unfinished previous write";
            File.WriteAllText(pending,recovery);
            string id=Guid.NewGuid().ToString("D");
            Assert.True(WorldId.Write(world,id));
            Assert.Equal(id,WorldId.TryRead(world));
            Assert.Equal(recovery,File.ReadAllText(pending));
        }
        finally{Directory.Delete(world,true);}
    }
}
