using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TipCL.Models;
using TipCL.Core.Plugins;
using TipCL.Services;

namespace TipCL.Pages;

// 下载页 v2（download2）：灰色轨道分段（原版 / Mod / 整合包 / 数据包 / 资源包 / 光影 / 世界）+ 右上「任务 N」。
// 原版分段是本页自绘的版本列表，「安装」进入 InstallPage 子视图；其余分段内嵌既有 CatalogPage（业务不动）。
public sealed class DownloadPage : PageBase
{
	// 远程版本列表拉取超时（Smoke --smoke-search-timeout 会同步调整；原属 VersionPage，深清理后迁此）
	public static int FetchTimeoutMs = 9000;

	private static readonly string[] Segs = new string[7] { I18n.L("原版"), "Mod", I18n.L("整合包"), I18n.L("数据包"), I18n.L("资源包"), I18n.L("光影"), I18n.L("世界") };

	private static readonly CatalogKind[] Kinds = new CatalogKind[7] { null, CatalogKind.Mod, CatalogKind.Modpack, CatalogKind.Datapack, CatalogKind.ResourcePack, CatalogKind.Shader, CatalogKind.World };

	private readonly PageBase?[] _subs = new PageBase[7];

	private readonly ToggleButton[] _segBtns = new ToggleButton[7];

	private readonly ContentControl _host = new ContentControl();

	private readonly Grid _shell = Ui.G("Auto,*");

	// 分类标签行(原版 / Mod / 整合包…);编辑「下载」页期间收起,让编辑条落在内容区顶部
	private Grid? _vanillaTop;

	/// <summary>原版分段视图：筛选行 + 版本列表卡两个区块，交给 BlockHost 排布与持久化。</summary>
	private readonly BlockHost _vanillaHost;

	private readonly TextBox _search = Ui.Input(I18n.L("搜索版本"));

	private readonly Button[] _filters = new Button[3];

	private readonly ListBox _list;

	private readonly TextBlock _taskN = Ui.Txt("0", 11.0, bold: true, "B.OnAccentStrong");

	private List<VersionRow> _all = new List<VersionRow>();
	private CompositionHost? _versionsHost;
	private VersionBrowsePlan? _versionsPlan;

	private int _seg;
	private readonly TipCL.Presentation.DesktopSlot _sourceSlot;

	private int _filter = -1;
	private VersionRow? _newestRelease;
	private int _segmentGeneration;

	public override string Title => I18n.L("下载");

	public DownloadPage()
	{
		Loaded += (_, _) =>
		{
			_versionsHost = CompositionHost.Current;
			_versionsHost.Changed += VersionsPolicyChanged;
			if (_versionsPlan != null) VersionsPolicyChanged(VersionBrowsePlan.Capability);
		};
		Unloaded += (_, _) =>
		{
			if (_versionsHost != null) _versionsHost.Changed -= VersionsPolicyChanged;
			_versionsHost = null;
		};
		SPanel rail = Ui.H(0.0);
		for (int i = 0; i < 7; i++)
		{
			int k = i;
			ToggleButton t = new ToggleButton
			{
				Style = Ui.S("Seg.Item"),
				Content = Segs[i]
			};
			t.Click += delegate
			{
				ShowSeg(k);
			};
			_segBtns[i] = t;
			rail.Children.Add(t);
		}
		Border segRail = new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = rail,
			HorizontalAlignment = HorizontalAlignment.Left
		};
		Border badge = Ui.Pane(_taskN.Center(), "B.AccentStrong", 8.0, 0.0);
		badge.Padding = new Thickness(6.0, 0.0, 6.0, 1.0);
		Button task = Ui.Btn("", BtnKind.Normal, delegate
		{
			Win?.Navigate("tasks");
		});
		task.Content = Ui.H(6.0, Ui.Glyph("\ue896", 13.0), Ui.Txt(I18n.L("任务"), 13.0, bold: true), badge);
		task.BorderThickness = new Thickness(0.0);
		Grid top = Ui.G(null, "*,Auto");
		top.Margin = new Thickness(22.0, 16.0, 22.0, 12.0);
		top.Add(segRail, 0);
		_sourceSlot = TipCL.Presentation.DesktopSlot.Sources(segRail, Segs, () => _seg, ShowSeg);
		// PLUGIN-UI-EXT：下载页工具栏挂载点（download.toolbar），在「任务」按钮左边
		top.Add(Ui.H(6.0, new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.DownloadToolbar), task).VCenter(), 0, 1);
		_shell.Add(top, 0);
		_shell.Add(_host, 1);
		TipCL.Presentation.SimpleLayoutHost.Bind(_shell, "download.sources", top, rail, segRail, _host, (FrameworkElement)top.Children[1]);
		// R35 真机修复(win-fix2):编辑「下载」页时,编辑条要在**内容区顶部**(效果图 layout3.html .bodyA > .ebar),
		// 不能夹在分类标签行和列表中间。编辑的只是「原版」这一栏的区块,编辑期间把分类标签行收起,完成后恢复。
		_vanillaTop = top;

		_search.TextChanged += delegate
		{
			Apply();
		};
		string[] fl = new string[3] { I18n.L("正式版"), I18n.L("快照"), I18n.L("远古") };
		Grid bar = Ui.G(null, "*,Auto");
		SPanel fs = Ui.H(4.0);
		for (int i = 0; i < 3; i++)
		{
			int k = i;
			_filters[i] = Ui.Btn(fl[i], BtnKind.Ghost, (_, _) => SelectFilter(k));
			fs.Children.Add(_filters[i]);
		}
		bar.Add(_search, 0);
		bar.Add(fs.M(8.0, 0.0, 0.0, 0.0), 0, 1);
		// 筛选行与列表卡的旧间距 12 = BlockHost 区块间距 10 + 行自留下边距 2，默认视觉与旧版逐像素一致
		bar.Margin = new Thickness(22.0, 0.0, 22.0, 2.0);
		_list = Ui.VirtualList<VersionRow>(RowUi, 0.0);
		Border card = Ui.Card(_list, 0.0);
		card.Padding = new Thickness(0.0, 4.0, 0.0, 4.0);
		card.Margin = new Thickness(22.0, 0.0, 22.0, 16.0);
		// PlainList already recycles containers, but the outer scrolling block
		// would otherwise measure the whole manifest at unbounded height.
		void FitList() => card.MaxHeight = Math.Max(96, _host.ActualHeight
			- bar.ActualHeight - bar.Margin.Top - bar.Margin.Bottom - Core.Launcher.Layout.LayoutSchema.GapDefault
			- card.Margin.Top - card.Margin.Bottom);
		FitList();
		_host.SizeChanged += (_, _) => FitList();
		bar.SizeChanged += (_, _) => FitList();
		SelectFilter(0);
		TipCL.Presentation.SimpleLayoutHost.Bind(bar, "download.filters", _search, fs, card);
		// 布局自定义：页边距仍由 bar/card 自管，宿主边距传 0 防叠加
		_vanillaHost = new BlockHost("download", new List<BlockSpec>
		{
			new BlockSpec { Id = "filters", Title = I18n.L("筛选"), Content = bar },
		new BlockSpec { Id = "list", Title = I18n.L("版本列表"), Content = card }
		}, new Thickness(0.0));
		// R35 win-dl:编辑态边距交给编辑器(效果图 layout3 .bodyA 左右 22 + .cv 上 18),块自己的 22px 左右边距收掉 ——
		// 这样块 = 可见内容,虚线 / 选中框贴着内容外 4px 完整一圈,块名标签和右上按钮整块露在编辑条下面,不被滚动区裁切。
		_vanillaHost.Editor.EditMargin = new double[4] { 22.0, TipCL.Pages.Layout.LayoutV3Compat.EditCanvasTop, 22.0, 16.0 };
		Thickness barMargin = bar.Margin;
		Thickness cardMargin = card.Margin;
		_vanillaHost.Editor.EditingChanged += delegate(bool editing)
		{
			// 只收起分类标签行(原版 / Mod / 整合包…,在区块宿主外面);「筛选」「版本列表」两块都在宿主里,编辑态照常显示、可拖
			if (_vanillaTop != null)
			{
				_vanillaTop.Visibility = (editing ? Visibility.Collapsed : Visibility.Visible);
			}
			bar.Margin = (editing ? new Thickness(0.0) : barMargin);
			card.Margin = (editing ? new Thickness(0.0) : cardMargin);
		};

		base.Content = _shell;
		TaskStore.Added += delegate
		{
			Dispatcher.BeginInvoke(new Action(SyncTasks));
		};
		TaskStore.Updated += delegate(TaskRow r)
		{
			if (r.Finished)
			{
				Dispatcher.BeginInvoke(new Action(SyncTasks));
			}
		};
		ShowSeg(0);
	}

	private void SyncTasks()
	{
		_taskN.Text = TaskStore.RunningCount.ToString();
	}

	private void ShowSeg(int k)
	{
		int generation = ++_segmentGeneration;
		_subs[_seg]?.OnHidden();
		_seg = k;
		_sourceSlot.SyncSelection();
		for (int i = 0; i < 7; i++)
		{
			_segBtns[i].IsChecked = i == k;
		}
		if (k == 0)
		{
			_host.Content = _vanillaHost.Root;
			return;
		}
		PageBase p = _subs[k] ?? (_subs[k] = new CatalogPage(Kinds[k]));
		_host.Content = p;
		Run(async delegate
		{
			await p.EnsureLoadedAsync();
			if (generation == _segmentGeneration && IsLoaded && ReferenceEquals(_host.Content, p))
				p.OnShown();
		});
	}

	public void OpenInstall(VersionRow row)
	{
		base.Content = new InstallPage(row.Version, row.TypeLabel, delegate
		{
			base.Content = _shell;
		});
	}

	private UIElement RowUi(VersionRow r)
	{
		Button b = Ui.Btn(I18n.L("安装"), BtnKind.Soft, delegate
		{
			OpenInstall(r);
		}, "\ue896");
		bool hot = r.Type == "snapshot" || ReferenceEquals(r, _newestRelease);
		Grid g = Ui.G(null, "130,*,110,Auto");
		g.Add(Ui.Txt(r.Version, 13.5, bold: true).Trim().VCenter(), 0);
		g.Add(hot ? Ui.Tag(r.TypeLabel, "B.AccentText", "B.AccentSoft").Left() : Ui.Tag(r.TypeLabel).Left(), 0, 1);
		g.Add(Ui.Txt(r.Date, 12.5, bold: false, "B.InkFaint").VCenter(), 0, 2);
		g.Add(b.VCenter(), 0, 3);
		Border row = new Border
		{
			Height = 46.0,
			Padding = new Thickness(18.0, 0.0, 18.0, 0.0),
			BorderThickness = new Thickness(0.0, (_list.Items.Count > 0 && ReferenceEquals(_list.Items[0], r)) ? 0.0 : 1.0, 0.0, 0.0),
			Background = System.Windows.Media.Brushes.Transparent,
			Child = g
		};
		row.SetResourceReference(Border.BorderBrushProperty, "B.RowLine");
		TipCL.Presentation.SimpleLayoutHost.Bind(row, "catalog.release", g, b);
		row.MouseEnter += delegate
		{
			row.SetResourceReference(Border.BackgroundProperty, "B.RowHover");
			b.Style = Ui.S("Btn.Primary");
		};
		row.MouseLeave += delegate
		{
			row.Background = System.Windows.Media.Brushes.Transparent;
			b.Style = Ui.S("Btn.Soft");
		};
		return row;
	}

	private void SelectFilter(int filter)
	{
		if (_filter == filter) return;
		_filter = filter;
		for (int i = 0; i < 3; i++)
		{
			_filters[i].Style = Ui.S((i == _filter) ? "Btn.Soft" : "Btn.Ghost");
			_filters[i].FontWeight = (i == _filter) ? FontWeights.Bold : FontWeights.Normal;
		}
		Apply();
		// Do not carry a deep snapshot offset over to another category.
		if (_list.Items.Count > 0) _list.ScrollIntoView(_list.Items[0]);
	}

	private void Apply()
	{
		_newestRelease = _all.Where(r => r.Type == "release").OrderByDescending(r => r.Date, StringComparer.Ordinal).FirstOrDefault();
		string q = _search.Text?.Trim() ?? "";
		_list.ItemsSource = _all.Where((VersionRow r) => (_filter == 0) ? (r.Type == "release") : ((_filter == 1) ? (r.Type == "snapshot") : r.Type.StartsWith("old_", StringComparison.Ordinal))).Where((VersionRow r) => q.Length == 0 || r.Version.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
	}

	private void VersionsPolicyChanged(string capability)
	{
		if (capability != VersionBrowsePlan.Capability) return;
		void Refresh()
		{
			var host = _versionsHost;
			if (host == null || VersionBrowsePlan.Current(host) == _versionsPlan) return;
			_all.Clear();
			Apply();
			_ = ReloadVersionsAsync(host, cacheOnly: true);
		}
		if (Dispatcher.CheckAccess()) Refresh();
		else Dispatcher.BeginInvoke((Action)Refresh);
	}

	protected override async Task LoadAsync()
	{
		SyncTasks();
		await ReloadVersionsAsync(CompositionHost.Current);
	}

	private async Task ReloadVersionsAsync(CompositionHost host, bool cacheOnly = false)
	{
		var plan = _versionsPlan = VersionBrowsePlan.Current(host);
		bool Current() => VersionBrowsePlan.Current(host) == plan && _versionsPlan == plan;
		var local = await Api.TryCallAsync("get_version_list", null, new List<VersionRow>());
		if (!Current()) return;
		_all = local ?? new List<VersionRow>();
		Apply();
		if (cacheOnly) return;
		try
		{
			using CancellationTokenSource cts = new CancellationTokenSource(DownloadPage.FetchTimeoutMs);
			var rows = await Api.CallAsync<List<VersionRow>>("fetch_version_list", null, cts.Token);
			if (Current() && rows is { Count: > 0 })
			{
				_all = rows;
				Apply();
			}
		}
		catch (Exception ex)
		{
			if (Current() && _all.Count == 0) Toast(I18n.L("版本清单刷新失败"), ex.Message, ToastKind.Warning);
		}
	}

	public override void OnShown()
	{
		SyncTasks();
		_subs[_seg]?.OnShown();
	}

	public override void OnHidden()
	{
		++_segmentGeneration;
		_subs[_seg]?.OnHidden();
	}

	public override void OnEvent(BridgeEvent ev)
	{
		foreach (PageBase p in _subs)
		{
			p?.OnEvent(ev);
		}
	}
}
