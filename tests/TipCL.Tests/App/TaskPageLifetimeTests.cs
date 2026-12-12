using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages;
using Xunit;

namespace TipCL.Tests.App;

public class TaskPageLifetimeTests
{
    [Fact]
    public void OnlyMountedTaskPageReceivesUpdatesAndReturningPageReadsCurrentState() => TestApp.Run(() =>
    {
        string id = Guid.NewGuid().ToString("N");
        var page = new TasksPage();
        var window = new Window { Width = 900, Height = 660, Content = page };
        var row = TaskStore.Add(id, id + "-initial");
        TextBlock Title()
        {
            window.UpdateLayout();
            return page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == row.Title);
        }

        try
        {
            page.ShellAttach(null);
            window.Show();
            var first = Title();
            row.Title = id + "-visible";
            TaskStore.Update(row);
            Assert.Equal(row.Title, first.Text);

            // The shell caches the page. It must not keep building controls while hidden.
            page.ShellDetach();
            window.Content = null;
            row.Title = id + "-hidden";
            TaskStore.Update(row);
            Assert.Equal(id + "-visible", first.Text);

            window.Content = page;
            page.ShellAttach(null);
            var next = Title();
            row.Title = id + "-back";
            TaskStore.Update(row);
            Assert.Equal(row.Title, next.Text);

            // Closing a window need not involve a navigation first.
            window.Close();
            row.Title = id + "-closed";
            TaskStore.Update(row);
            Assert.Equal(id + "-back", next.Text);
        }
        finally
        {
            page.ShellDetach();
            window.Close();
            TaskStore.Finish(row, true);
            TaskStore.Remove(id);
        }
    });

    [Fact]
    public void PendingRebuildCannotReplaceFreshCardsAfterRemount() => TestApp.Run(() =>
    {
        var page = new TasksPage();
        var window = new Window { Width = 900, Height = 660, Content = page };
        string id = Guid.NewGuid().ToString("N");
        try
        {
            window.Show();
            TaskStore.Add(id, id);
            window.Content = null;
            window.Content = page;
            window.UpdateLayout();
            TextBlock Title() => page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == id);
            var mounted = Title();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Same(mounted, Title());
        }
        finally
        {
            window.Close();
            if (TaskStore.Get(id) is { } row) TaskStore.Finish(row, true);
            TaskStore.Remove(id);
        }
    });
}
