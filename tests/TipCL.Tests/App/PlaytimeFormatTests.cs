using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;
#if !WPF_CLIENT_TESTS
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
#endif

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class PlaytimeFormatTests : IDisposable
{
    private const string Id = "full-duration", Key = "service.playtime";
    private const string Raw = "3661 秒", Detailed = "1 小时 1 分钟 1 秒";
    private readonly string _previous = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-duration-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public PlaytimeFormatTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
    }

    public void Dispose()
    {
        Utils.SetRoot(_previous);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    [Theory]
    [InlineData("\"words\"", "\"invalid\"")]
    [InlineData("\"words\"", "\"clock\"")]
    [InlineData("\"schema\": 1", "\"schema\": 2")]
    [InlineData("\"showSecondsWithHours\": true", "\"showSecondsWithHours\": \"true\"")]
    [InlineData("\"mode\": \"words\"", "\"mode\": \"words\", \"formatString\": \"{1}\"")]
    [InlineData("\"permissions\": [", "\"permissions\": [\"launcher\", ")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    public void RejectsMixedOrExecutableDurationPackages(string before, string after)
    {
        var text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(before, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(before, after)));
    }

    private static async Task<string> ApiFormat()
    {
#if WPF_CLIENT_TESTS
        await Task.CompletedTask;
        return Assert.IsType<string>(new BackendApi(new EventBus()).format_playtime(3661L));
#else
        return (await InProcessApi.Instance.CallAsync<string>("format_playtime", new { seconds = 3661 }))!;
#endif
    }

    [Fact]
    public async Task FormatChangesAndRecoversAcrossOrdinaryInstallRevocationAndColdLoad()
    {
        Playtime.RecordSession("alpha", "v1", 3661L);
        string file = Path.Combine(_home, Playtime.PLAYTIME_FILE);
        byte[] original = File.ReadAllBytes(file);
        string normal = ReviewedPlan.Expected("playtime-format", "0231EFF696E6CE9E4BC493AE572826F68BF845B002746D71DC04A2C1E4F0DAC1") == "publisher" ? "1 小时 1 分钟" : Raw;
        var zip = ReviewedPlan.Package(_home, Id);
        var host = new CompositionHost(Profile);

        async Task Check(string expected)
        {
            Assert.Equal(expected, await ApiFormat());
            Assert.Equal(expected, Playtime.FormatSummary(Playtime.GetPlaytime("alpha")["total"]));
            Assert.Equal(3661L, Playtime.GetTotalPlaytime());
            Assert.Equal(original, File.ReadAllBytes(file));
        }

        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            await Check(normal);
            host.Select(Key, "tipcl.playtime.clock");
            await Check("01:01:01");
            host.Select(Key, null);
            ReviewedPlan.Install(manager, host, Id, Key, zip);
            await Check(Detailed);
            Assert.Equal("1 分钟 1 秒", Playtime.FormatDuration(61L));
            Assert.Equal("0 秒", Playtime.FormatDuration(-3L));
            manager.SetEnabled(Id, false);
            Assert.Contains(Key, host.Pending);
            await Check(Raw);
            manager.SetEnabled(Id, true);
            await Check(Detailed);
        });

        var cold = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(cold, _home, async manager =>
        {
            Assert.Contains(Key, cold.Pending);
            await Check(Raw);
#if WPF_CLIENT_TESTS
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(manager, Array.Empty<object>());
#else
            Assert.Contains(Id, manager.LoadEnabled());
#endif
            await Check(Detailed);
            manager.SetEnabled(Id, false);
            cold.Select(Key, null);
            await Check(normal);
        });
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task MountedAvaloniaPlaytimePageShowsTheChosenUnitsAndRevertsOnRevoke() => TestApp.RunAsync(async () =>
    {
        Playtime.RecordSession("alpha", "v1", 3661L);
        var host = new CompositionHost(Profile);
        var zip = ReviewedPlan.Package(_home, Id);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Key, zip);
            var view = new PlaytimeView();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            T Find<T>(string name) => Assert.IsType<T>(typeof(PlaytimeView).GetField(name, flags)!.GetValue(view));
            Task Reload() => Assert.IsAssignableFrom<Task>(typeof(PlaytimeView).GetMethod("ReloadAsync", flags)!.Invoke(view, null));
            var window = new Window { Content = view };
            try
            {
                window.Show();
                Find<ComboBox>("_inst").Items.Add("alpha");
                Find<ComboBox>("_inst").SelectedIndex = 0;
                await Reload();
                Assert.Equal(Detailed, Find<TextBlock>("_total").Text);
                manager.SetEnabled(Id, false);
                await Reload();
                Assert.Equal(Raw, Find<TextBlock>("_total").Text);
            }
            finally { window.Close(); }
        });
    });
#endif
}
