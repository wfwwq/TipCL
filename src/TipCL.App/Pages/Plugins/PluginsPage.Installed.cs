// ————— 已安装分段(卡片 / 启停 / 卸载 / 本地安装) —————
// M4-H P6:从 PluginsPage.cs 拆出,与 Windows 版 Pages/Plugins/PluginsPage.Installed.cs 同名同分段。

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.App.Common;
using TipCL.App.Controls;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;

using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Plugins;

public sealed partial class PluginsPage
{
    // ————— 已安装 —————

    private async Task LoadInstalledAsync()
    {
        List<PluginInfo> list = new List<PluginInfo>();
        _store.Load();
        var records = _store.All().ToDictionary(r => r.Id, StringComparer.Ordinal);
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(_dirs.PluginsRoot))
            {
                string id = Path.GetFileName(dir);
                if (id.StartsWith(".") || IsOfficialId(id)) continue;
                records.TryGetValue(id, out var rec);
                if (rec?.Source == "dev") continue; // Linked manifest takes precedence over a copied directory.
                var info = InfoFromDir(id, dir, rec);
                if (info != null) list.Add(info);
                records.Remove(id);
            }
        }
        catch { }
        foreach (var rec in records.Values)
        {
            if (IsOfficialId(rec.Id)) continue;
            if (rec.Source == "dev" && Directory.Exists(rec.DevPath))
            {
                var linked = InfoFromDir(rec.Id, rec.DevPath, rec);
                if (linked != null) list.Add(linked);
                continue;
            }
            // 记录在但目录没了（开发文件夹被移走等）：仍列出，卡片里给提示
            list.Add(new PluginInfo
            {
                Id = rec.Id,
                Name = rec.Id,
                Version = rec.Version,
                Enabled = rec.Enabled && !rec.RequiresConsent && rec.Source != "wpf-view",
                Source = rec.Source,
                DevPath = rec.DevPath,
                Error = (rec.Source == "dev" && rec.DevPath.Length > 0) ? I18nCore.Tr("开发文件夹不存在：") + rec.DevPath : I18nCore.Tr("扩展目录缺失"),
            });
        }
        _installed = LegacyRows(list);
        ApplyMarketBadges();
        await Dispatcher.UIThread.InvokeAsync(RenderInstalled);
        // 已经读过市场索引就顺带标上「有更新」;没读过就后台读一次(失败静默,不影响已安装列表)
        if (!_marketLoaded && !_badgeFetching)
        {
            _badgeFetching = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await LoadMarketAsync(refresh: false);
                }
                catch (Exception)
                {
                    // 市场打不开时「有更新」徽标不出现,不打扰用户
                }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ApplyMarketBadges();
                    RenderInstalled();
                });
            });
        }
    }

    /// <summary>「有更新」徽标的文案(有市场版本号就带上,便于一眼看出更新到哪一版)。</summary>
    internal static string UpdateBadgeText(PluginInfo p)
        => p.MarketVersion.Length > 0 ? I18nCore.Tr("有更新 → v") + p.MarketVersion : I18nCore.Tr("有更新");

    /// <summary>把市场索引里的版本信息贴到已安装列表上(有更新就显示徽标)。</summary>
    private void ApplyMarketBadges()
    {
        if (!_marketLoaded)
        {
            return;
        }
        var byId = new Dictionary<string, MarketItem>(StringComparer.Ordinal);
        foreach (MarketItem m in _market)
        {
            if (m.Id.Length > 0)
            {
                byId[m.Id] = m;
            }
        }
        foreach (PluginInfo p in _installed)
        {
            if (byId.TryGetValue(p.Id, out MarketItem? m))
            {
                p.UpdateAvailable = m.Updatable && string.IsNullOrEmpty(_store.Get(p.Id)?.PinnedVersion);
                p.MarketVersion = p.UpdateAvailable ? m.Version : "";
            }
            else
            {
                p.UpdateAvailable = false;
                p.MarketVersion = "";
            }
        }
    }

    private PluginInfo? InfoFromDir(string id, string dir, PluginRecord? rec)
    {
        try
        {
            var m = PluginManifest.LoadDir(dir);
            return new PluginInfo
            {
                Id = id,
                Name = m.Name,
                Version = m.Version,
                Author = m.Author,
                Description = m.Description,
                Runtime = m.Runtime,
                Homepage = m.Homepage,
                Enabled = rec?.Enabled == true && !rec.RequiresConsent && rec.Source != "wpf-view",
                Source = rec?.Source ?? "local",
                DevPath = rec?.DevPath ?? "",
                Permissions = m.Permissions,
                Granted = rec?.GrantedPermissions ?? new List<string>(),
                ReviewedContentHash = rec?.ContentHash ?? "",
                RequestsSavePresentation = SavePresentationApproval.Required(m),
                // 状态必须问宿主:此前这里写死 "stopped",扩展真的在跑(或崩了)也一直显示「已停止」。
                State = LiveState(id),
                Error = rec?.Source == "wpf-view" ? I18nCore.Tr("请使用安装此扩展的 WPF 版管理它。") : LiveError(id),
            };
        }
        catch (Exception ex)
        {
            return new PluginInfo
            {
                Id = id,
                Name = id,
                Enabled = rec?.Enabled == true && !rec.RequiresConsent && rec.Source != "wpf-view",
                Source = rec?.Source ?? "local",
                DevPath = rec?.DevPath ?? "",
                Error = I18nCore.Tr("清单读取失败：") + ex.Message,
            };
        }
    }

    /// <summary>宿主眼里的真实状态(disabled 用空串表示 —— 卡片靠 Enabled 判断已禁用)。</summary>
    private static string LiveState(string id)
    {
        try
        {
            string state = PluginRuntime.Info(id)?.State ?? "";
            if (state == "disabled") return "";
            return state == "dev" ? "stopped" : state; // 开发链接停着时按「已停止」显示
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>宿主记下的加载失败原因(清单/引擎问题这里也拿得到)。</summary>
    private static string LiveError(string id)
    {
        try
        {
            return PluginRuntime.Info(id)?.Error ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static Border StateBadge(PluginInfo p)
    {
        if (!p.Enabled && p.State != "restart_required")
        {
            return U.Tag(I18nCore.Tr("已禁用"));
        }
        return p.State switch
        {
            "running" => U.Tag(I18nCore.Tr("运行中"), "B.Ok", "B.AccentSoft"),
            "error" => U.Tag(I18nCore.Tr("出错"), "B.Danger", "B.DangerSoft"),
            "restart_required" => U.Tag(I18nCore.Tr("需重启"), "B.Warn", "B.WarnSoft"),
            "loading" => U.Tag(I18nCore.Tr("加载中"), "B.Info", "B.InfoSoft"),
            "stopped" => U.Tag(I18nCore.Tr("已停止")),
            _ => U.Tag(p.State.Length > 0 ? p.State : I18nCore.Tr("未知")),
        };
    }

    private Border InstalledCard(PluginInfo p)
    {
        string n = p.DisplayName.Trim();
        var letter = U.Txt(n.Length > 0 ? char.ToUpperInvariant(n[0]).ToString() : "?", 14, bold: true, "B.OnAccentStrong");
        letter.FontWeight = FontWeight.ExtraBold;
        var logo = U.Pane(letter.Center(), "B.AccentStrong", 9, 0);
        logo.Background = PluginLogo.BrushFor(p.Id.Length > 0 ? p.Id : n);
        logo.Width = 36;
        logo.Height = 36;
        var name = U.Txt(p.DisplayName, 15, bold: true).Trim();
        name.FontWeight = FontWeight.ExtraBold;
        name.Tip(p.Id);
        var sw = U.Switch(p.Enabled);
        bool devAvailable = p.Source != "wpf-view" && (p.Source != "dev" || ExtensionPacks.IsEnabled(ExtensionPacks.DevTools));
        sw.IsEnabled = devAvailable || p.Enabled; // Still allow disabling or unlinking an existing link.
        sw.Tip(p.Enabled ? I18nCore.Tr("点击禁用") : I18nCore.Tr("点击启用"));
        // 代码回弹开关时不要再走一遍处理器:否则「取消启用」会接着执行一次禁用,写日志还弹「已禁用」
        bool reverting = false;
        sw.IsCheckedChanged += async delegate
        {
            if (reverting)
            {
                return;
            }
            bool on = sw.IsChecked == true;
            if (on && !devAvailable)
            {
                reverting = true;
                sw.IsChecked = false;
                reverting = false;
                return;
            }
            sw.IsEnabled = false;
            try
            {
                // Installation is not a grant. Show the entire manifest for this
                // extension (also when it declares no permissions), never a delta.
                var record = _store.Get(p.Id);
                var requested = EffectivePermissionsOf(p.Permissions, p.Runtime, true);
                bool approve = on && (record?.RequiresConsent != false ||
                    requested.Except(record.GrantedPermissions).Any() ||
                    (p.RequestsSavePresentation && !SavePresentationApproval.Matches(record)));
                if (approve && !await ConfirmEnableAsync(p, requested))
                {
                    reverting = true;
                    sw.IsChecked = false;
                    reverting = false;
                    return;
                }
                var r = await Task.Run(() => approve
                    ? PluginRuntime.Host.ApproveAndEnable(p.Id, requested, p.ReviewedContentHash,
                        p.RequestsSavePresentation ? ProviderReviewPurpose.SavePresentationV2 : ProviderReviewPurpose.None)
                    : PluginRuntime.SetEnabled(p.Id, on));
                if (on && !Py.Truthy(r.Get("runnable")))
                {
                    // .NET(WPF)扩展没有运行时:启用状态照落盘,但如实告诉用户它不会被执行
                    ToastHost.Show(p.DisplayName, Py.S(r.Get("reason")), ToastKind.Warning);
                }
                else if (on && Py.S(r.Get("state")) == "error")
                {
                    // 里落盘成功但跑不起来:别报「已启用」骗人
                    ToastHost.Show(I18nCore.Tr("启用失败"), Py.S(r.Get("error")), ToastKind.Error);
                }
                else
                {
                    ToastHost.Show(on ? I18nCore.Tr("已启用") : I18nCore.Tr("已禁用"), p.DisplayName, ToastKind.Success);
                }
            }
            catch (Exception ex)
            {
                reverting = true;
                sw.IsChecked = !on;
                reverting = false;
                ToastHost.Show(on ? I18nCore.Tr("启用失败") : I18nCore.Tr("禁用失败"), ex.Message, ToastKind.Error);
                return;
            }
            finally { sw.IsEnabled = devAvailable || sw.IsChecked == true; }
            _ = LoadInstalledAsync();
        };
        var top = U.G(null, "Auto,*,Auto");
        top.Add(logo, 0);
        top.Add(name.VCenter().Mk(10, 0, 8, 0), 0, 1);
        top.Add(sw.VCenter(), 0, 2);
        var desc = U.Muted(p.Description).Wrap();
        desc.FontSize = 12.5;
        desc.Height = 36;
        desc.TextTrimming = TextTrimming.CharacterEllipsis;
        desc.Margin = new Thickness(0, 10, 0, 12);
        var moreBtn = U.IconBtn(MoreGlyph, I18nCore.Tr("更多"));
        var menu = new ContextMenu();
        // PLUGIN-UI-EXT（与 Windows 版同一拍板，2026-12-05）：原「设置」打开的是 manifest config 自动表单 / 扩展自己的设置视图，
        // 改名「配置」，与宿主原生渲染的「扩展设置」（ctx.settings.page 注册了才出现）区分；两项 ToolTip 写清区别，
        // 哪项不可用就整项隐藏，不出现灰掉的空项。每次打开菜单现查（扩展可能刚启停 / 刚注册）。
        var configItem = new MenuItem { Header = U.H(6, U.Txt(SettingsGlyph, 13), U.Txt(I18nCore.Tr("配置"))) };
        configItem.Tip(I18nCore.Tr("扩展声明的配置项"));
        configItem.Click += delegate { ShowSettings(p); };
        menu.Items.Add(configItem);
        var pluginSettingsItem = new MenuItem { Header = U.H(6, U.Txt("✦", 13), U.Txt(I18nCore.Tr("扩展设置"))) };
        pluginSettingsItem.Tip(I18nCore.Tr("扩展提供的设置页面"));
        pluginSettingsItem.Click += delegate { _ = PluginSettingsForm.ShowWindowAsync(p.Id, p.DisplayName); };
        menu.Items.Add(pluginSettingsItem);
        menu.Opening += delegate
        {
            configItem.IsVisible = p.Source != "wpf-view" && PluginRuntime.HasConfig(p.Id);
            pluginSettingsItem.IsVisible = PluginSettingsForm.HasPage(p.Id);
            PluginSlotHost.AppendMenu(menu, PluginSlots.MenuPluginsCard, () => PyDict.Of("plugin", p.Id));
        };
        AddItem(menu, I18nCore.Tr("权限"), "⚿", delegate { ShowPermissions(p); });
        if (devAvailable)
            AddItem(menu, I18nCore.Tr("版本与运行管理"), "↶", async delegate { await ManagePluginAsync(p); });
        if (p.Source == "market" && string.IsNullOrEmpty(_store.Get(p.Id)?.PinnedVersion))
        {
            AddItem(menu, p.MarketVersion.Length > 0 ? I18nCore.Tr("更新到 v") + p.MarketVersion : I18nCore.Tr("从市场更新"), "↑", async delegate { await UpdateFromMarketAsync(p); });
        }
        AddItem(menu, I18nCore.Tr("打开数据目录"), "▤", delegate { OpenFolder(_dirs.DataDir(p.Id)); });
        AddItem(menu, I18nCore.Tr("查看日志"), "≡", delegate { _ = ShowLogAsync(p.Id, p.DisplayName); });
        if (devAvailable && p.Source == "dev" && p.DevPath.Length > 0)
        {
            AddItem(menu, I18nCore.Tr("打开开发文件夹"), "▤", delegate { OpenFolder(p.DevPath); });
        }
        if (p.Homepage.Length > 0)
        {
            AddItem(menu, I18nCore.Tr("扩展主页"), "⌘", delegate { OpenUrl(p.Homepage); });
        }
        menu.Items.Add(new Separator());
        if (p.Source != "wpf-view") AddItem(menu, p.Source == "dev" ? I18nCore.Tr("取消链接") : I18nCore.Tr("卸载"), "✕", async delegate { await UninstallAsync(p); });
        moreBtn.ContextMenu = menu;
        moreBtn.Click += delegate
        {
            // [audit/B] 同 PluginsPage.cs 的「更多」菜单:先确认按钮还在可视树里再 Open,
            // 并对 Open 自身做兜底(点得快 / 卡片刚被重建时目标可能没有可视根)。
            if (moreBtn.GetVisualRoot() == null)
            {
                return;
            }
            try
            {
                menu.PlacementTarget = moreBtn;
                menu.Open(menu.PlacementTarget);
            }
            catch (Exception ex)
            {
                AppLog.Warn("扩展卡「更多」菜单打不开: " + ex.Message);
            }
        };
        var foot = U.G(null, "*,Auto");
        foot.Add(U.H(6,
            U.Muted(p.Source == "dev" ? I18nCore.Tr("开发链接") : (p.Version.Length > 0 ? "v" + p.Version : "")).VCenter(),
            (p.State == "running" && p.Enabled) ? null : StateBadge(p),
            p.UpdateAvailable ? U.Tag(UpdateBadgeText(p), "B.Warn", "B.WarnSoft").Tip(I18nCore.Tr("市场里有比本机更新的版本,在右侧菜单里更新")) : null,
            p.Source == "dev" ? U.Tag(I18nCore.Tr("开发"), "B.Warn", "B.WarnSoft").Tip(p.DevPath) : null,
            p.Source == "local" ? U.Tag(I18nCore.Tr("本地")) : null,
            p.Runtime == "dotnet" ? U.Tag(".NET") : null).VCenter(), 0);
        foot.Add(moreBtn.VCenter(), 0, 1);
        var body = U.V(0, top, desc, foot);
        if (ProviderActions(p, CompositionHost.Current, DrawInstalled) is WrapPanel options)
            body.Children.Add(options);
        if (p.Enabled && p.State == "running" && (p.Runtime == "node" || p.Runtime == "declarative") && p.Error.Length == 0)
        {
            var reload = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            AddReloadControl(reload, p.Id, p.DisplayName, official: false);
            body.Children.Add(reload);
        }
        if (p.Error.Length > 0)
        {
            body.Children.Add(U.Txt(p.Error, 12, bold: false, "B.Danger").Wrap().Mk(0, 6, 0, 0));
        }
        var card = U.Card(body, 16);
        card.Padding = new Thickness(18, 16, 18, 16);
        // UniformGrid 单元格会把子元素拉满整格高度；卡片要按内容自适应（贴效果图）
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(7);
        TipCL.Presentation.SimpleLayoutHost.Bind(card, "extensions.card", desc);
        return card;
    }

    internal static CheckBox UninstallDataOption() => new()
    {
        Content = U.Txt(I18nCore.Tr("同时删除此扩展的数据、日志、保存的凭据和回退历史")).Wrap(),
        IsChecked = false,
    };

    private async Task UninstallAsync(PluginInfo p)
    {
        var delData = UninstallDataOption();
        var body = U.V(10,
            U.Muted(p.Source == "dev" ? I18nCore.Tr("取消链接后开发文件夹本身不会被删除。") : I18nCore.Tr("会删除扩展文件；之后可以从市场重新安装。")).Wrap(),
            delData);
        body.MinWidth = 360;
        if (!await Dlg.Ask(p.Source == "dev" ? string.Format(I18nCore.Tr("取消链接「{0}」？"), p.DisplayName) : string.Format(I18nCore.Tr("卸载「{0}」？"), p.DisplayName), body)) return;
        try
        {
            PluginRuntime.Uninstall(p.Id, delData.IsChecked == true);
            ToastHost.Show(p.Source == "dev" ? I18nCore.Tr("已取消链接") : I18nCore.Tr("已卸载"), p.DisplayName, ToastKind.Success);
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("卸载失败"), ex.Message, ToastKind.Error);
        }
        await LoadInstalledAsync();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private async Task InstallLocalAsync(string path, bool dev)
    {
        if (!await Dlg.Ask(I18nCore.Tr("安装第三方扩展？"),
            U.Txt(I18nCore.Tr("仅安装你信任的扩展。第三方扩展可以访问文件、网络和本机程序。")).Wrap(),
            I18nCore.Tr("安装"), danger: true)) return;
        string label = Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/'));
        string err = "";
        try
        {
            if (!await ReviewLocalInstallAsync(path, dev)) return;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            err = ex.Message;
        }
        if (err.Length > 0)
        {
            ToastHost.Show(I18nCore.Tr("安装失败"), err, ToastKind.Error);
            return;
        }
        ToastHost.Show(dev ? I18nCore.Tr("已链接开发文件夹") : I18nCore.Tr("扩展已安装"), label, ToastKind.Success);
        PluginUiRefresh();
        await LoadInstalledAsync();
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, file);
            string target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    internal static async Task<bool> ConfirmEnableAsync(PluginInfo p, List<string> requested)
    {
        var body = U.V(10,
            U.Txt(p.DisplayName, 15, bold: true).Wrap(),
            U.Muted(p.Id + " · " + p.Version).Wrap());
        if (requested.Contains(PluginPermissions.System))
        {
            body.Children.Add(U.Pane(U.Txt(I18nCore.Tr("这个扩展会拿到完整的电脑权限(文件、网络、运行程序)。只启用你信任的来源。"), 12.5, bold: false, "B.Danger").Wrap(), "B.DangerSoft", 10, 10));
        }
        body.Children.Add(U.Muted(I18nCore.Tr("启用后它会拿到这些权限：")));
        if (p.RequestsSavePresentation)
            body.Children.Add(U.Muted(I18nCore.Tr(SavePresentationApproval.Disclosure)).Wrap());
        body.Children.Add(new ScrollViewer
        {
            Content = PluginPermsView.List(requested),
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        body.MinWidth = 420;
        return await Dlg.Ask(I18nCore.Tr("启用扩展"), body, I18nCore.Tr("允许并启用"), I18nCore.Tr("取消"), danger: requested.Contains(PluginPermissions.System), width: 560);
    }

    /// <summary>权限面板(参考版是 plugins_permissions 的只读展示;Linux 侧读清单 + 落盘授权)。</summary>
    private void ShowPermissions(PluginInfo p)
    {
        var perms = EffectivePermissionsOf(p.Granted.Count > 0 ? p.Granted : p.Permissions, p.Runtime, true);
        _ = Dlg.Panel(string.Format(I18nCore.Tr("「{0}」的权限"), p.DisplayName),
            new ScrollViewer { Content = PluginPermsView.List(perms), MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            560);
    }

    /// <summary>从市场更新:现取一次索引条目(离线/索引里没有就如实报错),再走与市场页相同的安装链。</summary>
    private async Task UpdateFromMarketAsync(PluginInfo p)
    {
        PyDict? entry = null;
        try
        {
            entry = await Task.Run(() => new PluginMarket().Find(p.Id, false));
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("更新失败"), ex.Message, ToastKind.Error);
            return;
        }
        if (entry == null)
        {
            ToastHost.Show(I18nCore.Tr("市场里没有这个扩展"), p.Id, ToastKind.Warning);
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(PyJson.Dumps(entry, ensureAscii: false));
            await InstallFromMarketAsync(MarketItem.From(doc.RootElement.Clone()), entry);
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("更新失败"), ex.Message, ToastKind.Error);
        }
    }

}
