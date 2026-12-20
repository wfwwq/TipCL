using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionIsolationTransitionTests
{
    [Theory]
    [InlineData("mods", "saves", "saves", false)]
    [InlineData("saves", "mods", "mods", false)]
    [InlineData("saves", "mods", "config", true)]
    [InlineData("saves", "all", "mods", true)]
    public void NewlyPrivateFolderNoLongerWritesThroughToSharedData(string before, string after, string folder, bool seed)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var inst = new Instance("fixture");
            inst.Create();
            const string version = "v1";
            string shared = Directory.CreateDirectory(Path.Combine(inst.path, folder)).FullName;
            string dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), version)).FullName;
            string target = Path.Combine(dir, folder);
            File.WriteAllText(Path.Combine(shared, "original.txt"), "shared");
            var previous = VersionSettings.Save(inst, version, PyDict.Of("isolation", before));
            if (OperatingSystem.IsWindows())
                VersionSettings.ApplyIsolation(inst, version, previous);
            else
                Directory.CreateSymbolicLink(target, shared); // stand-in for the Windows directory link
            Assert.True(SingleRoot.IsLink(target));

            VersionSettings.SetIsolation(inst, version, after, seed);
            Assert.True(Directory.Exists(target));
            Assert.False(SingleRoot.IsLink(target));
            Assert.Equal(seed, File.Exists(Path.Combine(target, "original.txt")));
            File.WriteAllText(Path.Combine(target, "private.txt"), "private");
            Assert.False(File.Exists(Path.Combine(shared, "private.txt")));
            Assert.Equal("shared", File.ReadAllText(Path.Combine(shared, "original.txt")));
        }
        finally { Config.Reset(); }
    }

    [Fact]
    public void AlreadyPrivateSaveLinkKeepsItsCustomStorage()
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var instance = new Instance("fixture");
            var separate = new Instance("archive");
            instance.Create();
            separate.Create();
            const string version = "v1";
            string dir = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), version)).FullName;
            string target = Path.Combine(dir, "saves");
            string custom = Path.Combine(separate.path, "saves");
            if (OperatingSystem.IsWindows())
            {
                VersionSettings.ApplyIsolation(separate, version, PyDict.Of("isolation", "mods"));
                Directory.Move(Path.Combine(separate.VersionsDir(), version, "saves"), target);
            }
            else Directory.CreateSymbolicLink(target, custom);
            File.WriteAllText(Path.Combine(custom, "custom.txt"), "custom");
            VersionSettings.ApplyIsolation(instance, version, PyDict.Of("isolation", "saves"));
            Assert.True(SingleRoot.IsLink(target));
            Assert.Equal("custom", File.ReadAllText(Path.Combine(target, "custom.txt")));
        }
        finally { Config.Reset(); }
    }
}
