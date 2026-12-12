using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TipCL.Services;
using TipCL.Core.Plugins;

namespace TipCL.Pages.Plugins;

/// <summary>
/// 顶部页签「扩展」：官方扩展 / 已安装 / 扩展市场；开发者、扩展设置（市场源等）收在右上 ⋯ 菜单。
/// 扩展设置是本页里的子视图（不是对话框：自定义设置页是 WebView，放进对话层会被 airspace 挡住）。
/// </summary>
public sealed partial class PluginsPage : PageBase
{
	private enum Tab
	{
		Packs,
		Installed,
		Market,
		Dev
	}

	private readonly ToggleButton _tPacks;

	private readonly ToggleButton _tInstalled;

	private readonly ToggleButton _tMarket;

	private readonly ContentControl _body = new ContentControl
	{
		Focusable = false
	};

	private Tab _tab;

	private bool _subView;

	private readonly UIElement _installedView;

	private readonly Dictionary<string, string> _taskPlugin = new Dictionary<string, string>();

	public override string Title => I18n.L("扩展系统");

	public PluginsPage()
	{
		_tPacks = TabBtn(I18n.L("官方扩展"), Tab.Packs);
		_tInstalled = TabBtn(I18n.L("已安装"), Tab.Installed);
		_tMarket = TabBtn(I18n.L("扩展市场"), Tab.Market);
		Button more = Ui.IconBtn("\ue712", I18n.L("更多"));
		ContextMenu menu = new ContextMenu();
		AddItem(menu, I18n.L("刷新"), "\ue72c", delegate
		{
			PageBase.Run(ReloadAllAsync, I18n.L("刷新失败"));
		});
		if (ExtensionPacks.IsEnabled(ExtensionPacks.DevTools)) AddItem(menu, I18n.L("开发者"), "\uebe8", delegate
		{
			SelectTab(Tab.Dev);
		});
		AddItem(menu, I18n.L("扩展设置"), "\ue713", delegate
		{
			ShowSubView(I18n.L("扩展设置"), PageBase.ScrollBody(PluginSettingsCard.Build()));
		});
		more.ContextMenu = menu;
		more.Click += delegate
		{
			menu.PlacementTarget = more;
			menu.IsOpen = true;
		};
		Grid head = Ui.G(null, "*,Auto");
		head.Margin = new Thickness(22.0, 16.0, 22.0, 12.0);
		head.Add(new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = Ui.H(0.0, _tPacks, _tInstalled, _tMarket),
			HorizontalAlignment = HorizontalAlignment.Left
		}, 0);
		head.Add(Ui.H(6.0, new PluginSlotHost(PluginSlotHost.PluginsToolbar, () => new Dictionary<string, object?> { ["tab"] = _tab.ToString().ToLowerInvariant() }), Ui.Btn(I18n.L("从文件安装"), BtnKind.Normal, delegate
		{
			string path = Dlg.PickFile(I18n.L("扩展包") + " (*.zip;*.tipclx)|*.zip;*.tipclx", I18n.L("选择扩展包"));
			if (path?.EndsWith(".tipclx", StringComparison.OrdinalIgnoreCase) == true)
				PageBase.Run(() => InstallPackAsync(path), I18n.L("安装失败"));
			else if (path != null)
			{
				PageBase.Run(() => InstallLocalAsync(path, dev: false, null), I18n.L("安装失败"));
			}
		}), more).VCenter(), 0, 1);
		// 扩展页整体改区块宿主:页签栏 / 内容两块,右键即可拖。
		BlockHost host = new BlockHost("plugins", new List<BlockSpec>
		{
			new BlockSpec
			{
				Id = "tabs",
				Title = I18n.L("页签"),
				Content = head,
				MinCols = 4
			},
			new BlockSpec
			{
				Id = "content",
				Title = I18n.L("内容"),
				Content = _body,
				// 内容自带滚动(已安装列表 / 市场):网格里占满剩余高度,且至少半宽,
				// 否则扩展卡片网格会被缩成一条细线(录屏 1:06–1:16)
				Fill = true,
				MinCols = 6
			}
		});
		base.Content = host;
		_installedHost = new UniformGrid
		{
			Columns = 3,
			Margin = new Thickness(15.0, 0.0, 15.0, 16.0)
		};
		_installedView = Ui.Scroll(_installedHost);
		_marketHost = Ui.V(10.0);
		BuildMarketChrome();
		if (ExtensionPacks.IsEnabled(ExtensionPacks.DevTools)) BuildDev();
		HookDrop();
		SelectTab(Tab.Packs);
	}

	/// <summary>把扩展 zip 或文件夹拖进扩展页 = 本地安装。</summary>
	private void HookDrop()
	{
		base.AllowDrop = true;
		base.PreviewDragOver += delegate(object _, DragEventArgs e)
		{
			if (e.Data.GetDataPresent(DataFormats.FileDrop))
			{
				e.Effects = DragDropEffects.Copy;
				e.Handled = true;
			}
		};
		base.PreviewDrop += delegate(object _, DragEventArgs e)
		{
			if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths) || paths.Length == 0)
			{
				return;
			}
			string path = paths[0];
			if (path.EndsWith(".tipclx", StringComparison.OrdinalIgnoreCase))
			{
				e.Handled = true;
				PageBase.Run(() => InstallPackAsync(path), I18n.L("安装失败"));
				return;
			}
			bool zip = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tipcl", StringComparison.OrdinalIgnoreCase);
			if (zip || Directory.Exists(path))
			{
				e.Handled = true;
				PageBase.Run(() => InstallLocalAsync(path, dev: false, null), I18n.L("安装失败"));
			}
		};
	}

	private ToggleButton TabBtn(string text, Tab tab)
	{
		ToggleButton b = new ToggleButton
		{
			Content = text,
			Style = Ui.S("Seg.Item")
		};
		b.Click += delegate
		{
			SelectTab(tab);
		};
		return b;
	}

	private void SelectTab(Tab tab)
	{
		if (tab == Tab.Dev && !ExtensionPacks.IsEnabled(ExtensionPacks.DevTools)) tab = Tab.Packs;
		_tab = tab;
		_tPacks.IsChecked = tab == Tab.Packs;
		_subView = false;
		_tInstalled.IsChecked = tab == Tab.Installed;
		_tMarket.IsChecked = tab == Tab.Market;
		DisposeSubView();
		switch (tab)
		{
		case Tab.Packs:
			ShowPacks();
			break;
		case Tab.Installed:
			_body.Content = _installedView;
			break;
		case Tab.Market:
			_body.Content = _marketView;
			if (!_marketLoaded && AppServices.Ready)
			{
				PageBase.Run(() => LoadMarketAsync(refresh: false), I18n.L("扩展市场加载失败"));
			}
			else RenderMarket();
			break;
		case Tab.Dev:
			_body.Content = _devView;
			if (AppServices.Ready)
			{
				PageBase.Run(LoadDevAsync, I18n.L("读取失败"));
			}
			break;
		}
	}

	/// <summary>给外部用：直接打开某个标签（比如设置页里的「模型供应商」入口）。</summary>
	public void ShowTab(string name)
	{
		SelectTab(name switch
		{
			"packs" => Tab.Packs,
			"market" => Tab.Market,
			"dev" => Tab.Dev,
			_ => Tab.Installed,
		});
	}

	protected override async Task LoadAsync()
	{
		await LoadInstalledAsync();
		if (_tab == Tab.Packs) ShowPacks();
		else if (_tab == Tab.Market)
		{
			await LoadMarketAsync(refresh: false);
		}
		else if (_tab == Tab.Dev)
		{
			await LoadDevAsync();
		}
	}

	private async Task ReloadAllAsync()
	{
		await PluginUi.RefreshAsync();
		await LoadInstalledAsync();
		if (_tab == Tab.Packs) ShowPacks();
		else if (_tab == Tab.Market)
		{
			await LoadMarketAsync(refresh: true);
		}
		else if (_tab == Tab.Dev)
		{
			await LoadDevAsync();
		}
	}

	/// <summary>设置里改了加速镜像后强刷市场缓存（忽略 10 分钟 TTL）。</summary>
	internal void RefreshMarketSoon()
	{
		if (_tab == Tab.Market)
		{
			PageBase.Run(async delegate
			{
				await LoadMarketAsync(refresh: true);
			}, I18n.L("刷新失败"));
		}
	}

	/// <summary>dev-shot 专用：渲染「⋯ → 扩展设置」子视图（Context menus 是独立弹层，离屏截图拍不到）。</summary>
	internal void ShowSettingsSubViewForDevShot()
	{
		ShowSubView(I18n.L("扩展设置"), PageBase.ScrollBody(PluginSettingsCard.Build()));
	}

	public override void OnEvent(BridgeEvent ev)
	{
		switch (ev.Event)
		{
		case "plugins.changed":
			PageBase.Run(async delegate
			{
				await LoadInstalledAsync();
				if (_marketLoaded)
				{
					await LoadMarketAsync(refresh: false);
				}
			});
			break;
		case "progress":
		case "task_added":
			if (_taskPlugin.TryGetValue(ev.TaskId, out string plugin))
			{
				SyncProgress(plugin, ev.TaskId);
			}
			break;
		case "finished":
			if (_taskPlugin.TryGetValue(ev.TaskId, out string plugin2))
			{
				_taskPlugin.Remove(ev.TaskId);
				SyncProgress(plugin2, ev.TaskId, done: true);
				PageBase.Run(async delegate
				{
					await PluginUi.RefreshAsync();
					await LoadInstalledAsync();
					if (_marketLoaded)
					{
						await LoadMarketAsync(refresh: false);
					}
				});
			}
			break;
		}
	}

	/// <summary>启动一个扩展后台任务（安装 / 更新 / 本地安装），把任务和扩展对上，好在卡片上显示进度。</summary>
	private async Task StartPluginTaskAsync(string method, object args, string plugin, FrameworkElement? source)
	{
		JsonElement r = await PageBase.Api.CallAsync(method, args);
		string taskId = J.TaskId(r);
		if (taskId.Length > 0)
		{
			_taskPlugin[taskId] = plugin;
			SyncProgress(plugin, taskId);
			if (source != null)
			{
				PageBase.Win?.FlyToTasks(source, I18n.L("已加入队列"));
			}
		}
		else if (J.TryGet(r, "error", out JsonElement err) && err.ValueKind == JsonValueKind.String)
		{
			PageBase.Toast(I18n.L("操作失败"), err.GetString() ?? "", ToastKind.Error);
		}
		else
		{
			await PluginUi.RefreshAsync();
			await LoadInstalledAsync();
		}
	}

	private static string PluginDataDir(string id)
	{
		string root;
		try
		{
			root = BridgeHost.FindRoot();
		}
		catch
		{
			root = AppContext.BaseDirectory;
		}
		return Path.Combine(root, "plugin-data", id);
	}

	internal static void OpenFolder(string path)
	{
		try
		{
			Directory.CreateDirectory(path);
			Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"")
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			PageBase.Toast(I18n.L("打不开文件夹"), ex.Message, ToastKind.Warning);
		}
	}

	/// <summary>页面内子视图（扩展设置）：顶部带返回。</summary>
	private void ShowSubView(string title, UIElement content, UIElement? right = null)
	{
		DisposeSubView();
		_subView = true;
		Button back = Ui.IconBtn("\ue76b", I18n.L("返回"), delegate
		{
			SelectTab(_tab);
		});
		Grid head = Ui.G(null, "Auto,*,Auto");
		head.Add(back.VCenter(), 0);
		head.Add(Ui.H2(title).VCenter().M(6.0, 0.0, 0.0, 0.0), 0, 1);
		if (right != null)
		{
			head.Add(right, 0, 2);
		}
		head.Margin = new Thickness(18.0, 12.0, 22.0, 8.0);
		Grid g = Ui.G("Auto,*");
		g.Add(head, 0);
		g.Add(content, 1);
		_body.Content = g;
	}

	private PluginWebView? _subWeb;

	private void DisposeSubView()
	{
		_subWeb?.Dispose();
		_subWeb = null;
	}

	public override void OnHidden()
	{
		// 离开扩展页时关掉自定义设置页的浏览器（设置页不需要常驻）
		if (_subView && _subWeb != null)
		{
			SelectTab(_tab);
		}
	}
}
