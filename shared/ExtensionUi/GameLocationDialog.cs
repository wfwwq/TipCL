using System;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using TipCL.Services;
#else
using TipCL.App.Common;
#endif

namespace TipCL.ExtensionUi;

internal static class GameLocationDialog
{
    internal static async Task<string?> ConfirmAsync(string requested, string current, bool shareLibraries,
        bool shareAssets, Func<bool> stillCurrent)
    {
        var host = CompositionHost.Current;
        var plan = GameLocationPlan.Current(host);
        string preview = plan.Preview(requested, current, shareLibraries, shareAssets);
        if (!await Dlg.Confirm(I18nCore.Tr("选择游戏目录"), preview) || !stillCurrent()) return null;
        using var lease = host.Acquire(GameLocationPlan.Capability);
        // A selection, permission, or directory may change while the user reads the dialog.
        if (!ReferenceEquals(plan, GameLocationPlan.Current(host)) ||
            preview != plan.Preview(requested, current, shareLibraries, shareAssets)) return null;
#if NETFRAMEWORK
        var api = AppServices.Client;
#else
        var api = InProcessApi.Instance;
#endif
        return await api.CallAsync<string>("set_game_dir", new { path = requested });
    }
}
