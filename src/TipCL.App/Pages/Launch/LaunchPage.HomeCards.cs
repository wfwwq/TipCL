using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Pages.Layout;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;

namespace TipCL.App.Pages.Launch;

public sealed partial class LaunchPage
{
    private HomeCardEditor? _homeEditor;
    internal bool EditingCards => _homeEditor?.Editing == true;

    private void AttachHomeCards(Grid root, List<BlockSpec> specs)
    {
        HomeCardOptions Draft(bool compact) => new(specs.Skip(1).Select(s => (s.Id, s.Title, s.DefaultVisible)),
            UiPrefs.Load().GetHomeCards(compact), compact);

        void Mount(HomeCardOptions? options)
        {
            // Reuse live controls (notes, progress and launch state). Only the
            // base grid is replaced; never detach content from an advanced editor.
            if (_blocks != null)
            {
                root.Children.Remove(_blocks);
                foreach (var spec in specs)
                    if (spec.Content?.Parent is Border old) old.Child = null;
            }
            var page = PageDefaultLayouts.LaunchContent();
            if (options != null && (options.Compact || options.Preference().Count > 0))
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
            Reserve(EditingCards);
            root.Children.Add(_blocks);
        }

        void Reserve(bool editing) =>
            _blocks!.Margin = new Thickness(0, editing ? HomeCardOptions.HeaderHeight : 0, 0, 0);

        if (PlayerPack.LayoutAvailable)
        {
            Mount(null);
            HomeCardHold.Watch(root, () => _blocks!.IsEditing, () => _blocks!.EnterEdit());
            return;
        }

        _homeEditor = new HomeCardEditor(root, Draft, Mount, draft =>
        {
            var prefs = UiPrefs.Load();
            prefs.SetHomeCards(draft.Preference(), draft.Compact);
            prefs.Save();
        }, Reserve);
        foreach (var spec in specs)
        {
            var body = new Border { Child = spec.Content };
            var frame = new Grid { Children = { body } };
            if (spec.Id == "news") frame.HorizontalAlignment = HorizontalAlignment.Left;
            if (spec.Id == LayoutEngine.LaunchHeroBlockId) LayoutFill.SetFillsBody(frame, true);
            _homeEditor.Register(spec.Id, frame, body);
            spec.Content = frame;
        }
        Mount(Draft(_homeEditor.Compact));
    }
}
