// Shared by the two native clients. The index contains factory labels and references
// to live setting rows only, never text input, choices, memory, paths or credentials.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using System.Threading;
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
using TipCL.App.Common;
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
    public static int Score(string query, string title, string aliases, string section) =>
        SettingsSearchPlan.Default.Select(query, "", title, aliases, "", "field", false, section);

    // 搜索框标签的显示文案。WPF 的 I18n 以中文原文为 key，C# 专用的点号键要先经
    // Core 词表折成中文原文，否则词表缺条目时会把 key 原样显示到界面
    // （搜索框水印出现 Settings.Search.Placeholder 就是这么来的）。
    public static string LabelText(string key)
    {
#if NETFRAMEWORK
        return I18n.L(I18nCore.Tr(key, "zh_CN"));
#else
        return I18nCore.Tr(key);
#endif
    }
}

public sealed partial class SettingsPage
{
    private readonly struct SearchLabel
    {
        public readonly string Key;
        public readonly string Text;
        public readonly string Terms;

        private SearchLabel(string key)
        {
            Key = key;
            Text = SettingsSearchMatch.LabelText(key);
            Terms = I18nCore.Tr(key, "zh_CN") + " " + I18nCore.Tr(key, "en");
        }

        // Use the exact same translation key for the row and both search languages.
        public static SearchLabel Tr(string key) => new SearchLabel(key);
    }

    private sealed class SearchTarget
    {
        internal int Tab;
        internal SearchLabel Label;
        internal string Group = "";
        internal string Scope => BlockId ?? (Tab == 2 ? "java" : Label.Key);
        internal string Kind => Editor != null || JavaEditor != null ? "field" : BlockId != null ? "group" : "page";
        internal Element? Row;
        internal Element? Editor;
        internal string? BlockId;
        internal Element? Block;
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
    private readonly CompositionHost _searchHost = CompositionHost.Current;
    private Grid _searchBar = null!;
    private Button _restoreSearch = null!;
    private SettingsSearchPlan _searchPlan = SettingsSearchPlan.Off;
    private int _searchRevision, _searchEpoch, _displayedEpoch;
    private SearchTarget? _firstMatch;

    // The extension owns the temporary categories. Expose only declared labels,
    // live rows and the existing selection path, never form or preference values.
    internal event Action<int, string?>? SectionSelected;
    private string? _sectionTarget;
#if NETFRAMEWORK
    internal int SelectedSettingsTab => _current;
#else
    internal int SelectedSettingsTab => _navSelected;
#endif

    internal void RefreshSectionSearch()
    {
        if (string.IsNullOrWhiteSpace(_settingsSearch.Text)) return;
#if NETFRAMEWORK
        RefreshSearch();
#else
        // A mode change may be raised by Unloaded halfway through detaching
        // the results panel. Rebuild only after that tree transition finishes.
        int revision = _searchRevision;
        Dispatcher.UIThread.Post(() => { if (revision == _searchRevision) RefreshSearch(); });
#endif
    }

    internal void SelectSection(int tab, string? id)
    {
        _sectionTarget = id;
        try { Select(tab); }
        finally { _sectionTarget = null; }
    }

    internal IEnumerable<(string Key, Element Row)> SectionFields(string id)
        => _searchTargets.Where(t => t.BlockId == id && t.Editor != null && t.Row != null && t.Row != t.Block)
            .Select(t => (t.Label.Key, t.Row!));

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
            if (groupPanel != null)
                TipCL.Presentation.SimpleLayoutHost.Bind(groupPanel, "settings.block." + block.Id, this);
            _searchTargets.Add(new SearchTarget
            {
                Tab = tab, Label = SearchLabel.Tr(block.Title), Row = block.Content,
                BlockId = block.Id, Block = block.Content, GroupPanel = groupPanel
            });
            foreach (var field in _searchFields)
            {
                if (!InSection(field.Row, block.Content, false) || field.Label.Text == block.Title) continue;
                _searchTargets.Add(new SearchTarget
                {
                    Tab = tab, Label = field.Label, Group = block.Title,
                    Editor = field.Editor, Row = field.Row, BlockId = block.Id, Block = block.Content, GroupPanel = groupPanel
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
        if (SectionSelected != null && target.Block != null)
        {
            // A category or saved layout may have unmounted a block. Its own
            // fields are still searchable, but optional and conditionally hidden
            // services remain unavailable. No unsaved form text enters the index.
            if (target.Label.Key == "应用数据" && target.BlockId == "storage") return true;
            if (CustomAiOnly(target)) return true;
            return InSection(target.Row, target.Block);
        }
        return target.Row == null || InSection(target.Row, _views[target.Tab]);
    }

    private bool CustomAiOnly(SearchTarget target) => target.Row != null && target.BlockId == "ai"
        && _aiCustomRows.Contains(target.Row) && !InSection(target.Row, target.Row);

    private Grid WithSettingsSearch(Element body, IEnumerable<BlockSpec> general, IEnumerable<BlockSpec> network)
    {
        IndexBlocks(0, general);
        IndexBlocks(3, network);
        _searchFields.Clear();
        void Page(int tab, SearchLabel label) => _searchTargets.Add(new SearchTarget { Tab = tab, Label = label });
        Page(0, SearchLabel.Tr("通用"));
        Page(1, SearchLabel.Tr("账号"));
        Page(2, SearchLabel.Tr("Java"));
        void Java(SearchLabel label, Func<JavaSettings, Element> editor) => _searchTargets.Add(
            new SearchTarget { Tab = 2, Group = "Java", Label = label, JavaEditor = editor });
        Java(SearchLabel.Tr("默认 Java"), java => java.DefaultJavaEditor);
        Java(SearchLabel.Tr("自定义路径"), java => java.JavaPathEditor);
        Java(SearchLabel.Tr("发行版"), java => java.JavaVendorEditor);
        Page(4, SearchLabel.Tr("服务器"));
        Page(5, SearchLabel.Tr("游戏时长"));
        Page(6, SearchLabel.Tr("反馈与关于"));
        Page(LayoutView, SearchLabel.Tr("布局"));
        Page(PluginSettingsView, SearchLabel.Tr("扩展设置"));
#if !NETFRAMEWORK
        _searchTargets.Add(new SearchTarget { Tab = 0, Label = SearchLabel.Tr("Settings.Search.FrameRate"),
            Row = _fps, Editor = _fps });
#endif
        var root = UiFactory.G("Auto,Auto,*");
        var bar = _searchBar = UiFactory.G(null, "*,Auto");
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
        string restore = SearchLabel.Tr("搜索设置").Text + ": " + SearchLabel.Tr("恢复默认").Text;
        _restoreSearch = UiFactory.Btn(restore, BtnKind.Normal, (_, _) => RestoreSearchDefault());
        _restoreSearch.Name = "RestoreSettingsSearch";
        _restoreSearch.Margin = bar.Margin;
        _restoreSearch.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_restoreSearch, restore);
        root.Children.Add(_restoreSearch);
        Grid.SetRow(_searchResults, 1);
        root.Children.Add(_searchResults);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        TipCL.Presentation.SimpleLayoutHost.Bind(root, "settings.search", _settingsSearch, _searchResults,
#if NETFRAMEWORK
            (FrameworkElement)body);
#else
            body);
#endif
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
        Loaded += (_, _) =>
        {
            _searchHost.Changed += SearchProviderChanged;
            RefreshSearch();
        };
        Unloaded += (_, _) =>
        {
            _searchHost.Changed -= SearchProviderChanged;
            Interlocked.Increment(ref _searchEpoch);
        };
        RefreshSearch();
        return root;
    }

    private void SearchProviderChanged(string capability)
    {
        if (capability != SettingsSearchPlan.Capability) return;
        int epoch = Interlocked.Increment(ref _searchEpoch);
        void Update() { if (IsLoaded && epoch == Volatile.Read(ref _searchEpoch)) RefreshSearch(); }
#if NETFRAMEWORK
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Update);
#else
        Dispatcher.UIThread.Post(Update);
#endif
    }

    private static void ShowSearchElement(Element item, bool show)
    {
#if NETFRAMEWORK
        item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
#else
        item.IsVisible = show;
#endif
    }

    private bool CanRestoreSearchDefault() =>
        !_searchHost.SafeMode && SettingsSearchPlan.Default.Available
        && _searchHost.Pending.Contains(SettingsSearchPlan.Capability);

    private void RestoreSearchDefault()
    {
        if (!IsLoaded || !CanRestoreSearchDefault()) return;
        try { _searchHost.Select(SettingsSearchPlan.Capability, null); }
        catch (Exception ex) when (ex is InvalidOperationException || ex is IOException
            || ex is InvalidDataException || ex is UnauthorizedAccessException)
        {
            Toast(SearchLabel.Tr("无法切换此功能").Text, kind: ToastKind.Warning);
        }
    }

    private void RefreshSearch()
    {
        int revision = ++_searchRevision;
        _displayedEpoch = Volatile.Read(ref _searchEpoch);
        bool resultHadFocus = _resultButtons.Any(button => button.IsKeyboardFocusWithin);
        _searchPlan = SettingsSearchPlan.Current(_searchHost);
        bool canRestore = CanRestoreSearchDefault();
        ShowSearchElement(_searchBar, _searchPlan.Available);
        ShowSearchElement(_restoreSearch, canRestore);
        // Don't strand keyboard users when the focused result is replaced, or
        // move focus away from a settings editor that did not own that result.
        if (resultHadFocus)
        {
            if (_searchPlan.Available) _settingsSearch.Focus();
            else if (canRestore) _restoreSearch.Focus();
        }
        _firstMatch = null;
        _resultButtons.Clear();
        _searchList.Children.Clear();
        string text = (_settingsSearch.Text ?? "").Trim();
        ShowSearchElement(_clearSearch, !string.IsNullOrEmpty(_settingsSearch.Text));
        ShowSearchElement(_searchResults, _searchPlan.Available && text.Length > 0);
        if (!_searchPlan.Available || text.Length == 0) return;
        var matches = _searchTargets.Where(CanShow)
            .Select(t => (Target: t, Rank: _searchPlan.Select(text, t.Label.Key, t.Label.Text, t.Label.Terms,
                t.Scope, t.Kind, SectionSelected != null, t.Group)))
            .Where(x => x.Rank >= 0)
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Target.Group.Length == 0 ? 0 : 1);
        foreach (var match in matches)
        {
            var target = match.Target;
            _firstMatch ??= target;
            var button = UiFactory.Btn(target.Caption, BtnKind.Ghost, (_, _) => RevealSearchResult(target, revision));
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
        if (string.IsNullOrEmpty(_settingsSearch.Text)) ShowSearchElement(_searchResults, false);
        _settingsSearch.Text = "";
        if (focus) _settingsSearch.Focus();
    }

    private bool CurrentSearch() => IsLoaded && _searchPlan.Available &&
        _displayedEpoch == Volatile.Read(ref _searchEpoch) && ReferenceEquals(_searchPlan, SettingsSearchPlan.Current(_searchHost));

    internal bool FocusSettingsSearch()
    {
        if (!CurrentSearch() || !_settingsSearch.Focus()) return false;
        _settingsSearch.SelectAll();
        return true;
    }

    private void RevealSearchResult(SearchTarget target, int revision)
    {
        if (revision == _searchRevision && CurrentSearch())
            RevealSetting(target, _searchPlan, _displayedEpoch);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (!CurrentSearch()) return;
#if NETFRAMEWORK
        bool shortcut = Keyboard.Modifiers == ModifierKeys.Control;
#else
        bool shortcut = e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta;
#endif
        bool input = _settingsSearch.IsKeyboardFocusWithin;
        int index = _resultButtons.FindIndex(b => b.IsKeyboardFocusWithin);
        if (shortcut && e.Key == Key.F)
        {
            FocusSettingsSearch();
        }
        else if (!input && index < 0) return;
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_settingsSearch.Text)) ResetSearch(true);
        else if (input && e.Key == Key.Enter)
        {
            if (_firstMatch != null) RevealSearchResult(_firstMatch, _searchRevision);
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

    // The compact extension mounts categories on Loaded. Resolve the same
    // destination as Settings search afterwards, without changing any values.
    internal void OpenWallpaperSettings()
    {
        void Open()
        {
            if (!IsLoaded) return;
            var target = _searchTargets.FirstOrDefault(t => t.BlockId == "wallpaper" && t.Row == t.Block);
            if (target != null) RevealSetting(target);
        }
#if NETFRAMEWORK
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)Open);
#else
        Dispatcher.UIThread.Post(Open, DispatcherPriority.Loaded);
#endif
    }

    private void RevealSetting(SearchTarget target, SettingsSearchPlan? plan = null, int epoch = 0)
    {
        if (!CanShow(target)) { RefreshSearch(); return; }
        bool explainMode = SectionSelected != null && CustomAiOnly(target);
        if (explainMode) target = _searchTargets.First(t => t.Editor == _aiMode);
        ResetSearch(false);
        if (SectionSelected != null && target.BlockId != null)
            SelectSection(target.Tab, target.BlockId);
        else if (SelectedSettingsTab != target.Tab) Select(target.Tab);
        int revision = _searchRevision;
        void Reveal()
        {
            if (plan != null && (epoch != Volatile.Read(ref _searchEpoch) || !CurrentSearch())) return;
            if (revision != _searchRevision || !CanShow(target)
                || !ReferenceEquals(_view.Content, _views[target.Tab])) return;
            bool sectionOnly = plan?.FocusEditor == false;
            Element? editor = sectionOnly ? null : target.Editor;
            if (!sectionOnly && target.JavaEditor != null && _views[target.Tab] is JavaSettings java)
                editor = target.JavaEditor(java);
            var row = sectionOnly ? target.Block ?? _views[target.Tab] : target.Row ?? editor ?? _views[target.Tab];
            if (row == null) return;
            // Expand only the selected result, not every candidate as the user types.
            for (Element? current = row; current != null; )
            {
                if (current is Expander fold) fold.IsExpanded = true;
                if (current == target.Block && current != row) break;
#if NETFRAMEWORK
                current = (current as FrameworkElement)?.Parent as Element;
#else
                current = current.Parent as Element;
#endif
            }
            if (target.GroupPanel is { } panel && panel.Children.Count == 1 && panel.Children[0] is Expander section)
                section.IsExpanded = true;
            if (explainMode)
            {
                var note = UiFactory.Small(SearchLabel.Tr("此项仅适用于自定义 AI 接口，请先查看接入方式。").Text);
                note.TextWrapping = TextWrapping.Wrap;
                _searchList.Children.Add(note);
                ShowSearchElement(_searchResults, true);
            }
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
