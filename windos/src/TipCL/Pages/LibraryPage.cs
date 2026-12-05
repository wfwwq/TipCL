using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TipCL.Models;
using TipCL.Pages.Layout;
using TipCL.Services;

using TipCL.Core.Launcher.Layout;

namespace TipCL.Pages;

// 实例库（2026-11 效果图）：左栏文件夹列表（420 宽）+ 右栏版本选择（按加载器分组折叠）。
// 数据/行为与 VersionManagePage 同源：get_instances / get_version_rows（当前实例）/ 收藏走 Prefs.VmFavorites；
// 双击版本 = 设默认实例后跳启动页；行尾 收藏 / 卸载 / 版本设置。
// WP-U3：双栏页不套 BlockHost，右键「自定义布局…」显隐文件夹栏 / 导出导入布局（PageLayoutStore 直读直写 "library"，版本列表恒可见）。
public sealed class LibraryPage : PageBase
{
	private sealed class Ver
	{
		public string Id = "";

		public string Loader = "";

		public string Mc = "";

		public string Type = "release";

		public bool Isolated;

		public int Mods;

		public string IsolationLabel = "";

		public string Java = "";

		public long LastPlayed;
	}

	private sealed class Group
	{
		public string Key = "";

		public bool Open;

		public Border Card;

		public StackPanel Body;

		public TextBlock Chevron;

		public FrameworkElement Folded;
	}

	private sealed class FolderRow
	{
		public InstanceInfo Info = new InstanceInfo();

		public Border Root;

		public bool Hover;

		public void Paint(bool selected)
		{
			Root.SetResourceReference(Border.BackgroundProperty, (object)((selected || Hover) ? "B.AccentSoft" : "B.Paper2"));
			Root.SetResourceReference(Border.BorderBrushProperty, (object)(selected ? "B.Accent" : (Hover ? "B.AccentLite" : "B.Line")));
		}
	}

	private static readonly string[] LoaderKeys = new string[6] { "fabric", "forge", "quilt", "neoforge", "optifine", "liteloader" };

	private static readonly string[] LoaderNames = new string[6] { "Fabric", "Forge", "Quilt", "NeoForge", "OptiFine", "LiteLoader" };

	private static readonly Regex _SnapRx = new Regex("^\\d+w\\d+[a-z]", RegexOptions.IgnoreCase);

	private static readonly (string Key, string Title, bool Open)[] Defs = new(string, string, bool)[7]
	{
		("fabric", I18n.L("Fabric 版本"), true),
		("forge", I18n.L("Forge 版本"), true),
		("quilt", I18n.L("Quilt 版本"), true),
		("neoforge", I18n.L("NeoForge 版本"), true),
		("optifine", I18n.L("OptiFine 版本"), true),
		("liteloader", I18n.L("LiteLoader 版本"), true),
		("vanilla", I18n.L("原版版本"), true)
	};

	private readonly StackPanel _folders = new StackPanel();

	private readonly TextBlock _folderPath = Ui.Small("").Trim<TextBlock>();

	private readonly TextBlock _count = Ui.Muted("");

	private readonly TextBox _search = Ui.Input(I18n.L("过滤版本名"), "", 170.0);

	private readonly StackPanel _groupsHost = new StackPanel();

	private readonly SPanel _empty = Ui.Empty("\ue80a", I18n.L("这个文件夹还没有版本"), I18n.L("点左侧「添加或导入」，或到「下载」页装一个"));

	private readonly List<FolderRow> _folderRows = new List<FolderRow>();

	private List<InstanceInfo> _instances = new List<InstanceInfo>();

	private List<Ver> _vers = new List<Ver>();

	private string _folder = "";

	private string _defaultInstance = "";

	private string _rootPath = "";

	private static readonly List<string> _noFavs = new List<string>();

	// 页内切换前的原始内容（进入实例详情后返回时恢复；PageBase.Content 是 object）
	private object? _shell;

	// WP-U3 页面布局自定义:整页改区块宿主(两个区块:文件夹列表 / 版本选择)。
	// 原来只在文件夹行上能右键、且「自定义布局...」是个没动作的父项;现在整页任意位置右键都能进编辑,
	// 两块可以直接拖、拖右边/下边角改大小。
	private readonly BlockHost _host;

	private readonly Border _leftCard;

	private readonly SPanel _rightCol;

	// 「实例状态」区块(2026-11-19 录屏反馈:"实例管理加个实例状态卡片"):默认收在「已隐藏的区块」托盘里,
	// 编辑态点「+ 实例状态」即可加到页面上。内容随选中的文件夹 / 版本列表刷新。
	private readonly SPanel _statusBody = Ui.V(8.0);

	private readonly Border _statusCard;

	public override string Title => I18n.L("实例库");

	public LibraryPage()
	{
		// 左栏：文件夹列表卡
		Button add = Ui.Btn(I18n.L("添加已有文件夹"), BtnKind.Chip, delegate
		{
			Run(AddFolderAsync, I18n.L("导入失败"));
		}, "\ue8b7");
		add.Stretch<Button>();
		Button pack = Ui.Btn(I18n.L("导入整合包"), BtnKind.Chip, delegate
		{
			Run(ImportPackAsync);
		}, "\ue7b8");
		pack.Stretch<Button>();
		Button create = Ui.Btn(I18n.L("新建实例"), BtnKind.Soft, delegate
		{
			Run(CreateAsync, I18n.L("创建失败"));
		}, "\ue710");
		create.Stretch<Button>();
		Button migrate = Ui.Btn(I18n.L("导入官方启动器"), BtnKind.Chip, delegate
		{
			Run(MigrateAsync);
		}, "\ue8b5");
		migrate.Stretch<Button>();
		_folderPath.SetResourceReference(TextBlock.ForegroundProperty, (object)"B.InkMuted");
		TextBlock h = Ui.Txt(I18n.L("文件夹列表"), 18.0, bold: true);
		h.FontWeight = FontWeights.ExtraBold;
		Border left = Ui.Card(Ui.V(10.0, h, _folderPath, _folders, Ui.Sep(), Ui.Txt(I18n.L("添加或导入"), 13.0, bold: true), add, pack, create, migrate,
			// PLUGIN-UI-EXT：当前实例卡片挂载点（library.card），context.instance = 当前选中的实例
			new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.LibraryCard, () => new Dictionary<string, object?> { ["instance"] = _folder })), 14.0);
		// 左栏随窗口比例伸缩，窄窗不挤右栏（2026-11-07 用户反馈：420 固定宽在窄窗占比过大）
		// 宽度交给网格列(默认布局里 folders 占 4/12):不再写死 MinWidth/MaxWidth。
		// 原来 300/380 的夹逼在窄窗或 150% 缩放下会让左栏被裁,文件夹行看起来"没闭合"。
		left.HorizontalAlignment = HorizontalAlignment.Stretch;
		// 右栏头部两行：第一行 标题+计数+搜索+刷新；第二行 副说明完整换行显示
		TextBlock h2 = Ui.Txt(I18n.L("版本选择"), 21.0, bold: true);
		h2.FontWeight = FontWeights.ExtraBold;
		Button refresh = Ui.Btn(I18n.L("刷新"), BtnKind.Chip, delegate
		{
			Run(LoadAsync);
		}, "\ue72c");
		_search.TextChanged += delegate
		{
			RenderGroups();
		};
		// 「实例详情」入口（2026-11-07 拍板）：版本选择区头部动作簇，刷新钮左侧
		Button detail = Ui.Btn(I18n.L("实例详情"), BtnKind.Chip, delegate
		{
			Run(OpenDetailAsync, I18n.L("打开失败"));
		}, "\ue946");
		// 全局「存档管理」入口（不加顶部页签）：定位到当前实例
		Button saves = Ui.Btn(I18n.L("全部存档"), BtnKind.Chip, delegate
		{
			Run(() => SaveManagerDialog.ShowAsync(_folder, ""), I18n.L("打开失败"));
		}, "\ue8f1");
		Grid head = Ui.G("Auto,Auto", "Auto,Auto,*");
		TextBlock subHead = Ui.Txt(I18n.L("双击版本直接启动；行尾可管理存档/收藏/删除/设置"), 12.5, bold: false, "B.InkMuted");
		subHead.TextWrapping = TextWrapping.Wrap;
		head.Add(h2.VCenter(), 0, 0);
		head.Add(_count.VCenter().M(10.0, 0.0, 10.0, 0.0), 0, 1);
		// PLUGIN-UI-EXT：实例库工具栏挂载点（library.toolbar），占空着的 * 列、靠右
		TipCL.Pages.Plugins.PluginSlotHost libSlot = new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.LibraryToolbar, () => new Dictionary<string, object?> { ["instance"] = _folder });
		// 窗口自适配：动作簇放进靠右可换行的 WrapPanel（原来一行 Grid 在默认窗口下会把「刷新」裁掉一半）。
		// 头部宽度 < 760：按钮只留图标；< 560：搜索框缩窄；再放不下自动换到第二行。
		WrapPanel headActions = UiResponsive.Bar(head, 760.0, libSlot, _search, saves, detail, refresh);
		head.SizeChanged += delegate(object _, SizeChangedEventArgs e)
		{
			if (e.WidthChanged)
			{
				_search.Width = (e.NewSize.Width < 560.0) ? 120.0 : 170.0;
			}
		};
		head.Add(headActions, 0, 2);
		head.Add(subHead, 1, 0, 1, 3);
		_empty.Show(shown: false);
		// 壁纸下可读性（需求 1.2 审计第 5 项）：右栏头部的标题 / 计数 / 副说明直接压在壁纸上，有壁纸时套玻璃底板
		SPanel right = Ui.V(12.0, WallSafe.Plate(head, 8.0, 12.0), _groupsHost, _empty);
		right.VerticalAlignment = VerticalAlignment.Top;
		_leftCard = left;
		_rightCol = right;
		TextBlock h3 = Ui.Txt(I18n.L("实例状态"), 18.0, bold: true);
		h3.FontWeight = FontWeights.ExtraBold;
		_statusCard = Ui.Card(Ui.V(10.0, h3, _statusBody), 14.0);
		_statusCard.HorizontalAlignment = HorizontalAlignment.Stretch;
		RenderStatus();
		// 两个区块 + 页面默认布局(12 列网格:文件夹 4 列 / 版本 8 列,观感同原来的 1:2)。
		// 文档里还没有 library:main 时用这份默认布局;用户拖过之后才写进 v2。
		_host = new BlockHost("library:main", new List<BlockSpec>
		{
			new BlockSpec
			{
				Id = "folders",
				Title = I18n.L("文件夹列表"),
				Content = _leftCard
			},
			new BlockSpec
			{
				Id = "versions",
				Title = I18n.L("版本选择"),
				Content = _rightCol
			},
			new BlockSpec
			{
				Id = "status",
				Title = I18n.L("实例状态"),
				Content = _statusCard,
				DefaultVisible = false,
				MinCols = 3
			}
		}, null, DefaultLibraryPage());
		// 每次弹出前重建:菜单文字/勾选状态跟着当前布局走
		_host.ContextMenu = LayoutMenu();
		_host.ContextMenuOpening += delegate
		{
			_host.ContextMenu = LayoutMenu();
		};
		base.Content = _host;
		EnableDrop(() => new FileDrop.DropContext
		{
			Instance = _folder,
			PreferKind = "modpack"
		});
	}

	// ————— 页面布局自定义(WP-U3):真源是 v2(LayoutStoreV2),不再读写 v1 —————

	// 默认布局:12 列网格,文件夹 4 列 + 版本选择 8 列(与原来 1:2 的观感一致)。
	// 之前实例库左栏写死 MinWidth 300 / MaxWidth 380,窗口窄或 150% 缩放下被裁,
	// 文件夹行看起来"没闭合" —— 现在宽度由网格列算,跟着窗口伸缩。
	private static PageLayoutV2 DefaultLibraryPage()
	{
		return new PageLayoutV2
		{
			Mode = LayoutSchema.ModeGrid,
			Cols = 12,
			Blocks = new List<BlockLayout>
			{
				new BlockLayout
				{
					Id = "folders",
					X = 0.0,
					Y = 0.0,
					W = 4.0,
					H = 1.0,
					Span = 4
				},
				new BlockLayout
				{
					Id = "versions",
					X = 4.0,
					Y = 0.0,
					W = 8.0,
					H = 1.0,
					Span = 8
				},
				// R35 win-fix2:「实例状态」默认隐藏,只登记列宽(与文件夹栏同宽 4 列);从「添加」里显示时
				// 自动流到文件夹栏下面,不再按契约默认矩形缩成 1 列窄条挤在左栏旁边(录屏:左栏排布错乱)
				new BlockLayout
				{
					Id = "status",
					Hidden = true,
					Span = 4
				}
			}
		};
	}

	private bool FoldersVisible()
	{
		return !_host.IsBlockHidden("folders");
	}

	// 右键菜单:四项平铺同级。「自定义布局...」现在点了真的进编辑态(以前是个只有子菜单的死项)。
	// R34(§5.5 / D-81 Q2):保留区块编辑,只整理文案 ——
	//   • 文件夹栏改成一个固定的勾选项「显示文件夹栏」(勾 = 正在显示)。原来标题在「隐藏 / 显示」之间来回变、
	//     勾选状态又反着标,隐藏后会看到一个打了勾的「显示文件夹栏」;
	//   • 导出时建议的文件名不再带内部页面 id(原来是「library:main.json」,冒号在 Windows 文件名里本来就不合法)。
	//     导出内容不变:PageLayoutIO 导出的一直是全部页面(LoadAll),传进去的名字只决定建议的文件名。
	private ContextMenu LayoutMenu()
	{
		bool folders = FoldersVisible();
		ContextMenu menu = new ContextMenu();
		MenuItem edit = new MenuItem
		{
			Header = I18n.L("自定义布局...")
		};
		edit.Click += delegate
		{
			_host.EnterEdit();
		};
		menu.Items.Add(edit);
		MenuItem foldersItem = new MenuItem
		{
			Header = I18n.L("显示文件夹栏"),
			IsCheckable = true,
			IsChecked = folders
		};
		foldersItem.Click += delegate
		{
			SetFoldersVisible(!folders);
		};
		menu.Items.Add(foldersItem);
		MenuItem exportItem = new MenuItem
		{
			Header = I18n.L("导出布局")
		};
		exportItem.Click += delegate
		{
			PageLayoutIO.ExportToFileDialog("library");
		};
		menu.Items.Add(exportItem);
		MenuItem importItem = new MenuItem
		{
			Header = I18n.L("导入布局")
		};
		importItem.Click += delegate
		{
			PageLayoutIO.ImportFromFileDialog();
		};
		menu.Items.Add(importItem);
		return menu;
	}

	// 文件夹栏显隐:隐藏时版本选择自动铺满整行(0..12),恢复时回到右侧 8 列。
	private void SetFoldersVisible(bool visible)
	{
		_host.SetBlockHidden("folders", !visible);
		_host.MutatePage(delegate(PageLayoutV2 page)
		{
			BlockLayout? block = null;
			foreach (BlockLayout item in page.Blocks)
			{
				if (item.Id == "versions")
				{
					block = item;
				}
			}
			if (block == null)
			{
				return;
			}
			block.X = (visible ? 4.0 : 0.0);
			block.W = (visible ? 8.0 : 12.0);
			block.Span = (visible ? 8 : 12);
		});
	}

	protected override async Task LoadAsync()
	{
		_instances = (await Api.TryCallAsync("get_instances", null, new List<InstanceInfo>())) ?? new List<InstanceInfo>();
		_defaultInstance = await Api.TryCallAsync("get_setting", new
		{
			key = "default_instance",
			@default = ""
		}, "");
		_rootPath = (await Api.TryCallAsync("game_root_path", null, "")) ?? "";
		if (!_instances.Any((InstanceInfo i) => i.Name == _folder))
		{
			_folder = (_instances.Any((InstanceInfo i) => i.Name == _defaultInstance) ? _defaultInstance : (_instances.FirstOrDefault()?.Name ?? ""));
		}
		await EnsureCurrentAsync();
		await ReloadVersionsAsync();
		RenderFolders();
		RenderGroups();
	}

	public override async Task RefreshAsync()
	{
		await LoadAsync();
	}

	// 与 VersionManagePage 一致：get_version_rows 返回当前（默认）实例的版本，切文件夹先设默认
	private async Task EnsureCurrentAsync()
	{
		if (!string.IsNullOrEmpty(_folder) && _folder != _defaultInstance)
		{
			await InstancePage.SetDefaultAsync(_folder);
			_defaultInstance = _folder;
		}
	}

	private async Task ReloadVersionsAsync()
	{
		List<VersionRowDto> source = (await Api.TryCallAsync("get_version_rows", new
		{
			include_hidden = false
		}, new List<VersionRowDto>())) ?? new List<VersionRowDto>();
		// 上次游玩：从 get_playtime 的 sessions（start 时间戳 + version）派生每版本最近一次启动，无需新后端
		Dictionary<string, long> lastPlayed = new Dictionary<string, long>();
		JsonElement playtime = await Api.TryCallAsync<JsonElement>("get_playtime", new { instance = _defaultInstance });
		if (playtime.ValueKind == JsonValueKind.Object && playtime.TryGetProperty("sessions", out JsonElement sessions) && sessions.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in sessions.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("version", out JsonElement vEl) || !item.TryGetProperty("start", out JsonElement sEl) || !sEl.TryGetInt64(out long start))
				{
					continue;
				}
				string vid = vEl.ToString();
				if (vid.Length > 0 && (!lastPlayed.TryGetValue(vid, out long prev) || start > prev))
				{
					lastPlayed[vid] = start;
				}
			}
		}
		_vers = source.Select((VersionRowDto r) => new Ver
		{
			Id = r.Id,
			Loader = r.Loader,
			Mc = r.Mc,
			Type = InferType(r.Id),
			Isolated = r.Isolated,
			Mods = r.Mods,
			IsolationLabel = r.IsolationLabel,
			Java = r.Java,
			LastPlayed = lastPlayed.TryGetValue(r.Id, out long lp) ? lp : 0L
		}).ToList();
	}

	/// <summary>Unix 秒 → 「今天 14:20 / 3 天前 / 2026-09-15」；0 = 从未游玩。</summary>
	private static string LastPlayedText(long unixSec)
	{
		if (unixSec <= 0)
		{
			return "";
		}
		DateTime t = DateTimeOffset.FromUnixTimeSeconds(unixSec).LocalDateTime;
		DateTime today = DateTime.Today;
		if (t.Date == today)
		{
			return I18n.L("上次游玩 今天 {0:H:mm}", t);
		}
		if (t.Date == today.AddDays(-1.0))
		{
			return I18n.L("上次游玩 昨天 {0:H:mm}", t);
		}
		if ((today - t.Date).TotalDays < 30.0)
		{
			return I18n.L("上次游玩 {0} 天前", (int)(today - t.Date).TotalDays);
		}
		return I18n.L("上次游玩 {0:yyyy-MM-dd}", t);
	}

	private void SelectFolder(string name)
	{
		if (!(_folder == name))
		{
			_folder = name;
			UpdateFolderPath();
			PaintFolders();
			Run(async delegate
			{
				await EnsureCurrentAsync();
				await ReloadVersionsAsync();
				RenderFolders();
				RenderGroups();
			});
		}
	}

	private string FolderPathFor(string name)
	{
		string known = _instances.FirstOrDefault((InstanceInfo i) => i.Name == name)?.Path;
		if (!string.IsNullOrEmpty(known))
		{
			return known;
		}
		if (string.IsNullOrEmpty(_rootPath))
		{
			return "";
		}
		return _rootPath.TrimEnd('\\', '/') + "\\" + name;
	}

	private void RenderFolders()
	{
		_folders.Children.Clear();
		_folderRows.Clear();
		foreach (InstanceInfo instance in _instances)
		{
			FolderRow folderRow = BuildFolderRow(instance);
			_folderRows.Add(folderRow);
			_folders.Children.Add(folderRow.Root);
		}
		UpdateFolderPath();
		PaintFolders();
	}

	private void UpdateFolderPath()
	{
		string text = FolderPathFor(_folder);
		_folderPath.Text = ((text.Length > 0) ? text : I18n.L("当前文件夹"));
		_folderPath.ToolTip = ((text.Length > 0) ? text : null);
		ToolTipService.SetShowDuration(_folderPath, 60000);
	}

	private FolderRow BuildFolderRow(InstanceInfo info)
	{
		string instName = info.Name;
		TextBlock name = Ui.Txt(instName, 13.5, bold: true).Trim<TextBlock>();
		TextBlock count = Ui.Small(I18n.L("{0} 个版本", info.Versions)).Trim<TextBlock>();
		SPanel mid = Ui.V(1.0, name, count);
		mid.Margin = new Thickness(10.0, 0.0, 0.0, 0.0);
		Border icon = new Border
		{
			Width = 32.0,
			Height = 32.0,
			CornerRadius = new CornerRadius(8.0)
		};
		icon.SetResourceReference(Border.BackgroundProperty, (object)"B.AccentSoft");
		icon.Child = Ui.Glyph("\ue8b7", 14.0, "B.AccentText").Center<TextBlock>();
		SPanel tail = Ui.H(6.0);
		tail.VerticalAlignment = VerticalAlignment.Center;
		if (instName == _defaultInstance)
		{
			tail.Children.Add(Ui.Tag(I18n.L("默认"), "B.OnAccentStrong", "B.AccentStrong"));
		}
		tail.Children.Add(Ui.IconBtn("\ue712", I18n.L("实例操作"), delegate(object s, RoutedEventArgs _)
		{
			FolderMenu((FrameworkElement)s, instName);
		}, 13.0));
		Grid g = Ui.G(null, "Auto,*,Auto");
		g.Add(icon.VCenter<Border>(), 0);
		g.Add(mid.VCenter<SPanel>(), 0, 1);
		g.Add(tail, 0, 2);
		Border root = new Border
		{
			CornerRadius = new CornerRadius(10.0),
			Padding = new Thickness(10.0, 9.0, 10.0, 9.0),
			BorderThickness = new Thickness(1.0),
			Child = g,
			Cursor = Cursors.Hand,
			Margin = new Thickness(0.0, 0.0, 0.0, 6.0)
		};
		root.ToolTip = FolderPathFor(instName);
		FolderRow row = new FolderRow
		{
			Info = info,
			Root = root
		};
		root.MouseEnter += delegate
		{
			row.Hover = true;
			row.Paint(instName == _folder);
		};
		root.MouseLeave += delegate
		{
			row.Hover = false;
			row.Paint(instName == _folder);
		};
		root.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			if (!HitButton(e.OriginalSource as DependencyObject))
			{
				SelectFolder(instName);
			}
		};
		return row;
	}

	private void PaintFolders()
	{
		foreach (FolderRow folderRow in _folderRows)
		{
			folderRow.Paint(folderRow.Info.Name == _folder);
		}
	}

	private void RenderGroups()
	{
		_groupsHost.Children.Clear();
		string q = _search.Text?.Trim() ?? "";
		Dictionary<string, List<Ver>> map = new Dictionary<string, List<Ver>>();
		foreach (Ver ver in _vers)
		{
			if (q.Length == 0 || BclExtensions.Contains(ver.Id, q, StringComparison.OrdinalIgnoreCase))
			{
				string key = GroupKeyOf(ver);
				if (!map.TryGetValue(key, out var value))
				{
					value = (map[key] = new List<Ver>());
				}
				value.Add(ver);
			}
		}
		int total = 0;
		List<UIElement> cards = new List<UIElement>();
		(string, string, bool)[] defs = Defs;
		for (int i = 0; i < defs.Length; i++)
		{
			var (key2, title, def) = defs[i];
			if (!map.TryGetValue(key2, out var list) || list.Count == 0)
			{
				continue;
			}
			bool searching = q.Length > 0;
			Group group = BuildGroup(key2, title, list.Count, searching || PrefsOpen(key2, def));
			int ri = 0;
			foreach (Ver item in list.OrderBy((Ver v) => v.Id, StringComparer.OrdinalIgnoreCase))
			{
				UIElement row = BuildVerRow(item);
				if (ri++ > 0 && row is Border rb)
				{
					rb.BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0);
					rb.SetResourceReference(Border.BorderBrushProperty, (object)"B.RowLine");
				}
				group.Body.Children.Add(row);
			}
			ApplyOpen(group, group.Open);
			_groupsHost.Children.Add(group.Card);
			cards.Add(group.Card);
			total += list.Count;
		}
		_empty.Show(total == 0);
		_count.Text = I18n.L("共 {0} 个版本", total);
		RenderStatus();
		if (cards.Count > 0)
		{
			Motion.StaggerItems(cards);
		}
	}

	// ————— 实例状态区块 —————

	private void RenderStatus()
	{
		_statusBody.Children.Clear();
		if (string.IsNullOrEmpty(_folder))
		{
			_statusBody.Children.Add(Ui.Muted(I18n.L("还没有选中实例")));
			return;
		}
		InstanceInfo? info = _instances.FirstOrDefault((InstanceInfo i) => i.Name == _folder);
		bool isDefault = string.Equals(_folder, _defaultInstance, StringComparison.Ordinal);
		// 第一行:实例名 + 「默认」标签
		TextBlock name = Ui.Txt(_folder, 15.0, bold: true).Trim();
		SPanel nameRow = Ui.H(8.0, name.VCenter());
		if (isDefault)
		{
			nameRow.Children.Add(Ui.Tag(I18n.L("默认"), "B.OnAccent", "B.Accent").VCenter());
		}
		_statusBody.Children.Add(nameRow);
		string path = FolderPathFor(_folder);
		if (!string.IsNullOrEmpty(path))
		{
			TextBlock pathText = Ui.Small(path).Trim();
			pathText.ToolTip = path;
			_statusBody.Children.Add(pathText);
		}
		// 统计:版本数 / 模组总数 / 已装加载器 / 收藏
		int versions = _vers.Count;
		int mods = _vers.Sum((Ver v) => Math.Max(0, v.Mods));
		List<string> loaders = _vers.Select((Ver v) => LoaderLabel(v.Loader)).Where((string l) => l.Length > 0).Distinct().ToList();
		int favs = _vers.Count((Ver v) => IsFav(v.Id));
		_statusBody.Children.Add(StatusLine(I18n.L("版本"), versions.ToString()));
		_statusBody.Children.Add(StatusLine(I18n.L("模组"), mods.ToString()));
		_statusBody.Children.Add(StatusLine(I18n.L("加载器"), (loaders.Count > 0) ? string.Join(" / ", loaders) : I18n.L("原版")));
		if (favs > 0)
		{
			_statusBody.Children.Add(StatusLine(I18n.L("收藏"), favs.ToString()));
		}
		string mc = (info != null) ? (string.IsNullOrEmpty(info.McVersion) ? info.Mc : info.McVersion) : "";
		if (!string.IsNullOrEmpty(mc))
		{
			_statusBody.Children.Add(StatusLine(I18n.L("游戏版本"), mc));
		}
		if (info != null && !string.IsNullOrEmpty(info.Pack))
		{
			_statusBody.Children.Add(StatusLine(I18n.L("整合包"), string.IsNullOrEmpty(info.PackVersion) ? info.Pack : (info.Pack + " " + info.PackVersion)));
		}
		string java = (info != null) ? (string.IsNullOrEmpty(info.JavaLabel) ? info.Java : info.JavaLabel) : "";
		_statusBody.Children.Add(StatusLine("Java", string.IsNullOrEmpty(java) ? I18n.L("自动") : java));
		// 最近游玩的版本
		Ver? last = _vers.Where((Ver v) => v.LastPlayed > 0).OrderByDescending((Ver v) => v.LastPlayed).FirstOrDefault();
		if (last != null)
		{
			_statusBody.Children.Add(StatusLine(I18n.L("最近游玩"), last.Id + " · " + LastPlayedText(last.LastPlayed)));
		}
		else if (versions == 0)
		{
			_statusBody.Children.Add(Ui.Muted(I18n.L("这个文件夹还没有版本")));
		}
		// 动作:实例详情(与版本选择区头部同一入口)
		Button detail = Ui.Btn(I18n.L("实例详情"), BtnKind.Chip, delegate
		{
			Run(OpenDetailAsync, I18n.L("打开失败"));
		}, "\ue946");
		detail.HorizontalAlignment = HorizontalAlignment.Left;
		detail.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
		_statusBody.Children.Add(detail);
	}

	private static UIElement StatusLine(string label, string value)
	{
		Grid g = Ui.G(null, "Auto,*");
		TextBlock l = Ui.Small(label);
		l.MinWidth = 64.0;
		TextBlock v = Ui.Txt(value, 12.5).Trim();
		v.ToolTip = value;
		g.Add(l.VCenter(), 0, 0);
		g.Add(v.VCenter().M(8.0, 0.0, 0.0, 0.0), 0, 1);
		return g;
	}

	private static string LoaderLabel(string? loader)
	{
		string key = (loader ?? "").Trim().ToLowerInvariant();
		if (key.Length == 0 || key == "vanilla")
		{
			return "";
		}
		for (int i = 0; i < LoaderKeys.Length; i++)
		{
			if (key.Contains(LoaderKeys[i]))
			{
				return LoaderNames[i];
			}
		}
		return loader ?? "";
	}

	private Group BuildGroup(string key, string title, int count, bool open)
	{
		Group group = new Group
		{
			Key = key,
			Open = open
		};
		TextBlock head = Ui.Txt(title + " (" + count + ")", 13.5, bold: true, "B.AccentText").Trim<TextBlock>();
		string loaderKey = (LoaderKeys.Contains(key) ? key : "");
		UIElement icon = LoaderIcons.Tile(loaderKey, title, 22.0);
		TextBlock chev = Ui.Glyph("\ue70d", 12.0, "B.InkMuted");
		TextBlock folded = Ui.Small(I18n.L("已折叠"));
		folded.SetResourceReference(TextBlock.ForegroundProperty, (object)"B.InkFaint");
		SPanel bar = Ui.H(8.0, icon, head, Ui.Spring(), folded, chev);
		bar.VerticalAlignment = VerticalAlignment.Center;
		Border hd = new Border
		{
			Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
			Cursor = Cursors.Hand,
			Child = bar
		};
		StackPanel body = new StackPanel
		{
			Margin = new Thickness(8.0, 2.0, 8.0, 8.0)
		};
		Border sep = Ui.Sep();
		hd.MouseEnter += delegate
		{
			hd.SetResourceReference(Border.BackgroundProperty, (object)"B.Paper2");
		};
		hd.MouseLeave += delegate
		{
			hd.Background = null;
		};
		hd.MouseLeftButtonUp += delegate
		{
			ToggleGroup(group);
		};
		Border card = Ui.Card(Ui.V(0.0, hd, sep, body), 0.0);
		card.Margin = new Thickness(0.0, 0.0, 0.0, 10.0);
		group.Card = card;
		group.Body = body;
		group.Chevron = chev;
		group.Folded = folded;
		return group;
	}

	private void ApplyOpen(Group g, bool open)
	{
		g.Open = open;
		g.Body.Visibility = (open ? Visibility.Visible : Visibility.Collapsed);
		g.Folded.Visibility = (open ? Visibility.Collapsed : Visibility.Visible);
		g.Chevron.Text = (open ? "\ue70e" : "\ue70d");
	}

	private void ToggleGroup(Group g)
	{
		ApplyOpen(g, !g.Open);
		MainWindow win = Win;
		if (win?.Prefs != null)
		{
			win.Prefs.Expanded["lib:" + g.Key] = g.Open;
			win.SaveUiPrefs();
		}
	}

	private bool PrefsOpen(string key, bool def)
	{
		MainWindow win = Win;
		if (win?.Prefs != null && win.Prefs.Expanded.TryGetValue("lib:" + key, out var value))
		{
			return value;
		}
		return def;
	}

	private UIElement BuildVerRow(Ver v)
	{
		string inst = _folder;
		string id = v.Id;
		bool fav = IsFav(id);
		SPanel tags = Ui.H(6.0);
		if (v.Type == "snapshot")
		{
			tags.Children.Add(Ui.Tag(I18n.L("快照")));
		}
		if (v.Mods > 0)
		{
			tags.Children.Add(Ui.Tag(I18n.L("模组 {0}", v.Mods)));
		}
		if (v.Isolated && !string.IsNullOrEmpty(v.IsolationLabel))
		{
			tags.Children.Add(Ui.Tag(v.IsolationLabel));
		}
		SPanel nameRow = Ui.H(6.0, Ui.Txt(id, 15.0, bold: true).Trim<TextBlock>());
		if (tags.Children.Count > 0)
		{
			nameRow.Children.Add(tags);
		}
		string sub = SubLine(v);
		TextBlock subTb = Ui.Txt(sub, 12.5, bold: false, "B.InkMuted").Trim<TextBlock>();
		SPanel mid = Ui.V(2.0, nameRow, subTb);
		Button star = new Button
		{
			Style = Ui.S("Btn.Icon"),
			Content = Ui.Glyph(fav ? "\ue735" : "\ue734", 13.0, fav ? "B.Accent" : null),
			ToolTip = I18n.L(fav ? "取消收藏" : "收藏")
		};
		star.Click += delegate
		{
			ToggleFav(v);
		};
		Button del = Ui.IconBtn("\ue74d", I18n.L("卸载这个版本"), delegate
		{
			Run(() => UninstallAsync(inst, id), I18n.L("卸载失败"));
		}, 13.0);
		Button gear = Ui.IconBtn("\ue713", I18n.L("版本设置"), delegate
		{
			Run(async delegate
			{
				await VersionSetupDialog.ShowAsync(inst, id);
				await LoadAsync();
			});
		}, 13.0);
		// 按版本管理存档（需求 1.1）：开了存档隔离的版本只看自己的存档，没开就是实例共享存档
		Button saveBtn = Ui.IconBtn("\ue8f1", v.Isolated ? I18n.L("管理这个版本的存档") : I18n.L("管理存档（与本实例其他未隔离版本共享）"), delegate
		{
			Run(() => SaveManagerDialog.ShowForVersionAsync(inst, id, v.Isolated), I18n.L("打开失败"));
		}, 13.0);
		StackPanel tail = new StackPanel
		{
			Orientation = Orientation.Horizontal
		};
		tail.Children.Add(saveBtn);
		tail.Children.Add(star);
		tail.Children.Add(del);
		tail.Children.Add(gear);
		Grid g = Ui.G(null, "Auto,*,Auto");
		g.Add(LoaderIcons.Tile(v.Loader.ToLowerInvariant(), id, 36.0).VCenter<ThumbTile>(), 0);
		g.Add(mid.VCenter<SPanel>().M<SPanel>(10.0, 0.0, 10.0, 0.0), 0, 1);
		g.Add(tail, 0, 2);
		Border row = new Border
		{
			MinHeight = 72.0,
			Padding = new Thickness(10.0, 8.0, 10.0, 8.0),
			Background = Brushes.Transparent,
			Cursor = Cursors.Hand,
			Child = g
		};
		row.MouseEnter += delegate
		{
			row.SetResourceReference(Border.BackgroundProperty, (object)"B.RowHover");
		};
		row.MouseLeave += delegate
		{
			row.Background = Brushes.Transparent;
		};
		row.MouseLeftButtonDown += delegate(object _, MouseButtonEventArgs e)
		{
			if (!HitButton(e.OriginalSource as DependencyObject) && e.ClickCount == 2)
			{
				e.Handled = true;
				Run(() => LaunchVerAsync(inst, id));
			}
		};
		return row;
	}

	private static string SubLine(Ver v)
	{
		string type = v.Type switch
		{
			"release" => I18n.L("正式版"),
			"snapshot" => I18n.L("快照"),
			"old_beta" => I18n.L("旧测试"),
			"old_alpha" => I18n.L("旧阿尔法"),
			_ => "",
		};
		string s = ((type.Length > 0) ? (type + " " + v.Mc) : v.Mc);
		if (LoaderNames.Contains(v.Loader))
		{
			s = s + "，" + v.Loader;
		}
		if (!string.IsNullOrWhiteSpace(v.Java))
		{
			s = s + " · Java " + v.Java;
		}
		string lp = LastPlayedText(v.LastPlayed);
		if (lp.Length > 0)
		{
			s = s + " · " + lp;
		}
		return s;
	}

	private static string InferType(string id)
	{
		string text = id.ToLowerInvariant();
		if (text.StartsWith("rd-") || text.StartsWith("a1.") || text.StartsWith("c0.") || text.StartsWith("inf-") || text.StartsWith("alpha"))
		{
			return "old_alpha";
		}
		if (text.StartsWith("b1."))
		{
			return "old_beta";
		}
		if (_SnapRx.IsMatch(text) || text.Contains("-pre") || text.Contains("-rc"))
		{
			return "snapshot";
		}
		return "release";
	}

	private string GroupKeyOf(Ver v)
	{
		int num = Array.IndexOf(LoaderNames, v.Loader);
		if (num >= 0)
		{
			return LoaderKeys[num];
		}
		return "vanilla";
	}

	private List<string> Favs()
	{
		Dictionary<string, List<string>> prefs = Win?.Prefs.VmFavorites;
		if (prefs == null)
		{
			return _noFavs;
		}
		if (!prefs.TryGetValue(_folder, out var value))
		{
			value = new List<string>();
			prefs[_folder] = value;
		}
		return value;
	}

	private bool IsFav(string id)
	{
		return Favs().Contains(id);
	}

	private void ToggleFav(Ver v)
	{
		List<string> list = Favs();
		if (!list.Remove(v.Id))
		{
			list.Add(v.Id);
		}
		Win?.SaveUiPrefs();
		RenderGroups();
	}

	private async Task LaunchVerAsync(string inst, string ver)
	{
		await InstancePage.SetDefaultAsync(inst);
		_defaultInstance = inst;
		if (Win?.GetPage("launch") is LaunchPage launchPage)
		{
			launchPage.PreferInstance(inst, ver);
		}
		Win?.Navigate("launch");
	}

	// 页内切换到实例详情：get_version_rows 只认当前默认实例，进入前把选中文件夹设为默认（与双击启动同模式），返回后不回滚
	private async Task OpenDetailAsync()
	{
		if (string.IsNullOrEmpty(_folder))
		{
			return;
		}
		if (_folder != _defaultInstance)
		{
			await InstancePage.SetDefaultAsync(_folder);
			_defaultInstance = _folder;
		}
		InstanceInfo info = _instances.FirstOrDefault((InstanceInfo i) => i.Name == _folder) ?? new InstanceInfo
		{
			Name = _folder,
			Path = FolderPathFor(_folder)
		};
		_shell ??= base.Content;
		base.Content = new InstanceDetailPage(info, delegate
		{
			if (_shell is UIElement shell)
			{
				base.Content = shell;
			}
			Run(LoadAsync);
		});
	}

	private async Task UninstallAsync(string inst, string ver)
	{
		if (await Dlg.Confirm(I18n.L("卸载版本"), I18n.L("确定卸载「{0}」？该版本目录下的独立模组与存档会一并删除。", ver), I18n.L("卸载"), I18n.L("取消"), danger: true))
		{
			await Api.CallAsync("uninstall_version", new
			{
				spec = inst + " / " + ver
			});
			await LoadAsync();
			Toast(I18n.L("已卸载"), ver, ToastKind.Success);
		}
	}

	private void FolderMenu(FrameworkElement anchor, string instance)
	{
		ContextMenu menu = new ContextMenu();
		Item(I18n.L("打开文件夹"), async delegate
		{
			await Api.CallAsync("open_instance_folder", new
			{
				name = instance
			});
		});
		Item(I18n.L("设为默认实例"), async delegate
		{
			_folder = instance;
			await EnsureCurrentAsync();
			await LoadAsync();
			Toast(I18n.L("默认实例"), I18n.L("之后的启动将默认使用「{0}」", instance), ToastKind.Success);
		});
		Item(I18n.L("选择 Java…"), () => PickJavaAsync(instance));
		Item(I18n.L("管理模组"), async delegate
		{
			await ModsDialog.ShowAsync(instance);
		});
		menu.Items.Add(new Separator());
		Item(I18n.L("重命名…"), async delegate
		{
			string text = await Dlg.Prompt(I18n.L("重命名实例"), I18n.L("新名称"), instance);
			if (!string.IsNullOrWhiteSpace(text) && !(text == instance))
			{
				await Api.CallAsync("rename_instance", new
				{
					name = instance,
					new_name = text
				});
				await LoadAsync();
			}
		});
		Item(I18n.L("删除实例"), async delegate
		{
			if (await Dlg.Confirm(I18n.L("删除实例"), I18n.L("「{0}」下的版本、模组、存档都会被删除，且不可恢复。", instance), I18n.L("永久删除"), I18n.L("取消"), danger: true))
			{
				await Api.CallAsync("delete_instance", new
				{
					name = instance
				});
				await LoadAsync();
				Toast(I18n.L("已删除"), instance, ToastKind.Success);
			}
		});
		// PLUGIN-UI-EXT：插件挂在实例右键菜单（menu.library.card）上的项
		TipCL.Pages.Plugins.PluginSlotHost.AppendMenu(menu, TipCL.Pages.Plugins.PluginSlotHost.MenuLibraryCard, () => new Dictionary<string, object?> { ["instance"] = instance });
		menu.PlacementTarget = anchor;
		menu.IsOpen = true;
		void Item(string head, Func<Task> act)
		{
			MenuItem mi = new MenuItem
			{
				Header = head
			};
			mi.Click += delegate
			{
				Run(act);
			};
			menu.Items.Add(mi);
		}
	}

	private async Task PickJavaAsync(string instance)
	{
		List<JavaOption> opts = (await Api.TryCallAsync("java_combo_options", new
		{
			instance = instance,
			scan_system = true
		}, new List<JavaOption>())) ?? new List<JavaOption>();
		if (opts.Count == 0)
		{
			Toast(I18n.L("没找到 Java"), I18n.L("去 Java 页下载一个"), ToastKind.Warning);
			return;
		}
		string selected = await Api.TryCallAsync("java_combo_label_for", new
		{
			instance = instance,
			options = opts
		}, I18n.L("自动选择"));
		ComboBox combo = Ui.Combo(opts.Select((JavaOption o) => o.Label), selected);
		string cur = (await Api.TryCallAsync("instance_java_label", new
		{
			name = instance
		}, "")) ?? "";
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("留「自动选择」由启动器按版本匹配")), (string.IsNullOrEmpty(cur) ? null : Ui.Small(I18n.L("当前记录：") + cur)), combo);
		if (await Dlg.Ask(I18n.L("为「{0}」选择 Java", instance), body, I18n.L("保存")))
		{
			string java = opts.FirstOrDefault((JavaOption o) => o.Label == combo.Str())?.Value ?? I18n.L("自动选择");
			await Api.CallAsync("set_instance_java", new
			{
				name = instance,
				java = java
			});
			await LoadAsync();
		}
	}

	private async Task AddFolderAsync()
	{
		string path = Dlg.PickFolder(I18n.L("选择一个已有的游戏文件夹（含 versions 的 .minecraft）"));
		if (!string.IsNullOrWhiteSpace(path))
		{
			string fileName = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
			string name = await Dlg.Prompt(I18n.L("导入为文件夹"), I18n.L("显示名称"), fileName);
			if (!string.IsNullOrWhiteSpace(name))
			{
				await Api.StartTaskAsync("import_existing_folder", new
				{
					path = path,
					name = name
				});
				Toast(I18n.L("已开始导入"), I18n.L("导入进度看「下载任务」"), ToastKind.Success);
			}
		}
	}

	private async Task ImportPackAsync()
	{
		string file = Dlg.PickFile(I18n.L("整合包 (*.mrpack;*.zip)|*.mrpack;*.zip"), I18n.L("导入整合包"));
		if (file != null && Win != null)
		{
			await FileDrop.ImportModpackAsync(Win, file);
		}
	}

	private async Task CreateAsync()
	{
		string name = await Dlg.Prompt(I18n.L("新建实例"), I18n.L("实例名称（会创建独立的 .minecraft）"), "", I18n.L("例如：1.20.1 生存"));
		if (!string.IsNullOrWhiteSpace(name))
		{
			await Api.CallAsync("create_instance", new
			{
				name = name
			});
			await LoadAsync();
			Toast(I18n.L("已创建"), name, ToastKind.Success);
		}
	}

	private async Task MigrateAsync()
	{
		if (!(await Api.TryCallAsync("detect_official_launcher", null, fallback: false)))
		{
			Toast(I18n.L("没找到官方启动器"), I18n.L("未检测到 .minecraft 目录"), ToastKind.Warning);
			return;
		}
		string dir = await Api.TryCallAsync("official_launcher_dir", null, "");
		List<string> list = (await Api.TryCallAsync("scan_official_versions", null, new List<string>())) ?? new List<string>();
		TextBox target = Ui.Input("default", "default");
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("检测到：{0}", dir)), Ui.Muted(I18n.L("可导入 {0} 个版本：{1}{2}", list.Count, string.Join(I18n.L("、"), list.Take(8)), (list.Count > 8) ? " …" : "")), Ui.Txt(I18n.L("导入到实例"), 12.0, bold: false, "B.InkMuted"), target);
		if (await Dlg.Ask(I18n.L("导入官方启动器"), body, I18n.L("开始导入")))
		{
			await Api.StartTaskAsync("migrate_official_launcher", new
			{
				instance = (target.Text?.Trim() ?? "default")
			});
			Toast(I18n.L("已开始导入"), I18n.L("进度看下载任务"));
		}
	}

	private static bool HitButton(DependencyObject? d)
	{
		while (d != null)
		{
			if (d is Button)
			{
				return true;
			}
			d = VisualTreeHelper.GetParent(d);
		}
		return false;
	}
}
