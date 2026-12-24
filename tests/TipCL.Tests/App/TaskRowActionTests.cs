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
public class TaskRowActionTests
{
    private static Button ActionButton(Window window, TasksPage page, TaskRow row, string label)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var title = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == row.Title);
        return title.GetVisualAncestors().OfType<Border>()
            .SelectMany(b => b.GetVisualDescendants().OfType<Button>())
            .First(b => Equals(b.Content, I18nCore.Tr(label)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishedRowCanBeClearedIndividually(bool success) => TestApp.Run(() =>
    {
        string id = Guid.NewGuid().ToString("N");
        var row = TaskStore.Add(id, id);
        var other = TaskStore.Add(id + "-neighbor", id + "-neighbor");
        var page = new TasksPage();
        var window = new Window { Content = page };
        try
        {
            window.Show();
            TaskStore.Finish(row, success);
            var clear = ActionButton(window, page, row, "清除");
            Assert.True(clear.IsEnabled);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(TaskStore.Get(id));
            Assert.Same(other, TaskStore.Get(other.Id));
        }
        finally
        {
            window.Close();
            TaskStore.Remove(id);
            TaskStore.Finish(other, true);
            TaskStore.Remove(other.Id);
        }
    });

    [Fact]
    public Task PendingNativeTaskCancelStaysDisabledAfterProgress() => TestApp.RunAsync(async () =>
    {
        string title = Guid.NewGuid().ToString("N");
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = InProcessApi.Instance;
        var row = await api.StartTaskAsync(title, (_, _) => finish.Task);
        var page = new TasksPage();
        var window = new Window { Content = page };
        try
        {
            window.Show();
            var cancel = ActionButton(window, page, row, "取消");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TaskStore.Handle(new TaskEvent { Event = "progress", TaskId = row.Id, Current = 1, Total = 2 });
            Assert.False(ActionButton(window, page, row, "取消").IsEnabled);
        }
        finally
        {
            finish.TrySetResult();
            await api.CallAsync<object>("wait_task", new { task_id = row.Id, timeout = 10 });
            window.Close();
            TaskStore.Remove(row.Id);
        }
    });
}
