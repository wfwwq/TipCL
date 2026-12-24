using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class TaskLogLifetimeTests
{
    [Fact]
    public void FinishedActionAnnouncesClearNotCancel() => TestApp.Run(() =>
    {
        string id = Guid.NewGuid().ToString("N");
        var row = TaskStore.Add(id, id);
        var page = new TasksPage();
        var window = new Window { Content = page };
        try
        {
            window.Show();
            TaskStore.Finish(row, true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var title = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == id);
            var button = title.GetVisualAncestors().OfType<Border>()
                .SelectMany(b => b.GetVisualDescendants().OfType<Button>())
                .First(b => Equals(b.Content, I18nCore.Tr("清除")));
            Assert.Equal(I18nCore.Tr("清除"), AutomationProperties.GetName(button));
        }
        finally { window.Close(); TaskStore.Remove(id); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrelatedQueueChangesDoNotCloseTheLogBeingRead(bool removeNeighbor) => TestApp.Run(() =>
    {
        string id = Guid.NewGuid().ToString("N");
        string other = id + "-other";
        var row = TaskStore.Add(id, id);
        row.Append("reading this log");
        if (removeNeighbor) TaskStore.Add(other, other);
        var page = new TasksPage();
        var window = new Window { Width = 900, Height = 650, Content = page };
        try
        {
            window.Show();
            void Render() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            TextBox? VisibleLog() => page.GetVisualDescendants().OfType<TextBox>()
                .SingleOrDefault(t => t.IsEffectivelyVisible && t.Text == row.LogText);
            Render();
            var title = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == id);
            var log = title.GetVisualAncestors().OfType<Border>()
                .SelectMany(b => b.GetVisualDescendants().OfType<Button>())
                .First(b => AutomationProperties.GetName(b) == I18nCore.Tr("日志"));
            log.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Render();
            Assert.NotNull(VisibleLog());
            if (removeNeighbor)
            {
                TaskStore.Finish(TaskStore.Get(other)!, true);
                TaskStore.Remove(other);
            }
            else
                TaskStore.Add(other, other);
            Render();
            Assert.NotNull(VisibleLog());

            // Reusing the ID for a new task must not expose the old task's open log.
            TaskStore.Finish(row, true);
            TaskStore.Remove(id);
            TaskStore.Add(id, id).Append("new run");
            Render();
            Assert.Null(VisibleLog());
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible && t.Text?.Contains("new run") == true);
        }
        finally
        {
            window.Close();
            foreach (string key in new[] { id, other })
                if (TaskStore.Get(key) is { } task)
                {
                    TaskStore.Finish(task, true);
                    TaskStore.Remove(key);
                }
        }
    });
}
