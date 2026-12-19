using System;
using System.Collections.Generic;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages;
using TipCL.Pages.Layout;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Settings;
using TipCL.App.Ui;
using Kit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    // The native tab indices stay stable for extensions and keyboard search.
    // Categories are views of the same live form, not new settings documents.
    private static void Settings(Changes change, Panel nav, Element owner)
    {
        if (owner is not SettingsPage page || nav.Children.Count < 11 ||
            page._views[0] is not BlockHost { Sections: { } general } ||
            page._views[3] is not BlockHost { Sections: { } network }) return;

        var original = nav.Children.Cast<Element>().ToArray();
        var rail = new Grid { Name = "SimpleSettingsQuick" };
        var main = Kit.V(2);
        var tools = Kit.V(2);
        var more = Fold("SimpleSettingsTools", Tr("管理与工具"), tools);
        var choices = new Dictionary<string, Button>();
        rail.Children.Add(main);
        void Link(Panel destination, string key, string label, int tab, string? block = null)
        {
            var button = Kit.Btn(Tr(label), BtnKind.Ghost);
            button.Name = "SimpleSettings_" + key;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(10, 5, 8, 5);
            button.MinHeight = 34;
            button.Focusable = true;
            button.Content = new TextBlock { Text = Tr(label), TextWrapping = TextWrapping.Wrap };
            void Go(object? sender, RoutedEventArgs e) => page.SelectSection(tab, block);
            button.Click += Go;
            change.OnUndo(() => button.Click -= Go);
            choices.Add(key, button);
            destination.Children.Add(button);
        }
        Link(main, "launcher", "常规", 0, "launcher");
        Link(main, "game", "游戏", 0, "game");
        Link(main, "appearance", "外观", 0, "appearance");
        Link(main, "ai", "AI 助手", 0, "ai");
        Link(main, "storage", "存储", 0, "storage");
        Link(main, "account", "账号", 1);
        Link(main, "network", "下载与网络", 3);
        Link(tools, "java", "Java", 2);
        Link(tools, "servers", "服务器", 4);
        Link(tools, "playtime", "游戏时长", 5);
        Link(tools, "overview", "自定义总览", 0, "overview");
        main.Children.Add(more);
        Link(main, "about", "反馈与关于", 6);

        void Select(int tab, string? block)
        {
            var current = tab switch
            {
                1 => "account", 2 => "java", 3 => "network", 4 => "servers",
                5 => "playtime", 6 => "about", 7 or 8 => "tools",
                _ => block switch
                {
                    "appearance" or "wallpaper" or "themePack" => "appearance",
                    "ai" or "memory" or "mcp" => "ai",
                    "game" or "storage" or "overview" => block,
                    _ => "launcher"
                }
            };
            foreach (var choice in choices)
            {
                var button = choice.Value;
                bool active = choice.Key == current;
                var style = active ? "Btn.Soft" : "Btn.Ghost";
#if NETFRAMEWORK
                button.Style = Kit.S(style);
                ((TextBlock)button.Content).FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
#else
                button.Theme = Kit.Theme(style);
                ((TextBlock)button.Content!).FontWeight = active ? FontWeight.Bold : FontWeight.Normal;
#endif
                AutomationProperties.SetHelpText(button, active ? Tr("当前") : "");
            }
            if (tab is 2 or 4 or 5 or 7 or 8 || current == "overview") more.IsExpanded = true;
            if (tab == 3) network.ShowSection(new LayoutSection(new[] { "network" }, block));
            if (tab != 0) return;
            general.ShowSection(current switch
            {
                "overview" => null,
                "appearance" => new LayoutSection(new[] { "appearance", "wallpaper", "themePack" }, block),
                "ai" => new LayoutSection(new[] { "ai", "memory", "mcp" }, block),
                "launcher" => new LayoutSection(new[] { "launcher", "phoneSync" }, block),
                _ => new LayoutSection(new[] { current }, block),
            });
        }
        change.OnUndo(() =>
        {
            page.SectionSelected -= Select;
            general.ShowSection(null);
            network.ShowSection(null);
            nav.Children.Clear();
            tools.Children.Clear();
            foreach (var item in original) nav.Children.Add(item);
            page.RefreshSectionSearch();
        });
        nav.Children.Clear();
        // These optional tabs still own their live enabled/visible state.
        tools.Children.Add(original[7]);
        tools.Children.Add(original[8]);
        nav.Children.Add(rail);
        foreach (var item in original.Skip(9)) nav.Children.Add(item);
        page.SectionSelected += Select;
        Select(page.SelectedSettingsTab, page.SelectedSettingsTab == 0 ? "launcher" : null);
        page.RefreshSectionSearch();
    }

    private static Expander Fold(string name, string title, Element content)
    {
        var fold = new Expander
        {
            Name = name, Header = title, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = content.IsKeyboardFocusWithin,
#if !NETFRAMEWORK
            ContentTransition = null,
#endif
        };
        AutomationProperties.SetName(fold, title);
        return fold;
    }

    private static void SettingsBlock(Changes change, string id, Panel group, Element owner)
    {
        if (owner is not SettingsPage page) return;
        if (id is "wallpaper" or "themePack" or "memory")
        {
            SettingsGroup(change, group);
            return;
        }
        if (id == "appearance" && group.Children.Count == 3) change.Hide((Element)group.Children[0]);
        var title = id switch
        {
            "launcher" => "自定义主页",
            "appearance" => "动画与效果",
            "game" => "高级游戏选项",
            "storage" => "高级存储选项",
            "ai" => "高级 AI 选项",
            "network" => "高级网络选项",
            _ => null
        };
        if (title == null) return;
        var fields = page.SectionFields(id).ToArray();
#if NETFRAMEWORK
        if (id == "storage" && fields.FirstOrDefault(t => t.Key == "应用数据").Row is FrameworkElement app)
            change.Set(app.Visibility, Visibility.Visible, next => app.Visibility = next);
#endif
        bool Secondary(string key) => key is
            "自定义主页" or "界面动画" or "下载飞入动画" or "飞入动画时长" or
            "默认实例" or "新版本默认隔离" or "内存回收器" or "默认 JVM 参数" or
            "共享 libraries" or "共享 assets 资源" or
            "上下文窗口(token)" or "输出上限(token)" or "备用模型(可选)" or "备用模型（可选）" or
            "时光机 AI 命名" or "识图" or "下载并发线程数" or "单文件分片数" or "CurseForge Key";
        var extra = fields.Where(t => Secondary(t.Key)).Select(t => (Element)t.Row).ToArray();
        if (extra.Length == 0 || extra[0].Parent is not Panel rows ||
            extra.Any(item => item.Parent != rows)) return;
        // Remove the separator associated with each moved field. Restore both
        // the row and its own separator at their original offsets on unload.
        var original = rows.Children.Cast<Element>().ToArray();
        var taken = new HashSet<Element>(extra);
        bool kept = false;
        for (int i = 0; i < original.Length; i++)
        {
            if (original[i] is Border { Height: 1 }) continue;
            if (i > 0 && original[i - 1] is Border { Height: 1 } && (!kept || taken.Contains(original[i])))
                taken.Add(original[i - 1]);
            if (!taken.Contains(original[i])) kept = true;
        }
        var inner = Kit.V(4);
        var more = Fold("SimpleAdvanced_" + id, Tr(title), inner);
        more.IsExpanded = extra.Any(row => row.IsKeyboardFocusWithin);
        more.Margin = new Thickness(0, 6, 0, 0);
        change.OnUndo(() =>
        {
            rows.Children.Remove(more);
            inner.Children.Clear();
            for (int i = 0; i < original.Length; i++)
                if (taken.Contains(original[i])) rows.Children.Insert(i, original[i]);
        });
        foreach (var item in taken) rows.Children.Remove(item);
        foreach (var item in extra) inner.Children.Add(item);
        rows.Children.Add(more);
    }

    // Search owns the right viewport while typing, not a second scrolling form.
    private static void SettingsSearch(Changes change, Grid root, Element[] parts)
    {
        var query = (TextBox)parts[0];
        var results = (ScrollViewer)parts[1];
        var body = parts[2];
        var listRow = root.RowDefinitions[1];
        var formRow = root.RowDefinitions[2];
        var initialList = listRow.Height;
        var initialForm = formRow.Height;
        change.Set(results.MaxHeight, double.PositiveInfinity, value => results.MaxHeight = value);
        void Update()
        {
            bool searching = results.IsVisible && !string.IsNullOrWhiteSpace(query.Text);
            listRow.Height = searching ? initialForm : initialList;
            formRow.Height = searching ? new GridLength(0) : initialForm;
            body.IsHitTestVisible = !searching;
        }
        void Changed(object? sender, TextChangedEventArgs e) => Update();
#if NETFRAMEWORK
        void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Update();
        results.IsVisibleChanged += VisibilityChanged;
#else
        void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Element.IsVisibleProperty) Update();
        }
        results.PropertyChanged += VisibilityChanged;
#endif
        bool hit = body.IsHitTestVisible;
        change.OnUndo(() =>
        {
            query.TextChanged -= Changed;
#if NETFRAMEWORK
            results.IsVisibleChanged -= VisibilityChanged;
#else
            results.PropertyChanged -= VisibilityChanged;
#endif
            listRow.Height = initialList;
            formRow.Height = initialForm;
            body.IsHitTestVisible = hit;
        });
        query.TextChanged += Changed;
        Update();
    }
}
