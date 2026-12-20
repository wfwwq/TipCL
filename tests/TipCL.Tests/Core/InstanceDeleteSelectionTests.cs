using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class InstanceDeleteSelectionTests
{
    [Fact]
    public void FailedRemovalPreservesTheSelectedInstanceUntilSuccessfulRetry()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string oldRoot = Utils.ROOT;
        var config = Config.CONFIG;
        object oldFolder = config.Get("instances_dir");
        object oldSelection = config.Get("default_instance");
        try
        {
            Utils.SetRoot(root);
            string parent = Directory.CreateDirectory(Path.Combine(root, "instances")).FullName;
            string folder = Directory.CreateDirectory(Path.Combine(parent, "Meadow")).FullName;
            string marker = Path.Combine(folder, ".instance.json");
            File.WriteAllText(marker, "{}");
            config.Set("instances_dir", parent);
            config.Set("default_instance", "Meadow");
            config.Save();
            var instance = new Instance("Meadow");
            Assert.Equal(folder, instance.path);
            void AssertRefused()
            {
                Assert.Throws<InstanceError>(() => instance.Delete());
                Assert.True(Directory.Exists(folder));
                Assert.Equal("Meadow", config.Get("default_instance"));
                Assert.Equal("Meadow", new LauncherConfig().Get("default_instance"));
            }
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
                AssertRefused();
            }
            else
            {
                var mode = File.GetUnixFileMode(parent);
                try
                {
                    File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                    string probe = Path.Combine(parent, "permission-check");
                    try { File.WriteAllText(probe, ""); File.Delete(probe); return; }
                    catch (UnauthorizedAccessException) { }
                    AssertRefused();
                }
                finally { File.SetUnixFileMode(parent, mode); }
            }

            instance.Delete();
            Assert.False(Directory.Exists(folder));
            Assert.Equal("", config.Get("default_instance"));
            Assert.Equal("", new LauncherConfig().Get("default_instance"));
        }
        finally
        {
            Utils.SetRoot(oldRoot);
            config.Set("instances_dir", oldFolder);
            config.Set("default_instance", oldSelection);
            Directory.Delete(root, recursive: true);
        }
    }
}
