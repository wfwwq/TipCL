using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.App.Common.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

[Collection(GlobalStateCollection.Name)]
public sealed class InstanceCreateReadOnlyTests
{
    [Fact]
    public async Task CreateInstanceOnMarkedRootCreatesSeparateNamedChildren()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        object previous = Config.CONFIG.Get("instances_dir");
        try
        {
            Config.CONFIG.Set("instances_dir", root);
            string rootMeta = Path.Combine(root, ".instance.json");
            File.WriteAllText(rootMeta, "{}");
            foreach (string expected in new[] { "Meadow", "Meadow-2" })
            {
                var result = await InProcessApi.Instance.CallAsync<PyDict>("create_instance", new { name = "Meadow" });
                Assert.Equal(expected, result!["name"]);
                Assert.Equal(Path.Combine(root, expected), result["path"]);
                Assert.True(File.Exists(Path.Combine(root, expected, ".instance.json")));
            }
            Assert.Equal("{}", File.ReadAllText(rootMeta));
            Assert.False(Directory.Exists(Path.Combine(root, "mods")));
            Assert.True(new Instance("old-missing-name").is_root);
        }
        finally { Config.CONFIG.Set("instances_dir", previous); Directory.Delete(root, true); }
    }

    [Fact]
    public void ReadOnlyLookupPreservesSparseInstance()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        object previous = Config.CONFIG.Get("instances_dir");
        try
        {
            Config.CONFIG.Set("instances_dir", root);
            string child = Directory.CreateDirectory(Path.Combine(root, "Sparse")).FullName;
            File.WriteAllText(Path.Combine(child, ".instance.json"), "{}");
            Assert.Equal(child, InstancesApi.ResolveNoCreate("Sparse").path);
            Assert.Empty(Directory.GetDirectories(child));
        }
        finally { Config.CONFIG.Set("instances_dir", previous); Directory.Delete(root, true); }
    }
}
