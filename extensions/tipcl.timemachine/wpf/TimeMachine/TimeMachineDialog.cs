// 时光机对话框（WPF 版）。
//
// 入口：版本管理 → 存档管理 → 世界行「时光机」。
// 左侧时间线（会话 → 操作，勾选 / 类别色点 / 低置信标记），右侧俯视预览（每列最高的变化方块、
// 类别上色、红框标将被回滚的范围），底部「预览 / 回档所选 / 撤销上次回滚」。
// 顶部来源切换「自动 / 自动识别 / 精确记录」读写 config.json 的 timemachine.source，切换后刷新列表；
// 精确记录需要 Fabric + 伴生模组，不支持时按钮禁用并给出原因。游戏运行中顶部提示并禁止写回。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Sync;
using TipCL.Services;

namespace TipCL.Pages.Version.TimeMachine;

/// <summary>「时光机」对话框。</summary>
public sealed class TimeMachineDialog
{
	private static readonly SourcePreference[] Modes = new SourcePreference[3]
	{
		SourcePreference.Auto,
		SourcePreference.Snapshot,
		SourcePreference.Companion
	};

	private readonly string _instanceName;

	private readonly string _version;

	private readonly string _worldName;

	/// <summary>真实实例（用来判断 Fabric / 伴生模组）。</summary>
	private readonly Instance _instance;

	/// <summary>写回与备份用的实例：path 指向实际的 gameDir（版本隔离时是 versions/&lt;id&gt;）。</summary>
	private readonly Instance _applyInstance;

	private readonly string _gameDir;

	private readonly string _worldDir;

	private readonly SourceAvailability _companion;

	private readonly SPanel _timeline = Ui.V(6.0);

	private readonly SPanel _sourceRail = Ui.H(0.0);

	private readonly TextBlock _sourceNote = Ui.Muted("");

	private readonly TextBlock _sessionCount = Ui.Small("");

	private readonly TextBlock _bbox = Ui.Small("");

	private readonly TextBlock _status = Ui.Small("");

	private readonly ToggleButton[] _modeButtons = new ToggleButton[3];

	/// <summary>会话 id → 勾选的操作 id。不同会话的操作 id 会重名，必须带上会话。</summary>
	private readonly Dictionary<string, HashSet<string>> _selected = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

	private readonly Dictionary<string, SessionRecord> _loaded = new Dictionary<string, SessionRecord>(StringComparer.Ordinal);

	private readonly List<SessionRecord> _sessions = new List<SessionRecord>();

	private readonly List<PreviewOperation> _previewOps = new List<PreviewOperation>();

	private Border _banner;

	private TextBlock _bannerText;

	private Border _segRail;

	private Button _previewButton;

	private Button _applyButton;

	private Button _undoButton;

	private TopDownPreview _preview;

	private UIElement _root;

	private BlockStateTable _table;

	private SourcePreference _mode;

	private bool _gameRunning;

	private string _runningHint = "";

	private bool _busy;

	public TimeMachineDialog(string instance, string version, string world)
	{
		_instanceName = instance ?? "";
		_version = version ?? "";
		_worldName = world ?? "";
		_instance = new Instance((_instanceName.Length == 0) ? null : _instanceName);
		_gameDir = ((_version.Length == 0) ? _instance.path : VersionSettings.GameDir(_instance, _version));
		_worldDir = Path.Combine(_gameDir, "saves", _worldName);
		_applyInstance = new Instance((_instanceName.Length == 0) ? null : _instanceName);
		_applyInstance.path = _gameDir;
		_companion = TimeMachineSource.ProbeCompanion(_instance, _version, _worldDir);
		_mode = TimeMachineSource.Read();
	}

	/// <summary>打开对话框。</summary>
	public static async Task ShowAsync(string instance, string version, string world)
	{
		TimeMachineDialog dlg = new TimeMachineDialog(instance, version, world);
		Dlg.Panel(I18n.L("时光机 · {0}", world), dlg.Build(), DialogWidth(), null, dismissable: true);
		await dlg.RefreshAsync();
	}

	/// <summary>dev-only（DevShot --tm）：塞入假会话出图，生产路径只有 <see cref="ShowAsync" />。</summary>
	internal static TimeMachineDialog ShowDevShot(IReadOnlyList<SessionRecord> sessions, bool gameRunning = false)
	{
		TimeMachineDialog dlg = new TimeMachineDialog("dev-shot", "", "DemoWorld");
		// 出图固定按「自动」：用户的 config.json 可能选了别的档，截图不该跟着变。
		dlg._mode = SourcePreference.Auto;
		Dlg.Panel(I18n.L("时光机 · {0}", "DemoWorld"), dlg.Build(), DialogWidth(), null, dismissable: true);
		dlg.DevSetSessions(sessions, gameRunning);
		return dlg;
	}

	private static double DialogWidth()
	{
		double num = AppServices.Window?.ActualWidth ?? 900.0;
		return Math.Max(780.0, Math.Min(1040.0, num - 64.0));
	}

	private static double StageHeight()
	{
		return Math.Max(210.0, Math.Min(340.0, Ui.WindowPctOf(0.4, 240.0)));
	}

	// ─────────────────────────────── 组装 ───────────────────────────────

	public UIElement Build()
	{
		if (_root != null)
		{
			return _root;
		}
		BuildSourceBar();
		_bannerText = Ui.Txt("", 12.5, bold: true, fg: "B.WarnInk");
		_banner = Ui.Pane(Ui.H(8.0, Ui.Glyph("\ue7ba", 16.0, "B.Warn"), Ui.V(1.0, _bannerText, Ui.Small(I18n.L("时光机只在游戏退出后写存档；请先退出游戏再回档。")))),
			"B.WarnSoft", 8.0, 10.0);
		_banner.Visibility = Visibility.Collapsed;

		Grid head = Ui.G(null, "Auto,*,Auto");
		head.Add(Ui.Txt(I18n.L("时间线"), 13.0, bold: true).VCenter(), 0, 0);
		head.Add(_sessionCount.VCenter().Right(), 0, 2);
		ScrollViewer scroll = new ScrollViewer
		{
			Content = _timeline,
			MaxHeight = StageHeight(),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
		};
		Border left = Ui.Card(Ui.V(8.0, head, scroll), 10.0);
		left.Width = 380.0;

		Grid previewHead = Ui.G(null, "Auto,*,Auto");
		previewHead.Add(Ui.Txt(I18n.L("俯视预览"), 13.0, bold: true).VCenter(), 0, 0);
		previewHead.Add(Ui.Small(I18n.L("红框 = 将被回滚")).VCenter().Right(), 0, 2);
		_preview = new TopDownPreview
		{
			Height = StageHeight(),
			MinWidth = 300.0
		};
		_bbox.TextWrapping = TextWrapping.Wrap;
		Border right = Ui.Card(Ui.V(8.0, previewHead, _preview, _bbox, BuildLegend()), 10.0);

		Grid main = Ui.G(null, "Auto,12,*");
		main.Add(left, 0, 0);
		main.Add(right, 0, 2);

		_status.VCenter();
		_status.TextWrapping = TextWrapping.Wrap;
		_previewButton = Ui.Btn(I18n.L("预览"), BtnKind.Soft, delegate
		{
			PageBase.Run(PreviewPlanAsync, I18n.L("预览失败"));
		});
		_applyButton = Ui.Btn(I18n.L("回档所选"), BtnKind.Primary, delegate
		{
			PageBase.Run(RollbackSelectedAsync, I18n.L("回档失败"));
		});
		_undoButton = Ui.Btn(I18n.L("撤销上次回滚"), BtnKind.Normal, delegate
		{
			PageBase.Run(UndoLastAsync, I18n.L("回滚失败"));
		});
		Grid actions = Ui.G(null, "*,Auto");
		actions.Add(_status, 0, 0);
		actions.Add(Ui.H(8.0, _previewButton, _applyButton, _undoButton).Right(), 0, 1);

		_root = Ui.V(10.0, Ui.V(6.0, _segRail, _sourceNote), _banner, main, actions);
		UpdateSourceUi();
		UpdateActions();
		return _root;
	}

	private void BuildSourceBar()
	{
		for (int i = 0; i < Modes.Length; i++)
		{
			SourcePreference mode = Modes[i];
			ToggleButton button = new ToggleButton
			{
				Style = Ui.S("Seg.Item"),
				Content = Ui.Txt(TimeMachineSource.Label(mode), 13.0)
			};
			button.Click += delegate
			{
				OnSourceClicked(mode);
			};
			_modeButtons[i] = button;
			_sourceRail.Children.Add(button);
		}
		_sourceNote.TextWrapping = TextWrapping.Wrap;
		_sourceNote.MaxWidth = 760.0;
		_segRail = new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = _sourceRail,
			HorizontalAlignment = HorizontalAlignment.Left
		};
	}

	private UIElement BuildLegend()
	{
		SPanel row = Ui.H(10.0);
		BlockCategory[] array = new BlockCategory[8]
		{
			BlockCategory.Building,
			BlockCategory.Farming,
			BlockCategory.Redstone,
			BlockCategory.Terrain,
			BlockCategory.Decor,
			BlockCategory.Entity,
			BlockCategory.PlayerData,
			BlockCategory.Other
		};
		foreach (BlockCategory category in array)
		{
			row.Children.Add(Ui.H(4.0, Dot(category), Ui.Small(TimeMachineColors.Label(category))));
		}
		Border frame = new Border
		{
			Width = 12.0,
			Height = 8.0,
			BorderThickness = new Thickness(2.0),
			BorderBrush = new SolidColorBrush(Color.FromRgb(214, 69, 69)),
			VerticalAlignment = VerticalAlignment.Center
		};
		row.Children.Add(Ui.H(4.0, frame, Ui.Small(I18n.L("回滚范围"))));
		return row;
	}

	private static Border Dot(BlockCategory category)
	{
		return new Border
		{
			Width = 9.0,
			Height = 9.0,
			CornerRadius = new CornerRadius(4.5),
			Background = TimeMachineColors.BrushOf(category),
			VerticalAlignment = VerticalAlignment.Center
		};
	}

	// ─────────────────────────────── 数据 ───────────────────────────────

	/// <summary>重读会话索引并重建左右两栏（打开、来源切换、回档完成时调用）。</summary>
	public async Task RefreshAsync()
	{
		Build();
		_status.Text = I18n.L("正在读取时间线…");
		string gameDir = _gameDir;
		string world = _worldName;
		SessionLoad load = await Task.Run(() => LoadSessions(gameDir, world));
		_sessions.Clear();
		_sessions.AddRange(load.Sessions);
		_table = load.Table;
		_loaded.Clear();
		foreach (KeyValuePair<string, SessionRecord> item in load.Full)
		{
			_loaded[item.Key] = item.Value;
		}
		CleanSelection();
		RebuildPreviewOps();
		_preview.SetData(_previewOps, PreferredDimension(), _table);
		_preview.SetSelected(SelectedSet());
		FitNewestSession();
		_bbox.Text = I18n.L("点一个操作，这里显示它的包围盒");
		RebuildTimeline();
		await RefreshRunningAsync();
		UpdateSourceUi();
		UpdateActions();
		_sessionCount.Text = ((_sessions.Count == 0) ? I18n.L("还没有会话") : I18n.L("{0} 个会话", _sessions.Count));
		if (_sessions.Count == 0)
		{
			_status.Text = I18n.L("启动一次游戏并退出后，这里会出现按操作拆分的时间线");
		}
	}

	/// <summary>
	/// 打开时把体积可控的会话明细一起读进来，俯视预览才是「每列最高方块」而不是包围盒色块。
	/// 单个会话超过 4 MB 或总量超过 12 MB 就只留索引，点中/勾选时再按需读（见 LoadChanges）。
	/// </summary>
	private static SessionLoad LoadSessions(string gameDir, string world)
	{
		SessionLoad load = new SessionLoad();
		SnapshotStore store;
		try
		{
			store = RollbackService.StoreFor(gameDir, world);
		}
		catch (Exception)
		{
			load.Table = new BlockStateTable();
			return load;
		}
		try
		{
			load.Table = RollbackService.TableFor(store);
		}
		catch (Exception)
		{
			load.Table = new BlockStateTable();
		}
		try
		{
			load.Sessions.AddRange(TimelineStore.LoadSessions(store));
		}
		catch (Exception)
		{
			// 时间线坏了就当没有：界面还能打开，用户可以去看日志。
		}
		long num = 12582912L;
		foreach (SessionRecord session in load.Sessions)
		{
			string path = Path.Combine(store.ChangesDir, session.Id + ".json");
			long length;
			try
			{
				if (!File.Exists(path))
				{
					continue;
				}
				length = new FileInfo(path).Length;
			}
			catch (Exception)
			{
				continue;
			}
			if (length <= 0 || length > 4194304L || length > num)
			{
				continue;
			}
			num -= length;
			SessionRecord full = null;
			try
			{
				full = TimelineStore.LoadFull(store, session.Id);
			}
			catch (Exception)
			{
				full = null;
			}
			if (full == null)
			{
				continue;
			}
			session.Operations = full.Operations;
			session.Unrecorded = full.Unrecorded;
			session.NaturalChanges = full.NaturalChanges;
			load.Full[session.Id] = full;
		}
		return load;
	}

	/// <summary>打开时先铺满最近一次会话（否则相隔很远的旧操作会把新房子压成几个像素）。</summary>
	private void FitNewestSession()
	{
		if (_sessions.Count == 0)
		{
			return;
		}
		// 玩家数据没有空间位置，不参与取景，否则会把地图缩到 0,0。
		List<WorldOperation> list = _sessions[0].Operations.Where((WorldOperation o) => o.Category != BlockCategory.PlayerData).ToList();
		if (list.Count == 0)
		{
			return;
		}
		string dimension = list[0].Dimension;
		List<WorldOperation> list2 = list.Where((WorldOperation o) => string.Equals(o.Dimension, dimension, StringComparison.Ordinal)).ToList();
		if (list2.Count != 0)
		{
			_preview.FitArea(dimension, list2.Min((WorldOperation o) => o.MinX), list2.Min((WorldOperation o) => o.MinZ), list2.Max((WorldOperation o) => o.MaxX), list2.Max((WorldOperation o) => o.MaxZ));
		}
	}

	private string PreferredDimension()
	{
		return (_previewOps.Count == 0) ? Dimensions.Overworld : _previewOps[0].Dimension;
	}

	private void RebuildPreviewOps()
	{
		_previewOps.Clear();
		foreach (SessionRecord session in _sessions)
		{
			AddPreviewOps(session.Operations);
			AddPreviewOps(session.Unrecorded);
		}
	}

	private void AddPreviewOps(IEnumerable<WorldOperation> operations)
	{
		foreach (WorldOperation op in operations)
		{
			// 玩家数据没有空间位置，画在地图上会误导（0,0 处冒出个框）。
			if (op.Category == BlockCategory.PlayerData)
			{
				continue;
			}
			string sessionId = string.IsNullOrEmpty(op.SessionId) ? FindSessionOf(op) : op.SessionId;
			_previewOps.Add(new PreviewOperation
			{
				Key = KeyOf(sessionId, op.Id),
				Id = op.Id,
				Dimension = op.Dimension,
				MinX = op.MinX,
				MinZ = op.MinZ,
				MaxX = op.MaxX,
				MaxZ = op.MaxZ,
				Category = op.Category,
				Changes = ((op.Changes.Count > 0) ? op.Changes : null),
				Selected = IsSelected(sessionId, op.Id)
			});
		}
	}

	/// <summary>索引里记了操作的会话 id；老时间线可能为空，此时按所属会话兜底。</summary>
	private string FindSessionOf(WorldOperation op)
	{
		foreach (SessionRecord session in _sessions)
		{
			if (session.Operations.Contains(op))
			{
				return session.Id;
			}
		}
		return "";
	}

	private void RebuildTimeline()
	{
		_timeline.Children.Clear();
		if (_sessions.Count == 0)
		{
			_timeline.Children.Add(Ui.Empty("\ue823", I18n.L("还没有会话记录"), I18n.L("启动一次游戏并退出后，变化会被自动拆成操作出现在这里")));
			return;
		}
		foreach (SessionRecord session in _sessions)
		{
			_timeline.Children.Add(SessionHeader(session));
			foreach (WorldOperation op in session.Operations)
			{
				_timeline.Children.Add(OperationRow(session, op, unrecorded: false));
			}
			if (session.Unrecorded.Count > 0)
			{
				_timeline.Children.Add(Ui.Small(I18n.L("未记录的变化（对账发现，暂不支持回档）")));
				foreach (WorldOperation op2 in session.Unrecorded)
				{
					_timeline.Children.Add(OperationRow(session, op2, unrecorded: true));
				}
			}
		}
	}

	private UIElement SessionHeader(SessionRecord session)
	{
		string tag = TimeMachineSource.SessionTag(session, _mode);
		string label = TimeMachineSource.SessionLabel(session, _mode);
		string fg;
		string bg;
		if (label == I18n.L("精确记录"))
		{
			fg = "B.AccentText";
			bg = "B.AccentSoft";
		}
		else if (label == I18n.L("部分记录"))
		{
			fg = "B.WarnInk";
			bg = "B.WarnSoft";
		}
		else
		{
			fg = "B.Info";
			bg = "B.InfoSoft";
		}
		int num = session.Operations.Sum((WorldOperation o) => o.BlockCount);
		Grid grid = Ui.G(null, "Auto,Auto,*,Auto");
		grid.Add(new Border
		{
			Width = 7.0,
			Height = 7.0,
			CornerRadius = new CornerRadius(3.5),
			Background = TimeMachineColors.BrushOf(BlockCategory.PlayerData),
			VerticalAlignment = VerticalAlignment.Center
		}.M(0.0, 0.0, 6.0, 0.0), 0, 0);
		grid.Add(Ui.Txt(TimeRange(session.StartedAt, session.EndedAt), 12.5, bold: true).VCenter(), 0, 1);
		grid.Add(Ui.Small(I18n.L("{0} 个操作 · {1} 块", session.Operations.Count, num.ToString("N0", CultureInfo.InvariantCulture))).M(10.0, 0.0, 10.0, 0.0).VCenter(), 0, 2);
		grid.Add(Ui.Tag(tag, fg, bg).Right(), 0, 3);
		SPanel box = Ui.V(3.0, grid);
		if (session.IsRollback)
		{
			box.Children.Add(Ui.H(8.0, Ui.Tag(I18n.L("回滚"), "B.WarnInk", "B.WarnSoft"), Ui.Small(session.Note).Wrap()));
		}
		if (session.External)
		{
			box.Children.Add(Ui.Small(I18n.L("外部会话：没有会话前的快照，只能查看")).Wrap());
		}
		return box;
	}

	private UIElement OperationRow(SessionRecord session, WorldOperation op, bool unrecorded)
	{
		bool low = unrecorded || op.Confidence == Confidence.Low;
		bool companion = TimeMachineSource.Effective(session, _mode) == SourceKind.CompanionLog;
		bool selectable = !unrecorded && !session.External;
		CheckBox check = Ui.Check("", IsSelected(session.Id, op.Id));
		check.VCenter();
		check.IsEnabled = selectable;
		if (!selectable)
		{
			check.ToolTip = (unrecorded ? I18n.L("未记录的变化没有逐格明细，暂不支持回档") : I18n.L("外部会话只能查看：没有会话前的快照，回不到会话开始前"));
			ToolTipService.SetShowOnDisabled(check, true);
		}
		else
		{
			check.Checked += delegate
			{
				ToggleOp(session, op, on: true, check);
			};
			check.Unchecked += delegate
			{
				ToggleOp(session, op, on: false, check);
			};
		}
		string shownName = op.DisplayName;
		TextBlock name = Ui.Txt((shownName.Length > 0) ? shownName : I18n.L("未命名操作"), 12.5, bold: !low);
		name.Trim();
		if (shownName != op.Name && op.Name.Length > 0)
		{
			name.ToolTip = shownName + "\n" + I18n.L("AI 命名") + (string.IsNullOrEmpty(op.AiKind) ? "" : (" · " + op.AiKind)) + "\n" + I18n.L("本地名称") + ": " + op.Name;
		}
		List<string> list = new List<string> { ItemCountLabel(op) };
		if (op.Category == BlockCategory.PlayerData)
		{
			list.Add(I18n.L("默认不勾选"));
		}
		if (op.Dimension != Dimensions.Overworld)
		{
			list.Add(DimensionName(op.Dimension));
		}
		if (companion)
		{
			string text = ((op.StartMs.HasValue && op.StartMs.Value > 0) ? DateTimeOffset.FromUnixTimeMilliseconds(op.StartMs.Value).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) : "");
			if (text.Length > 0)
			{
				list.Add(text);
			}
			if (!string.IsNullOrWhiteSpace(op.PlayerName))
			{
				list.Add(op.PlayerName);
			}
		}
		if (low)
		{
			list.Add(I18n.L("低置信"));
		}
		Grid grid = Ui.G(null, "Auto,Auto,*,Auto");
		grid.Add(check, 0, 0);
		grid.Add(Dot(op.Category).M(2.0, 0.0, 4.0, 0.0), 0, 1);
		grid.Add(name, 0, 2);
		grid.Add(Ui.Small(string.Join(" · ", list)).VCenter(), 0, 3);
		Border card = Ui.RowCard(grid, delegate
		{
			FocusOperation(session, op);
		}, 7.0);
		card.Margin = new Thickness(0.0);
		if (low)
		{
			card.Opacity = 0.68;
		}
		if (unrecorded)
		{
			card.Opacity = 0.55;
		}
		if (op.Category == BlockCategory.PlayerData)
		{
			card.ToolTip = I18n.L("会影响玩家本人：背包/位置/进度");
		}
		return card;
	}

	private static string ItemCountLabel(WorldOperation op)
	{
		return op.Category switch
		{
			BlockCategory.Entity => I18n.L("{0} 只", op.EntityCount.ToString("N0", CultureInfo.InvariantCulture)),
			BlockCategory.PlayerData => I18n.L("{0} 个文件", op.FileCount.ToString("N0", CultureInfo.InvariantCulture)),
			_ => I18n.L("{0} 块", op.BlockCount.ToString("N0", CultureInfo.InvariantCulture)),
		};
	}

	private void ToggleOp(SessionRecord session, WorldOperation op, bool on, CheckBox check)
	{
		if (on)
		{
			if (!LoadChanges(session, op))
			{
				check.IsChecked = false;
				UpdateActions();
				_status.Text = I18n.L("这个操作的变更明细读不出来，不能回档");
				return;
			}
			GetSelection(session.Id).Add(op.Id);
			_preview.UpdateChanges(KeyOf(session.Id, op.Id), op.Changes);
		}
		else
		{
			GetSelection(session.Id).Remove(op.Id);
		}
		_preview.SetSelected(SelectedSet());
		UpdateActions();
	}

	/// <summary>会话明细按需读；超过 12 MB 的 changes 直接跳过，避免点一下卡住界面。</summary>
	private bool LoadChanges(SessionRecord session, WorldOperation op)
	{
		// 实体 / 玩家数据操作没有方块明细，但各自的改动已经在索引或会话里，能直接回滚。
		if (op.Changes.Count > 0 || op.EntityChanges.Count > 0 || op.FileChanges.Count > 0)
		{
			return true;
		}
		if (_loaded.TryGetValue(session.Id, out SessionRecord full))
		{
			WorldOperation hit = full.Operations.Concat(full.Unrecorded).FirstOrDefault((WorldOperation o) => o.Id == op.Id);
			if (hit != null && HasDetails(hit))
			{
				op.Changes = hit.Changes;
				op.EntityChanges = hit.EntityChanges;
				op.FileChanges = hit.FileChanges;
				return true;
			}
			return false;
		}
		try
		{
			string path = Path.Combine(RollbackService.StoreFor(_gameDir, _worldName).ChangesDir, session.Id + ".json");
			if (File.Exists(path) && new FileInfo(path).Length > 12582912L)
			{
				return false;
			}
		}
		catch (Exception)
		{
		}
		SessionRecord loaded = null;
		try
		{
			loaded = RollbackService.Session(_gameDir, _worldName, session.Id);
		}
		catch (Exception)
		{
			loaded = null;
		}
		if (loaded == null)
		{
			return false;
		}
		_loaded[session.Id] = loaded;
		WorldOperation found = loaded.Operations.Concat(loaded.Unrecorded).FirstOrDefault((WorldOperation o) => o.Id == op.Id);
		if (found == null || !HasDetails(found))
		{
			return false;
		}
		op.Changes = found.Changes;
		op.EntityChanges = found.EntityChanges;
		op.FileChanges = found.FileChanges;
		return true;
	}

	private static bool HasDetails(WorldOperation op)
	{
		return op.Changes.Count > 0 || op.EntityChanges.Count > 0 || op.FileChanges.Count > 0;
	}

	private void FocusOperation(SessionRecord session, WorldOperation op)
	{
		if (op.BlockCount == 0 && op.Changes.Count == 0)
		{
			LoadChanges(session, op);
		}
		_preview.UpdateChanges(KeyOf(session.Id, op.Id), op.Changes);
		PreviewOperation layer = _previewOps.Find((PreviewOperation o) => string.Equals(o.Key, KeyOf(session.Id, op.Id), StringComparison.Ordinal));
		if (layer != null)
		{
			_preview.FocusOn(layer);
		}
		_bbox.Text = BboxText(op);
	}

	// ─────────────────────────────── 来源切换 ───────────────────────────────

	private void OnSourceClicked(SourcePreference mode)
	{
		if (mode == SourcePreference.Companion && !_companion.Available)
		{
			UpdateSourceUi();
			return;
		}
		if (mode == _mode)
		{
			UpdateSourceUi();
			return;
		}
		_mode = mode;
		try
		{
			TimeMachineSource.Write(mode);
		}
		catch (Exception ex)
		{
			_status.Text = I18n.L("写入 config.json 失败：{0}", ex.Message);
		}
		PageBase.Run(async delegate
		{
			await RefreshAsync();
			_status.Text = I18n.L("来源已切换：{0}（已写入 config.json）", TimeMachineSource.Label(mode));
		}, I18n.L("读取失败"));
	}

	private void UpdateSourceUi()
	{
		for (int i = 0; i < _modeButtons.Length; i++)
		{
			ToggleButton button = _modeButtons[i];
			if (button == null)
			{
				continue;
			}
			button.IsChecked = (Modes[i] == _mode);
			button.IsEnabled = (Modes[i] != SourcePreference.Companion || _companion.Available);
			button.ToolTip = ((Modes[i] == SourcePreference.Companion) ? _companion.Reason : null);
			ToolTipService.SetShowOnDisabled(button, true);
		}
		if (_mode == SourcePreference.Snapshot)
		{
			_sourceNote.Text = I18n.L("自动识别：全部会话按快照对比显示（不需要伴生模组）。");
			_sourceNote.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
			return;
		}
		if (_mode == SourcePreference.Companion && !_companion.Available)
		{
			_sourceNote.Text = I18n.L("精确记录不可用：{0}；现在按自动识别显示。", _companion.Reason);
			_sourceNote.SetResourceReference(TextBlock.ForegroundProperty, "B.WarnInk");
			return;
		}
		if (_mode == SourcePreference.Companion)
		{
			_sourceNote.Text = I18n.L("精确记录：优先显示伴生日志；没有日志的会话仍按自动识别显示。");
			_sourceNote.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
			return;
		}
		_sourceNote.Text = I18n.L("自动：有伴生日志的会话显示精确记录，其余按快照显示。");
		_sourceNote.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
	}

	// ─────────────────────────────── 游戏运行 / 按钮状态 ───────────────────────────────

	private async Task RefreshRunningAsync()
	{
		bool running = false;
		BridgeClient api = AppServices.Client;
		if (api != null)
		{
			try
			{
				running = await api.TryCallAsync("is_game_running", null, fallback: false);
			}
			catch (Exception)
			{
				running = false;
			}
		}
		bool locked = false;
		try
		{
			locked = WorldSessionLock.IsLocked(_worldDir);
		}
		catch (Exception)
		{
			locked = false;
		}
		_gameRunning = running || locked;
		if (running)
		{
			_runningHint = I18n.L("游戏运行中，请先退出游戏");
		}
		else if (locked)
		{
			_runningHint = I18n.L("存档正被占用（session.lock 锁不住），请先退出游戏");
		}
		else
		{
			_runningHint = "";
		}
		if (_banner != null)
		{
			_banner.Visibility = (_gameRunning ? Visibility.Visible : Visibility.Collapsed);
		}
		if (_bannerText != null)
		{
			_bannerText.Text = _runningHint;
		}
	}

	private void UpdateActions()
	{
		int num = 0;
		int num2 = 0;
		foreach (SessionRecord session in _sessions)
		{
			if (!_selected.TryGetValue(session.Id, out HashSet<string> value))
			{
				continue;
			}
			foreach (WorldOperation op in session.Operations)
			{
				if (value.Contains(op.Id))
				{
					num++;
					num2 += op.ItemCount;
				}
			}
		}
		if (_applyButton != null)
		{
			_applyButton.IsEnabled = num > 0 && !_gameRunning && !_busy;
		}
		if (_previewButton != null)
		{
			_previewButton.IsEnabled = num > 0 && !_busy;
		}
		if (_undoButton != null)
		{
			_undoButton.IsEnabled = !_gameRunning && !_busy && _sessions.Exists((SessionRecord s) => s.IsRollback);
		}
		if (_applyButton != null && _gameRunning)
		{
			_applyButton.ToolTip = _runningHint;
			ToolTipService.SetShowOnDisabled(_applyButton, true);
		}
		if (_undoButton != null && !_undoButton.IsEnabled && _gameRunning)
		{
			_undoButton.ToolTip = _runningHint;
			ToolTipService.SetShowOnDisabled(_undoButton, true);
		}
		_status.Text = ((num == 0) ? I18n.L("勾选左侧操作后可以预览或回档") : I18n.L("已选 {0} 个操作 · {1} 项", num, num2.ToString("N0", CultureInfo.InvariantCulture)));
	}

	private HashSet<string> GetSelection(string sessionId)
	{
		if (!_selected.TryGetValue(sessionId, out HashSet<string> value))
		{
			value = new HashSet<string>(StringComparer.Ordinal);
			_selected[sessionId] = value;
		}
		return value;
	}

	private bool IsSelected(string sessionId, string opId)
	{
		return _selected.TryGetValue(sessionId, out HashSet<string> value) && value.Contains(opId);
	}

	/// <summary>
	/// 预览图层按「会话/操作」复合键认操作：不同会话的操作 id 都叫 op-1、op-2，
	/// 只按 opId 认会把别的会话里同名操作也画进红框。
	/// </summary>
	private HashSet<string> SelectedSet()
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		foreach (KeyValuePair<string, HashSet<string>> item in _selected)
		{
			foreach (string opId in item.Value)
			{
				hashSet.Add(KeyOf(item.Key, opId));
			}
		}
		return hashSet;
	}

	private static string KeyOf(string sessionId, string opId)
	{
		return sessionId + "/" + opId;
	}

	private void CleanSelection()
	{
		List<string> list = new List<string>();
		foreach (KeyValuePair<string, HashSet<string>> item in _selected)
		{
			SessionRecord session = _sessions.Find((SessionRecord s) => s.Id == item.Key);
			if (session == null)
			{
				list.Add(item.Key);
				continue;
			}
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			foreach (WorldOperation op in session.Operations)
			{
				hashSet.Add(op.Id);
			}
			item.Value.RemoveWhere((string id) => !hashSet.Contains(id));
		}
		foreach (string item2 in list)
		{
			_selected.Remove(item2);
		}
	}

	// ─────────────────────────────── 动作 ───────────────────────────────

	private async Task PreviewPlanAsync()
	{
		MergedPlan merged = await BuildPlanAsync("skip");
		RollbackPlan plan = merged.Plan;
		_status.Text = I18n.L("预览：方块 {0} 块 · 实体 {1} 个区块 · 玩家数据 {2} 个文件 · 冲突 {3} 处 · 影响 {4} 个区块 · 已是目标状态 {5} 处",
			plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture),
			plan.EntityWrites.Count.ToString("N0", CultureInfo.InvariantCulture),
			plan.FileWrites.Count.ToString("N0", CultureInfo.InvariantCulture),
			plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture),
			plan.AffectedChunks.ToString("N0", CultureInfo.InvariantCulture),
			plan.AlreadyDone.ToString("N0", CultureInfo.InvariantCulture));
		if (merged.Overlaps > 0)
		{
			_status.Text = _status.Text + " " + I18n.L("（{0} 处位置被多个所选操作改过，按最早那次回档）", merged.Overlaps);
		}
	}

	private async Task RollbackSelectedAsync()
	{
		await RollbackAsync(I18n.L("回档所选"));
	}

	/// <summary>按会话分别预览再合并：操作 id 在不同会话里会重名，裸 id 交给 Core 会回滚到别的会话。</summary>
	private async Task<MergedPlan> BuildPlanAsync(string mode)
	{
		List<(string SessionId, List<string> Ids)> groups = new List<(string, List<string>)>();
		foreach (SessionRecord session in _sessions.OrderBy((SessionRecord s) => s.StartedAt))
		{
			if (_selected.TryGetValue(session.Id, out HashSet<string> value) && value.Count > 0)
			{
				groups.Add((session.Id, new List<string>(value)));
			}
		}
		string gameDir = _gameDir;
		string world = _worldName;
		List<RollbackPlan> plans = await Task.Run(delegate
		{
			List<RollbackPlan> list = new List<RollbackPlan>();
			foreach ((string, List<string>) group in groups)
			{
				list.Add(RollbackService.Preview(gameDir, world, group.Item2, mode, group.Item1));
			}
			return list;
		});
		return TimeMachinePlan.Merge(plans);
	}

	/// <summary>预览 → 冲突对话框 → 确认卡 → 进度 → 完成提示。</summary>
	private async Task RollbackAsync(string action)
	{
		if (_gameRunning)
		{
			await Dlg.Alert(I18n.L("游戏运行中"), _runningHint);
			return;
		}
		_busy = true;
		UpdateActions();
		try
		{
			MergedPlan merged = await BuildPlanAsync("skip");
			RollbackPlan plan = merged.Plan;
			if (!plan.HasWork)
			{
				await Dlg.Alert(I18n.L("没有可回档的改动"), (plan.AlreadyDone > 0) ? I18n.L("选中的操作已经是回档后的状态（{0} 处不需要写）。", plan.AlreadyDone) : I18n.L("选中的操作没有可写入的方块、实体或玩家数据变化。"));
				return;
			}
			if (plan.ConflictCount > 0)
			{
				UIElement body = Ui.V(6.0,
					Ui.Txt(I18n.L("有 {0} 处冲突：这些位置在会话之后又被改过。", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture)), 13.0).Wrap(),
					Ui.Muted(I18n.L("跳过冲突格会保留现在世界里的样子；强制写回会按会话结束时的样子覆盖。")).Wrap(),
					Ui.Muted(I18n.L("推荐默认跳过，之后可以再单独处理。")).Wrap());
				int num = await Dlg.Choose(I18n.L("发现冲突"), body, new string[3]
				{
					I18n.L("取消"),
					I18n.L("强制写回"),
					I18n.L("跳过冲突格（默认）")
				}, 560.0);
				if (num <= 0)
				{
					return;
				}
				if (num == 1)
				{
					merged = await BuildPlanAsync("force");
					plan = merged.Plan;
				}
			}
			SPanel card = Ui.V(6.0,
				Ui.Txt(I18n.L("将写入 {0} 块，涉及 {1} 个区块。", plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture), plan.AffectedChunks), 13.0).Wrap(),
				(plan.EntityWrites.Count > 0 || plan.FileWrites.Count > 0) ? Ui.Muted(I18n.L("另外：实体 {0} 个区块、玩家数据 {1} 个文件。", plan.EntityWrites.Count, plan.FileWrites.Count)).Wrap() : null,
				(merged.Overlaps > 0) ? Ui.Muted(I18n.L("{0} 处位置被多个所选操作改过，按最早那次回档。", merged.Overlaps)).Wrap() : null,
				(plan.ConflictCount > 0) ? Ui.Muted((plan.ConflictMode == "force") ? I18n.L("{0} 处冲突将被强制覆盖", plan.ConflictCount) : I18n.L("{0} 处冲突将被跳过", plan.ConflictCount)).Wrap() : null,
				Ui.Muted(I18n.L("写入前会自动整档备份；完成后可在时间线里用「撤销上次回滚」恢复。")).Wrap(),
				Ui.Muted(I18n.L("玩家数据会影响玩家本人：背包/位置/进度。")).Wrap());
			if (!await Dlg.Ask(action, card, I18n.L("开始回档"), I18n.L("取消"), width: 520.0))
			{
				return;
			}
			ProgressBar bar = Ui.Prog(0.0);
			TextBlock line = Ui.Small(I18n.L("正在备份…"));
			Dlg.Layer panel = Dlg.Panel(I18n.L("正在回档"), Ui.V(8.0, line, bar), 440.0, null, dismissable: false);
			RollbackApplyResult result;
			try
			{
				result = await Task.Run(delegate
				{
					return RollbackService.Apply(_applyInstance, _worldName, plan, delegate(string msg, long done, long total)
					{
						Post(delegate
						{
							line.Text = msg;
							bar.Value = ((total > 0) ? Math.Max(0.0, Math.Min(100.0, done * 100.0 / total)) : 0.0);
						});
					}, null);
				});
			}
			catch (Exception ex)
			{
				panel.Close();
				await Dlg.Alert(I18n.L("回档失败"), ex.Message);
				await RefreshAsync();
				return;
			}
			panel.Close();
			await RefreshAsync();
			if (result.Errors.Count > 0)
			{
				await Dlg.Alert(I18n.L("回档失败"), string.Join("\n", result.Errors));
				return;
			}
			string text = I18n.L("已备份，可在时间线里撤销。") + "\n" + I18n.L("写入 {0} 块，涉及 {1} 个区块。", result.BlocksWritten.ToString("N0", CultureInfo.InvariantCulture), result.RegionsTouched);
			if (result.EntityChunksWritten > 0 || result.FilesWritten > 0)
			{
				text = text + "\n" + I18n.L("实体 {0} 个区块、玩家数据 {1} 个文件。", result.EntityChunksWritten, result.FilesWritten);
			}
			await Dlg.Alert(I18n.L("回档完成"), text);
		}
		finally
		{
			_busy = false;
			UpdateActions();
		}
	}

	private async Task UndoLastAsync()
	{
		SessionRecord last = _sessions.Find((SessionRecord s) => s.IsRollback);
		if (last == null)
		{
			await Dlg.Alert(I18n.L("没有可撤销的回滚"), I18n.L("时间线里还没有回滚记录。"));
			return;
		}
		string gameDir = _gameDir;
		string world = _worldName;
		SessionRecord full = null;
		try
		{
			full = await Task.Run(() => RollbackService.Session(gameDir, world, last.Id));
		}
		catch (Exception)
		{
			full = null;
		}
		SessionRecord source = full ?? last;
		if (source.Operations.Count == 0)
		{
			await Dlg.Alert(I18n.L("没有可撤销的回滚"), I18n.L("上一次回滚没有产生可逆的方块变化。"));
			return;
		}
		_selected.Clear();
		HashSet<string> selection = GetSelection(source.Id);
		foreach (WorldOperation op in source.Operations)
		{
			selection.Add(op.Id);
		}
		RebuildTimeline();
		_preview.SetSelected(SelectedSet());
		UpdateActions();
		await RollbackAsync(I18n.L("撤销上次回滚"));
	}

	private static void Post(Action action)
	{
		Dispatcher dispatcher = Application.Current?.Dispatcher;
		if (dispatcher == null)
		{
			action();
			return;
		}
		if (dispatcher.CheckAccess())
		{
			action();
		}
		else
		{
			dispatcher.BeginInvoke(action);
		}
	}

	// ─────────────────────────────── 文案 ───────────────────────────────

	private static string BboxText(WorldOperation op)
	{
		int num = op.MaxX - op.MinX + 1;
		int num2 = op.MaxY - op.MinY + 1;
		int num3 = op.MaxZ - op.MinZ + 1;
		return I18n.L("包围盒 X {0} ~ {1} · Y {2} ~ {3} · Z {4} ~ {5} · 尺寸 {6}×{7}×{8} · {9}",
			op.MinX, op.MaxX, op.MinY, op.MaxY, op.MinZ, op.MaxZ, num, num2, num3, DimensionName(op.Dimension));
	}

	private static string DimensionName(string dimension)
	{
		return dimension switch
		{
			Dimensions.Nether => I18n.L("下界"),
			Dimensions.End => I18n.L("末地"),
			Dimensions.Overworld => I18n.L("主世界"),
			_ => dimension,
		};
	}

	private static string TimeRange(long startSeconds, long endSeconds)
	{
		if (startSeconds <= 0)
		{
			return "";
		}
		DateTimeOffset dateTimeOffset = DateTimeOffset.FromUnixTimeSeconds(startSeconds).ToLocalTime();
		DateTimeOffset dateTimeOffset2 = ((endSeconds > 0) ? DateTimeOffset.FromUnixTimeSeconds(endSeconds).ToLocalTime() : dateTimeOffset);
		if (dateTimeOffset.Date == dateTimeOffset2.Date)
		{
			return dateTimeOffset.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + "–" + dateTimeOffset2.ToString("HH:mm", CultureInfo.InvariantCulture);
		}
		return dateTimeOffset.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + " – " + dateTimeOffset2.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
	}

	// ─────────────────────────────── dev-only ───────────────────────────────

	/// <summary>dev-only（DevShot --tm）：把截图看不到的状态压成一行，用来确认行数/勾选/按钮真的对。</summary>
	internal string DescribeShotState()
	{
		StringBuilder sb = new StringBuilder();
		sb.Append("sessions=").Append(_sessions.Count);
		sb.Append(" ops=").Append(_sessions.Sum((SessionRecord s) => s.Operations.Count));
		sb.Append(" rows=").Append(_timeline.Children.Count);
		sb.Append(" previewOps=").Append(_preview.OperationCount);
		sb.Append(" previewSize=").Append(Math.Round(_preview.ActualWidth)).Append("x").Append(Math.Round(_preview.ActualHeight));
		sb.Append(" dim=").Append(_preview.Dimension);
		Rect? red = _preview.SelectedWorldBounds;
		sb.Append(" red=").Append(red.HasValue ? (Math.Round(red.Value.X) + "," + Math.Round(red.Value.Y) + "," + Math.Round(red.Value.Width) + "x" + Math.Round(red.Value.Height)) : "none");
		sb.Append(" buttons=").Append(_previewButton.IsEnabled ? "P" : "-").Append(_applyButton.IsEnabled ? "A" : "-").Append(_undoButton.IsEnabled ? "U" : "-");
		sb.Append(" banner=").Append(_banner.Visibility == Visibility.Visible);
		sb.Append(" note=").Append(_sourceNote.Text);
		sb.Append(" status=").Append(_status.Text);
		return sb.ToString();
	}

	/// <summary>dev-only（DevShot --tm）：塞入假会话出图；生产路径只有 RefreshAsync。</summary>
	internal void DevSetSessions(IReadOnlyList<SessionRecord> sessions, bool gameRunning = false)
	{
		_sessions.Clear();
		if (sessions != null)
		{
			_sessions.AddRange(sessions);
		}
		_table = new BlockStateTable();
		_loaded.Clear();
		_selected.Clear();
		if (_sessions.Count > 0)
		{
			foreach (WorldOperation op in _sessions[0].Operations)
			{
				if (op.Category == BlockCategory.PlayerData)
				{
					continue;
				}
				GetSelection(_sessions[0].Id).Add(op.Id);
				break;
			}
		}
		RebuildPreviewOps();
		_preview.SetData(_previewOps, PreferredDimension(), _table);
		_preview.SetSelected(SelectedSet());
		FitNewestSession();
		RebuildTimeline();
		_sessionCount.Text = I18n.L("{0} 个会话", _sessions.Count);
		_bbox.Text = I18n.L("点一个操作，这里显示它的包围盒");
		_gameRunning = gameRunning;
		_runningHint = gameRunning ? I18n.L("游戏运行中，请先退出游戏") : "";
		_banner.Visibility = gameRunning ? Visibility.Visible : Visibility.Collapsed;
		_bannerText.Text = _runningHint;
		UpdateActions();
		UpdateSourceUi();
	}

	private sealed class SessionLoad
	{
		public List<SessionRecord> Sessions = new List<SessionRecord>();

		public Dictionary<string, SessionRecord> Full = new Dictionary<string, SessionRecord>(StringComparer.Ordinal);

		public BlockStateTable Table;
	}
}
