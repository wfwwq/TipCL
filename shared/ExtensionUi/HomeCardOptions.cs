using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
namespace TipCL.Pages;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Common;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using Kit = TipCL.App.Ui.Ui;
namespace TipCL.App.Pages.Launch;
#endif

/// <summary>Factory home cards only. The launch controls and advanced editor profiles
/// are deliberately outside this list. The dialog edits a draft until Apply.</summary>
internal sealed class HomeCardOptions
{
    internal static string Tr(string key) =>
#if NETFRAMEWORK
        I18n.L(key);
#else
        I18nCore.Tr(key);
#endif

    // A leading '-' means hidden. Keep hidden rows in order so they can be restored
    // in place. Known IDs only, first occurrence wins; add new cards at their defaults.
    private readonly List<(string Id, string Title, bool Visible)> _defaults;
    private readonly List<(string Id, string Title, bool Visible)> _cards = new();
    internal IReadOnlyList<(string Id, string Title, bool Visible)> Cards => _cards;
    internal bool Compact { get; }

    internal HomeCardOptions(IEnumerable<(string Id, string Title, bool Visible)> defaults,
        IEnumerable<string>? stored, bool compact = false)
    {
        Compact = compact;
        // The compact starter omits all optional cards without removing them
        // from the editor. An explicit saved order still wins on first use.
        _defaults = defaults.Select(c => (c.Id, c.Title, !compact && c.Visible)).ToList();
        var remaining = _defaults.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var token in stored ?? Array.Empty<string>())
        {
            if (string.IsNullOrEmpty(token)) continue;
            bool visible = token[0] != '-';
            string id = visible ? token : token.Substring(1);
            if (!remaining.TryGetValue(id, out var card)) continue;
            _cards.Add((card.Id, card.Title, visible));
            remaining.Remove(id);
        }
        _cards.AddRange(_defaults.Where(c => remaining.ContainsKey(c.Id)));
    }

    internal List<string> Preference() => _cards.SequenceEqual(_defaults)
        ? new List<string>() : _cards.Select(c => c.Visible ? c.Id : "-" + c.Id).ToList();

    internal const double HeaderHeight = 48;

    internal HomeCardOptions Copy() => new(_defaults, Preference(), Compact);

    internal bool Hide(string id)
    {
        int i = _cards.FindIndex(c => c.Id == id && c.Visible);
        if (i < 0) return false;
        _cards[i] = (id, _cards[i].Title, false);
        return true;
    }

    internal static void Describe(Button button, string description)
    {
        AutomationProperties.SetName(button, description);
#if NETFRAMEWORK
        button.ToolTip = description;
#else
        ToolTip.SetTip(button, description);
#endif
    }

    internal Task<bool> ShowAsync()
    {
        var rows = Kit.V(6);
        void Render(string? moved = null, int direction = 0)
        {
            rows.Children.Clear();
            for (int i = 0; i < _cards.Count; i++)
            {
                int index = i;
                var card = _cards[i];
                var row = Kit.G(null, "*,Auto,Auto");
                var show = new CheckBox
                {
                    Name = "HomeShow_" + card.Id,
                    Content = card.Title,
                    IsChecked = card.Visible,
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(show, card.Title);
                show.Click += delegate { _cards[index] = (card.Id, card.Title, show.IsChecked == true); };
                row.Children.Add(show);
                Button Move(int delta)
                {
                    int next = index + delta;
                    var b = Kit.Btn(delta < 0 ? "↑" : "↓", BtnKind.Normal);
                    b.Name = (delta < 0 ? "HomeUp_" : "HomeDown_") + card.Id;
                    b.Width = 36;
                    b.Height = 30;
                    b.Padding = new Thickness(0);
                    b.Margin = new Thickness(6, 0, 0, 0);
                    b.IsEnabled = next >= 0 && next < _cards.Count;
                    Describe(b, string.Format(delta < 0 ? Tr("上移{0}") : Tr("下移{0}"), card.Title));
                    b.Click += delegate
                    {
                        if (!b.IsEnabled) return;
                        (_cards[index], _cards[next]) = (_cards[next], _cards[index]);
                        Render(card.Id, delta);
                    };
                    Grid.SetColumn(b, delta < 0 ? 1 : 2);
                    row.Children.Add(b);
                    return b;
                }
                var up = Move(-1);
                var down = Move(1);
                rows.Children.Add(row);
                if (card.Id == moved)
                {
                    var button = direction < 0 ? up : down;
                    if (button.IsEnabled) button.Focus(); else show.Focus();
                }
            }
        }

        Render();
        var hint = Kit.Muted(Tr("勾选要显示的卡片，用上下箭头调整顺序。"));
        hint.TextWrapping =
#if NETFRAMEWORK
            TextWrapping.Wrap;
#else
            Avalonia.Media.TextWrapping.Wrap;
#endif
        var reset = Kit.Btn(Tr("恢复默认卡片"), BtnKind.Soft, delegate
        {
            _cards.Clear();
            _cards.AddRange(_defaults);
            Render();
        });
        reset.Name = "ResetHomeCards";
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        return Dlg.Ask(Tr("调整首页卡片"), Kit.V(12, hint, rows, reset), Tr("应用"), Tr("取消"), width: 420);
    }
}
