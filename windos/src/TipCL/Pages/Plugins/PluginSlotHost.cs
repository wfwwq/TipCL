using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;

namespace TipCL.Pages.Plugins;

/// <summary>
/// PLUGIN-UI-EXT 按钮挂载点的界面宿主：页面里每个位置只放一个它（几行代码），按 slot 名从 <see cref="PluginUi"/> 快照里取
/// kind=action 的按钮渲染。插件停用/卸载 → plugins.ui_changed → 快照刷新 → 这里重建，按钮自然消失；没有按钮时整个控件折叠。
/// 点击走 plugins_action(plugin, id, context)，context 里自动带 slot / where；插件那边的异常留在插件进程里，这里只提示「插件动作失败」。
/// 菜单类 slot（menu.* / tray）不用控件，调用 <see cref="AppendMenu"/> 往现有菜单里追加。
/// slot 名与 Core 的 PluginSlots 一致（界面层按约定不对 Core 类型做编译期依赖，所以这里抄一份）。
/// </summary>
public class PluginSlotHost : WrapPanel
{
	public const string TitleBar = "titlebar";
	public const string LaunchActions = "launch.actions";
	public const string LibraryToolbar = "library.toolbar";
	public const string LibraryCard = "library.card";
	public const string InstanceToolbar = "instance.toolbar";
	public const string DownloadToolbar = "download.toolbar";
	public const string PluginsToolbar = "plugins.toolbar";
	public const string SettingsToolbar = "settings.toolbar";
	public const string SavesToolbar = "saves.toolbar";
	public const string SavesWorldRow = "saves.world.row";
	public const string AiInput = "ai.input";
	public const string MenuLibraryCard = "menu.library.card";
	public const string MenuPluginsCard = "menu.plugins.card";
	public const string MenuWorld = "menu.world";
	public const string Tray = "tray";
	/// <summary>布局编辑器里用户自己拖进页面的插件按钮（块 id = plugin:&lt;plugin&gt;:button:&lt;id&gt;），点击时 context.slot = layout。</summary>
	public const string Layout = "layout";

	/// <summary>插件按钮能不能被用户拖进自定义布局：spec.layout 默认 true，插件可写 layout:false 关掉。</summary>
	public static bool IsLayoutable(UiContribution c)
	{
		return J.Bool(c.Spec, "layout", def: true);
	}

	/// <summary>布局编辑器「添加」抽屉里可选的全部插件按钮（不分 slot，同一插件同一 id 只列一次）。</summary>
	public static List<UiContribution> LayoutButtons()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		return PluginUi.OfKind("action").Where((UiContribution c) => IsVisible(c) && IsLayoutable(c) && seen.Add(c.Plugin + "\n" + c.Id)).ToList();
	}

	private const string DefaultGlyph = "\uea86";

	private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["launch"] = LaunchActions,
		["instance"] = InstanceToolbar,
		["title"] = TitleBar,
		["titleBar"] = TitleBar,
	};

	private readonly Func<Dictionary<string, object?>> _context;

	private readonly bool _iconOnly;

	private bool _subscribed;

	/// <summary>规范后的 slot 名。</summary>
	public string Slot { get; }

	/// <param name="slot">挂载点（老的 where 值也认：launch / instance）。</param>
	/// <param name="context">点击时给插件的上下文（实例名等），每次点击现取。</param>
	/// <param name="iconOnly">只显示图标（标题栏这种窄位置），文字进 tooltip。</param>
	public PluginSlotHost(string slot, Func<Dictionary<string, object?>>? context = null, bool iconOnly = false)
	{
		Slot = Normalize(slot);
		_context = context ?? (() => new Dictionary<string, object?>());
		_iconOnly = iconOnly;
		base.Orientation = Orientation.Horizontal;
		base.VerticalAlignment = VerticalAlignment.Center;
		// 列表卡片会反复创建/回收：订阅跟着可视树走，免得旧卡片被静态事件拽住
		base.Loaded += delegate
		{
			if (!_subscribed)
			{
				_subscribed = true;
				PluginUi.Changed += OnChanged;
			}
			Rebuild();
		};
		base.Unloaded += delegate
		{
			if (_subscribed)
			{
				_subscribed = false;
				PluginUi.Changed -= OnChanged;
			}
		};
		Rebuild();
	}

	public static string Normalize(string? slot)
	{
		string s = (slot ?? "").Trim();
		return Aliases.TryGetValue(s, out string? to) ? to : s;
	}

	/// <summary>按钮的挂载点：spec.slot，没有就用老字段 where。</summary>
	public static string SlotOf(UiContribution c)
	{
		string s = J.Str(c.Spec, "slot");
		return Normalize(s.Length > 0 ? s : c.Where);
	}

	public static bool IsVisible(UiContribution c)
	{
		return J.Bool(c.Spec, "visible", def: true);
	}

	public static bool IsEnabled(UiContribution c)
	{
		return J.Bool(c.Spec, "enabled", def: true);
	}

	/// <summary>某个 slot 上要显示的按钮（已按 order 排序，去掉 visible:false）。</summary>
	public static List<UiContribution> ButtonsFor(string slot)
	{
		string s = Normalize(slot);
		return PluginUi.OfKind("action").Where((UiContribution c) => IsVisible(c) && SlotOf(c) == s).ToList();
	}

	/// <summary>tooltip：插件写的 tooltip 优先，再附上「插件：xxx」，让用户知道按钮从哪来。</summary>
	public static string TooltipOf(UiContribution c, bool withLabel)
	{
		string tip = J.Str(c.Spec, "tooltip");
		string from = I18n.L("插件：{0}", PluginUi.PluginName(c.Plugin));
		List<string> parts = new List<string>();
		if (withLabel)
		{
			parts.Add(c.Label);
		}
		if (tip.Length > 0)
		{
			parts.Add(tip);
		}
		parts.Add(from);
		return string.Join("\n", parts);
	}

	private static string GlyphOf(UiContribution c)
	{
		string icon = c.Icon.Length > 0 ? c.Icon : J.Str(c.Spec, "icon");
		return (icon.Length > 0 && icon.Length <= 2) ? icon : DefaultGlyph;
	}

	private static string TextOf(UiContribution c)
	{
		string badge = J.Str(c.Spec, "badge");
		return badge.Length > 0 ? c.Label + "  " + badge : c.Label;
	}

	/// <summary>点击：发 plugins_action，context 里补 slot / where（老插件读 where）。</summary>
	public static void Invoke(UiContribution c, string slot, Func<Dictionary<string, object?>>? context)
	{
		Dictionary<string, object?> ctx;
		try
		{
			ctx = context?.Invoke() ?? new Dictionary<string, object?>();
		}
		catch (Exception ex)
		{
			Smoke.Note("plugins", ex.ToString());
			ctx = new Dictionary<string, object?>();
		}
		string s = Normalize(slot);
		ctx["slot"] = s;
		if (!ctx.ContainsKey("where"))
		{
			ctx["where"] = s;
		}
		PageBase.Run(async delegate
		{
			await AppServices.Client.CallAsync("plugins_action", new
			{
				plugin = c.Plugin,
				id = c.Id,
				context = ctx
			});
		}, I18n.L("插件动作失败"));
	}

	/// <summary>单个按钮（布局编辑器的「插件按钮」组件也用它）。</summary>
	public static Button CreateButton(UiContribution c, string slot, Func<Dictionary<string, object?>>? context, bool iconOnly = false)
	{
		UiContribution cc = c;
		Button b = iconOnly
			? Ui.IconBtn(GlyphOf(cc), TooltipOf(cc, withLabel: true))
			: Ui.Btn(TextOf(cc), BtnKind.Chip, null, GlyphOf(cc));
		if (!iconOnly)
		{
			b.ToolTip = TooltipOf(cc, withLabel: false);
		}
		b.IsEnabled = IsEnabled(cc);
		ToolTipService.SetShowOnDisabled(b, true);
		b.Click += delegate
		{
			Invoke(cc, slot, context);
		};
		return b;
	}

	/// <summary>
	/// 菜单类 slot：往 <paramref name="menu"/> 末尾追加本 slot 的插件菜单项（前面加一条分隔线）。
	/// 建议在菜单 Opened 时调用，每次先用 <see cref="RemoveMenu"/> 清掉上一次追加的项。返回追加了几项。
	/// </summary>
	public static int AppendMenu(ItemsControl menu, string slot, Func<Dictionary<string, object?>>? context)
	{
		RemoveMenu(menu);
		List<UiContribution> list = ButtonsFor(slot);
		if (list.Count == 0)
		{
			return 0;
		}
		if (menu.Items.Count > 0)
		{
			menu.Items.Add(new Separator { Tag = MenuTag });
		}
		foreach (UiContribution c in list)
		{
			UiContribution cc = c;
			MenuItem mi = new MenuItem
			{
				Header = TextOf(cc),
				ToolTip = TooltipOf(cc, withLabel: false),
				IsEnabled = IsEnabled(cc),
				Icon = new TextBlock { Text = GlyphOf(cc), FontFamily = Ui.GlyphFont },
				Tag = MenuTag
			};
			mi.Click += delegate
			{
				Invoke(cc, slot, context);
			};
			menu.Items.Add(mi);
		}
		return list.Count;
	}

	/// <summary>撤掉 <see cref="AppendMenu"/> 追加过的项。</summary>
	public static void RemoveMenu(ItemsControl menu)
	{
		for (int i = menu.Items.Count - 1; i >= 0; i--)
		{
			if (menu.Items[i] is FrameworkElement fe && ReferenceEquals(fe.Tag, MenuTag))
			{
				menu.Items.RemoveAt(i);
			}
		}
	}

	private static readonly object MenuTag = new object();

	private void OnChanged()
	{
		base.Dispatcher.BeginInvoke((Action)Rebuild);
	}

	private void Rebuild()
	{
		base.Children.Clear();
		foreach (UiContribution c in ButtonsFor(Slot))
		{
			Button b = CreateButton(c, Slot, _context, _iconOnly);
			b.Margin = _iconOnly ? new Thickness(2.0, 0.0, 2.0, 0.0) : new Thickness(0.0, 0.0, 6.0, 0.0);
			base.Children.Add(b);
		}
		base.Visibility = (base.Children.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
	}
}
