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
public class PreflightNativeLibrariesTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(null, true)]
    public void PreflightOnlyRequiresClientNatives(bool? client, bool expectWarning)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-preflight-natives-");
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            var instance = new Instance("Demo");
            instance.Create();
            const string version = "custom";
            string os = Utils.OS_NAME;
            var lib = PyDict.Of("name", "fixture:bridge:1", "natives", PyDict.Of(os, "natives-" + os + "-" + Utils.ARCH));
            if (client.HasValue) lib["clientreq"] = client.Value;
            var manifest = PyDict.Of("id", version, "mainClass", "fixture.Entry", "libraries", Py.L(lib));
            var dir = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), version));
            File.WriteAllText(Path.Combine(dir.FullName, version + ".json"), PyJson.Dumps(manifest));
            var result = Preflight.CheckLaunch(instance, version);
            Assert.Equal(expectWarning, Py.ListOr(result["items"]).Cast<PyDict>().Any(row => Py.S(row["code"]) == "natives_missing"));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            home.Delete(true);
        }
    }
}
