using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionIsolationTransitionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialModesStopSharingTheFoldersThatBecomePrivate(bool seed)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("isolation-test") { path = home };
            const string version = "1.20.1";
            string game = Path.Combine(home, "versions", version);
            Directory.CreateDirectory(game);

            VersionSettings.SetIsolation(instance, version, "saves");
            foreach (string name in new[] { "mods", "config" })
            {
                File.WriteAllText(Path.Combine(home, name, "shared.txt"), "original");
                Assert.True(File.Exists(Path.Combine(game, name, "shared.txt")));
            }
            VersionSettings.SetIsolation(instance, version, "mods", seed);
            foreach (string name in new[] { "mods", "config" })
            {
                string local = Path.Combine(game, name);
                Assert.Equal(seed, File.Exists(Path.Combine(local, "shared.txt")));
                File.WriteAllText(Path.Combine(local, "private.txt"), "private");
                Assert.False(File.Exists(Path.Combine(home, name, "private.txt")));
                Assert.Equal("original", File.ReadAllText(Path.Combine(home, name, "shared.txt")));
            }
            File.WriteAllText(Path.Combine(home, "saves", "global.txt"), "global");
            Assert.True(File.Exists(Path.Combine(game, "saves", "global.txt")));
            VersionSettings.SetIsolation(instance, version, "saves");
            Assert.False(File.Exists(Path.Combine(game, "saves", "global.txt")));
            File.WriteAllText(Path.Combine(game, "saves", "private.txt"), "private save");
            Assert.False(File.Exists(Path.Combine(home, "saves", "private.txt")));
            Assert.Equal("global", File.ReadAllText(Path.Combine(home, "saves", "global.txt")));
            Assert.Equal("private", File.ReadAllText(Path.Combine(game, "mods", "private.txt")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void ApplyingPrivateModePreservesACustomPrivateDirectoryLink()
    {
        if (OperatingSystem.IsWindows()) return; // creating an arbitrary symlink can require user privileges
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("isolation-test") { path = home };
            const string version = "1.20.1";
            string game = Directory.CreateDirectory(Path.Combine(home, "versions", version)).FullName;
            string custom = Directory.CreateDirectory(Path.Combine(home, "private-mod-storage")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(game, "mods"), custom);
            File.WriteAllText(Path.Combine(custom, "my-mod.txt"), "custom");
            VersionSettings.SetIsolation(instance, version, "mods");
            Assert.Equal(custom, Directory.ResolveLinkTarget(Path.Combine(game, "mods"), false)!.FullName);
            Assert.Equal("custom", File.ReadAllText(Path.Combine(game, "mods", "my-mod.txt")));
        }
        finally { Directory.Delete(home, true); }
    }
}
