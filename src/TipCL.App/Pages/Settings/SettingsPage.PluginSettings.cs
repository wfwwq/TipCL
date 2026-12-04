// PLUGIN-UI-EXT（2026-12-05）：设置页第 9 个内层视图「插件设置」，对齐 Windows 版 SettingsPage.PluginSettingsView = 8。
// 内容由宿主按插件 ctx.settings.register 声明的 schema 原生渲染（PluginSettingsForm.BuildSettingsView），不是 webui。
// 规则（lead 拍板）：没有任何运行中插件注册分区时整项隐藏，不出现灰掉的空项；每次进页 / 切到该项现查。
// 对共享的 SettingsPage.cs 只做最小插入：视图表 8 → 9、左导航追加一项、Select 里切到本项时重建、挂载时刷新可见性。
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Plugins;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Settings;

public sealed partial class SettingsPage
{
    /// <summary>「插件设置」视图在视图表/左导航里的下标（第 9 个）。</summary>
    internal const int PluginSettingsView = 8;

    private Border? _pluginSettingsNav;

    /// <summary>左导航的「插件设置」项；构建时记下引用以便按需显隐。</summary>
    private Border PluginSettingsNavBtn()
    {
        _pluginSettingsNav = NavBtn(PluginSettingsView, I18nCore.Tr("插件设置"));
        _pluginSettingsNav.IsVisible = SafeHasPluginSections();
        return _pluginSettingsNav;
    }

    /// <summary>重新判断「插件设置」是否该显示；当前正停在该项但已没有分区时退回「通用」。</summary>
    private void RefreshPluginSettingsNav()
    {
        if (_pluginSettingsNav == null) return;
        bool has = SafeHasPluginSections();
        _pluginSettingsNav.IsVisible = has;
        if (!has && _navSelected == PluginSettingsView) Select(0);
    }

    private Control BuildPluginSettingsView()
    {
        try { return PluginSettingsForm.BuildSettingsView(); }
        catch (System.Exception ex)
        {
            // 插件 schema 再怪也不能把设置页打崩
            return UiClass.Muted(I18nCore.Tr("插件设置加载失败") + ": " + ex.Message).Wrap();
        }
    }

    private static bool SafeHasPluginSections()
    {
        try { return PluginSettingsForm.HasSections(); }
        catch { return false; }
    }
}
