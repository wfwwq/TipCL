// 全局「存档管理」（WPF）。
//
// 入口：实例库「版本选择」头部的「存档管理」、文件夹右键「存档管理…」、实例详情 / 版本管理里的存档入口
// （后两者打开时定位到对应实例 / 版本）。不新增顶部页签。
// 左侧：实例 → 共享存档 / 每个存档隔离的版本 → 世界（可勾选做批量）；右侧：选中世界的详情、时光机、操作。
// 业务逻辑在 Core/Launcher/SaveManager（两套 UI 共用）；备份 / 导出 / 从备份恢复仍走既有 bridge 方法。
// 原 SavesDialog 的「截图 / 日志」保留为轻量窗口，从工具栏进入。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Models;
using TipCL.Pages.Version.TimeMachine;
using TipCL.Services;

namespace TipCL.Pages;

public sealed class SaveManagerDialog
{
	private readonly BridgeClient _api = AppServices.Client;

	private readonly Dictionary<string, WorldSummary> _cache = new Dictionary<string, WorldSummary>(StringComparer.Ordinal);

	private readonly HashSet<string> _checked = new HashSet<string>(StringComparer.Ordinal);

	private readonly SPanel _tree = Ui.V(4.0);

	private readonly SPanel _detail = Ui.V(12.0);

	private readonly TextBox _search = Ui.Input(I18n.L("搜索存档"), "", 220.0);

	private readonly TextBlock _batchText = Ui.Small("");

	private readonly List<Button> _batchButtons = new List<Button>();

	private List<SaveGroup> _groups = new List<SaveGroup>();

	private SaveGroup? _group;

	private string _world = "";

	private readonly string _focusInstance;

	private readonly string _focusVersion;

	private readonly string _focusWorld;

	private int _detailToken;

	/// <summary>从版本行进来时只显示这一组（实例 + 版本 / 共享存档）；点「查看全部」清掉。</summary>
	private bool _lockToFocus;

	private string _lockKey = "";

	private readonly SPanel _lockBar = Ui.H(8.0);

	private readonly SPanel _tmModeRail = Ui.H(0.0);

	private readonly TextBlock _tmNote = Ui.Small("");

	private SaveManagerDialog(string? instance, string? version, string? world, bool lockToFocus = false)
	{
		_focusInstance = instance ?? "";
		_focusVersion = version ?? "";
		_focusWorld = world ?? "";
		_lockToFocus = lockToFocus && _focusInstance.Length > 0;
	}

	/// <summary>打开全局存档管理；给了实例 / 版本 / 世界就定位过去。</summary>
	public static async Task ShowAsync(string? instance = null, string? version = null, string? world = null)
	{
		SaveManagerDialog dlg = new SaveManagerDialog(instance, version, world);
		Dlg.Panel(I18n.L("存档管理"), dlg.Build(), DialogWidth(), null, dismissable: true);
		await dlg.ReloadAsync(true);
	}

	/// <summary>按版本打开（实例库版本行的存档按钮）：只显示这个版本的存档；没开隔离时就是实例共享存档。</summary>
	public static async Task ShowForVersionAsync(string instance, string version, bool isolated)
	{
		// 没开隔离的版本用的是实例共享 saves（分组 VersionId 为空串）
		SaveManagerDialog dlg = new SaveManagerDialog(instance, isolated ? version : "", null, lockToFocus: true);
		Dlg.Panel(I18n.L("存档管理") + " · " + version, dlg.Build(), DialogWidth(), null, dismissable: true);
		await dlg.ReloadAsync(true);
	}

	private static double DialogWidth()
	{
		double num = AppServices.Window?.ActualWidth ?? 1000.0;
		return Math.Max(860.0, Math.Min(1180.0, num - 64.0));
	}

	private static string CheckKey(SaveGroup g, string folder) => g.Key + "\n" + folder;

	// ————— 布局 —————

	private UIElement Build()
	{
		_search.TextChanged += delegate
		{
			RenderTree();
		};
		Button import = Ui.Btn(I18n.L("导入存档"), BtnKind.Soft, delegate
		{
			PageBase.Run(ImportAsync, I18n.L("导入失败"));
		}, "\ue8b5");
		Button media = Ui.Btn(I18n.L("截图 / 日志"), BtnKind.Chip, delegate
		{
			SaveGroup g = _group ?? _groups.FirstOrDefault();
			if (g != null)
			{
				PageBase.Run(() => SavesDialog.ShowClassicAsync(g.Instance, g.VersionId));
			}
		});
		Button refresh = Ui.Btn(I18n.L("刷新"), BtnKind.Chip, delegate
		{
			_cache.Clear();
			PageBase.Run(() => ReloadAsync(false));
		}, "\ue72c");
		// PLUGIN-SLOT: saves.toolbar
		Grid toolbar = Ui.G(null, "Auto,*,Auto,Auto,Auto");
		toolbar.Add(_search.VCenter(), 0);
		toolbar.Add(import.VCenter().M(8.0, 0.0, 0.0, 0.0), 0, 2);
		toolbar.Add(media.VCenter().M(8.0, 0.0, 0.0, 0.0), 0, 3);
		toolbar.Add(refresh.VCenter().M(8.0, 0.0, 0.0, 0.0), 0, 4);

		_batchButtons.Add(Ui.Btn(I18n.L("备份所选"), BtnKind.Chip, delegate
		{
			PageBase.Run(BatchBackupAsync, I18n.L("备份失败"));
		}));
		_batchButtons.Add(Ui.Btn(I18n.L("导出所选"), BtnKind.Chip, delegate
		{
			PageBase.Run(BatchExportAsync, I18n.L("导出失败"));
		}));
		_batchButtons.Add(Ui.Btn(I18n.L("复制所选到…"), BtnKind.Chip, delegate
		{
			PageBase.Run(BatchCopyAsync, I18n.L("复制失败"));
		}));
		_batchButtons.Add(Ui.Btn(I18n.L("删除所选"), BtnKind.Danger, delegate
		{
			PageBase.Run(BatchDeleteAsync, I18n.L("删除失败"));
		}));
		Button clear = Ui.Btn(I18n.L("取消勾选"), BtnKind.Ghost, delegate
		{
			_checked.Clear();
			RenderTree();
		});
		_batchButtons.Add(clear);
		WrapPanel batch = new WrapPanel();
		batch.Children.Add(_batchText.VCenter().M(0.0, 0.0, 6.0, 4.0));
		foreach (Button b in _batchButtons)
		{
			batch.Children.Add(b.M(0.0, 0.0, 6.0, 4.0));
		}
		UpdateBatch();

		SmoothScroll treeScroll = Ui.Scroll(_tree);
		treeScroll.BindWindowMaxHeight(0.62, 320.0);
		SmoothScroll detailScroll = Ui.Scroll(_detail);
		detailScroll.BindWindowMaxHeight(0.62, 320.0);
		Border left = Ui.Card(treeScroll, 10.0);
		Border right = Ui.Card(detailScroll, 16.0);
		Grid body = Ui.G(null, "300,14,*");
		body.Add(left, 0);
		body.Add(right, 0, 2);
		_lockBar.Visibility = Visibility.Collapsed;
		return Ui.V(10.0, toolbar, BuildTimeMachineBar(), _lockBar, batch, body);
	}

	// ————— 时光机设置条：开关 / 记录模式 / AI 识别与命名 —————

	private static readonly SourcePreference[] TmModes = new SourcePreference[3]
	{
		SourcePreference.Auto,
		SourcePreference.Snapshot,
		SourcePreference.Companion
	};

	private UIElement BuildTimeMachineBar()
	{
		RollbackOptions opts = RollbackOptions.FromConfig();
		CheckBox on = Ui.Switch(opts.Enabled);
		on.ToolTip = I18n.L("开启后，每次启动游戏前给世界拍基线快照，退出后生成可按操作回滚的时间线");
		on.Click += delegate
		{
			SaveTimeMachineKey("timemachine.enabled", on.IsChecked == true);
			UpdateTmBar(on.IsChecked == true);
			_cache.Clear();
			PageBase.Run(ShowDetailAsync, I18n.L("读取失败"));
		};
		SourcePreference current = TimeMachineSource.Read();
		foreach (SourcePreference mode in TmModes)
		{
			ToggleButton b = new ToggleButton
			{
				Style = Ui.S("Seg.Item"),
				Content = Ui.Txt(TimeMachineSource.Label(mode), 12.5),
				IsChecked = mode == current,
				ToolTip = TmModeTip(mode)
			};
			if (mode == SourcePreference.Companion)
			{
				// WPF 版启动时不注入伴生模组，「精确记录」拿不到日志：先置灰（ToolTip 说明原因）
				b.IsEnabled = false;
				ToolTipService.SetShowOnDisabled(b, true);
			}
			SourcePreference m = mode;
			b.Click += delegate
			{
				try
				{
					TimeMachineSource.Write(m);
				}
				catch (Exception ex)
				{
					AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
				}
				foreach (ToggleButton x in _tmModeRail.Children.OfType<ToggleButton>())
				{
					x.IsChecked = x == b;
				}
			};
			_tmModeRail.Children.Add(b);
		}
		Border rail = new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = _tmModeRail,
			VerticalAlignment = VerticalAlignment.Center
		};
		CheckBox ai = Ui.Switch(opts.AiNaming);
		ai.ToolTip = I18n.L("退出游戏后，把每个操作的方块统计（不含坐标和存档文件）发给你在「设置 → AI 助手」里配置的接口，识别结构类型并起名；不会覆盖本地名称，关掉立即恢复");
		ai.Click += delegate
		{
			SaveTimeMachineKey("timemachine.ai_naming", ai.IsChecked == true);
			PageBase.Run(ShowDetailAsync, I18n.L("读取失败"));
		};
		WrapPanel row = new WrapPanel
		{
			VerticalAlignment = VerticalAlignment.Center
		};
		row.Children.Add(Ui.H(8.0, Ui.Glyph("", 15.0, "B.Accent").VCenter(), Ui.Txt(I18n.L("时光机"), 13.5, bold: true).VCenter(), on).M(0.0, 2.0, 22.0, 2.0));
		row.Children.Add(Ui.H(8.0, Ui.Txt(I18n.L("记录模式"), 12.5).VCenter(), rail).M(0.0, 2.0, 22.0, 2.0));
		row.Children.Add(Ui.H(8.0, Ui.Txt(I18n.L("AI 识别与命名"), 12.5).VCenter(), ai).M(0.0, 2.0, 0.0, 2.0));
		_tmNote.TextWrapping = TextWrapping.Wrap;
		UpdateTmBar(opts.Enabled);
		return Ui.Card(Ui.V(4.0, row, _tmNote), 10.0);
	}

	private void UpdateTmBar(bool enabled)
	{
		_tmModeRail.IsEnabled = enabled;
		_tmModeRail.Opacity = enabled ? 1.0 : 0.5;
		_tmNote.Text = enabled
			? I18n.L("已开启：启动游戏前自动拍快照，退出后在世界详情的「时光机」里按操作回滚。")
			: I18n.L("已关闭：新的游玩不会被记录，已有的时间线仍可查看和回滚。");
	}

	private static string TmModeTip(SourcePreference mode)
	{
		return mode switch
		{
			SourcePreference.Snapshot => I18n.L("自动识别：退出后对比快照，自动把改动聚类成「操作」"),
			SourcePreference.Companion => I18n.L("精确记录：需要 Fabric 伴生模组逐条记录改动；Windows 版暂未支持"),
			_ => I18n.L("自动：有伴生模组日志时用精确记录，否则用自动识别（推荐）"),
		};
	}

	private static void SaveTimeMachineKey(string key, bool value)
	{
		try
		{
			Config.CONFIG.Set(key, value);
			Config.CONFIG.Save();
		}
		catch (Exception ex)
		{
			AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
		}
	}

	private void RenderLockBar()
	{
		_lockBar.Children.Clear();
		if (_lockKey.Length == 0)
		{
			_lockBar.Visibility = Visibility.Collapsed;
			return;
		}
		SaveGroup? g = _groups.FirstOrDefault((SaveGroup x) => x.Key == _lockKey);
		string label = (g == null) ? _focusVersion : (g.Instance + " · " + g.Label);
		Button all = Ui.Btn(I18n.L("查看全部存档"), BtnKind.Ghost, delegate
		{
			_lockKey = "";
			_lockToFocus = false;
			RenderLockBar();
			RenderTree();
		});
		_lockBar.Children.Add(Ui.Glyph("", 12.0, "B.InkMuted").VCenter());
		_lockBar.Children.Add(Ui.Small(I18n.L("仅显示：{0}", label)).VCenter());
		_lockBar.Children.Add(all.VCenter());
		_lockBar.Visibility = Visibility.Visible;
	}

	// ————— 数据 —————

	private async Task ReloadAsync(bool applyFocus)
	{
		_tree.Children.Clear();
		_tree.Children.Add(Ui.Skeleton(18.0));
		_tree.Children.Add(Ui.Skeleton(18.0));
		_groups = await Task.Run(() => SaveManager.Groups());
		SaveGroup? keep = _group;
		_group = null;
		if (applyFocus && _focusInstance.Length > 0)
		{
			_group = _groups.FirstOrDefault((SaveGroup g) => g.Instance == _focusInstance && g.VersionId == _focusVersion)
				?? _groups.FirstOrDefault((SaveGroup g) => g.Instance == _focusInstance);
			_world = (_group != null && _group.Worlds.Contains(_focusWorld)) ? _focusWorld : (_group?.Worlds.FirstOrDefault() ?? "");
		}
		else if (keep != null)
		{
			_group = _groups.FirstOrDefault((SaveGroup g) => g.Key == keep.Key);
			if (_group != null && !_group.Worlds.Contains(_world))
			{
				_world = _group.Worlds.FirstOrDefault() ?? "";
			}
		}
		if (_group == null)
		{
			_group = _groups.FirstOrDefault((SaveGroup g) => g.Worlds.Count > 0) ?? _groups.FirstOrDefault();
			_world = _group?.Worlds.FirstOrDefault() ?? "";
		}
		// 已经不存在的勾选去掉
		if (_lockToFocus && applyFocus && _group != null && _group.Instance == _focusInstance)
		{
			_lockKey = _group.Key;
		}
		RenderLockBar();
		HashSet<string> alive = new HashSet<string>(_groups.SelectMany((SaveGroup g) => g.Worlds.Select((string w) => CheckKey(g, w))), StringComparer.Ordinal);
		_checked.RemoveWhere((string k) => !alive.Contains(k));
		RenderTree();
		await ShowDetailAsync();
	}

	private void RenderTree()
	{
		_tree.Children.Clear();
		string q = (_search.Text ?? "").Trim();
		if (_groups.Count == 0)
		{
			_tree.Children.Add(Ui.Empty("\ue74e", I18n.L("还没有实例"), I18n.L("先在实例库里添加或新建一个实例")));
			UpdateBatch();
			return;
		}
		foreach (IGrouping<string, SaveGroup> inst in _groups.GroupBy((SaveGroup g) => g.Instance))
		{
			if (_lockKey.Length > 0 && !inst.Any((SaveGroup g) => g.Key == _lockKey))
			{
				continue;
			}
			int total = inst.Sum((SaveGroup g) => g.Worlds.Count);
			Grid head = Ui.G(null, "Auto,*,Auto");
			head.Add(Ui.Glyph("\ue8b7", 13.0, "B.InkMuted").VCenter().M(0.0, 0.0, 6.0, 0.0), 0);
			head.Add(Ui.Txt(inst.Key, 13.5, bold: true).Trim().VCenter(), 0, 1);
			head.Add(Ui.Small(total.ToString(CultureInfo.InvariantCulture)).VCenter(), 0, 2);
			_tree.Children.Add(head.M(4.0, 8.0, 4.0, 2.0));
			foreach (SaveGroup g in inst)
			{
				if (_lockKey.Length > 0 && g.Key != _lockKey)
				{
					continue;
				}
				List<string> worlds = g.Worlds.Where((string w) => Matches(g, w, q)).ToList();
				if (q.Length > 0 && worlds.Count == 0)
				{
					continue;
				}
				_tree.Children.Add(Ui.Small(g.Label + " · " + g.Worlds.Count.ToString(CultureInfo.InvariantCulture)).M(10.0, 4.0, 4.0, 2.0));
				if (worlds.Count == 0)
				{
					_tree.Children.Add(Ui.Muted(I18n.L("还没有存档")).M(14.0, 0.0, 0.0, 4.0));
				}
				foreach (string w in worlds)
				{
					_tree.Children.Add(WorldRow(g, w));
				}
			}
		}
		UpdateBatch();
	}

	private bool Matches(SaveGroup g, string folder, string q)
	{
		if (q.Length == 0)
		{
			return true;
		}
		if (folder.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
		{
			return true;
		}
		return _cache.TryGetValue(CheckKey(g, folder), out WorldSummary s) && s.LevelName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
	}

	private UIElement WorldRow(SaveGroup g, string folder)
	{
		string key = CheckKey(g, folder);
		CheckBox check = Ui.Check("", _checked.Contains(key));
		check.Click += delegate
		{
			if (check.IsChecked == true)
			{
				_checked.Add(key);
			}
			else
			{
				_checked.Remove(key);
			}
			UpdateBatch();
		};
		string title = _cache.TryGetValue(key, out WorldSummary s) ? s.DisplayName : folder;
		Grid grid = Ui.G(null, "Auto,*");
		grid.Add(check.VCenter(), 0);
		grid.Add(Ui.V(0.0, Ui.Txt(title, 12.5, bold: true).Trim(), (title != folder) ? Ui.Small(folder).Trim() : null).VCenter().M(4.0, 0.0, 0.0, 0.0), 0, 1);
		Border row = Ui.RowCard(grid, delegate
		{
			_group = g;
			_world = folder;
			RenderTree();
			PageBase.Run(ShowDetailAsync, I18n.L("读取失败"));
		}, 7.0);
		if (_group != null && _group.Key == g.Key && _world == folder)
		{
			row.SetResourceReference(Border.BackgroundProperty, "B.LineSoft");
		}
		return row.M(6.0, 0.0, 0.0, 0.0);
	}

	private void UpdateBatch()
	{
		int n = _checked.Count;
		_batchText.Text = (n == 0) ? I18n.L("勾选左侧存档可批量操作") : I18n.L("已选 {0} 个存档", n);
		foreach (Button b in _batchButtons)
		{
			b.IsEnabled = n > 0;
		}
	}

	private List<(SaveGroup Group, string Folder)> CheckedItems()
	{
		List<(SaveGroup, string)> list = new List<(SaveGroup, string)>();
		foreach (SaveGroup g in _groups)
		{
			foreach (string w in g.Worlds)
			{
				if (_checked.Contains(CheckKey(g, w)))
				{
					list.Add((g, w));
				}
			}
		}
		return list;
	}

	// ————— 详情 —————

	private async Task ShowDetailAsync()
	{
		int token = ++_detailToken;
		_detail.Children.Clear();
		SaveGroup? g = _group;
		string folder = _world;
		if (g == null || folder.Length == 0)
		{
			_detail.Children.Add(Ui.Empty("\ue74e", I18n.L("这个版本还没有存档"), I18n.L("进游戏创建世界后会出现在这里，也可以用「导入存档」放进来")));
			return;
		}
		_detail.Children.Add(Ui.Skeleton(64.0, 64.0));
		_detail.Children.Add(Ui.Skeleton(18.0));
		_detail.Children.Add(Ui.Skeleton(18.0));
		WorldSummary s = await Task.Run(() => SaveManager.Describe(g.GameDir, folder));
		if (token != _detailToken)
		{
			return;
		}
		bool renamed = !_cache.TryGetValue(CheckKey(g, folder), out WorldSummary old) || old.DisplayName != s.DisplayName;
		_cache[CheckKey(g, folder)] = s;
		if (renamed)
		{
			RenderTree();
		}
		TextBlock size = Ui.Small(I18n.L("计算中…"));
		RenderDetail(g, s, size);
		long bytes = await Task.Run(() => SaveManager.DirSize(s.Path));
		s.Bytes = bytes;
		if (token == _detailToken)
		{
			size.Text = Fmt.Size(bytes);
		}
	}

	private void RenderDetail(SaveGroup g, WorldSummary s, TextBlock size)
	{
		_detail.Children.Clear();
		SPanel tags = Ui.H(6.0);
		if (s.VersionName.Length > 0)
		{
			tags.Children.Add(Ui.Tag(s.VersionName));
		}
		string mode = SaveManager.GameModeText(s);
		if (mode.Length > 0)
		{
			tags.Children.Add(Ui.Tag(mode));
		}
		string diff = SaveManager.DifficultyText(s.Difficulty);
		if (diff.Length > 0)
		{
			tags.Children.Add(Ui.Tag(diff));
		}
		if (s.Cheats)
		{
			tags.Children.Add(Ui.Tag(I18n.L("允许作弊")));
		}
		if (s.Locked)
		{
			tags.Children.Add(Ui.Tag(I18n.L("游戏正在使用"), "B.Danger"));
		}
		Grid head = Ui.G(null, "Auto,*");
		head.Add(Icon(s.IconPath, 72.0), 0);
		head.Add(Ui.V(4.0, Ui.Txt(s.DisplayName, 18.0, bold: true).Trim(), Ui.Small(I18n.L("文件夹：{0}", s.Folder)).Trim(), tags).VCenter().M(14.0, 0.0, 0.0, 0.0), 0, 1);
		_detail.Children.Add(head);
		if (!s.LevelDatOk)
		{
			_detail.Children.Add(Ui.Muted(I18n.L("level.dat 读不出来，世界可能已损坏；仍可备份、导出或从备份恢复")).Wrap());
		}

		Button copySeed = Ui.IconBtn("\ue8c8", I18n.L("复制种子"), delegate
		{
			try
			{
				Clipboard.SetText(s.Seed);
				AppServices.Toast(I18n.L("已复制"), s.Seed, ToastKind.Success);
			}
			catch (Exception)
			{
			}
		});
		copySeed.Show(s.Seed.Length > 0);
		SPanel info = Ui.V(6.0,
			Ui.Field(I18n.L("种子"), Ui.H(6.0, Ui.Mono((s.Seed.Length > 0) ? s.Seed : I18n.L("未知")).VCenter(), copySeed), null, 96.0),
			Ui.Field(I18n.L("最后游玩"), Ui.Small(FormatTime(s.LastPlayedMs)), null, 96.0),
			Ui.Field(I18n.L("大小"), size, null, 96.0),
			Ui.Field(I18n.L("所属"), Ui.Small(g.Instance + " · " + g.Label).Trim(), null, 96.0),
			Ui.Field(I18n.L("位置"), Ui.Small(s.Path).Wrap(), null, 96.0));
		_detail.Children.Add(info);
		_detail.Children.Add(Ui.Sep());
		_detail.Children.Add(TimeMachineCard(g, s));
		_detail.Children.Add(Ui.Sep());
		_detail.Children.Add(Ui.Txt(I18n.L("操作"), 13.0, bold: true));
		_detail.Children.Add(Actions(g, s));
	}

	private UIElement TimeMachineCard(SaveGroup g, WorldSummary s)
	{
		CheckBox sw = Ui.Switch(s.TimeMachineWorld);
		sw.Click += delegate
		{
			bool on = sw.IsChecked == true;
			PageBase.Run(async delegate
			{
				await Task.Run(() => SaveManager.SetTimeMachineEnabled(s.Path, on));
				AppServices.Toast(on ? I18n.L("已开启这个世界的时光机") : I18n.L("已关闭这个世界的时光机"), s.DisplayName, ToastKind.Success);
				await ShowDetailAsync();
			}, I18n.L("保存失败"));
		};
		Grid title = Ui.G(null, "*,Auto");
		title.Add(Ui.Txt(I18n.L("时光机"), 13.0, bold: true).VCenter(), 0);
		title.Add(Ui.H(6.0, Ui.Small(I18n.L("记录这个世界")).VCenter(), sw.VCenter()), 0, 1);

		string support = s.Format.Support switch
		{
			TimeMachineSupport.Full => I18n.L("完整支持"),
			TimeMachineSupport.Blocks => I18n.L("仅方块"),
			_ => I18n.L("仅整档快照"),
		};
		SPanel lines = Ui.V(4.0);
		if (!s.TimeMachineGlobal)
		{
			lines.Children.Add(Ui.Small(I18n.L("时光机总开关已关闭（存档管理顶部「时光机」），这里的开关在总开关开启后生效")).Wrap());
		}
		lines.Children.Add(Ui.H(6.0, Ui.Tag(support), Ui.Small((s.SnapshotCount > 0)
			? I18n.L("{0} 份快照 · 最近 {1}", s.SnapshotCount, FormatTime(s.LatestSnapshotAt * 1000))
			: I18n.L("还没有快照；开着时光机启动一次游戏，或点「立即快照」")).VCenter()));
		if (s.Format.Note.Length > 0)
		{
			lines.Children.Add(Ui.Small(s.Format.Note).Wrap());
		}

		Button open = Ui.Btn(I18n.L("打开时间线"), BtnKind.Primary, delegate
		{
			PageBase.Run(() => TimeMachineDialog.ShowAsync(g.Instance, g.VersionId, s.Folder));
		});
		open.IsEnabled = s.Format.Support != TimeMachineSupport.Snapshot || s.SnapshotCount > 0;
		Button snap = Ui.Btn(I18n.L("立即快照"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				string id;
				using (Dlg.Busy(I18n.L("正在拍快照…")))
				{
					id = await Task.Run(() => SaveManager.SnapshotNow(g.GameDir, s.Folder));
				}
				AppServices.Toast(I18n.L("快照已保存"), id, ToastKind.Success);
				await ShowDetailAsync();
			}, I18n.L("快照失败"));
		}, "\ue722");
		snap.IsEnabled = !s.Locked;
		return Ui.V(8.0, title, lines, Ui.H(8.0, open, snap));
	}

	private UIElement Actions(SaveGroup g, WorldSummary s)
	{
		WrapPanel wrap = new WrapPanel();
		void Add(Button b)
		{
			b.Margin = new Thickness(0.0, 0.0, 8.0, 8.0);
			wrap.Children.Add(b);
		}
		Add(Ui.Btn(I18n.L("打开文件夹"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => _api.CallAsync("open_save", new
			{
				instance = g.Instance,
				name = s.Folder,
				version = g.VersionId
			}));
		}, "\ue838"));
		Add(Ui.Btn(I18n.L("重命名…"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => RenameAsync(g, s), I18n.L("重命名失败"));
		}));
		Add(Ui.Btn(I18n.L("复制到…"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => CopyToAsync(new List<(SaveGroup, string)> { (g, s.Folder) }), I18n.L("复制失败"));
		}, "\ue8c8"));
		Add(Ui.Btn(I18n.L("备份"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				await _api.StartTaskAsync("backup_save", new
				{
					instance = g.Instance,
					name = s.Folder,
					version = g.VersionId
				});
				AppServices.Toast(I18n.L("已开始备份"), s.DisplayName);
			}, I18n.L("备份失败"));
		}));
		Add(Ui.Btn(I18n.L("从备份恢复…"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => RestoreAsync(g, s), I18n.L("还原失败"));
		}));
		Add(Ui.Btn(I18n.L("导出 zip…"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				string dest = Dlg.SaveFile(I18n.L("压缩包 (*.zip)|*.zip"), s.Folder + ".zip", I18n.L("导出存档"));
				if (dest != null)
				{
					using (Dlg.Busy(I18n.L("正在导出…")))
					{
						await _api.CallAsync("export_save", new
						{
							instance = g.Instance,
							name = s.Folder,
							dest = dest,
							version = g.VersionId
						});
					}
					AppServices.Toast(I18n.L("已导出"), dest, ToastKind.Success);
				}
			}, I18n.L("导出失败"));
		}));
		Add(Ui.Btn(I18n.L("装数据包…"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => SavesDialog.InstallDatapackAsync(g.Instance, g.VersionId, s.Folder), I18n.L("安装失败"));
		}, "\ue7b8"));
		Add(Ui.Btn(I18n.L("删除"), BtnKind.Danger, delegate
		{
			PageBase.Run(() => DeleteAsync(new List<(SaveGroup, string)> { (g, s.Folder) }), I18n.L("删除失败"));
		}, "\ue74d"));
		return wrap;
	}

	// ————— 单个操作 —————

	private async Task RenameAsync(SaveGroup g, WorldSummary s)
	{
		TextBox folder = Ui.Input("", s.Folder);
		TextBox level = Ui.Input("", s.LevelName);
		TextBlock err = Ui.Small("");
		err.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
		SPanel body = Ui.V(10.0,
			Ui.Field(I18n.L("文件夹名"), folder, I18n.L("磁盘上的目录名"), 96.0),
			Ui.Field(I18n.L("世界名"), level, I18n.L("游戏里显示的名字（level.dat）"), 96.0),
			Ui.Small(I18n.L("时光机时间线按世界 id 记录，改名不会丢失")).Wrap(),
			err);
		while (await Dlg.Ask(I18n.L("重命名存档"), body, I18n.L("保存")))
		{
			string newFolder = (folder.Text ?? "").Trim();
			string newLevel = (level.Text ?? "").Trim();
			string problem = SaveManager.ValidateFolderName(newFolder);
			if (problem.Length > 0)
			{
				err.Text = problem;
				continue;
			}
			string? levelArg = (newLevel.Length > 0 && newLevel != s.LevelName) ? newLevel : null;
			string dst = await Task.Run(() => SaveManager.Rename(g.GameDir, s.Folder, newFolder, levelArg));
			_cache.Remove(CheckKey(g, s.Folder));
			_checked.Remove(CheckKey(g, s.Folder));
			_world = Path.GetFileName(dst);
			AppServices.Toast(I18n.L("已重命名"), _world, ToastKind.Success);
			await ReloadAsync(false);
			return;
		}
	}

	private async Task RestoreAsync(SaveGroup g, WorldSummary s)
	{
		List<BackupRow> rows = (await _api.TryCallAsync("list_save_backups", new
		{
			instance = g.Instance,
			name = s.Folder,
			version = g.VersionId
		}, new List<BackupRow>())) ?? new List<BackupRow>();
		if (rows.Count == 0)
		{
			await Dlg.Alert(I18n.L("没有备份"), I18n.L("「{0}」还没有备份。先点「备份」做一份。", s.DisplayName));
			return;
		}
		ComboBox pick = Ui.Combo(rows.Select((BackupRow r) => r.Name + " · " + r.Size + " · " + r.Date));
		pick.SelectedIndex = 0;
		CheckBox overwrite = Ui.Check(I18n.L("覆盖现有存档（覆盖前会自动再备份一次）"), value: true);
		if (!(await Dlg.Ask(I18n.L("从备份恢复 · {0}", s.DisplayName), Ui.V(10.0, Ui.Muted(I18n.L("选择要恢复的备份")), pick, overwrite,
			Ui.Small(I18n.L("不覆盖时会恢复成一个新的存档文件夹")).Wrap()), I18n.L("恢复"))))
		{
			return;
		}
		BackupRow row = rows[Math.Max(0, pick.SelectedIndex)];
		bool replace = overwrite.IsChecked == true;
		string safety = "";
		using (Dlg.Busy(I18n.L("正在恢复…")))
		{
			if (replace && Directory.Exists(s.Path))
			{
				// 和 Avalonia 的 SaveBackups.RestoreWithSafetyBackup 同口径：先给当前存档打一份 zip，备份失败就不覆盖
				safety = await Task.Run(delegate
				{
					SaveManager.EnsureNotLocked(s.Path);
					Instance inst = new Instance((g.Instance.Length == 0) ? null : g.Instance);
					PyDict made = Saves.BackupSave(inst, s.Folder, (g.VersionId.Length == 0) ? null : g.VersionId);
					return Py.Str(made["name"]);
				});
			}
			await _api.CallAsync("restore_save_backup", new
			{
				instance = g.Instance,
				backup_name = row.Name,
				version = g.VersionId,
				overwrite = replace
			});
		}
		_cache.Remove(CheckKey(g, s.Folder));
		AppServices.Toast(I18n.L("已还原"), (safety.Length > 0) ? I18n.L("已从 {0} 还原；还原前的存档已备份为 {1}", row.Name, safety) : row.Name, ToastKind.Success);
		await ReloadAsync(false);
	}

	/// <summary>选目标存档目录（任何实例 / 版本）。返回 null = 取消。</summary>
	private async Task<SaveGroup?> PickTargetAsync(string title, string hint, SaveGroup? exclude)
	{
		List<SaveGroup> targets = _groups.Where((SaveGroup x) => exclude == null || x.Key != exclude.Key).ToList();
		if (targets.Count == 0)
		{
			await Dlg.Alert(title, I18n.L("没有其他可用的存档目录。给版本开启「存档隔离」后，它会有自己的存档目录。"));
			return null;
		}
		ComboBox pick = Ui.Combo(targets.Select((SaveGroup x) => x.Instance + " · " + x.Label));
		int idx = (_group != null) ? targets.FindIndex((SaveGroup x) => x.Instance == _group.Instance) : 0;
		pick.SelectedIndex = Math.Max(0, idx);
		if (!(await Dlg.Ask(title, Ui.V(8.0, Ui.Muted(hint), pick), I18n.L("继续"))))
		{
			return null;
		}
		return targets[Math.Max(0, pick.SelectedIndex)];
	}

	private async Task CopyToAsync(List<(SaveGroup Group, string Folder)> items)
	{
		if (items.Count == 0)
		{
			return;
		}
		// 允许复制到同一个目录（= 克隆一份，自动加序号）
		SaveGroup? target = await PickTargetAsync(I18n.L("复制存档到…"), I18n.L("复制到哪个版本的存档目录？重名时自动加序号；复制品的时光机时间线从零开始。"), null);
		if (target == null)
		{
			return;
		}
		List<string> done = new List<string>();
		List<string> failed = new List<string>();
		using (Dlg.Busy(I18n.L("正在复制…")))
		{
			foreach ((SaveGroup g, string folder) in items)
			{
				try
				{
					string dst = await Task.Run(() => SaveManager.Copy(Path.Combine(g.SavesDir, folder), target.SavesDir));
					done.Add(Path.GetFileName(dst));
				}
				catch (Exception ex)
				{
					failed.Add(folder + "：" + ex.Message);
				}
			}
		}
		Report(I18n.L("已复制 {0} 个存档", done.Count), failed);
		_group = target;
		_world = done.LastOrDefault() ?? _world;
		await ReloadAsync(false);
	}

	private async Task DeleteAsync(List<(SaveGroup Group, string Folder)> items)
	{
		if (items.Count == 0)
		{
			return;
		}
		string body = (items.Count == 1)
			? I18n.L("「{0}」会移到回收站，需要时可以从回收站找回。", items[0].Folder)
			: I18n.L("选中的 {0} 个存档会移到回收站，需要时可以从回收站找回。", items.Count);
		if (!(await Dlg.Confirm(I18n.L("删除存档"), body, I18n.L("移到回收站"), I18n.L("取消"), danger: true)))
		{
			return;
		}
		List<(SaveGroup, string)> notRecycled = new List<(SaveGroup, string)>();
		List<string> failed = new List<string>();
		int ok = 0;
		using (Dlg.Busy(I18n.L("正在删除…")))
		{
			foreach ((SaveGroup g, string folder) in items)
			{
				try
				{
					if (await Task.Run(() => SaveManager.Delete(Path.Combine(g.SavesDir, folder))))
					{
						ok++;
					}
					else
					{
						notRecycled.Add((g, folder));
					}
				}
				catch (Exception ex)
				{
					failed.Add(folder + "：" + ex.Message);
				}
			}
		}
		if (notRecycled.Count > 0 && await Dlg.Confirm(I18n.L("回收站不可用"),
			I18n.L("有 {0} 个存档没能移到回收站。要永久删除吗？永久删除后无法恢复。", notRecycled.Count), I18n.L("永久删除"), I18n.L("取消"), danger: true))
		{
			foreach ((SaveGroup g, string folder) in notRecycled)
			{
				try
				{
					await Task.Run(() => SaveManager.Delete(Path.Combine(g.SavesDir, folder), permanent: true));
					ok++;
				}
				catch (Exception ex)
				{
					failed.Add(folder + "：" + ex.Message);
				}
			}
		}
		foreach ((SaveGroup g, string folder) in items)
		{
			_checked.Remove(CheckKey(g, folder));
			_cache.Remove(CheckKey(g, folder));
		}
		Report(I18n.L("已删除 {0} 个存档", ok), failed);
		await ReloadAsync(false);
	}

	private async Task ImportAsync()
	{
		SaveGroup? target = _group;
		if (target == null || _groups.Count > 1)
		{
			target = await PickTargetAsync(I18n.L("导入存档"), I18n.L("导入到哪个版本的存档目录？"), null);
		}
		if (target == null)
		{
			return;
		}
		int choice = await Dlg.Choose(I18n.L("导入存档"), Ui.Muted(I18n.L("从压缩包还是从文件夹导入？压缩包里的世界可以在子目录中。")), new string[2]
		{
			I18n.L("压缩包 (.zip)"),
			I18n.L("世界文件夹")
		});
		string? source = choice switch
		{
			0 => Dlg.PickFile(I18n.L("压缩包 (*.zip)|*.zip"), I18n.L("选择存档压缩包")),
			1 => Dlg.PickFolder(I18n.L("选择世界文件夹")),
			_ => null,
		};
		if (string.IsNullOrEmpty(source))
		{
			return;
		}
		string dst;
		using (Dlg.Busy(I18n.L("正在导入…")))
		{
			dst = await Task.Run(() => SaveManager.Import(source!, target.SavesDir));
		}
		AppServices.Toast(I18n.L("已导入"), Path.GetFileName(dst), ToastKind.Success);
		_group = target;
		_world = Path.GetFileName(dst);
		await ReloadAsync(false);
	}

	// ————— 批量 —————

	private async Task BatchBackupAsync()
	{
		List<(SaveGroup Group, string Folder)> items = CheckedItems();
		foreach ((SaveGroup g, string folder) in items)
		{
			await _api.StartTaskAsync("backup_save", new
			{
				instance = g.Instance,
				name = folder,
				version = g.VersionId
			});
		}
		AppServices.Toast(I18n.L("已开始备份"), I18n.L("{0} 个存档", items.Count));
	}

	private async Task BatchExportAsync()
	{
		List<(SaveGroup Group, string Folder)> items = CheckedItems();
		string? dir = Dlg.PickFolder(I18n.L("导出到哪个文件夹"));
		if (string.IsNullOrEmpty(dir))
		{
			return;
		}
		List<string> failed = new List<string>();
		int ok = 0;
		using (Dlg.Busy(I18n.L("正在导出…")))
		{
			foreach ((SaveGroup g, string folder) in items)
			{
				string stem = SaveManager.SanitizeFolder(g.IsShared ? folder : (folder + " (" + g.VersionId + ")"));
				string dest = Path.Combine(dir!, stem + ".zip");
				for (int i = 2; File.Exists(dest); i++)
				{
					dest = Path.Combine(dir!, stem + " " + i.ToString(CultureInfo.InvariantCulture) + ".zip");
				}
				try
				{
					await _api.CallAsync("export_save", new
					{
						instance = g.Instance,
						name = folder,
						dest = dest,
						version = g.VersionId
					});
					ok++;
				}
				catch (Exception ex)
				{
					failed.Add(folder + "：" + ex.Message);
				}
			}
		}
		Report(I18n.L("已导出 {0} 个存档", ok), failed);
	}

	private Task BatchCopyAsync() => CopyToAsync(CheckedItems());

	private Task BatchDeleteAsync() => DeleteAsync(CheckedItems());

	// ————— 工具 —————

	private static void Report(string title, List<string> failed)
	{
		if (failed.Count == 0)
		{
			AppServices.Toast(title, "", ToastKind.Success);
			return;
		}
		AppServices.Toast(title, I18n.L("{0} 个失败：", failed.Count) + string.Join("；", failed.Take(3)), ToastKind.Error);
	}

	private static string FormatTime(long unixMs)
	{
		if (unixMs <= 0)
		{
			return I18n.L("未知");
		}
		try
		{
			return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
		}
		catch (ArgumentOutOfRangeException)
		{
			return I18n.L("未知");
		}
	}

	/// <summary>icon.png（64×64 像素画，最近邻放大）；没有就用地球图标占位。</summary>
	private static FrameworkElement Icon(string path, double size)
	{
		if (!string.IsNullOrEmpty(path))
		{
			try
			{
				// 统一走 WebpFallback（Win7 没有 WebP 解码器时转 PNG 重试）；先读成字节，不占着 icon.png
				byte[] data = File.ReadAllBytes(path);
				BitmapSource bmp = (BitmapSource)WebpFallback.Decode(data, delegate(byte[] bytes)
				{
					BitmapImage image = new BitmapImage();
					image.BeginInit();
					image.CacheOption = BitmapCacheOption.OnLoad;
					image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
					image.StreamSource = new MemoryStream(bytes);
					image.EndInit();
					image.Freeze();
					return image;
				});
				Border b = new Border
				{
					Width = size,
					Height = size,
					CornerRadius = new CornerRadius(12.0),
					Background = new ImageBrush(bmp)
					{
						Stretch = Stretch.UniformToFill
					}
				};
				RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.NearestNeighbor);
				return b;
			}
			catch (Exception)
			{
				// 坏图：退回占位
			}
		}
		Border pane = Ui.Pane(Ui.Glyph("\ue909", size * 0.42, "B.InkMuted").Center().VCenter(), "B.Paper2", 12.0, 0.0);
		pane.Width = size;
		pane.Height = size;
		return pane;
	}
}
