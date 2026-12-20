using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class RollbackBackupRetentionTests
{
    private static string Backup(string dir, string name, int age)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, name);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc).AddDays(-age));
        return path;
    }

    [Fact]
    public void PruningOneWorldLeavesCaseDistinctWorldAlone()
    {
        if (OperatingSystem.IsWindows()) return; // Windows world paths use case-insensitive matching.
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string mine = Backup(dir, "Moon-20260111-120000.tm-rollback.zip", 1);
            string other = Backup(dir, "moon-20260110-120000.tm-rollback.zip", 2);
            Assert.Equal(0, Saves.PruneRollbackBackups(dir, "Moon", 1));
            Assert.True(File.Exists(mine));
            Assert.True(File.Exists(other));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ProtectedBackupCountsTowardLimitEvenIfItsTimestampIsOlder()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string pinned = Backup(dir, "Moon-20260111-120000-1.tm-rollback.zip", 3);
            string newest = Backup(dir, "Moon-20260110-120000.tm-rollback.zip", 1);
            string spare = Backup(dir, "Moon-20260109-120000.tm-rollback.zip", 2);
            string manual = Backup(dir, "Moon-20260108-120000.zip", 4);
            Assert.Equal(1, Saves.PruneRollbackBackups(dir, "Moon", 2, Path.GetFileName(pinned)));
            Assert.True(File.Exists(pinned));
            Assert.True(File.Exists(newest));
            Assert.True(File.Exists(manual));
            Assert.False(File.Exists(spare));
        }
        finally { Directory.Delete(dir, true); }
    }
}
