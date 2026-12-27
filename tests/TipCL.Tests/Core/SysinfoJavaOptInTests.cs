using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class SysinfoJavaOptInTests
{
    [Fact]
    public void ReusingRecentDiagnosticsRespectsJavaInventoryScope()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-report-");
        string previous = Utils.ROOT, marker = Path.Combine(home.FullName, "example-system-jdk", "bin", "java");
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            // Keep discovery offline and independent of the runner's installed JDKs.
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            typeof(Java).GetField("_SYS_JAVA_DATA", flags)!.SetValue(null, new List<object> {
                PyDict.Of("name", "Fixture JDK", "exe", marker, "major", 21L) });
            typeof(Java).GetField("_SYS_JAVA_T", flags)!.SetValue(null, Py.Time());
            bool HasMarker(bool system, bool force = false) => Py.ListOr(Sysinfo.Collect(force, system)["java"])
                .Select(Py.D).Any(row => Py.S(row["path"]) == marker);
            Assert.False(HasMarker(false, force: true));
            Assert.True(HasMarker(true));
            Assert.False(HasMarker(false));
        }
        finally
        {
            Java.ResetCaches();
            // Do not retain this test's temporary profile in the diagnostics cache.
            typeof(Sysinfo).GetField("_cacheData", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, null);
            Utils.SetRoot(previous);
            Config.Reset();
            home.Delete(true);
        }
    }
}
