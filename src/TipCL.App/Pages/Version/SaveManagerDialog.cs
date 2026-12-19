// 全局「存档管理」（Avalonia，对齐 Windows 版 windos/src/TipCL/Pages/SaveManagerDialog.cs）。
//
// 入口：实例库「版本选择」头部的「存档管理」、版本管理里的「存档管理...」菜单、实例详情「存档」分段的「管理」。
// 不新增顶部页签。左侧 实例 → 共享存档 / 存档隔离版本 → 世界（可勾选批量），右侧详情 + 时光机 + 操作。
// 业务在 TipCL.Core.Launcher.SaveManager（两套 UI 共用）；还原走 SavesRestore（先自动备份再回滚，游戏运行中拒绝）。
// 原 SavesDialog（截图 / 崩溃报告 / 日志 + 插件动作槽）保留为 ShowClassicAsync，从工具栏进入；
// 插件的世界行动作槽（PluginActions.SavesWorldRow）在详情的操作区里同样显示。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;
using UiClass = TipCL.App.Ui.Ui;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Version;

public sealed class SaveManagerDialog
{
    private readonly InProcessApi _api = InProcessApi.Instance;
    private readonly Dictionary<string, WorldSummary> _cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
    private readonly StackPanel _tree = UiClass.V(4);
    private readonly StackPanel _detail = UiClass.V(12);
    private readonly TextBox _search = UiClass.Input(I18nCore.Tr("搜索存档"), "", 220);
    private readonly TextBlock _batchText = UiClass.Small("");
    private readonly List<Button> _batchButtons = new();
    private readonly string _focusInstance;
    private readonly string _focusVersion;
    private readonly string _focusWorld;
    private readonly Func<string, string, WorldSummary> _readDetail;
    private List<SaveGroup> _groups = new();
    private SaveGroup? _group;
    private string _world = "";
    private int _detailToken;
    private int _reloadToken;
    private bool _closed;
    private bool _actionsBusy;
    private Window? _owner;
    private Control? _catalogNotice;

    private SaveManagerDialog(string? instance, string? version, string? world, Func<string, string, WorldSummary> readDetail)
    {
        _focusInstance = instance ?? "";
        _focusVersion = version ?? "";
        _focusWorld = world ?? "";
        _readDetail = readDetail;
    }

    /// <summary>打开全局存档管理；给了实例 / 版本 / 世界就定位过去。关闭后返回。</summary>
    public static Task ShowAsync(string? instance = null, string? version = null, string? world = null, Window? owner = null) =>
        ShowCoreAsync(instance, version, world, owner, (dir, folder) => SaveManager.Describe(dir, folder));

    // Mounted tests use literal fixture facts without the platform process-lock probe.
    internal static Task ShowForTestsAsync(string instance, string version, string world, Window owner,
        Func<string, string, WorldSummary> readDetail) => ShowCoreAsync(instance, version, world, owner, readDetail);

    private static async Task ShowCoreAsync(string? instance, string? version, string? world, Window? owner,
        Func<string, string, WorldSummary> readDetail)
    {
        var dlg = new SaveManagerDialog(instance, version, world, readDetail);
        Dlg.PanelHandle handle = Dlg.OpenPanel(I18nCore.Tr("存档管理"), dlg.Build(), 1080, owner);
        dlg._owner = handle.Window;
        // 插件启停 / 动作注册变化时重画（世界行动作槽跟着增减），与原 SavesDialog 一致
        bool alive = true;
        Action<string> onPluginsChanged = changedId => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (alive) _ = Run(() => dlg.ReloadAsync(false), I18nCore.Tr("读取失败"));
        });
        var composition = CompositionHost.Current;
        void OnPolicyChanged(string capability)
        {
            if (capability == BusinessServices.Saves) onPluginsChanged(capability);
        }
        PluginFacade.Changed += onPluginsChanged;
        composition.Changed += OnPolicyChanged;
        try
        {
            await Run(() => dlg.ReloadAsync(true), I18nCore.Tr("读取失败"));
            await handle.Closed;
        }
        finally
        {
            alive = false;
            dlg._closed = true;
            dlg._detailToken++;
            dlg._reloadToken++;
            PluginFacade.Changed -= onPluginsChanged;
            composition.Changed -= OnPolicyChanged;
        }
    }

    private static string CheckKey(SaveGroup g, string folder) => g.Key + "\n" + folder;

    // ————— 布局 —————

    private Control Build()
    {
        _search.TextChanged += (_, _) => RenderTree();
        var import = U.Btn(I18nCore.Tr("导入存档"), BtnKind.Soft, (_, _) => _ = RunAction(ImportAsync, I18nCore.Tr("导入失败")), "Import");
        var media = U.Btn(I18nCore.Tr("截图 / 日志"), BtnKind.Chip, (_, _) =>
        {
            SaveGroup? g = _group ?? _groups.FirstOrDefault();
            if (g != null) _ = Run(() => SavesDialog.ShowClassicAsync(g.Instance, g.VersionId));
        });
        var refresh = U.Btn(I18nCore.Tr("刷新"), BtnKind.Chip, (_, _) =>
        {
            _cache.Clear();
            _ = Run(() => ReloadAsync(false), I18nCore.Tr("读取失败"));
        }, "Refresh");
        // PLUGIN-SLOT: saves.toolbar
        var toolbar = UiClass.G(null, "Auto,*,Auto,Auto,Auto");
        toolbar.Add(_search.VCenter(), 0, 0);
        toolbar.Add(import.VCenter().Mk(8, 0, 0, 0), 0, 2);
        toolbar.Add(media.VCenter().Mk(8, 0, 0, 0), 0, 3);
        toolbar.Add(refresh.VCenter().Mk(8, 0, 0, 0), 0, 4);

        _batchButtons.Add(Chip(I18nCore.Tr("备份所选"), BatchBackupAsync, I18nCore.Tr("备份失败")));
        _batchButtons.Add(Chip(I18nCore.Tr("导出所选"), BatchExportAsync, I18nCore.Tr("导出失败")));
        _batchButtons.Add(Chip(I18nCore.Tr("复制所选到…"), () => CopyToAsync(CheckedItems()), I18nCore.Tr("复制失败")));
        var batchDelete = UiClass.Btn(I18nCore.Tr("删除所选"), BtnKind.Danger);
        batchDelete.Click += (_, _) => _ = RunAction(() => DeleteAsync(CheckedItems()), I18nCore.Tr("删除失败"));
        _batchButtons.Add(batchDelete);
        var clear = UiClass.Btn(I18nCore.Tr("取消勾选"), BtnKind.Ghost);
        clear.Click += (_, _) =>
        {
            _checked.Clear();
            RenderTree();
        };
        _batchButtons.Add(clear);
        var batch = UiClass.H(6, new Control[] { _batchText.VCenter().Mk(0, 0, 6, 0) }.Concat(_batchButtons).ToArray());
        UpdateBatch();

        var left = UiClass.Card(Scroll(_tree), 10);
        var right = UiClass.Card(Scroll(_detail), 16);
        var body = UiClass.G(null, "300,14,*");
        body.Add(left, 0, 0);
        body.Add(right, 0, 2);
        TipCL.Presentation.SimpleLayoutHost.Bind(body, "aux.workspace", right);
        TipCL.Presentation.SimpleLayoutHost.Bind(batch, "aux.batch", _batchButtons[1], _batchButtons[2], batchDelete);
        var timeline = TimelineUi.Open();
        var sections = new List<Control> { toolbar };
        _catalogNotice = UiClass.Pane(UiClass.Txt(I18nCore.Tr("存档展示策略不可用，已切换为应急展示：分组、标签和排序可能有所不同。可在「扩展」里恢复默认，或选用一个自带存档展示的扩展。"), 12.5), "B.WarnSoft");
        _catalogNotice.IsVisible = !BusinessServices.SaveCatalog.Available;
        sections.Add(_catalogNotice);
        if (timeline != null) sections.Add(timeline.Bar(() => { _cache.Clear(); return ShowDetailAsync(); }));
        sections.Add(batch);
        sections.Add(body);
        return UiClass.V(10, sections.ToArray());

        static ScrollViewer Scroll(Control inner) => new()
        {
            Content = inner,
            MaxHeight = 560,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    // ————— 数据 —————

    private async Task ReloadAsync(bool applyFocus)
    {
        int token = ++_reloadToken;
        _detailToken++;
        _tree.Children.Clear();
        _tree.Children.Add(UiClass.Muted(I18nCore.Tr("读取中…")));
        var catalog = BusinessServices.SaveCatalog;
        if (_catalogNotice != null) _catalogNotice.IsVisible = !catalog.Available;
        var groups = await Task.Run(() => SaveManager.Groups());
        if (_closed || token != _reloadToken || !ReferenceEquals(catalog, BusinessServices.SaveCatalog)) return;
        _groups = groups;
        SaveGroup? keep = _group;
        _group = null;
        if (applyFocus && _focusInstance.Length > 0)
        {
            _group = _groups.FirstOrDefault(g => g.Instance == _focusInstance && g.VersionId == _focusVersion)
                ?? _groups.FirstOrDefault(g => g.Instance == _focusInstance);
            _world = _group != null && _group.Worlds.Contains(_focusWorld) ? _focusWorld : (_group?.Worlds.FirstOrDefault() ?? "");
        }
        else if (keep != null)
        {
            _group = _groups.FirstOrDefault(g => g.Key == keep.Key);
            if (_group != null && !_group.Worlds.Contains(_world)) _world = _group.Worlds.FirstOrDefault() ?? "";
        }
        if (_group == null)
        {
            _group = _groups.FirstOrDefault(g => g.Worlds.Count > 0) ?? _groups.FirstOrDefault();
            _world = _group?.Worlds.FirstOrDefault() ?? "";
        }
        RenderTree();
        await ShowDetailAsync();
    }

    private void RenderTree()
    {
        _tree.Children.Clear();
        string q = (_search.Text ?? "").Trim();
        var visible = new HashSet<string>(StringComparer.Ordinal);
        if (_groups.Count == 0)
        {
            _tree.Children.Add(UiClass.Empty("World", I18nCore.Tr("还没有实例"), I18nCore.Tr("先在实例库里添加或新建一个实例")));
            _checked.Clear();
            UpdateBatch();
            return;
        }
        foreach (var section in BusinessServices.SaveCatalog.Presentation.Groups(_groups))
        {
            int total = section.Groups.Sum(g => g.Worlds.Count);
            var head = UiClass.G(null, "*,Auto");
            head.Add(UiClass.Txt(section.Title, 13.5, bold: true).Trim().VCenter(), 0, 0);
            head.Add(UiClass.Small(total.ToString(CultureInfo.InvariantCulture)).VCenter(), 0, 1);
            _tree.Children.Add(head.Mk(4, 8, 4, 2));
            foreach (SaveGroup g in section.Groups)
            {
                var worlds = g.Worlds.Where(w => Matches(g, w, q)).ToList();
                if (q.Length > 0 && worlds.Count == 0) continue;
                if (section.ShowNested)
                    _tree.Children.Add(UiClass.Small(g.Label + " · " + g.Worlds.Count.ToString(CultureInfo.InvariantCulture)).Mk(10, 4, 4, 2));
                if (worlds.Count == 0) _tree.Children.Add(UiClass.Muted(I18nCore.Tr("还没有存档")).Mk(14, 0, 0, 4));
                foreach (string w in worlds)
                {
                    visible.Add(CheckKey(g, w));
                    _tree.Children.Add(WorldRow(g, w));
                }
            }
        }
        // A changed filter or extension must not leave hidden worlds in the destructive selection.
        _checked.IntersectWith(visible);
        if (_group != null && _world.Length > 0 && !visible.Contains(CheckKey(_group, _world)))
        {
            _world = "";
            _detailToken++;
            _detail.Children.Clear();
            _detail.Children.Add(UiClass.Muted(I18nCore.Tr("请从左侧选择存档")));
        }
        UpdateBatch();
    }

    private bool Matches(SaveGroup g, string folder, string q)
    {
        var filter = TipCL.Core.Plugins.BusinessServices.SaveCatalog;
        return filter.Includes(folder, q) ||
            (_cache.TryGetValue(CheckKey(g, folder), out var world) && filter.Includes(world.LevelName, q));
    }

    private Control WorldRow(SaveGroup g, string folder)
    {
        string key = CheckKey(g, folder);
        var check = UiClass.Check("", _checked.Contains(key));
        check.Click += (_, _) =>
        {
            if (check.IsChecked == true) _checked.Add(key);
            else _checked.Remove(key);
            UpdateBatch();
        };
        string title = _cache.TryGetValue(key, out WorldSummary? s) ? s.DisplayName : folder;
        var grid = UiClass.G(null, "Auto,*");
        grid.Add(check.VCenter(), 0, 0);
        grid.Add(UiClass.V(0, UiClass.Txt(title, 12.5, bold: true).Trim(), title != folder ? UiClass.Small(folder).Trim() : null).VCenter().Mk(4, 0, 0, 0), 0, 1);
        var row = UiClass.RowCard(grid, (_, _) =>
        {
            _group = g;
            _world = folder;
            RenderTree();
            _ = Run(ShowDetailAsync, I18nCore.Tr("读取失败"));
        }, 7);
        if (_group != null && _group.Key == g.Key && _world == folder) row.Dyn(Border.BackgroundProperty, "B.LineSoft");
        row.Name = "SaveWorldRow";
        return row.Mk(6, 0, 0, 0);
    }

    private void UpdateBatch()
    {
        int n = _checked.Count;
        _batchText.Text = n == 0 ? I18nCore.Tr("勾选左侧存档可批量操作") : I18nCore.Tr("已选 {n} 个存档").Replace("{n}", n.ToString(CultureInfo.InvariantCulture));
        foreach (Button b in _batchButtons) b.IsEnabled = n > 0 && !_actionsBusy;
    }

    private List<(SaveGroup Group, string Folder)> CheckedItems()
    {
        var list = new List<(SaveGroup, string)>();
        foreach (SaveGroup g in _groups)
            foreach (string w in g.Worlds)
                if (_checked.Contains(CheckKey(g, w))) list.Add((g, w));
        return list;
    }

    // ————— 详情 —————

    private async Task ShowDetailAsync()
    {
        int token = ++_detailToken;
        _detail.Children.Clear();
        SaveGroup? g = _group;
        string folder = _world;
        if (g != null && folder.Length == 0 && g.Worlds.Count > 0)
        {
            _detail.Children.Add(UiClass.Muted(I18nCore.Tr("请从左侧选择存档")));
            return;
        }
        if (g == null || folder.Length == 0)
        {
            _detail.Children.Add(UiClass.Empty("World", I18nCore.Tr("这个版本还没有存档"), I18nCore.Tr("进游戏创建世界后会出现在这里，也可以用「导入存档」放进来")));
            return;
        }
        _detail.Children.Add(UiClass.Muted(I18nCore.Tr("读取中…")));
        var presentation = BusinessServices.SaveCatalog.Presentation;
        WorldSummary s = await Task.Run(() => _readDetail(g.GameDir, folder));
        if (_closed || token != _detailToken || !ReferenceEquals(presentation, BusinessServices.SaveCatalog.Presentation)) return;
        bool renamed = !_cache.TryGetValue(CheckKey(g, folder), out WorldSummary? old) || old.DisplayName != s.DisplayName;
        _cache[CheckKey(g, folder)] = s;
        if (renamed) RenderTree();
        if (token != _detailToken) return;
        var size = UiClass.Small(I18nCore.Tr("计算中…"));
        RenderDetail(g, s, size, presentation);
        long bytes = await Task.Run(() => SaveManager.DirSize(s.Path));
        s.Bytes = bytes;
        if (!_closed && token == _detailToken) size.Text = GlobalModsDialog.SizeText(bytes);
    }

    private void RenderDetail(SaveGroup g, WorldSummary s, TextBlock size, SaveViewPlan presentation)
    {
        _detail.Children.Clear();
        var tags = UiClass.H(6);
        foreach (SaveViewFact fact in presentation.Tags)
            if (DetailValue(g, s, size, fact, tag: true) is { } value) tags.Children.Add(value);
        if (s.Locked) tags.Children.Add(UiClass.Tag(I18nCore.Tr("游戏正在使用"), "B.Danger"));
        var head = UiClass.G(null, "Auto,*");
        head.Add(Icon(s.IconPath, 72), 0, 0);
        head.Add(UiClass.V(4,
            UiClass.Txt(s.DisplayName, 18, bold: true).Trim(),
            UiClass.Small(I18nCore.Tr("文件夹：{folder}").Replace("{folder}", s.Folder)).Trim(),
            tags).VCenter().Mk(14, 0, 0, 0), 0, 1);
        _detail.Children.Add(head);
        if (!s.LevelDatOk) _detail.Children.Add(UiClass.Muted(I18nCore.Tr("level.dat 读不出来，世界可能已损坏；仍可备份、导出或从备份恢复")).Wrap());

        var copySeed = UiClass.Btn(I18nCore.Tr("复制"), BtnKind.Ghost, (sender, _e) =>
        {
            var top = TopLevel.GetTopLevel(sender as Control);
            if (top?.Clipboard != null && s.Seed.Length > 0)
            {
                _ = top.Clipboard.SetTextAsync(s.Seed);
                ToastHost.Show(I18nCore.Tr("已复制"), s.Seed, ToastKind.Success);
            }
        });
        copySeed.IsVisible = s.Seed.Length > 0;
        var info = UiClass.V(6,
            UiClass.Field(I18nCore.Tr("种子"), UiClass.H(6, UiClass.Mono(s.Seed.Length > 0 ? s.Seed : I18nCore.Tr("未知")).VCenter(), copySeed), null, 96));
        foreach (SaveViewFact fact in presentation.Facts)
            if (DetailValue(g, s, size, fact, tag: false) is { } value) info.Children.Add(value);
        info.Children.Add(UiClass.Field(I18nCore.Tr("位置"), UiClass.Small(s.Path).Wrap(), null, 96));
        TipCL.Presentation.SimpleLayoutHost.Bind(info, "aux.world-info");
        _detail.Children.Add(info);
        _detail.Children.Add(UiClass.Sep());
        if (TimelineUi.Open() is { } timeline)
        {
            int current = _detailToken;
            _detail.Children.Add(timeline.Card(g, s, ShowDetailAsync, _owner,
                () => !_closed && current == _detailToken, RunAction));
            _detail.Children.Add(UiClass.Sep());
        }
        // Recovery of interrupted ordinary restores belongs to the launcher.
        var interrupted = UiClass.V(2);
        _detail.Children.Add(interrupted);
        int detailToken = _detailToken;
        _ = Run(async () =>
        {
            string instName = g.Instance, versionId = g.VersionId, folder = s.Folder;
            List<string> left = await Task.Run(() =>
            {
                var inst = new Instance(instName);
                var names = new List<string>();
                try
                {
                    foreach (object o in Saves.InterruptedRestores(inst, versionId.Length == 0 ? null! : versionId))
                    {
                        if (o is not PyDict d) continue;
                        string target = Py.S(d.Get("target"));
                        string prev = Py.S(d.Get("previous"));
                        if (prev.Length > 0 && (target.Length == 0 || string.Equals(target, folder, StringComparison.OrdinalIgnoreCase))) names.Add(prev);
                    }
                }
                catch (Exception)
                {
                }
                return names;
            });
            if (_closed || detailToken != _detailToken) return;
            foreach (string n in left)
                interrupted.Children.Add(UiClass.Txt(I18nCore.Tr("有一次存档还原中途被打断，留下了原存档：{name}（没有删除，请确认后自行处理）").Replace("{name}", n), 12, false, "B.WarnInk").Wrap());
        }, I18nCore.Tr("读取失败"));
        _detail.Children.Add(UiClass.Txt(I18nCore.Tr("操作"), 13, bold: true));
        _detail.Children.Add(Actions(g, s));
    }

    private static Control? DetailValue(SaveGroup g, WorldSummary s, TextBlock size, SaveViewFact fact, bool tag)
    {
        if (fact == SaveViewFact.Size)
        {
            if (!tag) return UiClass.Field(I18nCore.Tr("大小"), size, null, 96);
            var badge = UiClass.Tag("");
            badge.Child = size;
            return badge;
        }
        (string label, string text) = fact switch
        {
            SaveViewFact.Version => (I18nCore.Tr("版本"), s.VersionName),
            SaveViewFact.Mode => ("", SaveManager.GameModeText(s)),
            SaveViewFact.Difficulty => ("", SaveManager.DifficultyText(s.Difficulty)),
            SaveViewFact.Cheats => ("", s.Cheats ? I18nCore.Tr("允许作弊") : ""),
            SaveViewFact.LastPlayed => (I18nCore.Tr("最后游玩"), FormatTime(s.LastPlayedMs)),
            SaveViewFact.Owner => (I18nCore.Tr("所属"), g.Instance + " · " + g.Label),
            _ => ("", ""),
        };
        if (text.Length == 0) return null;
        if (tag) return UiClass.Tag(text);
        var value = UiClass.Small(text);
        if (fact == SaveViewFact.Owner) value.Trim();
        return label.Length == 0 ? value : UiClass.Field(label, value, null, 96);
    }

    private Control Actions(SaveGroup g, WorldSummary s)
    {
        var wrap = new WrapPanel();
        var secondary = new List<Button>();
        void More(Button b) { secondary.Add(b); Add(b); }
        void Add(Button b)
        {
            b.Margin = new Thickness(0, 0, 8, 8);
            wrap.Children.Add(b);
        }
        Add(Chip(I18nCore.Tr("打开文件夹"), async () => { await _api.CallAsync<string>("open_save", new { instance = g.Instance, name = s.Folder, version = g.VersionId }); }));
        More(Chip(I18nCore.Tr("重命名…"), () => RenameAsync(g, s), I18nCore.Tr("重命名失败")));
        More(Chip(I18nCore.Tr("复制到…"), () => CopyToAsync(new List<(SaveGroup, string)> { (g, s.Folder) }), I18nCore.Tr("复制失败")));
        Add(Chip(I18nCore.Tr("备份"), async () =>
        {
            await Task.Run(() => Saves.BackupSave(new Instance(g.Instance), s.Folder, g.VersionId.Length == 0 ? null : g.VersionId));
            ToastHost.Show(I18nCore.Tr("存档备份完成"), s.DisplayName, ToastKind.Success);
        }, I18nCore.Tr("备份失败")));
        Add(Chip(I18nCore.Tr("从备份恢复…"), () => RestoreAsync(g, s), I18nCore.Tr("还原失败")));
        More(Chip(I18nCore.Tr("导出 zip…"), async () =>
        {
            string? dest = await Dlg.SaveFile(I18nCore.Tr("导出存档"), s.Folder + ".zip");
            if (dest == null) return;
            await _api.CallAsync<string>("export_save", new { instance = g.Instance, name = s.Folder, dest, version = g.VersionId });
            ToastHost.Show(I18nCore.Tr("已导出"), dest, ToastKind.Success);
        }, I18nCore.Tr("导出失败")));
        More(Chip(I18nCore.Tr("装数据包…"), () => SavesDialog.InstallDatapackAsync(g.Instance, g.VersionId, s.Folder), I18nCore.Tr("安装失败")));
        // 插件动作槽（与原存档对话框同一个槽位 saves.world-row）：单独一条横向按钮条，按 order 排列，整体参与换行
        var pluginStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 8, 8) };
        foreach (PyDict action in PluginFacade.ActionsForSlot(PluginActions.SavesWorldRow))
            pluginStrip.Children.Add(SavesDialog.PluginActionButton(g.Instance, g.VersionId, s.Folder, s.Path, action));
        if (pluginStrip.Children.Count > 0) wrap.Children.Add(pluginStrip);
        var del = UiClass.Btn(I18nCore.Tr("删除"), BtnKind.Danger);
        del.Click += (_, _) => _ = RunAction(() => DeleteAsync(new List<(SaveGroup, string)> { (g, s.Folder) }), I18nCore.Tr("删除失败"));
        More(del);
        TipCL.Presentation.SimpleLayoutHost.Bind(wrap, "aux.world-tools", secondary.ToArray());
        return wrap;
    }

    // ————— 单个操作 —————

    private async Task RenameAsync(SaveGroup g, WorldSummary s)
    {
        var folder = UiClass.Input("", s.Folder);
        var level = UiClass.Input("", s.LevelName);
        var err = UiClass.Small("");
        err.Dyn(TextBlock.ForegroundProperty, "B.Danger");
        var body = UiClass.V(10,
            UiClass.Field(I18nCore.Tr("文件夹名"), folder, I18nCore.Tr("磁盘上的目录名"), 96),
            UiClass.Field(I18nCore.Tr("世界名"), level, I18nCore.Tr("游戏里显示的名字（level.dat）"), 96),
            UiClass.Small(I18nCore.Tr("时光机时间线按世界 id 记录，改名不会丢失")).Wrap(),
            err);
        while (await Dlg.Ask(I18nCore.Tr("重命名存档"), body, I18nCore.Tr("保存"), owner: _owner))
        {
            string newFolder = (folder.Text ?? "").Trim();
            string newLevel = (level.Text ?? "").Trim();
            string problem = SaveManager.ValidateFolderName(newFolder);
            if (problem.Length > 0)
            {
                err.Text = problem;
                continue;
            }
            string? levelArg = newLevel.Length > 0 && newLevel != s.LevelName ? newLevel : null;
            string dst = await Task.Run(() => SaveManager.Rename(g.GameDir, s.Folder, newFolder, levelArg));
            _cache.Remove(CheckKey(g, s.Folder));
            _checked.Remove(CheckKey(g, s.Folder));
            _world = Path.GetFileName(dst);
            ToastHost.Show(I18nCore.Tr("已重命名"), _world, ToastKind.Success);
            await ReloadAsync(false);
            return;
        }
    }

    private async Task RestoreAsync(SaveGroup g, WorldSummary s)
    {
        string savesDir = Path.GetFullPath(g.SavesDir);
        var rows = (await _api.TryCallAsync<List<object?>>("list_save_backups", null, new { instance = g.Instance, name = s.Folder, version = g.VersionId }) ?? new())
            .OfType<PyDict>().ToList();
        if (rows.Count == 0)
        {
            await Dlg.Alert(I18nCore.Tr("没有备份"), I18nCore.Tr("「{name}」还没有备份。先点「备份」做一份。").Replace("{name}", s.DisplayName), _owner);
            return;
        }
        if (SavesRestore.GameRunning())
        {
            ToastHost.Show(I18nCore.Tr("还原失败"), SavesRestore.RunningHint, ToastKind.Warning);
            return;
        }
        var labels = rows.Select(d => Py.S(d.Get("name")) + " · " + GlobalModsDialog.SizeText(Py.Int(d.Get("bytes"))) + " · " + FormatTime(Py.Int(d.Get("mtime")) * 1000) + " · " + Py.S(d.Get("kind_label"))).ToList();
        var pick = UiClass.Combo(labels, labels[0], 420);
        var (canOverwrite, suggestOverwrite) = SaveBackups.OverwriteOptions;
        var overwrite = UiClass.Check(I18nCore.Tr("覆盖现有存档（覆盖前会自动再备份一次）"), suggestOverwrite);
        overwrite.IsEnabled = canOverwrite;
        if (!await Dlg.Ask(I18nCore.Tr("从备份恢复 · {name}").Replace("{name}", s.DisplayName),
                UiClass.V(10, UiClass.Muted(I18nCore.Tr("选择要恢复的备份")), pick, overwrite, UiClass.Small(I18nCore.Tr("不覆盖时会恢复成一个新的存档文件夹")).Wrap()),
                I18nCore.Tr("恢复"), owner: _owner))
            return;
        var row = rows[Math.Max(0, pick.SelectedIndex)];
        string backup = Py.S(row.Get("name"));
        PyDict restored = await SavesRestore.RestoreSelectedAsync(g.Instance, g.VersionId, backup, s.Folder,
            overwrite.IsChecked == true, savesDir, Py.S(row.Get("path")));
        ToastHost.Show(I18nCore.Tr("已还原"), SavesRestore.DoneText(restored, backup), ToastKind.Success);
        _cache.Remove(CheckKey(g, s.Folder));
        await ReloadAsync(false);
    }

    private async Task<SaveGroup?> PickTargetAsync(string title, string hint)
    {
        if (_groups.Count == 0)
        {
            await Dlg.Alert(title, I18nCore.Tr("没有其他可用的存档目录。给版本开启「存档隔离」后，它会有自己的存档目录。"), _owner);
            return null;
        }
        var targets = _groups.ToList();
        var labels = targets.Select(x => x.Instance + " · " + x.Label).ToList();
        int idx = _group != null ? Math.Max(0, _groups.FindIndex(x => x.Key == _group.Key)) : 0;
        var pick = UiClass.Combo(labels, labels[idx], 420);
        if (!await Dlg.Ask(title, UiClass.V(8, UiClass.Muted(hint), pick), I18nCore.Tr("继续"), owner: _owner)) return null;
        return targets[Math.Max(0, pick.SelectedIndex)];
    }

    private async Task CopyToAsync(List<(SaveGroup Group, string Folder)> items)
    {
        if (items.Count == 0) return;
        // 允许复制到同一个目录（= 克隆一份，自动加序号）
        SaveGroup? target = await PickTargetAsync(I18nCore.Tr("复制存档到…"), I18nCore.Tr("复制到哪个版本的存档目录？不会覆盖已有存档，复制品的时光机时间线从零开始。"));
        if (target == null) return;
        var done = new List<string>();
        var failed = new List<string>();
        foreach ((SaveGroup g, string folder) in items)
        {
            try
            {
                string dst = await Task.Run(() => SaveManager.Copy(Path.Combine(g.SavesDir, folder), target.SavesDir));
                done.Add(Path.GetFileName(dst));
            }
            catch (Exception ex)
            {
                failed.Add(I18nCore.Tr("{name}：{error}").Replace("{name}", folder).Replace("{error}", ex.Message));
            }
        }
        Report(I18nCore.Tr("已复制 {n} 个存档").Replace("{n}", done.Count.ToString(CultureInfo.InvariantCulture)), failed);
        _group = target;
        _world = done.LastOrDefault() ?? _world;
        await ReloadAsync(false);
    }

    private async Task DeleteAsync(List<(SaveGroup Group, string Folder)> items)
    {
        if (items.Count == 0) return;
        var selected = await Task.Run(() => items.Select(item =>
            new SaveManager.RemovalSelection(Path.Combine(item.Group.SavesDir, item.Folder))).ToArray());
        string body = items.Count == 1
            ? I18nCore.Tr("「{name}」会移到回收站，需要时可以从回收站找回。").Replace("{name}", items[0].Folder)
            : I18nCore.Tr("选中的 {n} 个存档会移到回收站，需要时可以从回收站找回。").Replace("{n}", items.Count.ToString(CultureInfo.InvariantCulture));
        if (!await Dlg.Confirm(I18nCore.Tr("删除存档"), body + selected[0].Notice, I18nCore.Tr("移到回收站"), I18nCore.Tr("取消"), danger: true, owner: _owner)) return;
        var notRecycled = new List<SaveManager.RemovalSelection>();
        var failed = new List<string>();
        int ok = 0;
        foreach (var request in selected)
        {
            try
            {
                if (await Task.Run(() => request.Apply())) ok++;
                else notRecycled.Add(request);
            }
            catch (Exception ex)
            {
                failed.Add(I18nCore.Tr("{name}：{error}").Replace("{name}", request.Folder).Replace("{error}", ex.Message));
            }
        }
        if (notRecycled.Count > 0 && await Dlg.Confirm(I18nCore.Tr("回收站不可用"),
                I18nCore.Tr("有 {n} 个存档没能移到回收站。要永久删除吗？永久删除后无法恢复。").Replace("{n}", notRecycled.Count.ToString(CultureInfo.InvariantCulture)),
                I18nCore.Tr("永久删除"), I18nCore.Tr("取消"), danger: true, owner: _owner))
        {
            foreach (var request in notRecycled)
            {
                try
                {
                    await Task.Run(() => request.Apply(permanent: true));
                    ok++;
                }
                catch (Exception ex)
                {
                    failed.Add(I18nCore.Tr("{name}：{error}").Replace("{name}", request.Folder).Replace("{error}", ex.Message));
                }
            }
        }
        foreach ((SaveGroup g, string folder) in items)
        {
            _checked.Remove(CheckKey(g, folder));
            _cache.Remove(CheckKey(g, folder));
        }
        Report(I18nCore.Tr("已删除 {n} 个存档").Replace("{n}", ok.ToString(CultureInfo.InvariantCulture)), failed);
        await ReloadAsync(false);
    }

    private async Task ImportAsync()
    {
        SaveGroup? target = _group;
        if (target == null || _groups.Count > 1) target = await PickTargetAsync(I18nCore.Tr("导入存档"), I18nCore.Tr("导入到哪个版本的存档目录？"));
        if (target == null) return;
        int choice = await Dlg.Choose(I18nCore.Tr("导入存档"), UiClass.Muted(I18nCore.Tr("从压缩包还是从文件夹导入？压缩包里的世界可以在子目录中。")),
            new[] { I18nCore.Tr("压缩包 (.zip)"), I18nCore.Tr("世界文件夹") }, 560, _owner);
        string? source = choice switch
        {
            0 => await Dlg.PickFile(I18nCore.Tr("选择存档压缩包"), "*.zip", "*.mcworld"),
            1 => await Dlg.PickFolder(I18nCore.Tr("选择世界文件夹")),
            _ => null,
        };
        if (string.IsNullOrEmpty(source)) return;
        bool bedrock = await Task.Run(() => BedrockWorlds.IsBedrockDirectory(source)
            || (File.Exists(source) && BedrockWorlds.InspectArchive(source) != null));
        if (bedrock)
        {
            await TipCL.App.Pages.Library.BedrockImportDialog.ShowAsync(source);
            await ReloadAsync(false);
            return;
        }
        string dst = await Task.Run(() => SaveManager.Import(source, target.SavesDir));
        ToastHost.Show(I18nCore.Tr("已导入"), Path.GetFileName(dst), ToastKind.Success);
        _group = target;
        _world = Path.GetFileName(dst);
        await ReloadAsync(false);
    }

    // ————— 批量 —————

    private async Task BatchBackupAsync()
    {
        var items = CheckedItems();
        foreach ((SaveGroup g, string folder) in items)
            await Task.Run(() => Saves.BackupSave(new Instance(g.Instance), folder, g.VersionId.Length == 0 ? null : g.VersionId));
        ToastHost.Show(I18nCore.Tr("存档备份完成"), I18nCore.Tr("{n} 个存档").Replace("{n}", items.Count.ToString(CultureInfo.InvariantCulture)));
    }

    private async Task BatchExportAsync()
    {
        var items = CheckedItems();
        string? dir = await Dlg.PickFolder(I18nCore.Tr("导出到哪个文件夹"));
        if (string.IsNullOrEmpty(dir)) return;
        var failed = new List<string>();
        int ok = 0;
        foreach ((SaveGroup g, string folder) in items)
        {
            string stem = SaveManager.SanitizeFolder(g.IsShared ? folder : folder + " (" + g.VersionId + ")");
            string dest = Path.Combine(dir, stem + ".zip");
            for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(dir, stem + " " + i.ToString(CultureInfo.InvariantCulture) + ".zip");
            try
            {
                await _api.CallAsync<string>("export_save", new { instance = g.Instance, name = folder, dest, version = g.VersionId });
                ok++;
            }
            catch (Exception ex)
            {
                failed.Add(I18nCore.Tr("{name}：{error}").Replace("{name}", folder).Replace("{error}", ex.Message));
            }
        }
        Report(I18nCore.Tr("已导出 {n} 个存档").Replace("{n}", ok.ToString(CultureInfo.InvariantCulture)), failed);
    }

    // ————— 工具 —————

    private static void Report(string title, List<string> failed)
    {
        if (failed.Count == 0)
        {
            ToastHost.Show(title, "", ToastKind.Success);
            return;
        }
        ToastHost.Show(title, I18nCore.Tr("{n} 个失败：").Replace("{n}", failed.Count.ToString(CultureInfo.InvariantCulture)) + string.Join(I18nCore.Tr("；"), failed.Take(3)), ToastKind.Error);
    }

    internal static string FormatTime(long unixMs)
    {
        if (unixMs <= 0) return I18nCore.Tr("未知");
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return I18nCore.Tr("未知");
        }
    }

    /// <summary>icon.png（64×64 像素画，最近邻放大）；没有就用地球图标占位。</summary>
    private static Control Icon(string path, double size)
    {
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                Bitmap bmp;
                using (FileStream fs = File.OpenRead(path)) bmp = new Bitmap(fs);
                var img = new Image { Source = bmp, Width = size, Height = size, Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.None);
                return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = img };
            }
            catch (Exception)
            {
                // 坏图：退回占位
            }
        }
        var pane = UiClass.Pane(UiClass.Icon("World", size * 0.42, "B.InkMuted").Center(), "B.Paper2", 12, 0);
        pane.Width = size;
        pane.Height = size;
        return pane;
    }

    private Button Chip(string text, Func<Task> act, string? err = null)
    {
        var b = UiClass.Btn(text, BtnKind.Chip);
        b.Click += (_, _) => _ = RunAction(act, err);
        return b;
    }

    private async Task RunAction(Func<Task> work, string? error = null)
    {
        if (_actionsBusy || _closed) return;
        _actionsBusy = true;
        _tree.IsEnabled = _detail.IsEnabled = false;
        UpdateBatch();
        try { await Run(work, error); }
        finally
        {
            _actionsBusy = false;
            _tree.IsEnabled = _detail.IsEnabled = true;
            UpdateBatch();
        }
    }

    internal static async Task Run(Func<Task> work, string? errTitle = null)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            if (errTitle != null) ToastHost.Show(errTitle, ex.Message, ToastKind.Warning);
            else AppLog.Warn("存档管理失败: " + ex.Message); // i18n:ignore(日志)
        }
    }
}
