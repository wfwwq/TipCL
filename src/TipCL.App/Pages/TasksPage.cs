using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;

namespace TipCL.App.Pages;

// 下载任务页(移植自 Windows 版 Pages/TasksPage.cs,Avalonia 重写):
// 概览(进行中 N · 共 M + 清除已完成)+ 任务列表;每张卡 = 标题 / 状态 / 进度条 / 速度
// + 取消(完成后变「清除」)+ 日志折叠框。数据源 = TaskStore(事件驱动增量刷新)。
// 与 Windows 的差异:崩溃分析钮(Windows 走 CrashUi)未移植,本版不呈现该钮(不做死按钮)。
public sealed class TasksPage : PageBase
{
    private sealed class Card
    {
        public bool Expanded;

        public DateTime LogPainted;

        public Border Root = null!;

        public TextBlock Title = null!;

        public TextBlock Status = null!;

        public TextBlock Speed = null!;

        public ProgressBar Bar = null!;

        public Button Cancel = null!;

        public Button Toggle = null!;

        public Border LogWrap = null!;

        public TextBox Log = null!;
    }

    private static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(100);

    private readonly StackPanel _list = UiClass.V(10);

    private Dictionary<TaskRow, Card> _cards = new();

    private readonly Button _clearFinished;
    private readonly TextBlock _summary = UiClass.Muted("");

    private bool _rebuildPending;
    private int _mountGeneration;

    public TasksPage() : base("tasks", I18nCore.Tr("下载任务"))
    {
        _clearFinished = UiClass.Btn(I18nCore.Tr("清除已完成"), BtnKind.Chip, (_, _) =>
        {
            TaskStore.ClearFinished();
            Rebuild();
        });
        var header = UiClass.Section(I18nCore.Tr("下载任务"), I18nCore.Tr("安装、下载、启动都在这里排队"),
            UiClass.H(8, _summary.VCenter(), _clearFinished));
        TipCL.Presentation.SimpleLayoutHost.Bind(header, "tasks.header");
        TipCL.Presentation.SimpleLayoutHost.Bind(_list, "aux.stack");
        Body = new BlockHost("tasks", new List<BlockSpec>
        {
            new() { Id = "header", Title = I18nCore.Tr("概览"), Content = header },
            new() { Id = "list", Title = I18nCore.Tr("任务列表"), Content = _list },
        }).Root;

        // 页面会被外壳缓存。静态事件只在页面挂到可视树时订阅，切走或关闭窗口都要解绑。
        // 返回时从队列快照重建，补上离开期间的变化。TaskStore.Emit 已在 UI 线程派发。
        AttachedToVisualTree += delegate
        {
            TaskStore.Added += OnTaskAdded;
            TaskStore.Updated += Sync;
            TaskStore.Cleared += QueueRebuild;
            Rebuild();
        };
        DetachedFromVisualTree += delegate
        {
            TaskStore.Added -= OnTaskAdded;
            TaskStore.Updated -= Sync;
            TaskStore.Cleared -= QueueRebuild;
            ++_mountGeneration;
            _rebuildPending = false;
        };
    }

    private void OnTaskAdded(TaskRow _) => QueueRebuild();

    // Combine bursts of additions and removals, but never paint a detached or remounted page.
    private void QueueRebuild()
    {
        if (_rebuildPending) return;
        _rebuildPending = true;
        int generation = _mountGeneration;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (generation != _mountGeneration) return;
            _rebuildPending = false;
            Rebuild();
        });
    }

    protected override void OnActivate() => Rebuild();

    private void Rebuild()
    {
        _list.Children.Clear();
        var previous = _cards;
        _cards = new();
        var rows = TaskStore.Rows.Reverse().ToList();
        _summary.Text = rows.Count == 0 ? "" : $"进行中 {TaskStore.RunningCount} · 共 {rows.Count}";
        if (rows.Count == 0)
        {
            var empty = UiClass.Empty("\ue896", I18nCore.Tr("还没有任务"), I18nCore.Tr("到「下载」页装个版本或模组试试"));
            TipCL.Presentation.SimpleLayoutHost.BindAction(empty, "aux.empty-tasks",
                () => (TopLevel.GetTopLevel(this) as Shell.MainWindow)?.Navigate("download"), _clearFinished);
            _list.Children.Add(empty);
            return;
        }
        foreach (var row in rows)
        {
            // Retain the open log for this task, not for a later task reusing its id.
            var card = previous.TryGetValue(row, out var existing) ? existing : Build(row);
            _cards[row] = card;
            _list.Children.Add(card.Root);
            Sync(row);
        }
        Motion.Stagger(_list, 24);
    }

    private Card Build(TaskRow row)
    {
        var title = UiClass.Txt(row.Title, 13.5, bold: true).Trim();
        var status = UiClass.Muted("");
        var speed = UiClass.Small("");
        var bar = UiClass.Prog();
        var cancel = UiClass.Btn(I18nCore.Tr("取消"), BtnKind.Ghost);
        var toggle = UiClass.Btn(I18nCore.Tr("日志"), BtnKind.Chip);

        var log = UiClass.LogBox();
        log.Height = 160;
        log.BorderThickness = new Thickness(0);
        log.Background = Avalonia.Media.Brushes.Transparent;
        var logWrap = UiClass.Pane(log, "B.Paper2", 9, 10);
        logWrap.IsVisible = false;

        var head = UiClass.G(null, "*,Auto");
        head.Add(UiClass.V(3, title, status).VCenter(), 0, 0);
        head.Add(UiClass.H(6, toggle, cancel).VCenter(), 0, 1);

        var barRow = UiClass.G(null, "*,Auto");
        barRow.Add(bar.VCenter(), 0, 0);
        barRow.Add(speed.Mk(10, 0, 0, 0).VCenter(), 0, 1);

        var root = UiClass.Card(UiClass.V(9, head, barRow, logWrap), 14);
        TipCL.Presentation.SimpleLayoutHost.Bind(root, "tasks.progress", barRow);
        TipCL.Presentation.SimpleLayoutHost.Bind(head, "aux.task", title, status, speed);
        Motion.HoverLift(root, 1.004);

        var card = new Card
        {
            Root = root,
            Title = title,
            Status = status,
            Speed = speed,
            Bar = bar,
            Cancel = cancel,
            Toggle = toggle,
            LogWrap = logWrap,
            Log = log,
        };

        cancel.Click += (_, _) =>
        {
            if (row.Finished)
            {
                TaskStore.Remove(row.Id);
                Rebuild();
            }
            else
            {
                cancel.IsEnabled = false;
                if (row.Cancel != null)
                {
                    // 插件任务：没有进程内的 CTS，取消要转成给插件的 tasks.cancel 通知。
                    row.Cancel();
                }
                else
                {
                    Api.CancelTask(row.Id);
                }
            }
        };

        toggle.Click += (_, _) =>
        {
            card.Expanded = !card.Expanded;
            if (card.Expanded)
            {
                card.Log.Text = row.LogText;
                card.Log.CaretIndex = card.Log.Text?.Length ?? 0;
                logWrap.IsVisible = true;
                Motion.FadeIn(logWrap, 200, 8);
            }
            else
            {
                logWrap.IsVisible = false;
            }
        };

        return card;
    }

    private void Sync(TaskRow row)
    {
        if (!_cards.TryGetValue(row, out var card))
        {
            QueueRebuild();
            return;
        }
        card.Title.Text = row.Title;
        card.Status.Text = row.Status;
        card.Speed.Text = row.Speed;
        card.Bar.IsIndeterminate = row.Indeterminate && !row.Finished;
        if (!card.Bar.IsIndeterminate)
            Motion.Progress(card.Bar, row.Progress);
        card.Cancel.IsEnabled = row.Finished || !row.CancelRequested;
        string action = row.Finished ? I18nCore.Tr("清除") : I18nCore.Tr("取消");
        card.Cancel.Content = action;
        AutomationProperties.SetName(card.Cancel, action);
        card.Bar.Dyn(ProgressBar.ForegroundProperty, row.Finished && !row.Success ? "B.Danger" : "B.Accent");
        if (card.Expanded && (row.Finished || DateTime.UtcNow - card.LogPainted >= LogInterval))
        {
            card.LogPainted = DateTime.UtcNow;
            card.Log.Text = row.LogText;
            card.Log.CaretIndex = card.Log.Text?.Length ?? 0;
        }
        _summary.Text = $"进行中 {TaskStore.RunningCount} · 共 {TaskStore.Rows.Count}";
    }
}
