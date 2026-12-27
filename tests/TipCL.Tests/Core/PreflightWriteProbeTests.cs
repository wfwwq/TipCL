using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class PreflightWriteProbeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckLaunchProbesWritabilityWithoutUsingAnExistingPath(bool directory)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-preflight-write-");
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            var instance = new Instance("Demo");
            instance.Create();
            string occupied = Path.Combine(instance.path, ".tipcl_write_probe");
            string file = directory ? Path.Combine(Directory.CreateDirectory(occupied).FullName, "user.txt") : occupied;
            File.WriteAllText(file, "keep");
            var result = Preflight.CheckLaunch(instance, "");
            Assert.DoesNotContain(Py.ListOr(result["items"]).Cast<PyDict>(), row => Py.S(row["code"]) == "not_writable");
            Assert.Equal("keep", File.ReadAllText(file));
            Assert.Empty(Directory.EnumerateFiles(instance.path, ".tipcl_write_probe-*"));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            home.Delete(true);
        }
    }
}
