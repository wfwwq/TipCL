using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Download;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class DownloadResponseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FiltersKeepTheLatestChoiceAndOnlyRealizeTheViewport(bool withEditor) => TestApp.Run(() =>
    {
        using var pack = withEditor
            ? ExtensionScope.Use(typeof(global::TipCL.Extensions.LayoutPack).Assembly)
            : ExtensionScope.Use();
        using var registry = CompositionHost.UseForTests(new CompositionHost());
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-versions-").FullName;
        Window? window = null;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            // Mount the controls directly, without shell activation or a live fetch.
            var page = new DownloadPage();
            T Field<T>(string name) => (T)typeof(DownloadPage).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var rows = Field<List<DownloadPage.VersionRow>>("_all");
            rows.Add(new() { Type = "release", Version = "stable" });
            for (int i = 0; i < 900; ++i)
                rows.Add(new() { Type = "snapshot", Version = $"snap-{i:0000}" });
            rows.Add(new() { Type = "old_alpha", Version = "alpha" });
            rows.Add(new() { Type = "old_beta", Version = "beta" });
            for (int i = 0; i < 20; ++i)
                rows.Add(new() { Type = "old_beta", Version = $"beta-{i}" });
            var list = Field<ListBox>("_list");
            var filters = Field<Button[]>("_filters");
            var search = Field<TextBox>("_search");
            window = new Window { Width = 980, Height = 640, Content = page };
            window.Show();
            void Render()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
            }
            void Click(int index) => filters[index].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(1);
            Render();
            Assert.Equal(900, list.Items.Count);
            Assert.Same(rows[1], list.Items[0]);
            Assert.InRange(list.Bounds.Height, 96, window.ClientSize.Height);
            // Count actual Avalonia containers, not just visible
            // text: an unbounded parent can realize all 900 even when clipped.
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 50);
            list.ScrollIntoView(899);
            Render();
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == "snap-0899");
            window.Width = 760;
            window.Height = 500;
            Click(2);
            Click(1);
            Click(2);
            Render();
            Assert.Equal(22, list.Items.Count);
            Assert.Same(rows[901], list.Items[0]);
            Assert.Same(rows[902], list.Items[1]);
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == "alpha");
            // The shared headless session can have null theme objects. Verify
            // the selected label itself rather than comparing theme identity.
            Assert.Equal(FontWeight.Normal, Assert.IsType<TextBlock>(filters[1].Content).FontWeight);
            Assert.Equal(FontWeight.SemiBold, Assert.IsType<TextBlock>(filters[2].Content).FontWeight);
            Click(1);
            Render();
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == "snap-0000");
            search.Text = "SNAP-0899";
            Click(1);
            Render();
            Assert.Single(list.Items);
            Assert.Same(rows[900], list.Items[0]);
            search.Text = "";
            Click(0);
            Render();
            Assert.Single(list.Items);
            Assert.Same(rows[0], list.Items[0]);
            Assert.Equal(FontWeight.SemiBold, Assert.IsType<TextBlock>(filters[0].Content).FontWeight);
            Assert.Equal(FontWeight.Normal, Assert.IsType<TextBlock>(filters[2].Content).FontWeight);
        }
        finally
        {
            window?.Close();
            TipCL.Presentation.DesktopPages.Shutdown();
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, true);
        }
    });
}
