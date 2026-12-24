// ————— 市场分段(索引 / 标签 / 卡片 / 详情 / 安装) —————
// M4-H P6:从 PluginsPage.cs 拆出,与 Windows 版 Pages/Plugins/PluginsPage.Market.cs 同名同分段。

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;

using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Plugins;

public sealed partial class PluginsPage
{
    // ————— 市场 —————

    private void BuildMarketChrome()
    {
        _search = U.Input(I18nCore.Tr("搜索扩展、作者、标签或 ID"));
        _search.TextChanged += delegate { RenderMarket(); };
        var sources = U.Btn(I18nCore.Tr("市场地址"), BtnKind.Chip, async delegate
        {
            var next = await PluginSettingsCard.EditIndexesDialogAsync(PluginSettingsCard.ParseIndexes(Config.CONFIG.Get(PluginMarket.SettingIndexes)));
            if (next != null) await LoadMarketAsync(refresh: true);
        }, "✎");
        _marketInfo = U.Small("");
        _tagBar = new WrapPanel();
        var top = MarketToolbar(sources);
        // [R32-LINMORE] 规格 §3-问题3:扩展市场从「一个 ScrollViewer 套 StackPanel」改成区块宿主
        // BlockHost("plugins:market"),三个区块 =「搜索栏」「标签」「扩展列表」。
        // 间距 10 / 边距 15,4,15,16 = 原来 U.V(10,...) + Mk(15,4,15,16) 的逐值等价;
        // 注意:这里**不能**照抄 Windows 的 PadDefaultCopy(18,14,18,16) —— Windows 原来就是
        // PageBase.ScrollBody(18,14,18,16),Linux 原来是自己给的 15,4,15,16。默认(非编辑态)渲染与 Linux 旧版一致。
        _marketView = new BlockHost("plugins:market", new List<BlockSpec>
        {
            new BlockSpec { Id = "toolbar", Title = I18nCore.Tr("搜索栏"), Content = top },
            new BlockSpec { Id = "tags", Title = I18nCore.Tr("标签"), Content = _tagBar },
            new BlockSpec { Id = "list", Title = I18nCore.Tr("扩展列表"), Content = _marketHost },
        }, null, MarketDefaultPage());
    }

    /// <summary>
    /// [R32-LINMORE] 规格 §4-能力2:扩展市场的出厂默认布局 —— 单列 stack,间距 10 / 边距 15,4,15,16
    /// (Linux 旧版页面主体的那一套值)。布局文件里还没有 plugins:market 记录时用它。
    /// </summary>
    private static PageLayoutV2 MarketDefaultPage()
    {
        var page = new PageLayoutV2
        {
            Mode = LayoutSchema.ModeStack,
            Gap = LayoutSchema.GapDefault,
            Pad = new double[] { 15.0, 4.0, 15.0, 16.0 },
        };
        page.Blocks.Add(new BlockLayout { Id = "toolbar", Span = 1, Z = 0 });
        page.Blocks.Add(new BlockLayout { Id = "tags", Span = 1, Z = 1 });
        page.Blocks.Add(new BlockLayout { Id = "list", Span = 1, Z = 2 });
        return page;
    }

    private async Task LoadMarketAsync(bool refresh)
    {
        int request = BeginMarketRequest();
        // The official catalog stays usable even if a community index is slow or offline.
        // Background update-badge refreshes must not touch Avalonia controls.
        if (Dispatcher.UIThread.CheckAccess())
        {
            RenderMarket();
        }
        List<MarketItem> items = new List<MarketItem>();
        List<string> errors = new List<string>();
        Dictionary<string, PyDict> entries = new Dictionary<string, PyDict>(StringComparer.Ordinal);
        try
        {
            (items, errors, entries) = await Task.Run(delegate
            {
                var market = new PluginMarket
                {
                    InstalledVersionOf = id => _store.Get(id)?.Version ?? "",
                    InstalledPinOf = id => _store.Get(id)?.PinnedVersion ?? "",
                };
                // Rows 比 Entries 多了 installed / updatable / permissionRows,LINUX 侧就地取用
                var rows = market.Rows(refresh);
                var list = new List<MarketItem>();
                var errs = new List<string>();
                var ents = new Dictionary<string, PyDict>(StringComparer.Ordinal);
                foreach (PyDict row in Py.ListOr(rows.Get("plugins")).OfType<PyDict>())
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(PyJson.Dumps(row, ensureAscii: false));
                        var mi = MarketItem.From(doc.RootElement.Clone());
                        if (mi.Id.Length == 0 || IsOfficialId(mi.Id)) continue;
                        if (_store.Get(mi.Id)?.Source is "dev" or "wpf-view") mi.Updatable = false;
                        list.Add(mi);
                        ents[mi.Id] = row;
                    }
                    catch { }
                }
                var indexes = Py.ListOr(rows.Get("indexes")).Select(Py.S).ToList();
                foreach (PyDict e in Py.ListOr(rows.Get("errors")).OfType<PyDict>())
                {
                    errs.Add(FailedSource(Py.S(e.Get("market")), indexes));
                }
                return (list, errs, ents);
            });
        }
        catch (Exception)
        {
            await Dispatcher.UIThread.InvokeAsync(delegate
            {
                if (!IsCurrentMarketRequest(request)) return;
                _marketLoaded = true;
                _market.Clear();
                _entries.Clear();
                RenderMarket();
                _marketInfo.Text = I18nCore.Tr("扩展市场打不开");
                ToolTip.SetTip(_marketInfo, null);
            });
            return;
        }
        await Dispatcher.UIThread.InvokeAsync(delegate
        {
            if (!IsCurrentMarketRequest(request)) return;
            _marketLoaded = true;
            _market = items;
            _entries.Clear();
            foreach (var kv in entries) _entries[kv.Key] = kv.Value;
            _marketInfo.Text = FailedSources(errors);
            RenderMarket();
        });
    }

    private Button InstallButton(MarketItem m, bool fromCard = false)
    {
        if (m.Installed && (!m.Updatable || !string.IsNullOrEmpty(_store.Get(m.Id)?.PinnedVersion)))
        {
            var done = U.Btn(I18nCore.Tr("已安装"), BtnKind.Ghost);
            done.IsEnabled = false;
            return done;
        }
        var b = U.Btn(m.Updatable ? I18nCore.Tr("更新") : I18nCore.Tr("安装"), m.Updatable ? BtnKind.Soft : BtnKind.Primary);
        b.Click += async delegate
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            try
            {
                if (fromCard && (m.Verified || PluginMarket.AllowUnverified()) && !await ConfirmCardDownloadAsync(m)) return;
                await InstallFromMarketAsync(m, owner: TopLevel.GetTopLevel(b) as Window);
            }
            finally { b.IsEnabled = true; }
        };
        if (m.Updatable && m.InstalledVersion.Length > 0)
        {
            b.Tip($"{m.InstalledVersion} → {m.Version}");
        }
        return b;
    }

    // ————— 安装 / 更新(真实现:下载 + sha256 + 原子替换,见 Core/Plugins/PluginInstaller) —————

    /// <summary>Resolve the actual package and its dependencies before asking to install. Enabling is separate.</summary>
    private async Task InstallFromMarketAsync(MarketItem m, PyDict? resolved = null, Window? owner = null)
    {
        var entry = resolved ?? (_entries.TryGetValue(m.Id, out var e) ? e : null);
        if (entry == null || IsOfficialId(m.Id) || Py.S(entry.Get("id")) != m.Id)
        {
            ToastHost.Show(I18nCore.Tr("安装失败"), I18nCore.Tr("市场条目已经过期,请刷新后重试。"), ToastKind.Warning);
            return;
        }
        if (!Py.Truthy(entry.Get("verified")) && !PluginMarket.AllowUnverified())
        {
            // Do not persist a weaker global trust policy from a single install.
            await Dlg.Alert(I18nCore.Tr("未审核的扩展"),
                string.Format(I18nCore.Tr("「{0}」没有经过市场审核。安装未审核扩展需要先打开「允许安装未审核扩展」。"), m.DisplayName),
                owner);
            return;
        }
        try
        {
            var manager = PluginRuntime.Host.Management();
            if (!await ReviewInstallAsync(manager, I18nCore.Tr("下载并解析扩展依赖"),
                () => manager.PrepareMarket(entry, updateOnly: m.Updatable), owner)) return;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            ToastHost.Show(m.Updatable ? I18nCore.Tr("更新失败") : I18nCore.Tr("安装失败"), ex.Message, ToastKind.Error);
            return;
        }
        ToastHost.Show(m.Updatable ? I18nCore.Tr("已更新") : I18nCore.Tr("已安装"), m.DisplayName + " v" + m.Version, ToastKind.Success);
        PluginUiRefresh();
        await LoadMarketAsync(refresh: false);
        await LoadInstalledAsync();
    }

    /// <summary>Node 扩展自动带 system(参考版 PluginPerms.Effective 的语义)。</summary>
    internal static List<string> EffectivePermissionsOf(IEnumerable<string> perms, string runtime, bool verified)
    {
        var list = perms.Distinct().ToList();
        if ((runtime.Length == 0 ? "node" : runtime) == "node" && !list.Contains(PluginPermissions.System)) list.Add(PluginPermissions.System);
        return list;
    }

    /// <summary>装完后让外壳的扩展快照与顶部页签跟上。</summary>
    private void PluginUiRefresh()
    {
        (TopLevel.GetTopLevel(this) as TipCL.App.Shell.MainWindow)?.RefreshPluginUi();
    }

}
