// PLUGIN-UI-EXT 按钮挂载点宿主（Linux/macOS 版）—— 与 Windows 版 windos/src/TipCL/Pages/Plugins/PluginSlotHost.cs 同名同语义：
//   · 每个页面位置只插一个 PluginSlotHost(slot, context)，它自己按 PluginRuntime.ActionsForSlot(slot) 渲染按钮；
//   · 插件启停 / 卸载 / 运行时 ui.actions.* 增删改时自动重画（订阅随可视树挂上 / 摘下，不被静态事件拽住）；
//   · 点击只发 ui.action 定向通知（不等插件返回），context 现取、补 slot / where；异常留在插件进程里；
//   · 菜单类 slot（menu.* / tray）用 AppendMenu 追加 MenuItem。
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Plugins;

public class PluginSlotHost : WrapPanel
{
    private const string DefaultGlyph = "✦";

    private readonly Func<PyDict> _context;

    private readonly bool _iconOnly;

    private bool _subscribed;

    /// <summary>规范后的 slot 名。</summary>
    public string Slot { get; }

    /// <param name="slot">挂载点（PluginSlots.* 常量；老名字 launch / instance 也认）。</param>
    /// <param name="context">点击时给插件的上下文（实例名等），每次点击现取。</param>
    /// <param name="iconOnly">只显示图标（标题栏这种窄位置），文字进 tooltip。</param>
    public PluginSlotHost(string slot, Func<PyDict>? context = null, bool iconOnly = false)
    {
        Slot = PluginSlots.Normalize(slot);
        _context = context ?? (() => new PyDict());
        _iconOnly = iconOnly;
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        AttachedToVisualTree += delegate
        {
            if (!_subscribed)
            {
                _subscribed = true;
                PluginFacade.ActionsChanged += OnChanged;
            }
            Rebuild();
        };
        DetachedFromVisualTree += delegate
        {
            if (_subscribed)
            {
                _subscribed = false;
                PluginFacade.ActionsChanged -= OnChanged;
            }
        };
        Rebuild();
    }

    /// <summary>某个 slot 上要显示的按钮行（{plugin, kind, id, spec}，已按 order 排序、去掉 visible:false）。</summary>
    public static List<PyDict> ButtonsFor(string slot)
    {
        try
        {
            return PluginFacade.ActionsForSlot(PluginSlots.Normalize(slot));
        }
        catch (Exception ex)
        {
            AppLog.Warn("插件按钮读取失败: " + ex.Message); // i18n:ignore 日志
            return new List<PyDict>();
        }
    }

    private static PyDict SpecOf(PyDict row) => row.Get("spec") as PyDict ?? new PyDict();

    private static string LabelOf(PyDict row)
    {
        string label = Py.Strip(Py.S(SpecOf(row).Get("label")));
        return label.Length > 0 ? label : Py.S(row.Get("id"));
    }

    private static string TextOf(PyDict row)
    {
        string badge = Py.S(SpecOf(row).Get("badge"));
        return badge.Length > 0 ? LabelOf(row) + "  " + badge : LabelOf(row);
    }

    private static string GlyphOf(PyDict row)
    {
        string icon = Py.S(SpecOf(row).Get("icon"));
        // 单个字形才当图标用；图片路径 / 长串在这一版退回默认字形
        return (icon.Length > 0 && icon.Length <= 2) ? icon : DefaultGlyph;
    }

    private static bool IsEnabled(PyDict row) => !(SpecOf(row).Get("enabled") is bool b) || b;

    private static string PluginName(string plugin)
    {
        string name = PluginFacade.Info(plugin)?.Manifest?.Name ?? "";
        return name.Length > 0 ? name : plugin;
    }

    /// <summary>tooltip：插件写的 tooltip 优先，再附上「插件：xxx」，让用户知道按钮从哪来。</summary>
    public static string TooltipOf(PyDict row, bool withLabel)
    {
        List<string> parts = new List<string>();
        if (withLabel)
        {
            parts.Add(LabelOf(row));
        }
        string tip = Py.S(SpecOf(row).Get("tooltip"));
        if (tip.Length > 0)
        {
            parts.Add(tip);
        }
        parts.Add(I18nCore.Tr("插件：{name}").Replace("{name}", PluginName(Py.S(row.Get("plugin")))));
        return string.Join("\n", parts);
    }

    /// <summary>点击：发 ui.action 定向通知，context 里补 slot / where（老插件读 where）。</summary>
    public static void Invoke(PyDict row, string slot, Func<PyDict>? context)
    {
        PyDict ctx;
        try
        {
            ctx = context?.Invoke() ?? new PyDict();
        }
        catch (Exception ex)
        {
            AppLog.Warn("插件按钮上下文取值失败: " + ex.Message); // i18n:ignore 日志
            ctx = new PyDict();
        }
        string s = PluginSlots.Normalize(slot);
        ctx["slot"] = s;
        if (!ctx.ContainsKey("where"))
        {
            ctx["where"] = s;
        }
        try
        {
            PluginFacade.DispatchAction(Py.S(row.Get("plugin")), Py.S(row.Get("id")), s, ctx);
        }
        catch (Exception ex)
        {
            AppLog.Warn("插件按钮点击转发失败: " + ex.Message); // i18n:ignore 日志
        }
    }

    /// <summary>单个按钮（布局编辑器的「插件按钮」组件也用它）。</summary>
    public static Button CreateButton(PyDict row, string slot, Func<PyDict>? context, bool iconOnly = false)
    {
        PyDict r = row;
        Button b = iconOnly
            ? U.IconBtn(GlyphOf(r), TooltipOf(r, withLabel: true))
            : U.Btn(TextOf(r), BtnKind.Chip, null, GlyphOf(r));
        if (!iconOnly)
        {
            b.Tip(TooltipOf(r, withLabel: false));
        }
        b.Name = "PluginSlot_" + Py.S(r.Get("plugin")) + "_" + Py.S(r.Get("id"));
        b.IsEnabled = IsEnabled(r);
        b.Click += delegate { Invoke(r, slot, context); };
        return b;
    }

    private static readonly object MenuTag = new object();

    /// <summary>
    /// 菜单类 slot：往 <paramref name="menu"/> 末尾追加本 slot 的插件菜单项（前面加一条分隔线）。
    /// 建议在菜单打开时调用；每次会先撤掉上一次追加的项。返回追加了几项。
    /// </summary>
    public static int AppendMenu(ItemsControl menu, string slot, Func<PyDict>? context)
    {
        RemoveMenu(menu);
        List<PyDict> list = ButtonsFor(slot);
        if (list.Count == 0)
        {
            return 0;
        }
        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator { Tag = MenuTag });
        }
        foreach (PyDict row in list)
        {
            PyDict r = row;
            MenuItem mi = new MenuItem
            {
                Header = U.H(6, U.Txt(GlyphOf(r), 13), U.Txt(TextOf(r))),
                IsEnabled = IsEnabled(r),
                Tag = MenuTag,
            };
            mi.Tip(TooltipOf(r, withLabel: false));
            mi.Click += delegate { Invoke(r, slot, context); };
            menu.Items.Add(mi);
        }
        return list.Count;
    }

    /// <summary>撤掉 <see cref="AppendMenu"/> 追加过的项。</summary>
    public static void RemoveMenu(ItemsControl menu)
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is Control c && ReferenceEquals(c.Tag, MenuTag))
            {
                menu.Items.RemoveAt(i);
            }
        }
    }

    private void OnChanged(string _)
    {
        Dispatcher.UIThread.Post(Rebuild);
    }

    private void Rebuild()
    {
        Children.Clear();
        foreach (PyDict row in ButtonsFor(Slot))
        {
            Button b = CreateButton(row, Slot, _context, _iconOnly);
            b.Margin = _iconOnly ? new Thickness(2, 0, 2, 0) : new Thickness(0, 0, 6, 0);
            Children.Add(b);
        }
        IsVisible = Children.Count > 0;
    }
}
