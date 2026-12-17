// 来源: Windows 版参考仓库 src/TipCL/Pages/SavesDialog.cs(M4-H P2 移植)。
// 存档管理:存档行(备份 / 导出 / 打开 / 装数据包 / 删除)+ 备份列表(还原 / 删除)+
// 截图 / 崩溃报告 / 日志(打开 / 导出)。
// 差异(见 DECISIONS D-19):Windows 侧存档行按 SaveRow POCO 取 Size/LastPlayed/Mode,
// 而 Core 实际返回的是 {name,path,icon,bytes,mtime} → 那三列在 Windows 上是空的;
// Linux 侧按实际键格式化(字节数 + 修改时间),不假装有「上次游玩 / 模式」。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Plugins;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Version;

/// <summary>存档管理对话框(照 Windows 版 SavesDialog)。</summary>
public static class SavesDialog
{
    // AI3-i18n:下拉文案现查词表(以前的静态只读数组在类型初始化时定死语言);选中项按下标映射到目录,
    // 不再拿文字和 Tr(...) 比 —— 以前下拉定在中文、界面切到 en 时,选「崩溃报告 / 日志」也会落到截图目录。
    internal static string[] MediaLabels => new[] { I18nCore.Tr("截图"), I18nCore.Tr("崩溃报告"), I18nCore.Tr("日志") };
    internal static readonly string[] MediaKinds = { "screenshots", "crash-reports", "logs" };

    /// <summary>下拉下标 → list_media 的 kind(越界时回落截图)。</summary>
    internal static string MediaKindAt(int index) => MediaKinds[index >= 0 && index < MediaKinds.Length ? index : 0];

    /// <summary>
    /// 存档入口（版本管理菜单等）：统一打开全局「存档管理」并定位到这个实例 / 版本。
    /// 原来的单版本对话框保留为 <see cref="ShowClassicAsync"/>（截图 / 崩溃报告 / 日志），从存档管理工具栏进入。
    /// </summary>
    public static Task ShowAsync(string instance, string version) => SaveManagerDialog.ShowAsync(instance, version);

    public static async Task ShowClassicAsync(string instance, string version)
    {
        var api = InProcessApi.Instance;
        var list = UiClass.V(8);
        var backups = UiClass.V(6);
        var media = UiClass.V(6);
        string[] mediaLabels = MediaLabels;
        var kind = UiClass.Combo(mediaLabels, mediaLabels[0], 130);
        var mediaCount = UiClass.Small("");

        // 插件启停会同时触发 Changed(id) 和 Changed("")，两次回调并发重载会互相清空/重填。
        // 每次重载领一个递增号，回来发现号变了就丢弃结果（只让最新一次落界面）。
        int reloadGeneration = 0;
        int mediaGeneration = 0;
        bool alive = true;
        bool actionBusy = false;

        async Task ReloadAsync()
        {
            int generation = ++reloadGeneration;
            var saves = await api.TryCallAsync<List<object?>>("list_saves", null, new { instance, version }) ?? new();
            if (!alive || generation != reloadGeneration) return;
            // 动作槽按钮（§1.1）：每次重载现取，插件停用/崩溃后按钮跟着消失。
            var pluginActions = PluginFacade.ActionsForSlot(PluginActions.SavesWorldRow);
            list.Children.Clear();
            if (saves.Count == 0)
                list.Children.Add(UiClass.Empty("World", I18nCore.Tr("这个版本还没有存档"), I18nCore.Tr("进游戏创建世界后会出现在这里")));
            foreach (var item in saves)
            {
                if (item is not PyDict d) continue;
                string name = Py.S(d.Get("name"));
                var col = UiClass.V(2,
                    UiClass.Txt(name, 13, bold: true).Trim(),
                    UiClass.Small(JoinMeta(GlobalModsDialog.SizeText(Py.Int(d.Get("bytes"))), TimeText(Py.Int(d.Get("mtime"))))));

                var acts = UiClass.H(6);
                if (TimelineUi.Open() is { } timeline)
                {
                    // 时光机入口（§13）：进 TimeMachineDialog，owner 取当前存档对话框，关闭后回到存档列表。
                    var timeMachine = UiClass.Btn(I18nCore.Tr("时光机"), BtnKind.Chip);
                    timeMachine.Name = "OpenTimeMachine";
                    timeMachine.Click += (_, _) => _ = Run(() => timeline.ShowAsync(instance, version, name, TopLevel.GetTopLevel(timeMachine) as Window), I18nCore.Tr("时光机打开失败"));
                    acts.Children.Add(timeMachine);
                }
                // 插件动作槽按钮紧挨着「时光机」：顺序由 Core 按 order 排好，这里不再重排。
                string worldDir = Py.S(d.Get("path"));
                foreach (PyDict action in pluginActions)
                    acts.Children.Add(PluginActionButton(instance, version, name, worldDir, action));
                acts.Children.Add(Chip(I18nCore.Tr("备份"), async () =>
                {
                    await Task.Run(() => Saves.BackupSave(new Instance(instance), name, string.IsNullOrEmpty(version) ? null : version));
                    ToastHost.Show(I18nCore.Tr("存档备份完成"), name, ToastKind.Success);
                    await ReloadAsync();
                }, I18nCore.Tr("备份失败")));
                acts.Children.Add(Chip(I18nCore.Tr("导出"), async () =>
                {
                    string? dest = await Dlg.SaveFile(I18nCore.Tr("导出存档"), name + ".zip");
                    if (dest == null) return;
                    await api.CallAsync<string>("export_save", new { instance, name, dest, version });
                    ToastHost.Show(I18nCore.Tr("已导出"), dest, ToastKind.Success);
                }, I18nCore.Tr("导出失败")));
                acts.Children.Add(Chip(I18nCore.Tr("打开"), async () => { await api.CallAsync<string>("open_save", new { instance, name, version }); }));
                acts.Children.Add(Chip(I18nCore.Tr("装数据包"), () => InstallDatapackAsync(instance, version, name), I18nCore.Tr("安装失败")));
                var del = UiClass.Btn(I18nCore.Tr("删除"), BtnKind.Danger, null);
                del.Click += (_, _) => _ = Execute(async () =>
                {
                    var request = new SaveManager.RemovalSelection(worldDir);
                    string action = request.AllowPermanent ? I18nCore.Tr("永久删除") : I18nCore.Tr("移到回收站");
                    string prompt = request.AllowPermanent
                        ? I18nCore.Tr("「{name}」会被永久删除,其中的建筑与进度都无法恢复。")
                        : I18nCore.Tr("「{name}」会移到回收站，需要时可以从回收站找回。");
                    if (!await Dlg.Confirm(I18nCore.Tr("删除存档"), prompt.Replace("{name}", name) + request.Notice,
                        action, I18nCore.Tr("取消"), danger: true)) return;
                    await Task.Run(() => request.Apply(permanent: request.AllowPermanent));
                    api.RaiseEvent(new ApiEvent { Event = "ui_changed" });
                    await ReloadAsync();
                }, I18nCore.Tr("删除失败"));
                acts.Children.Add(del);

                var grid = UiClass.G(null, "*,Auto");
                col.VCenter();
                grid.Add(col, 0, 0);
                acts.VCenter();
                grid.Add(acts, 0, 1);
                list.Children.Add(UiClass.RowCard(grid));
            }

            var backRows = await api.TryCallAsync<List<object?>>("list_save_backups", null, new { instance, version }) ?? new();
            if (!alive || generation != reloadGeneration) return;
            backups.Children.Clear();
            backups.Children.Add(UiClass.Txt(I18nCore.Tr("备份({n})").Replace("{n}", backRows.Count.ToString()), 12.5, bold: true));
            if (backRows.Count == 0) backups.Children.Add(UiClass.Muted(I18nCore.Tr("还没有备份")));
            // AI2-i18n-ux:游戏运行中存档还在被写入 → 禁用还原并提示(与 AI 工具 restore_save_backup 同口径)
            bool gameRunning = SavesRestore.GameRunning();
            if (gameRunning && backRows.Count > 0)
            {
                var hint = UiClass.Muted(SavesRestore.RunningHint);
                hint.Name = "SaveRestoreRunningHint";
                backups.Children.Add(hint);
            }
            foreach (var item in backRows.Take(20))
            {
                if (item is not PyDict d) continue;
                string bn = Py.S(d.Get("name"));
                var col = UiClass.V(1,
                    UiClass.Txt(bn, 12).Trim(),
                    UiClass.Small(JoinMeta(GlobalModsDialog.SizeText(Py.Int(d.Get("bytes"))), TimeText(Py.Int(d.Get("mtime"))),
                        Py.S(d.Get("kind_label")))));
                var acts = UiClass.H(6);
                // AI2-i18n-ux:还原 = 先自动备份当前存档再回滚(SaveBackups.RestoreWithSafetyBackup,与 AI 工具一致)
                var restore = Chip(I18nCore.Tr("还原"), async () =>
                {
                    if (SavesRestore.GameRunning())
                    {
                        ToastHost.Show(I18nCore.Tr("还原失败"), SavesRestore.RunningHint, ToastKind.Warning);
                        await ReloadAsync();
                        return;
                    }
                    var shown = (Path.GetFullPath(Worlds.SavesRoot(Saves.SelectedInstance(instance), version)), Py.S(d.Get("path")));
                    bool replace = SaveBackups.OverwriteOptions.Suggested;
                    string prompt = replace ? I18nCore.Tr("用「{name}」覆盖现有存档?还原前会先自动备份当前存档。")
                        : I18nCore.Tr("将「{name}」还原为副本？不会覆盖现有存档。");
                    if (await Dlg.Confirm(I18nCore.Tr("还原备份"), prompt.Replace("{name}", bn), I18nCore.Tr("还原")))
                    {
                        PyDict restored = await SavesRestore.RestoreAsync(instance, version, bn, overwrite: replace, shown: shown);
                        ToastHost.Show(I18nCore.Tr("已还原"), SavesRestore.DoneText(restored, bn), ToastKind.Success);
                        await ReloadAsync();
                    }
                }, I18nCore.Tr("还原失败"));
                restore.Name = "SaveRestoreButton";
                restore.IsEnabled = !gameRunning;
                if (gameRunning)
                {
                    ToolTip.SetTip(restore, SavesRestore.RunningHint);
                    ToolTip.SetShowOnDisabled(restore, true);
                }
                acts.Children.Add(restore);
                acts.Children.Add(Chip(I18nCore.Tr("删除"), async () =>
                {
                    if (!await Dlg.Confirm(I18nCore.Tr("删除备份"), bn, I18nCore.Tr("删除"), danger: true)) return;
                    await api.CallAsync<object>("delete_save_backup", new { instance, backup_name = bn, version });
                    await ReloadAsync();
                }, I18nCore.Tr("删除失败")));
                var grid = UiClass.G(null, "*,Auto");
                col.VCenter();
                grid.Add(col, 0, 0);
                acts.VCenter();
                grid.Add(acts, 0, 1);
                backups.Children.Add(grid);
            }
        }

        async Task ReloadMediaAsync()
        {
            int generation = ++mediaGeneration;
            string key = MediaKindAt(kind.SelectedIndex);
            var rows = await api.TryCallAsync<List<object?>>("list_media", null, new { instance, kind = key, version }) ?? new();
            if (!alive || generation != mediaGeneration) return;
            media.Children.Clear();
            mediaCount.Text = I18nCore.Tr("{n} 个文件").Replace("{n}", rows.Count.ToString());
            if (rows.Count == 0)
            {
                media.Children.Add(UiClass.Muted(I18nCore.Tr("这个目录还是空的")));
                return;
            }
            foreach (var item in rows.Take(60))
            {
                if (item is not PyDict d) continue;
                string path = Py.S(d.Get("path"));
                var col = UiClass.V(1,
                    UiClass.Txt(Py.S(d.Get("name")), 12.5).Trim(),
                    UiClass.Small(GlobalModsDialog.SizeText(Py.Int(d.Get("bytes")))));
                var acts = UiClass.H(6);
                acts.Children.Add(Chip(I18nCore.Tr("打开"), async () => { await api.TryCallAsync<bool>("open_media", false, new { path }); }));
                acts.Children.Add(Chip(I18nCore.Tr("导出"), async () =>
                {
                    string? dest = await Dlg.SaveFile(I18nCore.Tr("导出文件"), Py.S(d.Get("name")));
                    if (dest == null) return;
                    try
                    {
                        File.Copy(path, dest, overwrite: true);
                        ToastHost.Show(I18nCore.Tr("已导出"), dest, ToastKind.Success);
                    }
                    catch (Exception ex)
                    {
                        ToastHost.Show(I18nCore.Tr("导出失败"), ex.Message, ToastKind.Error);
                    }
                }));
                var grid = UiClass.G(null, "*,Auto");
                col.VCenter();
                grid.Add(col, 0, 0);
                acts.VCenter();
                grid.Add(acts, 0, 1);
                media.Children.Add(grid);
            }
        }

        kind.SelectionChanged += (_, _) => _ = Run(ReloadMediaAsync, I18nCore.Tr("读取失败"));

        var kindBar = UiClass.G(null, "Auto,Auto,*");
        kindBar.Add(UiClass.Txt(I18nCore.Tr("截图 / 日志"), 12.5, bold: true).VCenter(), 0, 0);
        kind.Mk(10, 0, 10, 0).VCenter();
        kindBar.Add(kind, 0, 1);
        kindBar.Add(mediaCount.VCenter(), 0, 2);

        var worlds = Scroll(list, 200);
        var body = UiClass.V(12,
            // PLUGIN-UI-EXT：saves.toolbar 挂载点（无插件按钮时是空 WrapPanel，不占高度）
            new TipCL.App.Pages.Plugins.PluginSlotHost(PluginSlots. SavesToolbar, () => PyDict.Of("instance", instance, "version", version ?? "")),
            worlds,
            UiClass.Sep(),
            UiClass.V(6, Scroll(backups, 150)),
            UiClass.Sep(),
            kindBar,
            Scroll(media, 170));
        TipCL.Presentation.SimpleLayoutHost.Bind(body, "aux.classic", worlds);

        Action<string> onPluginsChanged = id => Dispatcher.UIThread.Post(() =>
        {
            if (alive) _ = Run(ReloadAsync, I18nCore.Tr("读取失败"));
        });
        PluginFacade.Changed += onPluginsChanged;
        try
        {
            await ReloadAsync();
            await ReloadMediaAsync();
            await Dlg.Panel(I18nCore.Tr("存档管理 · {instance}").Replace("{instance}", instance) + (string.IsNullOrEmpty(version) ? "" : " / " + version), body, 780);
        }
        finally
        {
            alive = false;
            PluginFacade.Changed -= onPluginsChanged;
        }

        static ScrollViewer Scroll(Control inner, double h) => new()
        {
            Content = inner,
            MaxHeight = h,
            MinWidth = 560,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        async Task Execute(Func<Task> action, string? error = null)
        {
            if (actionBusy || !alive) return;
            actionBusy = true;
            list.IsEnabled = backups.IsEnabled = false;
            try { await Run(action, error); }
            finally { actionBusy = false; list.IsEnabled = backups.IsEnabled = true; }
        }

        Button Chip(string text, Func<Task> act, string? err = null)
        {
            var b = UiClass.Btn(text, BtnKind.Chip);
            b.Click += (_, _) => _ = Execute(act, err);
            return b;
        }
    }

    /// <summary>
    /// 插件动作槽按钮（v2 §1.1）：点击只发 ui.action 通知，不等插件返回；
    /// context 的 gameDir 从 list_saves 给的 worldDir 反推（worldDir = &lt;gameDir&gt;/saves/&lt;world&gt;），
    /// 这样隔离版本 / 共享存档两种布局都不用在这里再算一遍。
    /// </summary>
    internal static Button PluginActionButton(string instance, string version, string world, string worldDir, PyDict action)
    {
        PyDict spec = action.Get("spec") as PyDict ?? new PyDict();
        string id = Py.S(action.Get("id"));
        string label = Py.Strip(Py.S(spec.Get("label")));
        var btn = UiClass.Btn(label.Length > 0 ? label : id, BtnKind.Chip);
        btn.Name = "PluginAction_" + Py.S(action.Get("plugin")) + "_" + id;
        PyDict context = PyDict.Of(
            "instance", instance,
            "version", version,
            "gameDir", GameDirOf(worldDir),
            "world", world,
            "worldDir", worldDir);
        btn.Click += (_, _) => PluginFacade.DispatchAction(Py.S(action.Get("plugin")), id, PluginActions.SavesWorldRow, context);
        return btn;
    }

    private static string GameDirOf(string worldDir)
    {
        if (string.IsNullOrEmpty(worldDir)) return "";
        string savesDir = Path.GetDirectoryName(worldDir) ?? "";
        return savesDir.Length == 0 ? "" : (Path.GetDirectoryName(savesDir) ?? "");
    }

    /// <summary>把数据包装进某个存档的 datapacks(照 Windows InstallDatapackAsync)。</summary>
    internal static async Task InstallDatapackAsync(string instance, string version, string save)
    {
        var api = InProcessApi.Instance;
        var files = await api.CallAsync<List<string>>("get_installed_datapacks", new { instance, version }) ?? new();
        if (files.Count == 0)
        {
            await Dlg.Alert(I18nCore.Tr("没有数据包"), I18nCore.Tr("先到「下载 → 数据包」装一个,再回来装进存档。"));
            return;
        }
        var pick = UiClass.Combo(files, files[0], 320);
        if (!await Dlg.Ask(I18nCore.Tr("装进存档 · {save}").Replace("{save}", save), UiClass.V(8, UiClass.Muted(I18nCore.Tr("选择要装进这个世界的数据包")), pick), I18nCore.Tr("安装"))) return;
        string file = pick.SelectedItem as string ?? files[0];
        string dest = await api.CallAsync<string>("install_datapack_into_save", new
        {
            instance,
            filename = file,
            explicit_source = true,
            save_name = save,
            version,
        }) ?? "";
        ToastHost.Show(I18nCore.Tr("已安装"), dest.Length > 0 ? dest : file, ToastKind.Success);
    }

    /// <summary>装进哪个存档目录(隔离版本各有自己的 saves;照 Windows PickSaveTargetAsync)。</summary>
    public static async Task<string?> PickSaveTargetAsync(string instance, string title)
    {
        var api = InProcessApi.Instance;
        var rows = await api.TryCallAsync<List<ModsTarget>>("get_saves_targets", null, new { instance }) ?? new();
        if (rows.Count <= 1) return rows.Count == 1 ? rows[0].Value : "";
        var pick = UiClass.Combo(rows.Select(r => r.Label), rows[0].Label, 320);
        if (!await Dlg.Ask(title, UiClass.V(8, UiClass.Muted(I18nCore.Tr("装进哪个版本的存档目录?")), pick), I18nCore.Tr("继续"))) return null;
        int i = Math.Max(0, pick.SelectedIndex);
        return i < rows.Count ? rows[i].Value : "";
    }

    private static string TimeText(long unixSeconds)
    {
        if (unixSeconds <= 0) return "";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string JoinMeta(params string[] parts)
        => string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));

    private static async Task Run(Func<Task> work, string? errTitle = null)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            if (errTitle != null) ToastHost.Show(errTitle, ex.Message, ToastKind.Warning);
            else AppLog.Warn("存档管理失败: " + ex.Message);
        }
    }
}
