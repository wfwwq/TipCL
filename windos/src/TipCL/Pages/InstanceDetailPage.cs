using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

// 实例详情（v1 instance 结构 + v2 视觉）：返回 / 标题 / 启动；分段 模组·存档·资源包·光影·设置。
// 由实例库「管理」在页内切入（不注册导航）。业务全走既有后端方法；完整功能仍在 ModsDialog / SavesDialog，「设置」内嵌 VersionManagePage。
public sealed class InstanceDetailPage : PageBase
{
	private static readonly string[] Segs = new string[5] { I18n.L("模组"), I18n.L("存档"), I18n.L("资源包"), I18n.L("光影"), I18n.L("设置") };

	private readonly string _inst;

	private readonly ToggleButton[] _segBtns = new ToggleButton[5];

	private readonly ContentControl _host = new ContentControl();

	private readonly SPanel _rows = Ui.V(0.0);

	private readonly Button _more;

	private readonly SmoothScroll _listView;

	private VersionManagePage? _settings;

	private int _seg;

	private int _contentRequest;
	private bool _versionsReady;
	private static readonly string[] ContentFolders = { "mods", "saves", "resourcepacks", "shaderpacks" };
	private VersionRowDto? SelectedVersion => _verBox.SelectedIndex >= 0 && _verBox.SelectedIndex < _vers.Count
		? _vers[_verBox.SelectedIndex] : null;
	private string ContentVersion(int segment) => SelectedVersion?.ContentVersion(ContentFolders[segment]) ?? "";

	// 版本选择器：共享（大锅饭）模式下隐藏自有资源分段（2026-11-07）
	private readonly ComboBox _verBox = new ComboBox();

	private readonly List<VersionRowDto> _vers = new List<VersionRowDto>();

	private readonly TextBlock _sharedNote;

	private readonly TextBlock _isolatedNote;

	public override string Title => _inst;

	public InstanceDetailPage(InstanceInfo info, Action back)
	{
		_inst = info.Name;
		Button backBtn = Ui.IconBtn("\ue72b", I18n.L("返回"), delegate
		{
			back();
		});
		TextBlock title = new TextBlock
		{
			Text = _inst,
			Style = Ui.S("T.PageTitle"),
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		string meta = string.Join(" · ", new string[2] { string.IsNullOrEmpty(info.Mc) ? "" : ("Minecraft " + info.Mc), info.Pack }.Where((string s) => !string.IsNullOrEmpty(s)));
		Button launch = Ui.Btn(I18n.L("启动"), BtnKind.Primary, delegate
		{
			if (Win?.GetOriginalPage("launch") is LaunchPage lp)
			{
				Run(() => lp.LaunchNowAsync(_inst, SelectedVersion?.Id));
			}
		}, "\ue768");
		Grid head = Ui.G(null, "Auto,*,Auto");
		head.Add(backBtn.VCenter().M(0.0, 0.0, 8.0), 0);
		head.Add(Ui.V(2.0, title, meta.Length == 0 ? null : Ui.Txt(meta, 12.0, bold: false, "B.InkMuted").Trim()).VCenter(), 0, 1);
		// PLUGIN-UI-EXT：实例详情工具栏挂载点（instance.toolbar，与版本管理页的老 where=instance 同一处），在「启动」左边
		head.Add(Ui.H(6.0, new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.InstanceToolbar, () => new Dictionary<string, object?> { ["instance"] = _inst, ["version"] = SelectedVersion?.Id ?? "" }), launch).VCenter(), 0, 2);

		_sharedNote = Ui.Txt(I18n.L("该版本为共享（大锅饭）模式，模组/存档使用实例共享目录；开启独立隔离请见版本管理页"), 12.5, bold: false, "B.InkMuted");
		_sharedNote.TextWrapping = TextWrapping.Wrap;
		_sharedNote.VerticalAlignment = VerticalAlignment.Center;
		_sharedNote.MaxWidth = 420.0;
		_sharedNote.Show(shown: false);
		_isolatedNote = Ui.Txt("", 12.5, bold: false, "B.InkMuted");
		_isolatedNote.TextWrapping = TextWrapping.Wrap;
		_isolatedNote.VerticalAlignment = VerticalAlignment.Center;
		_isolatedNote.MaxWidth = 420.0;
		_isolatedNote.Show(shown: false);
		_verBox.MinWidth = 200.0;
		_verBox.SelectionChanged += delegate
		{
			ApplyVersionSegs();
			if (_seg < 4) Run(LoadSegAsync, I18n.L("读取失败"));
		};

		SPanel rail = Ui.H(0.0);
		for (int i = 0; i < 5; i++)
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
		// 右侧：打开既有完整管理对话框（导入/检查更新/备份等不在本页重做）
		_more = Ui.Btn(I18n.L("更多管理"), BtnKind.Chip, delegate
		{
			Run(() => (_seg == 0) ? ModsDialog.ShowAsync(_inst, ContentVersion(0)) : SavesDialog.ShowAsync(_inst, ContentVersion(1)));
		});
		_more.IsEnabled = false;
		Grid bar = Ui.G(null, "Auto,*,Auto,Auto");
		bar.Add(new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = rail,
			HorizontalAlignment = HorizontalAlignment.Left
		}, 0);
		bar.Add(_sharedNote, 0, 1);
		bar.Add(_isolatedNote, 0, 1);
		bar.Add(_verBox.VCenter().M(12.0, 0.0, 0.0, 0.0), 0, 2);
		bar.Add(_more.VCenter().M(8.0, 0.0, 0.0, 0.0), 0, 3);

		Border card = Ui.Card(_rows, 0.0);
		card.Padding = new Thickness(0.0, 4.0, 0.0, 4.0);
		card.Margin = new Thickness(22.0, 0.0, 22.0, 16.0);
		card.VerticalAlignment = VerticalAlignment.Top;
		_listView = Ui.Scroll(card);

		Grid shell = Ui.G("Auto,Auto,*");
		// 壁纸下可读性（需求 1.2 审计）：页头标题 / 元信息 / 分段条旁的说明文字都在卡片外，有壁纸时套玻璃底板
		shell.Add(WallSafe.Plate(head, 8.0, 12.0, new Thickness(22.0, 16.0, 22.0, 12.0)), 0);
		shell.Add(WallSafe.Plate(bar, 6.0, 12.0, new Thickness(22.0, 0.0, 22.0, 12.0)), 1);
		shell.Add(_host, 2);
		TipCL.Presentation.SimpleLayoutHost.Bind(bar, "catalog.detail", _verBox, backBtn, _sharedNote, _isolatedNote);
		base.Content = shell;
		ShowSeg(0);
		Run(LoadVersionsAsync);
	}

	// 详情页始终读取自身实例；其他页面切换默认实例不会改变这里的目标。
	private async Task LoadVersionsAsync()
	{
		string? keep = SelectedVersion?.Id;
		var versions = await Api.CallAsync<List<VersionRowDto>>("get_version_rows", new { instance = _inst, include_hidden = false });
		if (versions == null) throw new InvalidOperationException(I18n.L("读取失败"));
		_vers.Clear();
		_vers.AddRange(versions);
		_versionsReady = true;
		_more.IsEnabled = true;
		if (_vers.Count == 0)
		{
			_verBox.Show(shown: false);
			ApplyVersionSegs();
			if (_seg < 4) await LoadSegAsync();
			return;
		}
		_verBox.Items.Clear();
		foreach (VersionRowDto r in _vers)
		{
			_verBox.Items.Add(string.IsNullOrEmpty(r.IsolationLabel) ? r.Id : (r.Id + " · " + r.IsolationLabel));
		}
		int idx = _vers.FindIndex((VersionRowDto r) => r.Id == keep);
		_verBox.SelectedIndex = (idx >= 0) ? idx : 0;
	}

	// 完全共享时只显示设置；部分隔离的版本仍可打开独立存档或模组。
	private void ApplyVersionSegs()
	{
		VersionRowDto? cur = SelectedVersion;
		bool shared = cur != null && cur.Isolation == "none";
		for (int i = 0; i < 4; i++)
		{
			_segBtns[i].Show(!shared);
		}
		_sharedNote.Show(shared);
		_isolatedNote.Text = cur?.IsolationLabel ?? "";
		_isolatedNote.Show(cur != null && !shared);
		if (shared && _seg < 4)
		{
			ShowSeg(4);
		}
	}

	private void ShowSeg(int k)
	{
		_seg = k;
		for (int i = 0; i < 5; i++)
		{
			_segBtns[i].IsChecked = i == k;
		}
		_more.Show(k < 2);
		if (k == 4)
		{
			VersionManagePage p = _settings ?? (_settings = new VersionManagePage { Folder = _inst });
			_host.Content = p;
			Run(async delegate
			{
				await p.EnsureLoadedAsync();
				p.OnShown();
			});
			return;
		}
		_host.Content = _listView;
		Run(LoadSegAsync, I18n.L("读取失败"));
	}

	private async Task LoadSegAsync()
	{
		int seg = _seg;
		if (!_versionsReady || seg >= ContentFolders.Length) return;
		int request = ++_contentRequest;
		string ver = ContentVersion(seg);
		_rows.Children.Clear();
		List<UIElement> rows = new List<UIElement>();
		if (seg == 0)
		{
			foreach (ModEntry m in (await Api.TryCallAsync("get_installed_mod_entries", new { instance = _inst, version = ver }, new List<ModEntry>())) ?? new List<ModEntry>())
			{
				string file = m.Filename;
				CheckBox sw = Ui.Switch(m.Enabled);
				sw.Checked += delegate
				{
					Run(() => Api.MutateAsync("enable_mod", new { instance = _inst, filename = file, version = ver }, I18n.L("启用模组失败")));
				};
				sw.Unchecked += delegate
				{
					Run(() => Api.MutateAsync("disable_mod", new { instance = _inst, filename = file, version = ver }, I18n.L("停用模组失败")));
				};
#if PREMIUM
				// premium：副行显示版本号（后端 ModEntry 无作者字段，作者无法显示）；compact 保持文件名
				string sub = string.Join(" · ", new[] { m.Version, file }.Where((string x) => !string.IsNullOrWhiteSpace(x)).Distinct());
				rows.Add(Row(string.IsNullOrWhiteSpace(m.Name) ? file : m.Name, sub, sw));
#else
				rows.Add(Row(string.IsNullOrWhiteSpace(m.Name) ? file : m.Name, file, sw));
#endif
			}
		}
		else if (seg == 1)
		{
			foreach (SaveRow s in (await Api.TryCallAsync("list_saves", new { instance = _inst, version = ver }, new List<SaveRow>())) ?? new List<SaveRow>())
			{
				string name = s.Name;
				rows.Add(Row(name, string.Join(" · ", new string[2] { s.Size, s.LastPlayed }.Where((string x) => !string.IsNullOrWhiteSpace(x))), Ui.Btn(I18n.L("打开"), BtnKind.Chip, delegate
				{
					Run(() => Api.CallAsync("open_save", new { instance = _inst, name, version = ver }));
				})));
			}
		}
		else
		{
			string kind = (seg == 2) ? "resourcepack" : "shader";
			foreach (string f in (await Api.TryCallAsync((seg == 2) ? "get_installed_resourcepacks" : "get_installed_shaders", new { instance = _inst, version = ver }, new List<string>())) ?? new List<string>())
			{
				string file = f;
				rows.Add(Row(file, null, Ui.Btn(I18n.L("删除"), BtnKind.Ghost, delegate
				{
					Run(async delegate
					{
						if (await Dlg.Confirm(I18n.L("删除"), file, I18n.L("删除"), I18n.L("取消"), danger: true))
						{
							await Api.CallAsync("delete_" + kind, new { instance = _inst, filename = file, version = ver });
							await LoadSegAsync();
						}
					}, I18n.L("删除失败"));
				})));
			}
		}
		if (seg != _seg || request != _contentRequest)
		{
			return;
		}
		_rows.Children.Clear();
		if (rows.Count == 0)
		{
			_rows.Children.Add(Ui.Empty("\ue80a", I18n.L("这里还是空的"), I18n.L("到「下载」页搜索安装")).M(0.0, 18.0, 0.0, 18.0));
			return;
		}
		for (int i = 0; i < rows.Count; i++)
		{
			if (i > 0 && rows[i] is Border b)
			{
				b.BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0);
			}
			_rows.Children.Add(rows[i]);
		}
	}

	// 白卡内一行：高 46，行间 B.RowLine 细线，悬停 B.RowHover（同 DownloadPage）
	private static Border Row(string name, string? sub, UIElement tail)
	{
		Grid g = Ui.G(null, "*,Auto");
		g.Add(Ui.V(1.0, Ui.Txt(name, 13.5, bold: true).Trim(), string.IsNullOrEmpty(sub) ? null : Ui.Txt(sub, 11.5, bold: false, "B.InkFaint").Trim()).VCenter(), 0);
		g.Add(((FrameworkElement)tail).VCenter().M(12.0, 0.0, 0.0, 0.0), 0, 1);
		Border row = new Border
		{
			MinHeight = 46.0,
			Padding = new Thickness(18.0, 4.0, 18.0, 4.0),
			Background = System.Windows.Media.Brushes.Transparent,
			Child = g
		};
		TipCL.Presentation.SimpleLayoutHost.Bind(row, "catalog.detail.row", (FrameworkElement)g.Children[0]);
		row.SetResourceReference(Border.BorderBrushProperty, "B.RowLine");
		row.MouseEnter += delegate
		{
			row.SetResourceReference(Border.BackgroundProperty, "B.RowHover");
		};
		row.MouseLeave += delegate
		{
			row.Background = System.Windows.Media.Brushes.Transparent;
		};
		return row;
	}
}
