using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class StaleSaveSelectionTests
{
    [Theory]
    [InlineData("list")]
    [InlineData("delete")]
    [InlineData("export")]
    [InlineData("backup")]
    [InlineData("restore")]
    [InlineData("delete-backup")]
    public void RemovedSelectedVersionNeverUsesSharedWorld(string op)
    {
        string old = Utils.ROOT;
        string? home = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-stale-save-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            Config.CONFIG.Set("default_isolation", "none");
            var inst = new Instance("stale-save") { path = game };
            string version = Directory.CreateDirectory(Path.Combine(game, "versions", "selected")).FullName;
            File.WriteAllText(Path.Combine(version, "selected.json"), "{\"id\":\"selected\"}");
            File.WriteAllText(Path.Combine(version, "tipcl.json"), "{\"isolation\":\"all\"}");
            Directory.CreateDirectory(Path.Combine(version, "saves", "Private"));
            Assert.Contains(Saves.ListSaves(inst, "selected"), row => ((PyDict)row)["name"] as string == "Private");
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string level = Path.Combine(world, "level.dat");
            File.WriteAllBytes(level, new byte[] { 10, 0, 0, 0 });
            string backup = (string)Saves.BackupSave(inst, "World")["name"];
            string backupPath = Path.Combine(game, "backups", backup);
            byte[] originalBackup = File.ReadAllBytes(backupPath);
            byte[] latest = { 10, 0, 0, 1, 0, 1, 65, 1, 0 };
            File.WriteAllBytes(level, latest);
            Directory.Delete(version, true);
            string output = Path.Combine(game, "export.zip");
            var error = Assert.Throws<SaveError>(() =>
            {
                switch (op)
                {
                    case "list": Saves.ListSaves(inst, "selected"); break;
                    case "delete": Saves.DeleteSave(inst, "World", "selected"); break;
                    case "export": Saves.ExportSave(inst, "World", output, "selected"); break;
                    case "backup": Saves.BackupSave(inst, "World", "selected"); break;
                    case "restore": Saves.RestoreBackup(inst, backup, "selected", "World", true); break;
                    case "delete-backup": Saves.DeleteBackup(inst, backup, "selected"); break;
                }
            });
            Assert.Contains("selected", error.Message);
            Assert.Equal(latest, File.ReadAllBytes(level));
            Assert.Equal(originalBackup, File.ReadAllBytes(backupPath));
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(backupPath)!, "*.zip"));
            Assert.False(File.Exists(output));
            Assert.False(Directory.Exists(version));
            Assert.Contains(Saves.ListSaves(inst), row => ((PyDict)row)["name"] as string == "World");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", home);
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(game, true);
        }
    }
}
