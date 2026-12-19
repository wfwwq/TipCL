using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class ServerBookmarkScopeTests
{
    private const string Alpha = "Fixture-Alpha", Beta = "Fixture-Beta";
    private const string A = "Alpha bookmark", B = "Beta bookmark";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PendingBookmarkActionsDoNotChangeAnotherSelectedInstance(bool edit) =>
        InBookmarks(_ => new ServersView(), async (window, view, combo, alpha, beta) =>
        {
            combo.SelectedItem = Alpha;
            await Wait(() => Has(view, A), "Alpha bookmark not rendered");
            string operation = edit ? "编辑" : "删除";
            byte[][] beforeA = Snapshot(alpha), beforeB = Snapshot(beta);
            Click(ButtonOf(view, operation));
            await Wait(() => window.OwnedWindows.Any(), "bookmark confirmation not shown");
            var modal = Assert.Single(window.OwnedWindows);
            string updated = "Updated bookmark";
            if (edit)
                modal.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Text == A).Text = updated;

            // A selection event can arrive while a bookmark confirmation is outstanding.
            // Use the production ComboBox and modal controls, with only these two synthetic lists.
            combo.SelectedItem = Beta;
            await Wait(() => Has(view, B), "Beta bookmark not rendered");
            Click(ButtonOf(modal, edit ? "保存" : "删除"));
            await Settle();
            SameFiles(beforeA, alpha);
            SameFiles(beforeB, beta);
            Assert.True(Has(view, B));

            Click(ButtonOf(view, operation));
            await Wait(() => window.OwnedWindows.Any(), "current Beta confirmation not shown");
            modal = Assert.Single(window.OwnedWindows);
            if (edit)
                modal.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Text == B).Text = updated;
            Click(ButtonOf(modal, edit ? "保存" : "删除"));
            await Wait(() => edit ? Has(view, updated) : !Has(view, B), "current Beta operation did not complete");
            SameFiles(beforeA, alpha);
            Assert.False(beforeB[0].SequenceEqual(Snapshot(beta)[0]), "current selected bookmark data should change");
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OpenBookmarkActionsDoNotWriteAnotherRowAfterReloadingGameOrder(bool edit) =>
        InBookmarks(_ => new ServersView(), async (window, view, combo, alpha, beta) =>
        {
            const string sibling = "Sibling bookmark";
            const string description = "Only a synthetic bookmark";
            combo.SelectedItem = Alpha;
            await Wait(() => Has(view, A), "Alpha bookmark not rendered");
            Servers.AddServer(alpha, sibling, "sibling.invalid", 25566, description);
            // Re-select to load the complete normal list before opening Alpha's action.
            combo.SelectedItem = Beta;
            await Wait(() => Has(view, B), "Beta bookmark not rendered");
            combo.SelectedItem = Alpha;
            await Wait(() => Has(view, A) && Has(view, sibling), "both bookmarks not rendered");
            Click(ButtonsOf(view, edit ? "编辑" : "删除").First());
            await Wait(() => window.OwnedWindows.Any(), "bookmark confirmation not shown");
            var confirmation = Assert.Single(window.OwnedWindows);
            if (edit)
                confirmation.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Text == A).Text = "Updated alpha";

            // Two ordinary co-owned operations move Alpha to the next position
            // without changing the selected instance or the open confirmation.
            Servers.DeleteServer(alpha, 0L);
            Servers.AddServer(alpha, A, "alpha.invalid", 25565L, description);
            Assert.Equal(sibling, Servers.GetServer(alpha, 0)["name"]);
            Assert.Equal(A, Servers.GetServer(alpha, 1)["name"]);
            byte[][] beforeA = Snapshot(alpha), beforeB = Snapshot(beta);
            Click(ButtonOf(confirmation, edit ? "保存" : "删除"));
            await Settle();
            SameFiles(beforeA, alpha);
            SameFiles(beforeB, beta);
            Assert.Equal(Alpha, combo.SelectedItem);
            await Wait(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "服务器书签已变更，请刷新列表后重试。"), "bookmark changed warning not shown");
        });

    [Fact]
    public Task GuardedBookmarkRequestsRejectIncompleteRowsAndNeverCreateMissingInstances() =>
        InBookmarks(_ => new ServersView(), async (_, _, _, alpha, beta) =>
        {
            byte[][] beforeA = Snapshot(alpha), beforeB = Snapshot(beta);
            var api = InProcessApi.Instance;
            await Assert.ThrowsAsync<ServerError>(() =>
                api.CallAsync<object>("delete_server", new { instance = Alpha, index = 0L, expected = new { name = A } }));
            const string missingName = "Fixture-Missing";
            var missing = new Instance(missingName);
            Assert.False(Directory.Exists(missing.path));
            await Assert.ThrowsAsync<InstanceError>(() =>
                api.CallAsync<object>("update_server", new
                {
                    instance = missingName, index = 0L, name = "Updated",
                    expected = new { name = A, ip = "alpha.invalid", port = 25565L, description = "Only a synthetic bookmark" },
                }));
            Assert.False(Directory.Exists(missing.path));
            SameFiles(beforeA, alpha);
            SameFiles(beforeB, beta);
        });

    [Fact]
    public async Task LateOldServerListCannotReplaceTheSelectedInstancesRows()
    {
        bool armed = false;
        var requests = new Dictionary<string, (TaskCompletionSource<List<object>?> Waiter, List<object> Rows)>();
        await InBookmarks(instances => new ServersView(name =>
        {
            var rows = instances.TryGetValue(name, out var instance) ? Servers.ListServers(instance) : new List<object>();
            if (!armed || !instances.ContainsKey(name))
                return Task.FromResult<List<object>?>(rows);
            var waiter = new TaskCompletionSource<List<object>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            requests[name] = (waiter, rows);
            return waiter.Task;
        }), async (_, view, combo, alpha, beta) =>
        {
            combo.SelectedItem = Beta;
            await Wait(() => Has(view, B), "Beta bookmark not rendered");
            armed = true;
            combo.SelectedItem = Alpha;
            await Wait(() => requests.ContainsKey(Alpha), "older Alpha request not started");
            Assert.False(Has(view, B), "previous selection should not leave stale actionable rows");
            combo.SelectedItem = Beta;
            await Wait(() => requests.ContainsKey(Beta), "newer Beta request not started");
            var next = requests[Beta];
            next.Waiter.SetResult(next.Rows);
            await Wait(() => Has(view, B), "newly selected Beta bookmark not rendered");
            var old = requests[Alpha];
            old.Waiter.SetResult(old.Rows);
            await Settle();
            Assert.False(Has(view, A));
            Assert.True(Has(view, B));
            Assert.Equal(Beta, combo.SelectedItem);
            Assert.Single(Servers.ListServers(alpha));
            Assert.Single(Servers.ListServers(beta));
        });
    }

    private static Task InBookmarks(Func<Dictionary<string, Instance>, ServersView> create,
        Func<Window, ServersView, ComboBox, Instance, Instance, Task> test) => TestApp.RunAsync(async () =>
    {
        string priorRoot = Utils.ROOT;
        string language = I18nCore.CurrentLang;
        var priorConfig = Config.CONFIG.data.Copy();
        var owner = Dlg.Owner;
        var toastOwner = ToastHost.Owner;
        var home = Directory.CreateTempSubdirectory("tipcl-bookmark-scope-");
        Window? win = null;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
            I18nCore.CurrentLang = "zh_CN";
            var alpha = new Instance(Alpha);
            var beta = new Instance(Beta);
            alpha.Create();
            beta.Create();
            Servers.AddServer(alpha, A, "alpha.invalid", 25565, "Only a synthetic bookmark");
            Servers.AddServer(beta, B, "beta.invalid", 25565, "Only a synthetic bookmark");
            var view = create(new Dictionary<string, Instance> { [Alpha] = alpha, [Beta] = beta });
            win = new Window { Width = 980, Height = 720, Content = view };
            Dlg.Owner = win;
            ToastHost.Owner = win;
            win.Show();
            view.ShellAttach(null);
            var combo = Assert.Single(view.GetLogicalDescendants().OfType<ComboBox>());
            await Wait(() => combo.Items.Contains(Alpha) && combo.Items.Contains(Beta), "instance selector not ready");
            await test(win, view, combo, alpha, beta);
        }
        finally
        {
            if (win != null)
            {
                foreach (var dialog in win.OwnedWindows.ToArray()) dialog.Close();
                win.Close();
            }
            Dlg.Owner = owner;
            ToastHost.Owner = toastOwner;
            Utils.SetRoot(priorRoot);
            Config.Reset();
            Config.CONFIG.data = priorConfig;
            I18nCore.CurrentLang = language;
            home.Delete(true);
        }
    });

    private static byte[][] Snapshot(Instance i) =>
        [File.ReadAllBytes(Path.Combine(i.path, Servers.SERVER_FILE)), File.ReadAllBytes(Path.Combine(i.path, Servers.GAME_FILE))];

    private static void SameFiles(byte[][] expected, Instance instance)
    {
        var actual = Snapshot(instance);
        Assert.Equal(expected[0], actual[0]);
        Assert.Equal(expected[1], actual[1]);
    }

    private static bool Has(Control tree, string text) =>
        tree.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == text);

    private static IEnumerable<Button> ButtonsOf(Control tree, string text) =>
        tree.GetLogicalDescendants().OfType<Button>().Where(b =>
            AutomationProperties.GetName(b) == text || Equals(b.Content, text) || b.Content is TextBlock t && t.Text == text);

    private static Button ButtonOf(Control tree, string text) => Assert.Single(ButtonsOf(tree, text));

    private static void Click(Button button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Wait(Func<bool> ready, string reason)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < 7000)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(12);
        }
        Assert.True(ready(), reason);
    }

    private static async Task Settle()
    {
        // The confirmation continuation and real API work run after modal dismissal.
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(12);
        }
    }
}
