using System.Reflection;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class CrashReportSelectionTests
{
    [Theory]
    [InlineData("get_crash")]
    [InlineData("open_crash_file")]
    [InlineData("export_crash_report")]
    [InlineData("latest")]
    [InlineData("exact")]
    public async Task ExpiredReportNeverSubstitutesAnotherGamesReport(string route)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-crash-selection-").FullName;
        var api = new InProcessApi();
        var field = typeof(InProcessApi).GetField("Crashes", BindingFlags.NonPublic | BindingFlags.Static)!;
        var cache = (System.Collections.IDictionary)field.GetValue(null)!;
        var previous = cache.Keys.Cast<string>().Select(k => (Key: k, Value: cache[k])).ToArray();
        var open = Crash.ShellOpenHook;
        string? opened = null;
        try
        {
            cache.Clear(); Crash.ShellOpenHook = path => opened = path;
            string log = Path.Combine(home, "fixture.log"); File.WriteAllText(log, "synthetic log");
            for (int i = 0; i < 42; i++)
                InProcessApi.RememberCrash("fixture-" + i, PyDict.Of("headline", "Report " + i, "direct_file", log, "detail", "Synthetic detail " + i));
            const string evicted = "fixture-0";
            if (route is "latest" or "exact")
            {
                var rep = await api.CallAsync<PyDict>("get_crash", route == "latest" ? null : new { task_id = "fixture-30" });
                Assert.Equal(route == "latest" ? "Report 41" : "Report 30", rep!.Get("headline"));
            }
            else if (route == "get_crash")
                Assert.Empty((await api.CallAsync<PyDict>(route, new { task_id = evicted }))!);
            else
            {
                string dest = Path.Combine(home, "report.zip"); byte[] original = {1, 2, 3}; File.WriteAllBytes(dest, original);
                var error = await Record.ExceptionAsync(() => api.CallAsync<string>(route, new { task_id = evicted, dest }));
                Assert.Equal(original, File.ReadAllBytes(dest));
                Assert.Null(opened);
                Assert.IsType<LaunchError>(error);
            }
        }
        finally { Crash.ShellOpenHook = open; cache.Clear(); foreach (var item in previous) cache.Add(item.Key, item.Value); Directory.Delete(home, true); }
    }
}
