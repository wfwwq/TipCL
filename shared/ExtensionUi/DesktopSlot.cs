using System;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core.Plugins;
using static TipCL.Presentation.DesktopPageBundle;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Shell;
using Kit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Presentation;

internal sealed class NativeSlot : IPageProvider
{
    internal readonly Func<DesktopSlot, Element> Render;
    private NativeSlot(Func<DesktopSlot, Element> render) => Render = render;
    internal static readonly NativeSlot News = new(slot => slot.Original);
    internal static readonly NativeSlot Sources = new(slot => slot.Original);
    internal static readonly NativeSlot Guide = new(slot => slot.SourcePicker());
}

/// <summary>In-place replacement of one trusted host slot. No whole-page
/// teardown, no late callbacks into a detached control, no executable input.</summary>
internal sealed class DesktopSlot
{
    private readonly CompositionHost _host;
    private readonly Border _anchor;
    private readonly string _key;
    private readonly NativeSlot _default;
    private readonly Func<Task>? _reload;
    private readonly string[]? _sources;
    private readonly Func<int>? _selected;
    private readonly Action<int>? _choose;
    private IPageProvider? _active;
    private object? _service;
    private ComboBox? _picker;
    private bool _attached;
    private bool _updating;
    internal readonly Element Original;
    internal bool IsOriginal => ReferenceEquals(_anchor.Child, Original);
    internal int Revision { get; private set; }
    // A provider can change on a worker thread before the dispatcher has rerendered this slot.
    internal bool CurrentNews(int revision) => revision == Revision && IsOriginal &&
        ReferenceEquals(_active, _host.Resolve<IPageProvider>(_key) ?? _default) &&
        ReferenceEquals(_service, NewsPolicy.Current(_host));

    internal static DesktopSlot News(Border anchor, Func<Task> reload) =>
        new(anchor, "slot.launch.news", NativeSlot.News, reload, null, null, null);

    internal static DesktopSlot Sources(Border anchor, string[] labels, Func<int> selected, Action<int> choose) =>
        new(anchor, "slot.download.sources", NativeSlot.Sources, null, labels, selected, choose);

    private DesktopSlot(Border anchor, string key, NativeSlot standard, Func<Task>? reload,
        string[]? sources, Func<int>? selected, Action<int>? choose)
    {
        DesktopPages.EnsureDefaults();
        _host = CompositionHost.Current;
        _anchor = anchor;
        _key = key;
        _default = standard;
        _reload = reload;
        _sources = sources;
        _selected = selected;
        _choose = choose;
        Original = (Element)anchor.Child!;
        Render(initial: true);
        anchor.Loaded += (_, _) =>
        {
            if (_attached) return;
            _attached = true;
            _host.Changed += Changed;
            Render(initial: false);
        };
        anchor.Unloaded += (_, _) =>
        {
            _attached = false;
            _host.Changed -= Changed;
        };
    }

    private void Changed(string key)
    {
        if (key != _key && !(key == "service.news" && _reload != null)) return;
        void Apply() { if (_attached) Render(initial: false); }
#if NETFRAMEWORK
        _anchor.Dispatcher.BeginInvoke(new Action(Apply));
#else
        Dispatcher.UIThread.Post(Apply);
#endif
    }

    private void Render(bool initial)
    {
        var selected = _host.Resolve<IPageProvider>(_key) ?? _default;
        object? service = _reload == null ? null : NewsPolicy.Current(_host);
        if (ReferenceEquals(selected, _active) && ReferenceEquals(service, _service)) return;
        Revision++;
        _active = selected;
        _service = service;
        _picker = null;
        Element next = Original;
        try
        {
            if (selected is NativeSlot native) next = native.Render(this);
            else if (selected is PagePresentation data && DesktopPages.Valid(data)) next = Cards(data);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Slot failed ({0}): {1}", _key, ex.GetType().Name);
        }
        if (!ReferenceEquals(next, _anchor.Child)) _anchor.Child = next;
        if (!initial && IsOriginal && _reload != null) _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        try { await _reload!(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("News refresh failed: {0}", ex.GetType().Name); }
    }

    private bool Active(int revision) => _attached && Revision == revision &&
        ReferenceEquals(_active, _host.Resolve<IPageProvider>(_key));

    private Button Reset(int revision) =>
        PresentationPage.Command("ResetDesktopSlot", Tr("恢复默认"), () =>
        {
            if (Active(revision)) _host.Select(_key, null);
        });

    internal void SyncSelection()
    {
        if (_picker == null || _selected == null) return;
        _updating = true;
        try { _picker.SelectedIndex = _selected(); }
        finally { _updating = false; }
    }

    private ComboBox Picker()
    {
        int revision = Revision;
        var picker = new ComboBox
        {
            Name = "DownloadSourcePicker", ItemsSource = _sources, SelectedIndex = _selected!(),
            MinWidth = 126, Margin = new Thickness(0, 0, 8, 4)
        };
        AutomationProperties.SetName(picker, Tr("下载类别"));
        picker.SelectionChanged += delegate
        {
            if (!_updating && picker.SelectedIndex >= 0 && picker.SelectedIndex < _sources!.Length &&
                picker.SelectedIndex != _selected() && Active(revision)) _choose!(picker.SelectedIndex);
        };
        return _picker = picker;
    }

    internal Element SourcePicker()
    {
        var row = new WrapPanel();
        row.Children.Add(Picker());
        row.Children.Add(Reset(Revision));
        return row;
    }

    private Element Cards(PagePresentation data)
    {
        var row = new WrapPanel();
        int revision = Revision;
        if (_sources != null) row.Children.Add(Picker());
        // A community title is text, not the caption of a trusted action.
        var caption = _host.Provider(_key) == "tipcl.launch.digest" ? Tr("游戏速览") : Tr("扩展内容");
        var open = PresentationPage.Command("OpenSlotCards", caption, () =>
        {
            if (Active(revision)) _ = ShowCardsAsync(data, revision);
        });
        open.MaxWidth = 220;
        row.Children.Add(open);
        row.Children.Add(Reset(revision));
        return row;
    }

    private async Task ShowCardsAsync(PagePresentation data, int revision)
    {
        try
        {
            var choose = new ComboBox { ItemsSource = data.Cards.Select(c => c.Title).ToArray(), SelectedIndex = 0 };
            AutomationProperties.SetName(choose, Tr("选择内容"));
            var text = Kit.Txt("", 14);
            text.TextWrapping = TextWrapping.Wrap;
            var target = Kit.Muted("");
            void Describe()
            {
                if (choose.SelectedIndex < 0) return;
                var card = data.Cards[choose.SelectedIndex];
                text.Text = card.Text;
                target.Text = card.Route == null ? "" : Tr("打开") + " · " + Tr(Find(card.Route)!.Label);
            }
            choose.SelectionChanged += delegate { Describe(); };
            Describe();
            var reading = new ScrollViewer { MaxHeight = 180, Content = text };
            var source = Kit.Muted(Tr("扩展内容") + " · " + _host.Provider(_key));
            source.TextWrapping = TextWrapping.Wrap;
            var title = Kit.Txt(data.Title, 15, bold: true);
            title.TextWrapping = TextWrapping.Wrap;
            var content = Kit.V(10, source, title, choose, reading, target);
            if (!await Dlg.Ask(Tr("选择内容"), content, Tr("确定"), Tr("取消"), width: 420)
                || !Active(revision) || choose.SelectedIndex < 0) return;
            var route = data.Cards[choose.SelectedIndex].Route;
            if (route == null || !DesktopPages.SafeRoute(route)) return;
#if NETFRAMEWORK
            (Window.GetWindow(_anchor) as MainWindow)?.Navigate(route);
#else
            (TopLevel.GetTopLevel(_anchor) as MainWindow)?.Navigate(route);
#endif
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Card view failed: {0}", ex.GetType().Name); }
    }
}
