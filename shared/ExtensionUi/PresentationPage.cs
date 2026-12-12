using System;
using TipCL.Core.Plugins;
using static TipCL.Presentation.DesktopPageBundle;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TipCL.App.Common;
using TipCL.App.Ui;
using Kit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Presentation;

/// <summary>The host owns the escape controls and all action labels. Untrusted
/// page data can create readable cards and ordinary navigation, never forms,
/// privileged buttons, embedded browsers or input/consent prompts.</summary>
internal sealed class PresentationPage : PageBase
{
#if NETFRAMEWORK
    private readonly string _title;
    public override string Title => _title;
#endif
    internal PresentationPage(string id, PagePresentation data, string provider, Action<string> navigate,
        Action openOriginal, Action restore)
#if !NETFRAMEWORK
        : base(id, data.Title)
#endif
    {
#if NETFRAMEWORK
        Id = id;
        _title = data.Title;
#endif
        Name = "ProviderPage";
        var original = Command("OpenOriginalPage", id == "launch" ? Tr("打开启动控制") : Tr("打开原页面"), openOriginal, true);
        var reset = Command("ResetPageProvider", Tr("恢复默认页面"), restore);
        var tools = new WrapPanel();
        tools.Children.Add(original);
        tools.Children.Add(reset);
        var source = Kit.Muted(Tr("扩展页面") + " · " + provider);
        source.TextWrapping = TextWrapping.Wrap;
        var header = Kit.V(6, source, tools);
        header.Margin = new Thickness(20, 14, 20, 0);

        var cards = CardList(data, navigate);
        var scroll = new ScrollViewer
        {
            Content = cards,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(20, 10, 20, 14)
        };
        SimpleLayoutHost.Bind(scroll, "blocks:provider");
        var root = Kit.G("Auto,*");
        root.Children.Add(header);
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;
    }

    internal static Button Command(string name, string text, Action action, bool primary = false)
    {
        var button = Kit.Btn(text, primary ? BtnKind.Primary : BtnKind.Normal);
        button.Name = name;
        button.Focusable = true;
        button.Margin = new Thickness(0, 0, 8, 4);
        AutomationProperties.SetName(button, text);
        button.Click += delegate
        {
            try { action(); }
            catch
            {
                // A write failure must not silently look like a successful reset.
                var error = Tr("无法切换提供方，请重试");
                AutomationProperties.SetName(button, error);
                button.Content = error;
            }
        };
        return button;
    }

    internal static Element CardList(PagePresentation data, Action<string> navigate)
    {
        var title = Kit.H2(data.Title);
        title.TextWrapping = TextWrapping.Wrap;
        var list = Kit.V(10, title);
        int index = 0;
        foreach (var card in data.Cards)
        {
            var label = Kit.Txt(card.Title, 15, bold: true);
            label.TextWrapping = TextWrapping.Wrap;
            var text = Kit.Muted(card.Text);
            text.TextWrapping = TextWrapping.Wrap;
            var content = Kit.V(5, label, text);
            if (card.Route is { } target && DesktopPages.SafeRoute(target))
            {
                var button = Command("ProviderRoute" + index, Tr("打开") + " · " + Tr(Find(target)!.Label),
                    () => navigate(target));
                button.HorizontalAlignment = HorizontalAlignment.Left;
                content.Children.Add(button);
            }
            list.Children.Add(Kit.Card(content, 14));
            index++;
        }
        return list;
    }
}
