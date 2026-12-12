using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using TipCL.App.Pages.Layout;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;

namespace TipCL.App.Pages.Launch;

public sealed partial class LaunchPage
{
    private void AttachHomeCards(Grid root, List<BlockSpec> specs)
    {
        var adjust = HomeCardOptions.AdjustButton();
        HomeCardOptions Draft() => new(specs.Skip(1).Select(s => (s.Id, s.Title, s.DefaultVisible)),
            UiPrefs.Load().GetHomeCards());

        void Mount(HomeCardOptions? options)
        {
            // Reuse the live controls (notes, progress and launch state). Only the
            // base grid is replaced; never detach content from an advanced editor.
            if (_blocks != null)
            {
                root.Children.Remove(_blocks);
                foreach (var spec in specs)
                    if (spec.Content?.Parent is Border old) old.Child = null;
            }
            var page = PageDefaultLayouts.LaunchContent();
            if (options != null && options.Preference().Count > 0)
            {
                // A single column fits narrow windows and preserves exact reading order.
                page.Blocks.RemoveRange(1, page.Blocks.Count - 1);
                int row = 1;
                foreach (var card in options.Cards)
                    page.Blocks.Add(new BlockLayout
                    {
                        Id = card.Id, Hidden = !card.Visible, Span = PageDefaultLayouts.Cols,
                        W = PageDefaultLayouts.Cols, H = 1, MinH = 1, X = 0,
                        Y = card.Visible ? row++ : 0, Z = page.Blocks.Count
                    });
            }
            _blocks = new BlockHost(LayoutEngine.LaunchHeroPageId, specs, new Thickness(56, 0, 24, 18), page);
            _blocks.EditingChanged += editing => adjust.IsVisible = !editing;
            _blocks.Margin = new Thickness(0, HomeCardOptions.HeaderHeight, 0, 0);
            root.Children.Insert(root.Children.Contains(adjust) ? root.Children.IndexOf(adjust) : root.Children.Count, _blocks);
        }

        Mount(PlayerPack.LayoutAvailable ? null : Draft());
        adjust.Click += async delegate
        {
            if (_blocks!.OffersLayoutMenu)
            {
                _blocks.EnterEdit();
                return;
            }
            var draft = Draft();
            if (await draft.ShowAsync())
            {
                var prefs = UiPrefs.Load();
                prefs.SetHomeCards(draft.Preference());
                prefs.Save();
                Mount(draft);
            }
            adjust.Focus();
        };
        root.Children.Add(adjust);
    }
}
