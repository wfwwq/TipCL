using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginManagementUiTests
{
    [Fact]
    public Task PlanPermissionAndRuntimePromptsAreSeparateAndDismissible() => TestApp.RunAsync(async () =>
    {
        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            owner.Show();
            Dlg.Owner = owner;
            var plugin = new PluginInfo { Id = "test.local", Version = "1.2.3", Runtime = "node", Name = "Local" };
            async Task Dismiss(Task<bool> pending, params string[] expected)
            {
                var dialog = Assert.Single(owner.OwnedWindows);
                var descendants = dialog.GetLogicalDescendants().ToList();
                var lines = descendants.OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                foreach (var item in expected)
                    Assert.Contains(lines, line => line.Contains(item, StringComparison.Ordinal));
                var cancel = Assert.Single(descendants.OfType<Button>(), b => b.IsCancel);
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(4)));
                Assert.Empty(owner.OwnedWindows);
            }

            await Dismiss(PluginsPage.ConfirmInstallAsync("test.dependency 1.0\ntest.local 1.2.3"),
                "test.dependency", plugin.Id, I18nCore.Tr("请核对以下清单。安装或更新的扩展及依赖将保持禁用，须逐个确认权限后才能启用。"));
            var permissions = PluginsPage.EffectivePermissionsOf(new[] { PluginPermissions.Ui }, "node", true);
            await Dismiss(PluginsPage.ConfirmEnableAsync(plugin, permissions),
                plugin.Id, plugin.Version, PluginPermissions.Ui, PluginPermissions.System);
            await Dismiss(PluginsPage.ConfirmNodeAsync(plugin, owner), plugin.Id, "nodejs.org", "SHA-256");
            Assert.Empty(plugin.Granted);
            Assert.False(plugin.Enabled);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previous;
        }
    });

    [Fact]
    public Task LocalPlanRequiresReviewAndLeavesTheExtensionDisabled() => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-ui-local-plan-").FullName;
        var owner = new Window();
        var rows = new List<TaskRow>();
        void Added(TaskRow row)
        {
            if (row.Title == "test.local" || row.Title == I18nCore.Tr("安装扩展及依赖")) rows.Add(row);
        }
        try
        {
            owner.Show();
            TaskStore.Added += Added;
            var dirs = new PluginDirs(home);
            using var host = new PluginHost(dirs);
            string package = Directory.CreateDirectory(Path.Combine(home, "package")).FullName;
            File.WriteAllText(Path.Combine(package, PluginManifest.FileName),
                """{"id":"test.local","version":"1.2.3","name":"Local","runtime":"node","main":"main.js","permissions":["ui"]}""");
            File.WriteAllText(Path.Combine(package, "main.js"), "");

            async Task<bool> Review(bool accept)
            {
                var manager = host.Management();
                manager.Entries = () => throw new InvalidOperationException("No network expected.");
                var task = PluginsPage.ReviewInstallAsync(manager, "test.local",
                    () => manager.PrepareLocal(package), owner);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!owner.OwnedWindows.Any() && !task.IsCompleted) await Task.Delay(10, timeout.Token);
                if (task.IsCompleted) return await task;
                var dialog = Assert.Single(owner.OwnedWindows);
                var content = dialog.GetLogicalDescendants().ToArray();
                Assert.Contains(content.OfType<TextBlock>(), t => t.Text?.Contains("test.local") == true
                    && t.Text.Contains("1.2.3") && t.Text.Contains("SHA-256") && t.Text.Contains("system"));
                Assert.Null(host.StateStore.Get("test.local"));
                var action = Assert.Single(content.OfType<Button>(), b => accept ? b.IsDefault : b.IsCancel);
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return await task.WaitAsync(timeout.Token);
            }

            Assert.False(await Review(false));
            Assert.Null(host.StateStore.Get("test.local"));
            Assert.False(Directory.Exists(dirs.PluginDir("test.local")));
            Assert.True(await Review(true));
            var installed = host.StateStore.Get("test.local");
            Assert.NotNull(installed);
            Assert.False(installed.Enabled);
            Assert.True(installed.RequiresConsent);
            Assert.Empty(installed.GrantedPermissions);
            Assert.False(host.IsRunning("test.local"));
            Assert.Empty(Directory.EnumerateDirectories(dirs.StagingRoot, "plan-*"));
        }
        finally
        {
            TaskStore.Added -= Added;
            for (int i = 0; i < 100 && rows.Any(r => !r.Finished); i++) await Task.Delay(10);
            foreach (var row in rows) TaskStore.Remove(row.Id);
            owner.Close();
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public async Task QueueFailureOrCancellationBeforeStartDoesNotLeaveTheUiWaiting()
    {
        string home = Directory.CreateTempSubdirectory("tipcl-extension-queue-").FullName;
        try
        {
            using var host = new PluginHost(new PluginDirs(home));
            var manager = host.Management();
            int calls = 0;
            var queue = new JobQueue();
            Task<int> Run() => PluginsPage.RunPluginJobAsync("test", manager, () => ++calls, queue)
                .WaitAsync(TimeSpan.FromSeconds(5));

            queue.Mode = "throw";
            await Assert.ThrowsAsync<InvalidOperationException>(Run);
            queue.Mode = "cancel";
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
            queue.Mode = "skip";
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
            queue.Mode = "pending";
            var skipped = Run();
            queue.RaiseEvent(new ApiEvent { TaskId = "other", Event = "finished", Message = "error" });
            Assert.False(skipped.IsCompleted);
            queue.RaiseEvent(new ApiEvent { TaskId = "test", Event = "finished", Message = "rejected" });
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => skipped);
            Assert.Equal("rejected", failure.Message);
            Assert.Equal(0, calls);
            queue.Mode = "run";
            Assert.Equal(1, await Run());
            await Assert.ThrowsAsync<InvalidDataException>(() => PluginsPage.RunPluginJobAsync<int>(
                "test", manager, () => throw new InvalidDataException(), queue).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(queue.Subscribed);
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    private sealed class JobQueue : IApi
    {
        public string Mode = "";
        public bool Subscribed => BridgeEvent != null;
        public event Action<ApiEvent>? BridgeEvent;
        public void RaiseEvent(ApiEvent ev) => BridgeEvent?.Invoke(ev);
        public bool CancelTask(string taskId) => false;
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<T?> TryCallAsync<T>(string method, T? fallback = default, object? args = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public async Task<TaskRow> StartTaskAsync(string title, Func<TaskProgress, CancellationToken, Task> work,
            CancellationToken ct = default)
        {
            if (Mode == "throw") throw new InvalidOperationException("queue unavailable");
            var row = new TaskRow { Id = "test" };
            if (Mode == "pending") return row;
            if (Mode == "skip") row.CancelRequested = true;
            else
            {
                try { await work(new TaskProgress(row.Id, this), new CancellationToken(Mode == "cancel")); }
                catch (OperationCanceledException) { row.CancelRequested = true; }
                catch (InvalidDataException) { row.Status = "failed"; }
            }
            row.Finished = true;
            return row;
        }
    }
}
