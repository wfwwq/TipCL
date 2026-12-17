using System;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
namespace TipCL.Pages;
#else
using Avalonia.Threading;
namespace TipCL.App.Pages.Settings;
#endif

public sealed partial class SettingsPage
{
    private readonly CompositionHost _appearanceHost = CompositionHost.Current;
    private AppearancePlan? _listedAppearance;
    private AppearancePlan ListedAppearance => _listedAppearance is { Available: true } plan
        ? plan : throw new InvalidOperationException(I18nCore.Tr("区块不可用"));

    private void WireAppearance()
    {
        Loaded += (_, _) =>
        {
            _appearanceHost.Changed += AppearanceChanged;
            if (_listedAppearance != null && !ReferenceEquals(_listedAppearance, AppearancePlan.Current(_appearanceHost)))
                Run(ReloadThemesAsync);
        };
        Unloaded += (_, _) => _appearanceHost.Changed -= AppearanceChanged;
    }

    private void AppearanceChanged(string capability)
    {
        if (capability != AppearancePlan.Capability) return;
        // Only refresh the picker. A whole-page reload could discard unrelated edits.
        void Refresh() { if (IsLoaded) Run(ReloadThemesAsync); }
#if NETFRAMEWORK
        Dispatcher.BeginInvoke((Action)Refresh);
#else
        Dispatcher.UIThread.Post(Refresh);
#endif
    }

    // Dialogs can stay open across provider switches. A previously displayed choice
    // must not use the new provider's possibly broader scope without a fresh click.
    private IDisposable BeginThemeAction(AppearancePlan shown)
    {
        var lease = _appearanceHost.Acquire(AppearancePlan.Capability);
        if (ReferenceEquals(shown, AppearancePlan.Current(_appearanceHost))) return lease;
        lease.Dispose();
        throw new InvalidOperationException(I18nCore.Tr("区块不可用"));
    }
}
