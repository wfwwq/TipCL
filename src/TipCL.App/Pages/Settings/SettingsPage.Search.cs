// Shared by the two native clients. The index contains factory labels and references
// to live setting rows only, never text input, choices, memory, paths or credentials.
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TipCL.Services;
using UiFactory = TipCL.Services.Ui;
using Element = System.Windows.UIElement;
using JavaSettings = TipCL.Pages.JavaPage;
namespace TipCL.Pages;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using UiFactory = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
using JavaSettings = TipCL.App.Pages.Settings.JavaView;
namespace TipCL.App.Pages.Settings;
#endif

/// <summary>Pure ranking, also usable by the WPF logic tests without creating a window.</summary>
public static class SettingsSearchMatch
{
    private static string Fold(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static int Score(string query, string title, string aliases, string section)
    {
        string needle = Fold(query);
        if (needle.Length == 0) return -1;
        string name = Fold(title);
        if (name == needle) return 0;
        if (name.StartsWith(needle, StringComparison.Ordinal)) return 1;
        if (name.Contains(needle)) return 2;
        string synonyms = Fold(aliases);
        if (synonyms.Contains(needle)) return 3;
        string group = Fold(section);
        foreach (string token in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string part = Fold(token);
            if (!name.Contains(part) && !synonyms.Contains(part) && !group.Contains(part)) return -1;
        }
        return 4;
    }
}

public sealed partial class SettingsPage
{
    private readonly struct SearchLabel
    {
        public readonly string Text;
        public readonly string Terms;

        private SearchLabel(string key, string aliases)
        {
#if NETFRAMEWORK
            Text = I18n.L(key);
#else
            Text = I18nCore.Tr(key);
#endif
            Terms = I18nCore.Tr(key, "zh_CN") + " " + I18nCore.Tr(key, "en") + " " + aliases;
        }

        // Use the exact same translation key for the row and both search languages.
        public static SearchLabel Tr(string key, string aliases = "") => new SearchLabel(key, aliases);
    }

    private sealed class SearchTarget
    {
        internal int Tab;
        internal SearchLabel Label;
        internal string Group = "";
        internal string GroupTerms = "";
        internal Element? Row;
        internal Element? Editor;
        internal Panel? GroupPanel;
        internal Func<JavaSettings, Element>? JavaEditor;
        internal string Caption => Group.Length == 0 ? Label.Text : Group + "  ›  " + Label.Text;
    }

    private readonly List<(Element Row, Element Editor, SearchLabel Label)> _searchFields = new();
    private readonly List<SearchTarget> _searchTargets = new();
    private readonly List<Button> _resultButtons = new();
    private readonly TextBox _settingsSearch = UiFactory.Input(SearchLabel.Tr("Settings.Search.Placeholder").Text);
    private readonly StackPanel _searchList = new();
    private readonly ScrollViewer _searchResults = new();
    private Button _clearSearch = null!;
    private int _searchRevision;
    private SearchTarget? _firstMatch;

    private Grid SearchField(SearchLabel label, Element editor, string? hint = null)
        => TrackSearchPanel(label, UiFactory.Field(label.Text, editor, hint), editor);

    // A live slot may be shown or hidden by an extension without rebuilding the page.
    private T TrackSearchPanel<T>(SearchLabel label, T row, Element? editor = null) where T : Element
    {
        _searchFields.Add((row, editor ?? row, label));
        // Live optional panels can be enabled or removed while Settings is cached.
        // Keep the current query and user-entered values; rebuild only its matches.
        if (editor == null)
        {
            void Changed()
            {
                if (_clearSearch != null && !string.IsNullOrWhiteSpace(_settingsSearch.Text)) RefreshSearch();
            }
#if NETFRAMEWORK
            row.IsVisibleChanged += (_, _) => Changed();
#else
            row.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Changed(); };
#endif
        }
        return row;
    }

    // Logical parents work before the other tab has a visual tree too. Do not
    // treat an off-screen tab as hidden or index a row removed by a custom layout.
    private static bool InSection(Element? current, Element? root, bool onlyVisible = true)
    {
        while (current != null)
        {
#if NETFRAMEWORK
            if (onlyVisible && current.Visibility != Visibility.Visible) return false;
            if (ReferenceEquals(current, root)) return true;
            current = (current as FrameworkElement)?.Parent as Element;
#else
            if (onlyVisible && !current.IsVisible) return false;
            if (ReferenceEquals(current, root)) return true;
            current = current.Parent as Element;
#endif
        }
        return false;
    }

    private void IndexBlocks(int tab, IEnumerable<BlockSpec> specs)
    {
        foreach (BlockSpec block in specs)
        {
            if (block.Content == null) continue;
            var groupPanel = block.Content as Panel;
            if (groupPanel != null && block.Id is "wallpaper" or "themePack" or "storage" or "memory")
                TipCL.Presentation.SimpleLayoutHost.Bind(groupPanel, "settings.group");
            string terms = block.Id switch
            {
                "appearance" => SearchLabel.Tr("外观", "theme appearance").Terms,
                "wallpaper" => SearchLabel.Tr("壁纸", "wallpaper background").Terms,
                "themePack" => SearchLabel.Tr("主题包", "theme pack").Terms,
                "launcher" => SearchLabel.Tr("启动器", "launcher").Terms,
                "game" => SearchLabel.Tr("游戏", "game").Terms,
                "storage" => SearchLabel.Tr("存储", "storage").Terms,
                "ai" => SearchLabel.Tr("AI 助手", "ai assistant").Terms,
                "memory" => SearchLabel.Tr("记忆", "ai memory").Terms,
                "network" => SearchLabel.Tr("下载与网络", "downloads network").Terms,
                "phoneSync" => SearchLabel.Tr("手机同步", "phone sync").Terms,
                _ => block.Id
            };
            _searchTargets.Add(new SearchTarget
            {
                Tab = tab, Label = SearchLabel.Tr(block.Title, terms), Row = block.Content, GroupPanel = groupPanel
            });
            foreach (var field in _searchFields)
            {
                if (!InSection(field.Row, block.Content, false) || field.Label.Text == block.Title) continue;
                _searchTargets.Add(new SearchTarget
                {
                    Tab = tab, Label = field.Label, Group = block.Title, GroupTerms = terms,
                    Editor = field.Editor, Row = field.Row, GroupPanel = groupPanel
                });
            }
        }
    }

    private bool CanShow(SearchTarget target)
    {
#if NETFRAMEWORK
        if (_nav[target.Tab]?.Visibility != Visibility.Visible) return false;
#else
        if (!_nav[target.Tab].Pill.IsVisible) return false;
        if (ReferenceEquals(target.Editor, _fps)) return _fps.IsVisible;
#endif
        return target.Row == null || InSection(target.Row, _views[target.Tab]);
    }

    private Grid WithSettingsSearch(Element body, IEnumerable<BlockSpec> general, IEnumerable<BlockSpec> network)
    {
        IndexBlocks(0, general);
        IndexBlocks(3, network);
        _searchFields.Clear();
        void Page(int tab, SearchLabel label) => _searchTargets.Add(new SearchTarget { Tab = tab, Label = label });
        Page(0, SearchLabel.Tr("通用", "general"));
        Page(1, SearchLabel.Tr("账号", "account login microsoft 登录 账户 离线"));
        Page(2, SearchLabel.Tr("Java", "jdk jre runtime 运行时"));
        void Java(SearchLabel label, Func<JavaSettings, Element> editor) => _searchTargets.Add(
            new SearchTarget { Tab = 2, Group = "Java", GroupTerms = "java jdk jre", Label = label, JavaEditor = editor });
        Java(SearchLabel.Tr("默认 Java", "java default jre"), java => java.DefaultJavaEditor);
        Java(SearchLabel.Tr("自定义路径", "java path java.exe java 路径"), java => java.JavaPathEditor);
        Java(SearchLabel.Tr("发行版", "vendor distribution 下载运行时"), java => java.JavaVendorEditor);
        Page(4, SearchLabel.Tr("服务器", "server multiplayer servers.dat 联机"));
        Page(5, SearchLabel.Tr("游戏时长", "playtime statistics 游玩时间 时长统计"));
        Page(6, SearchLabel.Tr("反馈与关于", "about feedback version 版本 帮助"));
        Page(LayoutView, SearchLabel.Tr("布局", "layout widgets 小组件"));
        Page(PluginSettingsView, SearchLabel.Tr("扩展设置", "plugins extensions 插件"));
#if !NETFRAMEWORK
        _searchTargets.Add(new SearchTarget { Tab = 0, Label = SearchLabel.Tr("Settings.Search.FrameRate", "fps 帧率"),
            Row = _fps, Editor = _fps });
#endif
        var root = UiFactory.G("Auto,Auto,*");
        var bar = UiFactory.G(null, "*,Auto");
        // This grid is the right pane. The splitter already supplies its leading inset.
        bar.Margin = new Thickness(0, 12, 18, 6);
        _settingsSearch.Name = "SettingsSearch";
        _settingsSearch.MaxLength = 128;
        AutomationProperties.SetName(_settingsSearch, SearchLabel.Tr("Settings.Search.Placeholder").Text);
        _clearSearch = UiFactory.Btn("×", BtnKind.Ghost, (_, _) => ResetSearch(true));
        _clearSearch.Name = "ClearSettingsSearch";
        _clearSearch.Margin = new Thickness(4, 0, 0, 0);
        AutomationProperties.SetName(_clearSearch, SearchLabel.Tr("Settings.Search.Clear").Text);
        _searchResults.Name = "SettingsSearchResults";
        _searchResults.MaxHeight = 176;
        _searchResults.Margin = new Thickness(0, 0, 18, 6);
        _searchResults.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _searchResults.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _searchResults.Content = _searchList;
        bar.Children.Add(_settingsSearch);
        Grid.SetColumn(_clearSearch, 1);
        bar.Children.Add(_clearSearch);
        root.Children.Add(bar);
        Grid.SetRow(_searchResults, 1);
        root.Children.Add(_searchResults);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
#if NETFRAMEWORK
        _clearSearch.ToolTip = SearchLabel.Tr("Settings.Search.Clear").Text;
        _settingsSearch.TextChanged += (_, _) => RefreshSearch();
        PreviewKeyDown += OnSearchKey;
#else
        // TipCL's theme reads Tag. Fluent/custom themes may render Watermark instead.
        _settingsSearch.Watermark = SearchLabel.Tr("Settings.Search.Placeholder").Text;
        ToolTip.SetTip(_clearSearch, SearchLabel.Tr("Settings.Search.Clear").Text);
        _settingsSearch.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) RefreshSearch(); };
        AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);
#endif
        RefreshSearch();
        return root;
    }

    private static void ShowSearchElement(Element item, bool show)
    {
#if NETFRAMEWORK
        item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
#else
        item.IsVisible = show;
#endif
    }

    private void RefreshSearch()
    {
        ++_searchRevision;
        _firstMatch = null;
        _resultButtons.Clear();
        _searchList.Children.Clear();
        string text = (_settingsSearch.Text ?? "").Trim();
        ShowSearchElement(_clearSearch, !string.IsNullOrEmpty(_settingsSearch.Text));
        ShowSearchElement(_searchResults, text.Length > 0);
        if (text.Length == 0) return;
        var matches = _searchTargets.Where(CanShow)
            .Select(t => (Target: t, Rank: SettingsSearchMatch.Score(text, t.Label.Text, t.Label.Terms, t.GroupTerms)))
            .Where(x => x.Rank >= 0).OrderBy(x => x.Rank)
            .ThenBy(x => x.Target.Group.Length == 0 ? 0 : 1);
        foreach (var match in matches)
        {
            var target = match.Target;
            _firstMatch ??= target;
            var button = UiFactory.Btn(target.Caption, BtnKind.Ghost, (_, _) => RevealSetting(target));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Content = new TextBlock { Text = target.Caption, TextTrimming = TextTrimming.CharacterEllipsis };
#if NETFRAMEWORK
            button.ToolTip = target.Caption;
#else
            ToolTip.SetTip(button, target.Caption);
#endif
            _resultButtons.Add(button);
            _searchList.Children.Add(button);
        }
        if (_resultButtons.Count == 0)
            _searchList.Children.Add(UiFactory.Small(SearchLabel.Tr("Settings.Search.Empty").Text));
#if NETFRAMEWORK
        _searchResults.ScrollToTop();
#else
        _searchResults.Offset = default;
#endif
    }

    private void ResetSearch(bool focus)
    {
        ++_searchRevision;
        _settingsSearch.Text = "";
        if (focus) _settingsSearch.Focus();
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
#if NETFRAMEWORK
        bool shortcut = Keyboard.Modifiers == ModifierKeys.Control;
#else
        bool shortcut = e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta;
#endif
        bool input = _settingsSearch.IsKeyboardFocusWithin;
        int index = _resultButtons.FindIndex(b => b.IsKeyboardFocusWithin);
        if (shortcut && e.Key == Key.F)
        {
            _settingsSearch.Focus();
            _settingsSearch.SelectAll();
        }
        else if (!input && index < 0) return;
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_settingsSearch.Text)) ResetSearch(true);
        else if (input && e.Key == Key.Enter)
        {
            if (_firstMatch != null) RevealSetting(_firstMatch);
        }
        else if ((e.Key == Key.Down || e.Key == Key.Up) && _resultButtons.Count > 0)
        {
            int next = index + (e.Key == Key.Down ? 1 : -1);
            if (next < 0 || next >= _resultButtons.Count) _settingsSearch.Focus();
            else
            {
                _resultButtons[next].Focus();
                _resultButtons[next].BringIntoView();
            }
        }
        else return;
        e.Handled = true;
    }

    private void RevealSetting(SearchTarget target)
    {
        if (!CanShow(target)) { RefreshSearch(); return; }
        ResetSearch(false);
#if NETFRAMEWORK
        if (_current != target.Tab) Select(target.Tab);
#else
        if (_navSelected != target.Tab) Select(target.Tab);
#endif
        int revision = _searchRevision;
        void Reveal()
        {
            if (revision != _searchRevision || !CanShow(target)
                || !ReferenceEquals(_view.Content, _views[target.Tab])) return;
            Element? editor = target.Editor;
            if (target.JavaEditor != null && _views[target.Tab] is JavaSettings java)
                editor = target.JavaEditor(java);
            var row = target.Row ?? editor ?? _views[target.Tab];
            if (row == null) return;
            // Expand only the selected result, not every candidate as the user types.
            if (target.GroupPanel is { } panel && panel.Children.Count == 1 && panel.Children[0] is Expander fold)
                fold.IsExpanded = true;
            UpdateLayout();
            var focus = EditorIn(editor);
            if (focus == null)
            {
                // A section, informative row or action is a scroll destination, not an action to run.
                _settingsSearch.Focus();
                if (editor == null && row is Panel group && group.Children.Count > 0)
                    row = group.Children[0];
            }
            else focus.Focus();
#if NETFRAMEWORK
            (row as FrameworkElement)?.BringIntoView();
#else
            row.BringIntoView();
#endif
        }
#if NETFRAMEWORK
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)Reveal);
#else
        Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);
#endif
    }

    private static Element? EditorIn(Element? editor)
    {
        if (editor == null || !editor.IsEnabled || !InSection(editor, editor)) return null;
        if (editor is TextBox || editor is ComboBox || editor is Slider || editor is CheckBox) return editor;
        if (editor is ContentControl slot && !(editor is Button) && slot.Content is Element content)
            return EditorIn(content);
        if (editor is Panel panel)
            foreach (Element child in panel.Children)
                if (EditorIn(child) is { } control) return control;
        return null;
    }
}
