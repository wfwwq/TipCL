// ————— 开发者分段(本地安装 / 运行环境 / 供应商 / 日志) —————
// M4-H P6:从 PluginsPage.cs 拆出,与 Windows 版 Pages/Plugins/PluginsPage.Dev.cs 同名同分段。
//
// 与参考版的差别(见 docs/PARITY.md §7.1/§7.2):
// - 参考版的「运行环境」卡显示 Node 宿主是否已下载、页面 token、WebView2 状态;Linux 版已有 Node 宿主
//   (Core.Plugins.PluginRuntime 的 node 子进程),但网页界面仍不内嵌,卡片把这两件事分开写清楚。
// - 参考版的「模型供应商」是给扩展直接调模型的(PluginLlm);没有扩展进程就没有消费者,
//   所以不提供「添加供应商」按钮(不做点了没用的入口),只列已存在的记录。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Plugins;

internal sealed class DeveloperPanel : IDeveloperPanel
{
    private readonly PluginsPage _page;
    private readonly StackPanel _providerHost = new() { Spacing = 8 };
    private readonly ComboBox _logPick = new() { Width = 240 };
    private readonly TextBox _logBox = U.LogBox();
    private const string HostLogId = "_host"; // Not a valid extension ID.
    private readonly List<string> _logIds = new();
    public Control View { get; private set; } = null!;

    public DeveloperPanel(PluginsPage page)
    {
        _page = page;
        BuildDev();
    }

    private void BuildDev()
    {
        var zip = U.Btn(I18nCore.Tr("从 zip 安装"), BtnKind.Soft, async delegate
        {
            string? path = await Dlg.PickFile(I18nCore.Tr("选择扩展包"), "*.zip");
            if (path != null) await _page.InstallForDevAsync(path, dev: false);
        });
        var folder = U.Btn(I18nCore.Tr("从文件夹安装"), BtnKind.Soft, async delegate
        {
            string? path = await Dlg.PickFolder(I18nCore.Tr("选择扩展文件夹(里面有 tipcl-plugin.json)"));
            if (path != null) await _page.InstallForDevAsync(path, dev: false);
        });
        var link = U.Btn(I18nCore.Tr("链接开发文件夹"), BtnKind.Primary, async delegate
        {
            string? path = await Dlg.PickFolder(I18nCore.Tr("选择扩展开发文件夹(不复制,只记录路径)"));
            if (path != null) await _page.InstallForDevAsync(path, dev: true);
        });
        var local = U.Card(U.V(8,
            U.Section(I18nCore.Tr("本地安装"), I18nCore.Tr("zip / 文件夹会复制进 TipCL(先落暂存目录再原子替换);开发文件夹只链接,不复制")),
            U.H(8, zip, folder, link),
            U.Small(I18nCore.Tr("也可以直接把扩展 zip 或文件夹拖进这个页面。"))));

        var runtime = U.Card(U.V(6,
            U.Section(I18nCore.Tr("运行环境"), I18nCore.Tr("Node 扩展已能执行;.NET 扩展与内嵌网页仍不可用")),
            U.V(2,
                U.Field(I18nCore.Tr("Node 扩展"), U.Txt(string.Format(I18nCore.Tr("可用:自动查找 Node {0}+(PATH / runtime/node),必要时下载便携版"), TipCL.Core.Plugins.NodeRuntime.MinMajor), 13), null, 140),
                U.Field(I18nCore.Tr(".NET 扩展"), U.Muted(I18nCore.Tr("参考契约是 net48 的 TipCL 程序集 + WPF 界面类型,本进程加载不了")), null, 140),
                U.Field(I18nCore.Tr("网页界面"), U.Muted(I18nCore.Tr("没有内置网页视图;扩展给出的地址可以在浏览器里打开")), null, 140),
                U.Field(I18nCore.Tr("文件管理"), U.Txt(I18nCore.Tr("可用:安装 / 更新 / 卸载 / 启停 / 日志 / 数据目录"), 13), null, 140)),
            U.Small(I18nCore.Tr("扩展代码跑在独立的 node 宿主子进程里;内嵌网页界面还没有移植,只能在浏览器打开。"))));

        var providers = U.Card(U.V(8,
            U.Section(I18nCore.Tr("模型供应商"), I18nCore.Tr("给扩展直接调用模型用的 OpenAI 兼容端点(参考版由扩展宿主消费)")),
            _providerHost,
            U.Small(I18nCore.Tr("第一阶段的宿主 API 还没接 LLM / 凭据接口,所以这里不提供「添加供应商」入口;已存在的记录只做展示。"))));

        _logBox.Height = 300;
        _logPick.SelectionChanged += delegate { _ = LoadLogAsync(); };
        var logRefresh = U.Btn(I18nCore.Tr("刷新"), BtnKind.Chip, delegate { _ = LoadLogAsync(); }, "⟳");
        var logFolder = U.Btn(I18nCore.Tr("打开日志文件夹"), BtnKind.Chip, delegate { _page.OpenForDev(_page.DirsForDev.LogsRoot); });
        var logs = U.Card(U.V(8,
            U.Section(I18nCore.Tr("扩展日志"), I18nCore.Tr("安装、启停、失败原因都写在这里(plugin-logs/<id>.log)")),
            U.H(8, _logPick, logRefresh, logFolder),
            _logBox));
        View = new ScrollViewer
        {
            Content = U.V(10, local, runtime, providers, logs).Mk(15, 4, 15, 16),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    public async Task ReloadAsync()
    {
        await _page.EnsureInstalledForDevAsync();
        string keep = _logPick.SelectedIndex >= 0 && _logPick.SelectedIndex < _logIds.Count ? _logIds[_logPick.SelectedIndex] : "";
        _logIds.Clear();
        _logIds.AddRange(_page.InstalledForDev.Select(p => p.Id));
        _logIds.Add(HostLogId);
        var names = _page.InstalledForDev.Select(p => p.DisplayName).ToList();
        names.Add(I18nCore.Tr("宿主"));
        await Dispatcher.UIThread.InvokeAsync(delegate
        {
            _logPick.Items.Clear();
            foreach (string n in names) _logPick.Items.Add(n);
            int idx = _logIds.IndexOf(keep);
            _logPick.SelectedIndex = idx >= 0 ? idx : (_logIds.Count > 0 ? 0 : -1);
        });
        _providerHost.Children.Clear();
        var providers = _page.StoreForDev.Providers();
        if (providers.Count == 0)
        {
            _providerHost.Children.Add(U.Muted(I18nCore.Tr("没有额外供应商(默认的 tipcl 跟随 AI 设置)。")));
        }
        foreach (var p in providers)
        {
            _providerHost.Children.Add(U.RowCard(U.V(2,
                U.H(6, U.Txt(p.Name, 13, bold: true), U.Tag(p.Id)),
                U.Small(p.BaseUrl).Trim()), null, 10));
        }
        await LoadLogAsync();
    }

    private async Task LoadLogAsync()
    {
        int i = _logPick.SelectedIndex;
        if (i < 0 || i >= _logIds.Count)
        {
            _logBox.Text = "";
            return;
        }
        string id = _logIds[i];
        var dirs = _page.DirsForDev;
        string path = id == HostLogId ? Path.Combine(dirs.LogsRoot, "_host.log") : dirs.LogFile(id);
        string text;
        try
        {
            text = await Task.Run(() => File.Exists(path)
                ? string.Join("\n", File.ReadLines(path).TakeLast(400)) : I18nCore.Tr("(日志是空的)"));
        }
        catch (Exception ex) { text = I18nCore.Tr("读不到日志:") + ex.Message; }
        if (_logPick.SelectedIndex == i && i < _logIds.Count && _logIds[i] == id) _logBox.Text = text;
    }
}
