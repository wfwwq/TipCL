using System.Reflection;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class PlaytimeHistoryTests
{
    [Theory]
    [InlineData("exit")]
    [InlineData("clear-version")]
    [InlineData("clear-instance")]
    [InlineData("list")]
    public async Task AnInterruptedHistoryIsNotReplacedWithAnEmptyOne(string action)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-playtime-history-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var api = new InProcessApi();
            Playtime.RecordSession("Older", "1.0", 7200);
            string path = Path.Combine(home, Playtime.PLAYTIME_FILE);
            byte[] complete = File.ReadAllBytes(path);
            byte[] interrupted = complete.Take(complete.Length - 2).ToArray();
            File.WriteAllBytes(path, interrupted);
            async Task Attempt()
            {
                if (action == "exit")
                {
                    var tracker = new PlaytimeTracker("Newer", "1.1");
                    tracker.Start();
                    typeof(PlaytimeTracker).GetField("_started", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(tracker, Py.Time() - 120);
                    tracker.Stop();
                }
                else if (action == "list") await api.CallAsync<PyDict>("get_all_playtime");
                else await api.CallAsync<object>("clear_playtime", new { instance = "Newer", version = action == "clear-version" ? "1.1" : "" });
            }
            var error = await Record.ExceptionAsync(Attempt);
            Assert.Equal(interrupted, File.ReadAllBytes(path));
            Assert.NotNull(error);
            File.WriteAllBytes(path, complete); // e.g. user restores a known-good copy
            await Attempt();
            var rows = await api.CallAsync<PyDict>("get_all_playtime");
            Assert.Equal(7200L, Py.D(rows!.Get("Older")).Get("total"));
            Assert.Equal(action == "exit", rows.ContainsKey("Newer"));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }

    [Fact]
    public async Task FirstRunCanStartHistoryAndExplicitResetStillWorks()
    {
        string home = Directory.CreateTempSubdirectory("tipcl-playtime-first-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset(); var api = new InProcessApi();
            Assert.Equal(0L, await api.CallAsync<long>("get_total_playtime"));
            Playtime.RecordSession("One", "1.0", 60);
            Assert.Equal(60L, await api.CallAsync<long>("get_total_playtime"));
            await api.CallAsync<object>("clear_playtime", new { instance = "", version = "" });
            Assert.Equal(0L, await api.CallAsync<long>("get_total_playtime"));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }
}
