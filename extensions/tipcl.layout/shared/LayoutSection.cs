// Filtering is presentation-only. In edit mode Render uses the real plan,
// including all user-created rows and the original grid/canvas geometry.
#if NETFRAMEWORK
namespace TipCL.Pages.Layout;
#else
namespace TipCL.App.Pages.Layout;
#endif

public sealed partial class LayoutEditor : ISectionLayout
{
    private LayoutSection? _section;
    private LayoutSection? CurrentSection => _edit ? null : _section;

    void ISectionLayout.ShowSection(LayoutSection? section)
    {
        if (_section == null && section == null) return;
        _section = section;
        if (_edit) return;
        Render();
#if NETFRAMEWORK
        _scroll.ScrollToTop();
#else
        _scroll.Offset = default;
#endif
    }
}
