using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class CrashReportSelectionTests
{
    [Theory]
    [InlineData("get_crash")]
    [InlineData("open_crash_file")]
    [InlineData("export_crash_report")]
    [InlineData("latest")]
    [InlineData("exact")]
    public void ExpiredReportNeverSubstitutesAnotherGamesReport(string route)
    {
        using var home = new TestHome();
        var backend = new BackendApi(new EventBus());
        var api = new RpcDispatcher(backend);
        var open = Crash.ShellOpenHook;
        string? opened = null;
        try
        {
            Crash.ShellOpenHook = path => opened = path;
            string log = Path.Combine(home.Dir, "fixture.log"); File.WriteAllText(log, "synthetic log");
            for (int i = 0; i < 42; i++)
                backend.Emit("crash", PyDict.Of("task_id", "fixture-" + i, "headline", "Report " + i, "direct_file", log, "detail", "Synthetic detail " + i));
            const string evicted = "fixture-0";
            if (route is "latest" or "exact")
            {
                var report = Assert.IsType<PyDict>(api.Call("get_crash", route == "latest" ? new PyDict() : PyDict.Of("task_id", "fixture-30")));
                Assert.Equal(route == "latest" ? "Report 41" : "Report 30", report.Get("headline"));
            }
            else if (route == "get_crash")
                Assert.Equal(0, Assert.IsType<PyDict>(api.Call(route, PyDict.Of("task_id", evicted))).Count);
            else
            {
                string dest = Path.Combine(home.Dir, "report.zip"); byte[] original = {1, 2, 3}; File.WriteAllBytes(dest, original);
                var args = route == "open_crash_file" ? PyDict.Of("task_id", evicted) : PyDict.Of("task_id", evicted, "dest", dest);
                var error = Record.Exception(() => api.Call(route, args));
                Assert.Equal(original, File.ReadAllBytes(dest));
                Assert.Null(opened);
                Assert.IsType<LaunchError>(error);
            }
        }
        finally { Crash.ShellOpenHook = open; }
    }
}
