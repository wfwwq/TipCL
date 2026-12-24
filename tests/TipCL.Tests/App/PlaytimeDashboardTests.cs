using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Reflection;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class PlaytimeDashboardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("North")]
    [InlineData("Empty")]
    [InlineData("全部实例")]
    public Task ChangingScopeShowsRecordedVersionsAndThatScopesTotal(string? scope) => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-playtime-page-").FullName;
        string previous = Utils.ROOT;
        var page = new PlaytimeView();
        var window = new Window { Content = page, Width = 900, Height = 650 };
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var combo = (ComboBox)typeof(PlaytimeView).GetField("_inst", fields)!.GetValue(page)!;
        var list = (StackPanel)typeof(PlaytimeView).GetField("_list", fields)!.GetValue(page)!;
        var total = (TextBlock)typeof(PlaytimeView).GetField("_total", fields)!.GetValue(page)!;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            foreach (var name in new[] { "North", "Empty", "全部实例" })
                await InProcessApi.Instance.CallAsync<object>("create_instance", new { name });
            Playtime.RecordSession("North", "Alpha", 9000);
            Playtime.RecordSession("North", "Beta", 600);
            Playtime.RecordSession("全部实例", "Gamma", 1200);
            window.Show(); page.ShellAttach(null);
            for (int i = 0; i < 120 && !combo.Items.Contains("Empty"); i++) await Task.Delay(10);
            Assert.Contains("Empty", combo.Items.Cast<object>());
            if (scope != null)
                combo.SelectedIndex = Enumerable.Range(1, combo.Items.Count - 1).Single(i => Equals(combo.Items[i], scope));
            string[] wanted = scope switch
            {
                null => new[] { "North", "全部实例" },
                "North" => new[] { "Alpha", "Beta" },
                "Empty" => new[] { I18nCore.Tr("这个实例还没有记录") },
                _ => new[] { "Gamma" }
            };
            string[] visible = Array.Empty<string>();
            for (int i = 0; i < 100; i++)
            {
                window.UpdateLayout();
                visible = list.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
                if (wanted.All(visible.Contains)) break;
                await Task.Delay(10);
            }
            foreach (var label in wanted) Assert.Contains(label, visible);
            Assert.DoesNotContain("versions", visible);
            long seconds = scope switch { null => 10800, "North" => 9600, "Empty" => 0, _ => 1200 };
            Assert.Equal(Playtime.FormatDuration(seconds), total.Text);
            if (scope == "North") Assert.True(Array.IndexOf(visible, "Alpha") < Array.IndexOf(visible, "Beta"));
        }
        finally { window.Close(); Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    });
}
