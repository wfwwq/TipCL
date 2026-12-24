// PLUGIN-UI-EXT 扩展设置的原生渲染（Linux/macOS 版，不是 WebView）—— 与 Windows 版
// windos/src/TipCL/Pages/Plugins/PluginSettingsForm.cs 同一套字段语义：
//   扩展用 ctx.settings.section / page 声明 schema，宿主在这里画成表单，值经 PluginRuntime.SaveSettings 交给 Core 校验、持久化、通知扩展。
//   两处共用：设置页「扩展设置」导航（BuildSettingsView）、扩展卡片「⋯ → 扩展设置」窗口（ShowWindowAsync）。
//   保存策略：开关 / 下拉 / 滑块改了就存，文本 / 数字 / 密码失焦或回车时存；Core 拒绝时就地提示并回滚到旧值。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;
using UiF = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Plugins;

public static class PluginSettingsForm
{
    private static PyDict Dict(object? o) => o as PyDict ?? new PyDict();

    private static IEnumerable<PyDict> Items(object? o) => Py.ListOr(o).OfType<PyDict>();

    private static string Text(object? v)
    {
        return v switch
        {
            null => "",
            bool b => b ? "true" : "false",
            double d => d.ToString("0.################", CultureInfo.InvariantCulture),
            float f => ((double)f).ToString("0.################", CultureInfo.InvariantCulture),
            _ => Py.S(v),
        };
    }

    private static TextBlock Wrapped(TextBlock t)
    {
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>保存一个值（后台线程，SecretStore 可能要调 secret-tool）；失败提示并在 UI 线程上调 <paramref name="revert"/>。</summary>
    private static void Save(string plugin, string key, object? value, Action? revert = null)
    {
        _ = Task.Run(() =>
        {
            try
            {
                PluginFacade.SaveSettings(plugin, PyDict.Of(key, value));
            }
            catch (Exception ex)
            {
                ToastHost.Show(I18nCore.Tr("设置没有保存"), ex.Message, ToastKind.Warning);
                if (revert != null)
                {
                    Dispatcher.UIThread.Post(revert);
                }
            }
        });
    }

    /// <summary>一组字段 → 表单行。<paramref name="section"/> 是 button 点击时带给扩展的分组 id（独立窗口为 "main"）。</summary>
    public static StackPanel Fields(string plugin, string section, IEnumerable<PyDict> fields, PyDict values)
    {
        StackPanel rows = U.V(4);
        foreach (PyDict f in fields)
        {
            try
            {
                Control? row = Row(plugin, section, f, values);
                if (row != null)
                {
                    rows.Children.Add(row);
                }
            }
            catch (Exception ex)
            {
                // 扩展给的 schema 再怪也只坏一行，不拖垮整个设置页
                AppLog.Warn("扩展设置项渲染失败: " + ex); // i18n:ignore 日志
                rows.Children.Add(Wrapped(U.Muted(I18nCore.Tr("这一项显示不了：{error}").Replace("{error}", ex.Message))));
            }
        }
        return rows;
    }

    private static Control? Row(string plugin, string section, PyDict f, PyDict values)
    {
        string type = Py.S(f.Get("type"));
        if (type.Length == 0)
        {
            type = "text";
        }
        string key = Py.S(f.Get("key"));
        string label = Py.S(f.Get("label"));
        if (label.Length == 0)
        {
            label = key;
        }
        string desc = Py.S(f.Get("description"));
        bool disabled = Py.Truthy(f.Get("disabled"));
        object? cur = values.ContainsKey(key) ? values.Get(key) : null;
        if (cur == null)
        {
            cur = f.Get("default");
        }
        if (type == "slider" && Py.Truthy(f.Get("integer")) && PluginInteger.NeedsTextSlider(f.Get("min"), f.Get("max"), cur))
            type = "number";
        Control control;
        switch (type)
        {
            case "label":
                return Wrapped(U.Muted(desc.Length > 0 ? (label.Length > 0 ? label + "\n" + desc : desc) : label));
            case "switch":
            {
                CheckBox sw = U.Switch(cur is bool on && on);
                bool reverting = false;
                sw.IsCheckedChanged += delegate
                {
                    if (reverting)
                    {
                        return;
                    }
                    bool v = sw.IsChecked == true;
                    Save(plugin, key, v, delegate
                    {
                        reverting = true;
                        sw.IsChecked = !v;
                        reverting = false;
                    });
                };
                control = sw;
                break;
            }
            case "select":
            {
                List<PyDict> opts = Items(f.Get("options")).ToList();
                List<string> labels = opts.Select(o =>
                {
                    string l = Py.S(o.Get("label"));
                    return l.Length > 0 ? l : Text(o.Get("value"));
                }).ToList();
                string currentKey = PluginSettingsSchema.ValueKey(cur);
                int idx = opts.FindIndex(o => PluginSettingsSchema.ValueKey(o.Get("value")) == currentKey);
                ComboBox combo = UiF.Combo(labels, width: 260);
                combo.SelectedIndex = idx;
                int last = combo.SelectedIndex;
                bool reverting = false;
                combo.SelectionChanged += delegate
                {
                    int i = combo.SelectedIndex;
                    if (reverting || i < 0 || i >= opts.Count || i == last)
                    {
                        return;
                    }
                    int prev = last;
                    last = i;
                    Save(plugin, key, opts[i].Get("value"), delegate
                    {
                        reverting = true;
                        combo.SelectedIndex = prev;
                        last = prev;
                        reverting = false;
                    });
                };
                control = combo;
                break;
            }
            case "slider":
            {
                double min = Py.FloatOr(f.Get("min"), 0);
                double max = Py.FloatOr(f.Get("max"), 100);
                bool integer = Py.Truthy(f.Get("integer"));
                double step = Py.FloatOr(f.Get("step"), integer ? 1 : (max - min) / 100);
                Slider s = new Slider
                {
                    Minimum = min,
                    Maximum = max,
                    SmallChange = step,
                    LargeChange = step * 10,
                    TickFrequency = step,
                    IsSnapToTickEnabled = step > 0,
                    Value = Py.FloatOr(cur, min),
                    Width = 220,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                string Fmt(double d) => integer ? Math.Round(d).ToString(CultureInfo.InvariantCulture) : d.ToString("0.##", CultureInfo.InvariantCulture);
                TextBlock val = U.Small(Fmt(s.Value));
                double saved = s.Value;
                bool reverting = false;
                // 拖动时只更新数字，停下 400ms 再存（不为每一格发一次保存）
                DispatcherTimer debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                debounce.Tick += delegate
                {
                    debounce.Stop();
                    if (Math.Abs(s.Value - saved) < 1e-9)
                    {
                        return;
                    }
                    double prev = saved;
                    saved = s.Value;
                    Save(plugin, key, integer ? (object)(long)Math.Round(s.Value) : s.Value, delegate
                    {
                        reverting = true;
                        saved = prev;
                        s.Value = prev;
                        reverting = false;
                    });
                };
                s.PropertyChanged += (_, e) =>
                {
                    if (e.Property != Slider.ValueProperty)
                    {
                        return;
                    }
                    val.Text = Fmt(s.Value);
                    if (!reverting)
                    {
                        debounce.Stop();
                        debounce.Start();
                    }
                };
                control = U.H(8, s, val.VCenter());
                break;
            }
            case "button":
            {
                string buttonText = Py.S(f.Get("buttonText"));
                Button b = U.Btn(buttonText.Length > 0 ? buttonText : label, BtnKind.Chip);
                b.Click += delegate
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            PluginFacade.InvokeSettingsButton(plugin, key, section);
                        }
                        catch (Exception ex)
                        {
                            ToastHost.Show(I18nCore.Tr("扩展动作失败"), ex.Message, ToastKind.Warning);
                        }
                    });
                };
                control = b;
                if (buttonText.Length == 0)
                {
                    // 按钮自己就写着 label，左侧不再重复
                    label = "";
                }
                break;
            }
            case "password":
            {
                bool isSet = Text(cur) == PluginSettingsSchema.RedactedMark;
                TextBox pb = U.Input(isSet ? I18nCore.Tr("已设置，留空不修改") : Py.S(f.Get("placeholder")), "", 320);
                pb.PasswordChar = '•';
                TextBlock setTag = U.Small(I18nCore.Tr("已设置")).VCenter();
                setTag.IsVisible = isSet;
                Button clear = U.Btn(I18nCore.Tr("清除"), BtnKind.Ghost);
                clear.IsVisible = isSet;
                clear.Click += delegate
                {
                    pb.Text = "";
                    setTag.IsVisible = false;
                    clear.IsVisible = false;
                    Save(plugin, key, "");
                };
                void Commit()
                {
                    string v = pb.Text ?? "";
                    if (v.Length == 0)
                    {
                        return;
                    }
                    pb.Text = "";
                    pb.Watermark = I18nCore.Tr("已设置，留空不修改");
                    setTag.IsVisible = true;
                    clear.IsVisible = true;
                    Save(plugin, key, v);
                }
                pb.LostFocus += delegate { Commit(); };
                pb.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        Commit();
                    }
                };
                control = U.H(6, pb, setTag, clear);
                break;
            }
            default:
            {
                // text / textarea / number
                bool multi = type == "textarea";
                bool number = type == "number";
                TextBox tb = U.Input(Py.S(f.Get("placeholder")), Text(cur), number ? 160 : 320);
                if (multi)
                {
                    tb.AcceptsReturn = true;
                    tb.TextWrapping = TextWrapping.Wrap;
                    tb.MinHeight = 72;
                    tb.VerticalContentAlignment = VerticalAlignment.Top;
                }
                string saved = tb.Text ?? "";
                void Commit()
                {
                    string now = tb.Text ?? "";
                    if (now == saved)
                    {
                        return;
                    }
                    string prev = saved;
                    saved = now;
                    object? v = now;
                    if (number)
                    {
                        try { v = PluginSettingsSchema.Coerce(f, now); }
                        catch (PluginSchemaException ex)
                        {
                            ToastHost.Show(I18nCore.Tr("设置没有保存"), ex.Message, ToastKind.Warning);
                            saved = prev;
                            tb.Text = prev;
                            return;
                        }
                    }
                    Save(plugin, key, v, delegate
                    {
                        saved = prev;
                        tb.Text = prev;
                    });
                }
                tb.LostFocus += delegate { Commit(); };
                tb.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter && !multi)
                    {
                        Commit();
                    }
                };
                control = tb;
                break;
            }
        }
        control.IsEnabled = !disabled;
        return U.Field(label, control, desc.Length > 0 ? desc : null);
    }

    private static TextBlock GroupTitle(string text)
    {
        TextBlock t = U.Txt(text, 14, bold: true);
        t.Margin = new Thickness(2, 8, 0, 2);
        return t;
    }

    // ───────────────────────────── 设置页「扩展设置」导航 ─────────────────────────────

    /// <summary>设置页导航「扩展设置」要不要出现：有运行中扩展登记了 settingsSection。</summary>
    public static bool HasSections()
    {
        try
        {
            return PluginFacade.HasSettingsSections();
        }
        catch (Exception ex)
        {
            AppLog.Warn("扩展设置导航判断失败: " + ex.Message); // i18n:ignore 日志
            return false;
        }
    }

    /// <summary>设置页「扩展设置」视图：每个扩展分组一块卡片（分组标题 + 来自哪个扩展）。</summary>
    public static Control BuildSettingsView()
    {
        StackPanel host = U.V(10);
        host.Margin = new Thickness(18, 14, 18, 22);
        host.MaxWidth = 860;
        host.HorizontalAlignment = HorizontalAlignment.Left;
        TextBlock title = U.Txt(I18nCore.Tr("扩展设置"), 21, bold: true);
        title.FontWeight = FontWeight.ExtraBold;
        StackPanel body = U.V(10);
        host.Children.Add(title);
        host.Children.Add(Wrapped(U.Small(I18nCore.Tr("由已启用的扩展添加；改动会立即保存并通知扩展"))));
        host.Children.Add(body);
        List<PyDict> rows;
        try
        {
            rows = PluginFacade.SettingsSectionRows();
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("读取扩展设置失败"), ex.Message, ToastKind.Warning);
            rows = new List<PyDict>();
        }
        foreach (PyDict r in rows)
        {
            string plugin = Py.S(r.Get("plugin"));
            PyDict sec = Dict(r.Get("section"));
            string head = Py.S(sec.Get("title"));
            if (head.Length == 0)
            {
                head = Py.S(sec.Get("id"));
            }
            StackPanel card = U.V(6);
            string sdesc = Py.S(sec.Get("description"));
            if (sdesc.Length > 0)
            {
                card.Children.Add(Wrapped(U.Small(sdesc)));
            }
            card.Children.Add(Fields(plugin, Py.S(sec.Get("id")), Items(sec.Get("fields")), Dict(r.Get("values"))));
            string name = Py.S(r.Get("name"));
            body.Children.Add(U.H(8, GroupTitle(head), U.Tag(name.Length > 0 ? name : plugin).VCenter()));
            body.Children.Add(U.Card(card, 14));
        }
        if (body.Children.Count == 0)
        {
            body.Children.Add(U.Empty("✦", I18nCore.Tr("没有扩展设置"), I18nCore.Tr("启用的扩展用 ctx.settings.section() 声明设置后会出现在这里")));
        }
        return new ScrollViewer { Content = host, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    // ───────────────────────────── 扩展独立设置窗口 ─────────────────────────────

    /// <summary>扩展卡片「⋯」菜单要不要出现「扩展设置」：扩展运行中且注册了 settingsPage（ctx.settings.page）。</summary>
    public static bool HasPage(string plugin)
    {
        try
        {
            return PluginFacade.HasStandaloneSettings(plugin);
        }
        catch (Exception ex)
        {
            AppLog.Warn("扩展独立设置判断失败: " + ex.Message); // i18n:ignore 日志
            return false;
        }
    }

    /// <summary>打开扩展独立设置窗口（宿主原生渲染的对话层，不是扩展 WebView）。</summary>
    public static async Task ShowWindowAsync(string plugin, string displayName)
    {
        PyDict? r;
        try
        {
            r = PluginFacade.SettingsPage(plugin);
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("打开扩展设置失败"), ex.Message, ToastKind.Warning);
            return;
        }
        if (r == null)
        {
            ToastHost.Show(I18nCore.Tr("扩展设置不可用"), I18nCore.Tr("扩展没有在运行，或没有注册独立设置界面"), ToastKind.Warning);
            return;
        }
        PyDict page = Dict(r.Get("page"));
        PyDict values = Dict(r.Get("values"));
        StackPanel body = U.V(10);
        string desc = Py.S(page.Get("description"));
        if (desc.Length > 0)
        {
            body.Children.Add(Wrapped(U.Small(desc)));
        }
        foreach (PyDict g in Items(page.Get("sections")))
        {
            string gt = Py.S(g.Get("title"));
            if (gt.Length > 0)
            {
                body.Children.Add(GroupTitle(gt));
            }
            string gd = Py.S(g.Get("description"));
            if (gd.Length > 0)
            {
                body.Children.Add(Wrapped(U.Small(gd)));
            }
            body.Children.Add(U.Card(Fields(plugin, PluginSettingsSchema.PageId, Items(g.Get("fields")), values), 14));
        }
        string title = Py.S(page.Get("title"));
        string name = Py.S(r.Get("name"));
        if (name.Length == 0)
        {
            name = displayName;
        }
        double width = Math.Max(420, Math.Min(1100, Py.FloatOr(page.Get("width"), 640)));
        string head = title.Length > 0
            ? I18nCore.Tr("{name} · {title}").Replace("{name}", name).Replace("{title}", title)
            : I18nCore.Tr("{name} · 扩展设置").Replace("{name}", name);
        ScrollViewer scroll = new ScrollViewer { Content = body, MaxHeight = 620, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        await Dlg.Panel(head, scroll, width);
    }
}
