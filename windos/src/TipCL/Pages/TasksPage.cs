using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

public sealed class TasksPage : PageBase
{
	private sealed class Card
	{
		public bool Expanded;

		public DateTime LogPainted;

		public required Border Root { get; init; }

		public required TextBlock Title { get; init; }

		public required TextBlock Status { get; init; }

		public required TextBlock Speed { get; init; }

		public required ProgressBar Bar { get; init; }

		public required Button Cancel { get; init; }

		public required Button Toggle { get; init; }

		public required Button Crash { get; init; }

		public required Border LogWrap { get; init; }

		public required TextBox Log { get; init; }
	}

	private readonly SPanel _list = Ui.V(10.0);

	private readonly Dictionary<string, Card> _cards = new Dictionary<string, Card>();

	private readonly Button _clearFinished;
	private readonly TextBlock _summary = Ui.Muted("");

	private static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(100.0);

	private bool _watchingTasks;
	private int _mountGeneration;

	public override string Title => I18n.L("下载任务");

	public TasksPage()
	{
		_clearFinished = Ui.Btn(I18n.L("清除已完成"), BtnKind.Chip, delegate
		{
			TaskStore.ClearFinished();
			Rebuild();
		}, "\uea99");
		Grid grid = Ui.Section(I18n.L("下载任务"), I18n.L("安装、下载、启动都在这里排队"), Ui.H(8.0, _summary.VCenter(), _clearFinished));
		TipCL.Presentation.SimpleLayoutHost.Bind(grid, "tasks.header");
		// 布局自定义：概览与任务列表各成一个区块，默认顺序与可见性和旧版完全一致
		TipCL.Presentation.SimpleLayoutHost.Bind(_list, "aux.stack");
		base.Content = new BlockHost("tasks", new List<BlockSpec>
		{
			new BlockSpec { Id = "header", Title = I18n.L("概览"), Content = grid },
			new BlockSpec { Id = "list", Title = I18n.L("任务列表"), Content = _list }
		}).Root;
		EnableDrop(() => FileDrop.DropContext.None);
		// The shell may warm this cached page before it is in the visual tree.
		Loaded += OnTaskPageLoaded;
		Unloaded += OnTaskPageUnloaded;
	}

	private void OnTaskPageLoaded(object sender, RoutedEventArgs e)
	{
		if (_watchingTasks) return;
		_watchingTasks = true;
		TaskStore.Added += OnTaskAdded;
		TaskStore.Updated += OnTaskUpdated;
		TaskStore.Cleared += OnTasksCleared;
		Rebuild();
	}

	private void OnTaskPageUnloaded(object sender, RoutedEventArgs e)
	{
		if (!_watchingTasks) return;
		_watchingTasks = false;
		++_mountGeneration;
		TaskStore.Added -= OnTaskAdded;
		TaskStore.Updated -= OnTaskUpdated;
		TaskStore.Cleared -= OnTasksCleared;
	}

	private void OnTaskAdded(TaskRow _) => PostTaskUpdate(Rebuild);

	private void OnTaskUpdated(TaskRow row) => PostTaskUpdate(() => Sync(row));

	private void OnTasksCleared() => PostTaskUpdate(Rebuild);

	private void PostTaskUpdate(Action update)
	{
		int generation = _mountGeneration;
		base.Dispatcher.BeginInvoke((Action)(() =>
		{
			if (_watchingTasks && generation == _mountGeneration) update();
		}));
	}

	protected override Task LoadAsync()
	{
		Rebuild();
		return Task.CompletedTask;
	}

	public override void OnShown()
	{
		Rebuild();
	}

	private void Rebuild()
	{
		_list.Children.Clear();
		_cards.Clear();
		List<TaskRow> list = TaskStore.Rows.Reverse().ToList();
		_summary.Text = ((list.Count == 0) ? "" : I18n.L("进行中 {0} · 共 {1}", TaskStore.RunningCount, list.Count));
		if (list.Count == 0)
		{
			var empty = Ui.Empty("\ue896", I18n.L("还没有任务"), I18n.L("到「下载」页装个版本或模组试试"));
			TipCL.Presentation.SimpleLayoutHost.BindAction(empty, "aux.empty-tasks",
				() => PageBase.Win?.Navigate("download"), _clearFinished);
			_list.Children.Add(empty);
			return;
		}
		foreach (TaskRow item in list)
		{
			Card card = Build(item);
			_cards[item.Id] = card;
			_list.Children.Add(card.Root);
			Sync(item);
		}
		Motion.Stagger(_list, 24.0);
		PageBase.Run(ResolveTitlesAsync);
	}

	private async Task ResolveTitlesAsync()
	{
		foreach (TaskRow row in TaskStore.Rows.Where((TaskRow r) => r.Title == TaskStore.PlaceholderTitle).ToList())
		{
			string text = (await PageBase.Api.TryCallAsync("task_title", new
			{
				task_id = row.Id
			}, "")) ?? "";
			if (text.Length != 0 && !(text == row.Id) && !(text == row.Title))
			{
				row.Title = text;
				if (_cards.TryGetValue(row.Id, out Card value))
				{
					value.Title.Text = text;
				}
			}
		}
	}

	private Card Build(TaskRow row)
	{
		TextBlock textBlock = Ui.Txt(row.Title, 13.5, bold: true).Trim();
		TextBlock textBlock2 = Ui.Muted("");
		TextBlock textBlock3 = Ui.Small("");
		ProgressBar progressBar = Ui.Prog();
		Button cancel = Ui.Btn(I18n.L("取消"), BtnKind.Ghost);
		Button button = Ui.Btn(I18n.L("日志"), BtnKind.Chip, null, "\ue8fd");
		Button button2 = Ui.Btn(I18n.L("崩溃分析"), BtnKind.Chip, null, "\uebe8");
		button2.Visibility = Visibility.Collapsed;
		TextBox textBox = Ui.LogBox();
		textBox.Height = 160.0;
		textBox.BorderThickness = new Thickness(0.0);
		textBox.Background = Brushes.Transparent;
		Border logWrap = Ui.Pane(textBox, "B.Paper2", 9.0, 10.0);
		logWrap.Visibility = Visibility.Collapsed;
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(Ui.V(3.0, textBlock, textBlock2).VCenter(), 0);
		grid.Add(Ui.H(6.0, button2, button, cancel).VCenter(), 0, 1);
		Grid grid2 = Ui.G(null, "*,Auto");
		grid2.Add(progressBar.VCenter(), 0);
		grid2.Add(textBlock3.M(10.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Border border = Ui.Card(Ui.V(9.0, grid, grid2, logWrap), 14.0);
		TipCL.Presentation.SimpleLayoutHost.Bind(border, "tasks.progress", grid2);
		TipCL.Presentation.SimpleLayoutHost.Bind(grid, "aux.task", textBlock, textBlock2, textBlock3);
		Motion.HoverLift(border, 1.004, 1.0, 16.0);
		Card card = new Card
		{
			Root = border,
			Title = textBlock,
			Status = textBlock2,
			Speed = textBlock3,
			Bar = progressBar,
			Cancel = cancel,
			Toggle = button,
			Crash = button2,
			LogWrap = logWrap,
			Log = textBox
		};
		cancel.Click += delegate
		{
			PageBase.Run(async delegate
			{
				if (row.Finished)
				{
					TaskStore.Remove(row.Id);
					Rebuild();
				}
				else
				{
					cancel.IsEnabled = false;
					// 取消失败要把按钮恢复并提示(TryCallAsync 静默吞错 → 取消按钮"点了没反应")
					if (!await PageBase.Api.MutateAsync("cancel_task", new
					{
						task_id = row.Id
					}, I18n.L("取消失败")))
					{
						cancel.IsEnabled = true;
					}
				}
			});
		};
		button2.Click += delegate
		{
			PageBase.Run(async delegate
			{
				CrashReport crashReport = await PageBase.Api.TryCallAsync<CrashReport>("get_crash", new
				{
					task_id = row.Id
				});
				if (crashReport == null || string.IsNullOrWhiteSpace(crashReport.Title + crashReport.Headline + crashReport.Summary + crashReport.Detail))
				{
					PageBase.Toast(I18n.L("没有崩溃分析"), I18n.L("这个任务没有留下崩溃报告"));
				}
				else
				{
					if (string.IsNullOrEmpty(crashReport.TaskId))
					{
						crashReport.TaskId = row.Id;
					}
					await CrashUi.ShowAsync(crashReport, gameError: true);
				}
			});
		};
		button.Click += delegate
		{
			card.Expanded = !card.Expanded;
			if (card.Expanded)
			{
				card.Log.Text = row.Log.ToString();
				card.Log.ScrollToEnd();
				logWrap.Visibility = Visibility.Visible;
				Motion.FadeIn(logWrap, 200.0, 8.0);
			}
			else
			{
				logWrap.Visibility = Visibility.Collapsed;
			}
		};
		return card;
	}

	private void Sync(TaskRow row)
	{
		if (!_cards.TryGetValue(row.Id, out Card value))
		{
			Rebuild();
			return;
		}
		value.Title.Text = row.Title;
		value.Status.Text = row.Status;
		value.Speed.Text = row.Speed;
		value.Bar.IsIndeterminate = row.Indeterminate && !row.Finished;
		if (!value.Bar.IsIndeterminate)
		{
			Motion.Progress(value.Bar, row.Progress);
		}
		value.Cancel.IsEnabled = !row.Finished;
		value.Cancel.Content = (row.Finished ? I18n.L("清除") : I18n.L("取消"));
		value.Crash.Show(row.Finished && !row.Success);
		value.Bar.SetResourceReference(Control.ForegroundProperty, (row.Finished && !row.Success) ? "B.Danger" : "B.Accent");
		if (value.Expanded && (row.Finished || DateTime.UtcNow - value.LogPainted >= LogInterval))
		{
			value.LogPainted = DateTime.UtcNow;
			bool num = value.Log.VerticalOffset >= value.Log.ExtentHeight - value.Log.ViewportHeight - 20.0;
			value.Log.Text = row.Log.ToString();
			if (num)
			{
				value.Log.ScrollToEnd();
			}
		}
		_summary.Text = I18n.L("进行中 {0} · 共 {1}", TaskStore.RunningCount, TaskStore.Rows.Count);
	}
}
