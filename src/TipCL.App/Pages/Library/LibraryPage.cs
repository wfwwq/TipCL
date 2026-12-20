using System;
using Avalonia;
using Avalonia.Styling;
using TipCL.Core;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Plugins;
// 命名空间 TipCL.App.Pages.* 下 `Ui` 会被解析成命名空间而非类，用别名指到类（B0 同款约定）
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Library;

// 实例库（移植自 Windows 版 src/TipCL/Pages/LibraryPage.cs，2026-11 双栏版）：
// 左栏文件夹（实例）列表卡 + 右栏版本选择（按加载器分组折叠）。
// 数据走 PageBase.Api（snake_case 契约）；get_version_rows / open_instance_folder 等
// IApi 尚未实现的方法回落到 TipCL.Core 直调（见 progress/M2-B2.md 依赖申请）。
public sealed class LibraryPage : PageBase
{
    private sealed class InstRow
    {
        public string Name = "";
        public string Path = "";
        public int Versions;
    }

    private sealed class Ver
    {
        public string Id = "";
        public string Loader = "";
        public string Type = "release";
        public bool Isolated;
        public string IsolationLabel = "";
        public int Mods;
    }

    private sealed class Group
    {
        public string Key = "";
        public bool Open;
        public Border Card = null!;
        public StackPanel Body = null!;
        public Avalonia.Controls.Shapes.Path Chevron = null!;
        public TextBlock Folded = null!;
    }

    private sealed class FolderRowView
    {
        public InstRow Info = new();
        public Border Root = null!;
        public bool Hover;

        public void Paint(bool selected)
        {
            Root[!Border.BackgroundProperty] = Root.GetResourceObservable((selected || Hover) ? "B.AccentSoft" : "B.Paper").ToBinding();
            Root[!Border.BorderBrushProperty] = Root.GetResourceObservable(selected ? "B.Accent" : (Hover ? "B.AccentLite" : "B.Line")).ToBinding();
        }
    }

    private static readonly string[] LoaderKeys = { "fabric", "forge", "quilt", "neoforge", "optifine", "liteloader" };
    private static readonly string[] LoaderNames = { "Fabric", "Forge", "Quilt", "NeoForge", "OptiFine", "LiteLoader" };
    private static readonly (string Key, string Title, bool Open)[] Defs =
    {
        ("fabric", I18nCore.Tr("Fabric 版本"), true),
        ("forge", I18nCore.Tr("Forge 版本"), true),
        ("quilt", I18nCore.Tr("Quilt 版本"), true),
        ("neoforge", I18nCore.Tr("NeoForge 版本"), true),
        ("optifine", I18nCore.Tr("OptiFine 版本"), true),
        ("liteloader", I18nCore.Tr("LiteLoader 版本"), true),
        ("vanilla", I18nCore.Tr("原版版本"), true),
    };

    /// <summary>页面发起跳转请求（双击版本 → 启动页等）。外壳接线，见 progress/M2-B2.md 依赖申请。</summary>
    public static Action<string>? NavRequested; // 外壳接线（依赖申请见 progress/M2-B2.md）

    // 折叠态与收藏(R15):落 UiPrefs -> config.json 的 ui_prefs 键(缺口 B 已补)。
    // 折叠态键 = "lib:" + 分组键,对齐 Windows 版 Pages/LibraryPage.cs:658,666;
    // 收藏键 = 实例名 -> 版本 id 列表(VmFavorites)。一律现读现写,不留静态副本。

    private readonly StackPanel _folders = new();
    private readonly TextBlock _folderPath = UiClass.Small("");
    private readonly TextBlock _count = UiClass.Muted("");
    private readonly TextBox _search = UiClass.Input(I18nCore.Tr("过滤版本名"), "", 170);
    private readonly StackPanel _groupsHost = new();
    private readonly StackPanel _empty = UiClass.Empty("○", I18nCore.Tr("这个文件夹还没有版本"), I18nCore.Tr("点左侧「添加或导入」，或到「下载」页装一个"));
    private readonly List<FolderRowView> _folderRows = new();

    private List<InstRow> _instances = new();
    private List<Ver> _vers = new();
    private string _folder = "";
    private string _defaultInstance = "";
    private string _rootPath = "";

    // 页内切换前的原始内容（进入实例详情后返回时恢复）
    private Control? _shell;

    // [layout-fix] 规格 §3-问题6:实例库改成区块宿主 BlockHost("library:main")(表 1 的页面 ID)。
    // 两个区块 =「文件夹列表」与「版本选择」,默认 12 列网格里占 4 列 / 8 列(与原来 1:2 星号列的观感一致)。
    /// <summary>「文件夹列表」区块 id(进布局文档)。</summary>
    private const string FoldersBlockId = "folders";

    /// <summary>「版本选择」区块 id。</summary>
    private const string ListBlockId = "versions";

    private readonly StackPanel _rightCol;

    public LibraryPage() : base("library", I18nCore.Tr("实例库"))
    {
        // —— 左栏：文件夹列表卡 ——
        var add = U.Btn(I18nCore.Tr("添加已有文件夹"), BtnKind.Chip, (_, _) => Run(AddFolderAsync, I18nCore.Tr("导入失败")), "Folder");
        var pack = U.Btn(I18nCore.Tr("导入整合包"), BtnKind.Chip, (_, _) => Run(ImportPackAsync, I18nCore.Tr("导入整合包失败")), "Box");
        var create = U.Btn(I18nCore.Tr("新建实例"), BtnKind.Soft, (_, _) => Run(CreateAsync, I18nCore.Tr("创建失败")), "Add");
        var migrate = U.Btn(I18nCore.Tr("导入官方启动器"), BtnKind.Chip, (_, _) => Run(MigrateAsync, I18nCore.Tr("导入官方启动器失败")), "Import");
        var external = U.Btn(I18nCore.Tr("从其他启动器导入"), BtnKind.Chip, (_, _) => Run(() => LauncherImportDialog.ShowAsync(LoadAsync), I18nCore.Tr("导入失败")), "Import");
        external.Name = "OpenLauncherImport";
        _folderPath[!TextBlock.ForegroundProperty] = _folderPath.GetResourceObservable("B.InkMuted").ToBinding();
        var h = UiClass.Txt(I18nCore.Tr("文件夹列表"), 18, bold: true);
        h.FontWeight = FontWeight.ExtraBold;
        var left = UiClass.Card(UiClass.V(10, h, _folderPath, _folders, UiClass.Sep(), UiClass.Txt(I18nCore.Tr("添加或导入"), 13, bold: true), add, external, pack, create, migrate), 14);
        // [layout-fix] 规格 §3-问题1:去掉 MaxWidth,宽度完全由 4/12 列决定(对齐 Windows 冻结件的同款改动)
        left.HorizontalAlignment = HorizontalAlignment.Stretch;
        left.VerticalAlignment = VerticalAlignment.Top;

        // —— 右栏头部：标题 + 计数 + 搜索 + 实例详情 + 刷新 ——
        var h2 = UiClass.Txt(I18nCore.Tr("版本选择"), 21, bold: true);
        h2.FontWeight = FontWeight.ExtraBold;
        var refresh = U.Btn(I18nCore.Tr("刷新"), BtnKind.Chip, (_, _) => Run(LoadAsync), "Refresh");
        var detail = U.Btn(I18nCore.Tr("实例详情"), BtnKind.Chip, (_, _) => Run(() => OpenDetailAsync(), I18nCore.Tr("打开失败")), "Info");
        // 全局「存档管理」入口（不加顶部页签）：定位到当前实例，对齐 Windows 版
        var saves = U.Btn(I18nCore.Tr("存档管理"), BtnKind.Chip, (_, _) => Run(() => TipCL.App.Pages.Version.SaveManagerDialog.ShowAsync(_folder, ""), I18nCore.Tr("打开失败")));
        saves.Name = "OpenSaveManager";
        _search.TextChanged += (_, _) => RenderGroups();
        // 右栏只有页面宽度的约 2/3：固定 Auto 列相加会把最后一个按钮挤出视口。
        // 标题与操作分行；操作自然换行，保留按钮的完整点击区域和原主题。
        var heading = new WrapPanel { Orientation = Orientation.Horizontal };
        h2.VerticalAlignment = VerticalAlignment.Center;
        _count.Margin = new Thickness(10, 0, 0, 0);
        _count.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(h2);
        heading.Children.Add(_count);

        var toolbar = new WrapPanel { Name = "LibraryToolbar", Orientation = Orientation.Horizontal };
        var libSlot = new TipCL.App.Pages.Plugins.PluginSlotHost(TipCL.Core.Plugins.PluginSlots.LibraryToolbar,
            () => TipCL.Core.PyDict.Of("instance", _folder ?? ""));
        foreach (Control control in new Control[] { _search, saves, detail, refresh, libSlot })
        {
            control.Margin = new Thickness(0, 0, 8, 6);
            control.VerticalAlignment = VerticalAlignment.Center;
            toolbar.Children.Add(control);
        }
        var subHead = UiClass.Txt(I18nCore.Tr("双击版本直接启动；行尾可收藏/删除/设置"), 12.5, fg: "B.InkMuted");
        subHead.TextWrapping = TextWrapping.Wrap;
        var head = UiClass.V(4, heading, toolbar, subHead);
        head.Name = "LibraryHeader";
        TipCL.Presentation.SimpleLayoutHost.Bind(head, "library.tools", h2, _count, toolbar, subHead);
        _empty.IsVisible = false;

        _rightCol = UiClass.V(12, head, _groupsHost, _empty);
        _rightCol.VerticalAlignment = VerticalAlignment.Top;
        // [layout-fix] 规格 §3-问题6:实例库整体改成区块宿主(两个区块 =「文件夹列表」「版本选择」)。
        // 第 3 参边距不传(用布局文档的 pad,默认就是 PageBase.ScrollBody 的 18,14,18,16);
        // 第 4 参 defaultPage = 出厂默认网格布局,布局文件里还没有 library:main 时用它兜底。
        var host = new BlockHost("library:main", new List<BlockSpec>
        {
            new BlockSpec { Id = FoldersBlockId, Title = I18nCore.Tr("文件夹列表"), Content = left },
            new BlockSpec { Id = ListBlockId, Title = I18nCore.Tr("版本选择"), Content = _rightCol },
        }, null, LibraryDefaultPage());
        TipCL.Presentation.SimpleLayoutHost.Bind(host, "catalog.library", left, _folderPath, toolbar, _empty, create, pack, add, external, migrate);
        Content = host;
        _shell = host;
    }

    /// <summary>
    /// [layout-fix] 规格 §4-能力2:实例库的出厂默认布局 —— 12 列网格,文件夹列表 4 列 / 版本选择 8 列
    /// (与原 1:2 星号分栏的观感一致;间距取 18 = 原来那条分隔条的宽度)。布局文件里还没有
    /// <c>library:main</c> 记录时用它(老用户升上来第一眼仍然是左右并排)。
    /// </summary>
    private static PageLayoutV2 LibraryDefaultPage()
    {
        var page = new PageLayoutV2
        {
            Mode = LayoutSchema.ModeGrid,
            Cols = LayoutSchema.ColsDefault,
            RowH = 0.0,
            Gap = 18.0,
            // [R32-LINMORE] 页边距用 **Linux 旧版 PageBase.ScrollBody 的 20,16,20,16**(不是 Windows 的
            // 18,14,18,16:Windows 的 ScrollBody 就是 18,14)—— 这样"没写过布局文档"时页面文字基线
            // 与改动前逐像素对齐,差异只剩下面 grid 列宽那一条(1:2 星号 vs 4/8 列)。
            Pad = new double[] { 20.0, 16.0, 20.0, 16.0 },
        };
        page.Blocks.Add(new BlockLayout
        {
            Id = FoldersBlockId,
            X = 0.0,
            Y = 0.0,
            W = 4.0,
            H = 1.0,
            Span = 4,
            MinH = 1.0,
            Z = 0,
        });
        page.Blocks.Add(new BlockLayout
        {
            Id = ListBlockId,
            X = 4.0,
            Y = 0.0,
            W = 8.0,
            H = 1.0,
            Span = 8,
            MinH = 1.0,
            Z = 1,
        });
        return page;
    }

    // ———————————————— 数据 ————————————————

    protected override void OnCreate()
    {
        FileDrop.Attach(this);
    }

    private int _loadGeneration;
    private int _versionGeneration;

    private CompositionHost? _instanceProviderHost;
    private int _providerRefreshPending;
    private bool _providerRefreshRunning;

    protected override void OnActivate()
    {
        if (_instanceProviderHost == null)
        {
            _instanceProviderHost = CompositionHost.Current;
            _instanceProviderHost.Changed += InstanceProviderChanged;
        }
        Run(LoadAsync);
    }

    protected override void OnDeactivate()
    {
        if (_instanceProviderHost == null) return;
        _instanceProviderHost.Changed -= InstanceProviderChanged;
        _instanceProviderHost = null;
        ++_loadGeneration;
        ++_versionGeneration;
    }

    private void InstanceProviderChanged(string capability)
    {
        if (capability != BusinessServices.Instances || Interlocked.Exchange(ref _providerRefreshPending, 1) != 0)
            return;
        QueueInstanceProviderRefresh();
    }

    private void QueueInstanceProviderRefresh() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_providerRefreshRunning) Run(RefreshInstanceProviderAsync);
    });

    private async Task RefreshInstanceProviderAsync()
    {
        _providerRefreshRunning = true;
        try
        {
            // A switch may notify more than once or arrive while a disk read is
            // in progress. Keep at most one pending reload of the latest policy.
            while (Interlocked.Exchange(ref _providerRefreshPending, 0) != 0 && _instanceProviderHost != null)
                await LoadAsync();
        }
        finally
        {
            _providerRefreshRunning = false;
            // Don't strand a pending notification if a refresh threw after the
            // queued dispatcher callback saw that another refresh was running.
            if (Volatile.Read(ref _providerRefreshPending) != 0) QueueInstanceProviderRefresh();
        }
    }

    /// <summary>F5（外壳全局快捷键）刷新实例库：重新拉实例与版本列表。</summary>
    public override Task RefreshAsync() => LoadAsync();

    public override string ToString() => PageTitle;

    private async Task LoadAsync()
    {
        int generation = ++_loadGeneration;
        var instances = await FetchInstancesAsync();
        var defaultInstance = await Api.TryCallAsync("get_setting", "", new { key = "default_instance", dflt = "" }) ?? "";
        if (generation != _loadGeneration) return;
        _instances = instances;
        _defaultInstance = defaultInstance;
        _rootPath = SafeRootPath();
        if (_instances.All(i => i.Name != _folder))
            _folder = _instances.Any(i => i.Name == _defaultInstance) ? _defaultInstance : (_instances.FirstOrDefault()?.Name ?? "");
        await ReloadVersionsAsync();
        if (generation != _loadGeneration) return;
        RenderFolders();
        RenderGroups();
    }

    private async Task<List<InstRow>> FetchInstancesAsync()
    {
        var rows = new List<InstRow>();
        foreach (var d in await Api.TryCallAsync<List<object?>>("get_instances", new List<object?>()) ?? new List<object?>())
        {
            if (d is not PyDict dict) continue;
            var info = new InstRow
            {
                Name = Py.S(dict.Get("name")),
                Path = Py.S(dict.Get("path")),
                Versions = (dict.Get("versions") as List<object?> ?? new List<object?>()).Count,
            };
            if (info.Name.Length > 0) rows.Add(info);
        }
        return rows;
    }

    private static string SafeRootPath()
    {
        try { return Instances.RootDir(); }
        catch (Exception) { return ""; }
    }

    // 仅显式「设为默认」操作写配置；浏览列表已使用 instance 参数，不应改变全局默认值。
    private async Task EnsureCurrentAsync()
    {
        if (!string.IsNullOrEmpty(_folder) && _folder != _defaultInstance)
        {
            string folder = _folder;
            await SetDefaultInstanceAsync(folder);
            _defaultInstance = folder;
        }
    }

    internal static Task SetDefaultInstanceAsync(string instance)
        => Api.CallAsync<object>("save_settings", new { data = new { default_instance = instance } });

    private async Task ReloadVersionsAsync()
    {
        int generation = ++_versionGeneration;
        string folder = _folder;
        if (folder.Length == 0) { _vers.Clear(); return; }
        // 首选 IApi 契约 get_version_rows；B0 方法表尚未实现 → 本地扫描实例版本目录
        // 修缺陷 B:必须带上 instance —— 不传 instance 时 Core 的 Instance("") 落到**根实例**
        // (<TIPCL_HOME>/.minecraft/versions);本页左栏写的是「当前文件夹 <实例目录>」,
        // 行操作与 else 分支的本地扫描用的都是 _folder,列表必须与它们、与启动预检同源。
        var raw = await Api.TryCallAsync<List<object?>>("get_version_rows", null, new { instance = folder, include_hidden = false });
        var list = new List<Ver>();
        if (raw != null)
        {
            foreach (var item in raw)
            {
                if (item is not PyDict r) continue;
                list.Add(new Ver
                {
                    Id = Py.S(r.Get("id")),
                    Loader = Py.S(r.Get("loader")),
                    Type = InferType(Py.S(r.Get("id"))),
                    Isolated = Py.Truthy(r.Get("isolated")),
                    IsolationLabel = Py.S(r.Get("isolation_label")),
                    Mods = (int)Py.Int(r.Get("mods")),
                });
            }
        }
        else
        {
            list = await Task.Run(() => ScanLocalVersionsAsync(folder));
        }
        if (generation != _versionGeneration || folder != _folder) return;
        _vers = list;
    }

    // 本地版本扫描：InstalledIds + VersionSettings（隔离标签）+ id/版本 JSON 推加载器
    private static List<Ver> ScanLocalVersionsAsync(string instance)
    {
        var result = new List<Ver>();
        if (string.IsNullOrEmpty(instance)) return result;
        try
        {
            var inst = new Instance(instance);
            foreach (var idObj in inst.InstalledIds())
            {
                string id = Py.S(idObj);
                if (id.Length == 0 || VersionOps.IsHidden(inst, id)) continue;
                var ver = new Ver { Id = id, Type = InferType(id) };
                try
                {
                    string json = inst.VersionJson(id)?.ToString() ?? "";
                    foreach (var name in LoaderNames)
                        if (json.Contains(name, StringComparison.OrdinalIgnoreCase))
                        {
                            ver.Loader = name;
                            break;
                        }
                    var settings = VersionSettings.Load(inst, id);
                    ver.Isolated = VersionSettings.IsIsolated(settings);
                    string iso = Py.S(settings.Get("isolation"));
                    if (ver.Isolated)
                        ver.IsolationLabel = Py.S(VersionSettings.ISOLATION_LABELS.Get(iso, iso));
                    string modsDir = VersionSettings.ModsDir(inst, id);
                    if (Directory.Exists(modsDir))
                        ver.Mods = Directory.GetFiles(modsDir, "*.jar").Length
                                 + Directory.GetFiles(modsDir, "*.jar.disabled").Length;
                }
                catch (Exception) { /* 单版本异常不拖垮整表 */ }
                result.Add(ver);
            }
        }
        catch (Exception) { /* 实例不存在等情况 */ }
        return result;
    }

    private static string InferType(string id)
    {
        string t = id.ToLowerInvariant();
        if (t.StartsWith("rd-") || t.StartsWith("a1.") || t.StartsWith("c0.") || t.StartsWith("inf-") || t.StartsWith("alpha"))
            return "old_alpha";
        if (t.StartsWith("b1."))
            return "old_beta";
        if (t.Contains("-pre") || t.Contains("-rc") || (t.Length > 5 && char.IsDigit(t[0]) && t.Contains('w')))
            return "snapshot";
        return "release";
    }

    private string GroupKeyOf(Ver v)
    {
        int i = Array.IndexOf(LoaderNames, v.Loader);
        return i >= 0 ? LoaderKeys[i] : "vanilla";
    }

    // ———————————————— 渲染 ————————————————

    private void RenderFolders()
    {
        _folders.Children.Clear();
        _folderRows.Clear();
        foreach (var info in _instances)
        {
            var row = BuildFolderRow(info);
            _folderRows.Add(row);
            _folders.Children.Add(row.Root);
        }
        UpdateFolderPath();
        PaintFolders();
    }

    private string FolderPathFor(string name)
    {
        string known = _instances.FirstOrDefault(i => i.Name == name)?.Path ?? "";
        if (!string.IsNullOrEmpty(known)) return known;
        if (string.IsNullOrEmpty(_rootPath)) return "";
        return _rootPath.TrimEnd('/', '\\') + Path.DirectorySeparatorChar + name;
    }

    private void UpdateFolderPath()
    {
        string text = FolderPathFor(_folder);
        _folderPath.Text = text.Length > 0 ? text : I18nCore.Tr("当前文件夹");
        ToolTip.SetTip(_folderPath, text.Length > 0 ? text : null);
    }

    private FolderRowView BuildFolderRow(InstRow info)
    {
        string instName = info.Name;
        var name = UiClass.Txt(instName, 13.5, bold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var count = UiClass.Small($"{info.Versions} 个版本");
        count.TextTrimming = TextTrimming.CharacterEllipsis;
        var mid = UiClass.V(1, name, count);
        mid.Margin = new Thickness(10, 0, 0, 0);

        var icon = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(8) };
        icon[!Border.BackgroundProperty] = icon.GetResourceObservable("B.AccentSoft").ToBinding();
        icon.Child = Center(IconLib.Make("Folder", "B.AccentText", 14));
        TipCL.ExtensionUi.InstanceIcons.Bind(icon, instName, info.Path);

        var tail = UiClass.H(6);
        tail.VerticalAlignment = VerticalAlignment.Center;
        if (instName == _defaultInstance)
            tail.Children.Add(UiClass.Tag(I18nCore.Tr("默认"), "B.OnAccentStrong", "B.AccentStrong"));
        var moreBtn = UiClass.IconBtn("More", I18nCore.Tr("实例操作"), null, 13);
        moreBtn.Click += (_, _) => FolderMenu(moreBtn, instName);
        tail.Children.Add(moreBtn);

        var g = UiClass.G(null, "Auto,*,Auto");
        g.Add(icon, 0, 0).Children.OfType<Control>().Last().VerticalAlignment = VerticalAlignment.Center;
        g.Add(mid, 0, 1);
        g.Add(tail, 0, 2);

        var root = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 9),
            BorderThickness = new Thickness(1),
            Child = g,
            Cursor = new Cursor(StandardCursorType.Hand),
            Margin = new Thickness(0, 0, 0, 6),
        };
        ToolTip.SetTip(root, FolderPathFor(instName));
        var view = new FolderRowView { Info = info, Root = root };
        root.PointerEntered += (_, _) => { view.Hover = true; view.Paint(instName == _folder); };
        root.PointerExited += (_, _) => { view.Hover = false; view.Paint(instName == _folder); };
        root.Tapped += (_, e) =>
        {
            if (!HitButton(e.Source as Control)) SelectFolder(instName);
        };
        return view;
    }

    private static Control Center(Control c)
    {
        c.HorizontalAlignment = HorizontalAlignment.Center;
        c.VerticalAlignment = VerticalAlignment.Center;
        return c;
    }

    private void PaintFolders()
    {
        foreach (var row in _folderRows)
            row.Paint(row.Info.Name == _folder);
    }

    private void SelectFolder(string name)
    {
        if (_folder == name) return;
        _folder = name;
        _vers.Clear();
        RenderGroups();
        UpdateFolderPath();
        PaintFolders();
        Run(async () =>
        {
            await ReloadVersionsAsync();
            RenderFolders();
            RenderGroups();
        });
    }

    private void RenderGroups()
    {
        _groupsHost.Children.Clear();
        string q = _search.Text?.Trim() ?? "";
        var filter = TipCL.Core.Plugins.BusinessServices.Discovery;
        var map = new Dictionary<string, List<Ver>>();
        foreach (var ver in _vers)
        {
            if (filter.Matches(ver.Id, q))
            {
                string key = GroupKeyOf(ver);
                if (!map.TryGetValue(key, out var value))
                    map[key] = value = new List<Ver>();
                value.Add(ver);
            }
        }
        int total = 0;
        var cards = new List<Control>();
        foreach (var (key, title, def) in Defs)
        {
            if (!map.TryGetValue(key, out var list) || list.Count == 0)
                continue;
            bool searching = q.Length > 0;
            var group = BuildGroup(key, $"{title} ({list.Count})", searching || PrefsOpen(key, def));
            int ri = 0;
            foreach (var item in list.OrderBy(v => v.Id, StringComparer.OrdinalIgnoreCase))
            {
                var row = BuildVerRow(item);
                if (ri++ > 0)
                {
                    row.BorderThickness = new Thickness(0, 1, 0, 0);
                    row[!Border.BorderBrushProperty] = row.GetResourceObservable("B.RowLine").ToBinding();
                }
                group.Body.Children.Add(row);
            }
            ApplyOpen(group, group.Open);
            _groupsHost.Children.Add(group.Card);
            cards.Add(group.Card);
            total += list.Count;
        }
        _empty.IsVisible = total == 0;
        _count.Text = $"共 {total} 个版本";
        if (cards.Count > 0)
            Motion.Stagger(_groupsHost);
    }

    private Group BuildGroup(string key, string title, bool open)
    {
        var group = new Group { Key = key, Open = open };
        var head = UiClass.Txt(title, 13.5, bold: true, "B.AccentText");
        head.TextTrimming = TextTrimming.CharacterEllipsis;
        string loaderKey = Array.IndexOf(LoaderKeys, key) >= 0 ? key : "";
        var icon = TipCL.App.Pages.Download.LoaderIcons.Tile(loaderKey, title, 22);
        var chev = IconLib.Make("ChevronDown", "B.InkMuted", 12);
        var folded = UiClass.Small(I18nCore.Tr("已折叠"));
        folded[!TextBlock.ForegroundProperty] = folded.GetResourceObservable("B.InkFaint").ToBinding();
        var bar = UiClass.H(8, icon, head, UiClass.Spring(), folded, chev);
        bar.VerticalAlignment = VerticalAlignment.Center;

        var hd = new Border { Padding = new Thickness(12, 8), Cursor = new Cursor(StandardCursorType.Hand), Child = bar };
        var body = new StackPanel { Margin = new Thickness(8, 2, 8, 8) };
        var sep = UiClass.Sep();
        hd.PointerEntered += (_, _) => hd[!Border.BackgroundProperty] = hd.GetResourceObservable("B.Paper2").ToBinding();
        hd.PointerExited += (_, _) => hd.Background = null;
        hd.Tapped += (_, _) => ToggleGroup(group);
        var card = UiClass.Card(UiClass.V(0, hd, sep, body), 0);
        card.Margin = new Thickness(0, 0, 0, 10);
        group.Card = card;
        group.Body = body;
        group.Chevron = chev;
        group.Folded = folded;
        return group;
    }

    private void ApplyOpen(Group g, bool open)
    {
        g.Open = open;
        g.Body.IsVisible = open;
        g.Folded.IsVisible = !open;
        g.Chevron.Data = IconLib.Geo(open ? "ChevronUp" : "ChevronDown", 12);
    }

    private void ToggleGroup(Group g)
    {
        ApplyOpen(g, !g.Open);
        var prefs = UiPrefs.Load();
        prefs.SetExpanded(UiPrefs.LIB_PREFIX + g.Key, g.Open);
        prefs.Save();
    }

    private static bool PrefsOpen(string key, bool def)
        => UiPrefs.Load().GetExpanded(UiPrefs.LIB_PREFIX + key, def);

    private Border BuildVerRow(Ver v)
    {
        string inst = _folder;
        string id = v.Id;
        bool fav = IsFav(id);
        var tags = UiClass.H(6);
        if (v.Type == "snapshot")
            tags.Children.Add(UiClass.Tag(I18nCore.Tr("快照")));
        if (v.Mods > 0)
            tags.Children.Add(UiClass.Tag($"模组 {v.Mods}"));
        if (v.Isolated && !string.IsNullOrEmpty(v.IsolationLabel))
            tags.Children.Add(UiClass.Tag(v.IsolationLabel));

        var nameRow = UiClass.H(6, NameLabel(id, 15));
        if (tags.Children.Count > 0)
            nameRow.Children.Add(tags);
        var subTb = UiClass.Txt(SubLine(v), 12.5, fg: "B.InkMuted");
        subTb.TextTrimming = TextTrimming.CharacterEllipsis;
        var mid = UiClass.V(2, nameRow, subTb);

        var star = UiClass.IconBtn("Star", fav ? "取消收藏" : I18nCore.Tr("收藏"), null, 13);
        if (fav)
        {
            var filled = IconLib.Make("Star", "B.Accent", 13);
            filled[!Avalonia.Controls.Shapes.Shape.FillProperty] = filled.GetResourceObservable("B.Accent").ToBinding();
            star.Content = filled;
        }
        star.Click += (_, _) => { ToggleFav(v); };
        var del = UiClass.IconBtn("Trash", I18nCore.Tr("卸载这个版本"), null, 13);
        del.Click += (_, _) => Run(() => UninstallAsync(inst, id), I18nCore.Tr("卸载失败"));
        // M4-H R12 缺陷 2:与 Windows 对位(`windos/.../Pages/LibraryPage.cs:713-720`)——齿轮打开版本设置
        // 对话框,关掉后刷新列表;以前这里误挂 OpenDetailAsync,把用户送进「实例详情」页。
        // 实例详情仍由标题栏「实例详情」chip 与文件夹右键菜单进入(见上方 detail 与 FolderMenu)。
        var gear = UiClass.IconBtn("Gear", I18nCore.Tr("版本设置"), null, 13);
        gear.Click += (_, _) => Run(async () =>
        {
            await TipCL.App.Pages.Version.VersionSetupDialog.ShowAsync(inst, id);
            await LoadAsync();
        });
        // F11:默认布局的版本行也要能到「复制一份 / 修复(补全缺失文件) / 重命名」——
        // 这些动作原来只在版本管理页的行菜单里,实例库/实例详情没有可达入口。
        var more = UiClass.IconBtn("More", I18nCore.Tr("更多"), null, 13);
        more.Click += (_, _) => TipCL.App.Pages.Version.VersionRowMenu.Show(more, inst, id, false, LoadAsync);
        var tail = new StackPanel { Orientation = Orientation.Horizontal };
        tail.Children.Add(star);
        tail.Children.Add(del);
        tail.Children.Add(gear);
        tail.Children.Add(more);

        var g = UiClass.G(null, "Auto,*,Auto");
        var tile = TipCL.App.Pages.Download.LoaderIcons.Tile(v.Loader.ToLowerInvariant(), id, 36);
        g.Add(tile, 0, 0).Children.OfType<Control>().Last().VerticalAlignment = VerticalAlignment.Center;
        mid.Margin = new Thickness(10, 0, 10, 0);
        mid.VerticalAlignment = VerticalAlignment.Center;
        g.Add(mid, 0, 1);
        g.Add(tail, 0, 2);
        tail.VerticalAlignment = VerticalAlignment.Center;

        var row = new Border
        {
            MinHeight = 72,
            Padding = new Thickness(10, 8),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = g,
        };
        TipCL.Presentation.SimpleLayoutHost.BindAction(row, "library.version", () => Run(() => LaunchVerAsync(inst, id)), mid, tail, del);
        row.PointerEntered += (_, _) => row[!Border.BackgroundProperty] = row.GetResourceObservable("B.RowHover").ToBinding();
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.DoubleTapped += (_, e) =>
        {
            if (!HitButton(e.Source as Control))
            {
                e.Handled = true;
                Run(() => LaunchVerAsync(inst, id));
            }
        };
        return row;
    }

    private static TextBlock NameLabel(string text, double size)
    {
        var t = UiClass.Txt(text, size, bold: true);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    private static string SubLine(Ver v)
    {
        string type = v.Type switch
        {
            "release" => I18nCore.Tr("正式版"),
            "snapshot" => I18nCore.Tr("快照"),
            "old_beta" => I18nCore.Tr("旧测试"),
            "old_alpha" => I18nCore.Tr("旧阿尔法"),
            _ => "",
        };
        string s = type.Length > 0 ? $"{type} {v.Id}" : v.Id;
        if (Array.IndexOf(LoaderNames, v.Loader) >= 0)
            s += "，" + v.Loader;
        if (v.Isolated && !string.IsNullOrEmpty(v.IsolationLabel))
            s += " · " + v.IsolationLabel;
        return s;
    }

    private bool IsFav(string id) => UiPrefs.Load().IsFavorite(_folder, id);

    private void ToggleFav(Ver v)
    {
        var prefs = UiPrefs.Load();
        prefs.ToggleFavorite(_folder, v.Id);
        prefs.Save();
        RenderGroups();
    }

    private bool _launchRequested;

    private async Task LaunchVerAsync(string inst, string ver)
    {
        if (_launchRequested) return;
        _launchRequested = true;
        try
        {
            if (TopLevel.GetTopLevel(this) is TipCL.App.Shell.MainWindow win)
            {
                win.PreferLaunch(inst, ver);
                if (win.CurrentPage is TipCL.App.Pages.Launch.LaunchPage launch)
                    await launch.LaunchNowAsync(inst, ver);
            }
            else
            {
                TipCL.App.Pages.Launch.LaunchPage.Prefer(inst, ver);
                NavRequested?.Invoke("launch");
            }
        }
        finally { _launchRequested = false; }
    }

    // ———————————————— 页内切换：实例详情 ————————————————

    private Task OpenDetailAsync(string? focusVer = null)
    {
        if (string.IsNullOrEmpty(_folder)) return Task.CompletedTask;
        var found = _instances.FirstOrDefault(i => i.Name == _folder);
        var info = new InstanceDetailPage.InstInfo
        {
            Name = _folder,
            Versions = found?.Versions ?? _vers.Count,
        };
        _shell ??= (Control)Content!;
        Content = new InstanceDetailPage(this, info, () =>
        {
            if (_shell != null) Content = _shell;
            Run(LoadAsync);
        }, focusVer);
        return Task.CompletedTask;
    }

    // ———————————————— 实例操作 ————————————————

    private async Task UninstallAsync(string inst, string ver)
    {
        ExternalInstances.RequireManaged(new Instance(inst));
        if (!await Dlg.Confirm(I18nCore.Tr("卸载版本"), $"确定卸载「{ver}」？该版本目录下的独立模组与存档会一并删除。", I18nCore.Tr("卸载"), I18nCore.Tr("取消"), danger: true))
            return;
        // 后端拒绝或失败必须原样提示，不能再回落到直接删盘，绕过外部实例保护。
        await Api.CallAsync<object>("uninstall_version", new { spec = $"{inst} / {ver}" });
        await LoadAsync();
        Toast(I18nCore.Tr("已卸载"), ver, ToastKind.Success);
    }

    private void FolderMenu(Control anchor, string instance)
    {
        var menu = new ContextMenu();
        // PLUGIN-UI-EXT：menu.library.card 挂载点，每次打开现取
        menu.Opening += delegate { TipCL.App.Pages.Plugins.PluginSlotHost.AppendMenu(menu, TipCL.Core.Plugins.PluginSlots.MenuLibraryCard, () => TipCL.Core.PyDict.Of("instance", instance)); };
        void Item(string head, Action act)
        {
            var mi = new MenuItem { Header = head };
            mi.Click += (_, _) => Run(() => { act(); return Task.CompletedTask; });
            menu.Items.Add(mi);
        }
        TipCL.ExtensionUi.InstanceIcons.AppendMenu(menu, instance, FolderPathFor(instance), work => Run(work));
        Item(I18nCore.Tr("打开文件夹"), () => OpenInFileManager(FolderPathFor(instance), I18nCore.Tr("打开失败")));
        Item(I18nCore.Tr("设为默认实例"), () => Run(async () =>
        {
            _folder = instance;
            await EnsureCurrentAsync();
            await LoadAsync();
            Toast(I18nCore.Tr("默认实例"), $"之后的启动将默认使用「{instance}」", ToastKind.Success);
        }));
        Item(I18nCore.Tr("实例详情"), () => Run(async () =>
        {
            _folder = instance;
            await OpenDetailAsync();
        }));
        menu.Items.Add(new Separator());
        Item(I18nCore.Tr("重命名…"), () => Run(async () =>
        {
            string? text = await Dlg.Prompt(I18nCore.Tr("重命名实例"), I18nCore.Tr("新名称"), instance);
            if (!string.IsNullOrWhiteSpace(text) && text != instance)
            {
                await Api.CallAsync<object>("rename_instance", new { instance, name = instance, new_name = text });
                await LoadAsync();
            }
        }));
        bool isExternal = ExternalInstances.Find(instance) != null;
        Item(isExternal ? I18nCore.Tr("移除关联") : I18nCore.Tr("删除实例"), () => Run(async () =>
        {
            if (!await Dlg.Confirm(isExternal ? I18nCore.Tr("移除关联") : I18nCore.Tr("删除实例"), isExternal ? I18nCore.Tr("仅从 TipCL 移除关联，保留原启动器全部文件。") : $"「{instance}」下的版本、模组、存档都会被删除，且不可恢复。", isExternal ? I18nCore.Tr("移除关联") : I18nCore.Tr("永久删除"), I18nCore.Tr("取消"), danger: true))
                return;
            await Api.CallAsync<object>("delete_instance", new { instance, name = instance });
            await LoadAsync();
            Toast(I18nCore.Tr("已删除"), instance, ToastKind.Success);
        }));
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.Open(anchor);
    }

    private async Task AddFolderAsync()
    {
        string? path = await Dlg.PickFolder(I18nCore.Tr("选择一个已有的游戏文件夹（含 versions 的 .minecraft）"));
        if (string.IsNullOrWhiteSpace(path)) return;
        string fileName = Path.GetFileName(path.TrimEnd('\\', '/'));
        string? name = await Dlg.Prompt(I18nCore.Tr("导入为文件夹"), I18nCore.Tr("显示名称"), fileName);
        if (string.IsNullOrWhiteSpace(name)) return;
        StartFolderImport(path, name);
    }

    /// <summary>
    /// 起一次「导入为文件夹」后台任务（对齐 Windows 版 windos/src/TipCL/Pages/LibraryPage.cs:1158）。
    /// 为什么必须任务化：后端 import_existing_folder（Common/Api.cs:405）是**同步**搬
    /// versions + libraries + assets 的，直接在 UI 线程 await 会把窗口卡住；
    /// 包进 StartTaskAsync 后进度落在「下载任务」，失败也由任务行留痕（同时 WatchTask 给 toast）。
    /// </summary>
    internal string StartFolderImport(string path, string name)
    {
        TaskRow row = InProcessApi.Instance.StartFolderImport(path, name);
        // 收尾（成功/失败）时刷新左栏实例列表，见 WatchTask
        WatchTask(row.Id, I18nCore.Tr("导入完成"));
        Toast(I18nCore.Tr("已开始导入"), I18nCore.Tr("进度看「下载任务」"), ToastKind.Success);
        return row.Id;
    }

    private async Task ImportPackAsync()
    {
        string? file = await Dlg.PickFile(I18nCore.Tr("导入整合包"), "*.mrpack", "*.zip");
        if (file == null) return;
        // 整合包安装链（确认版本名 → install_modpack → 跳「下载任务」）只在 FileDrop 里有一份
        // （Common/FileDrop.cs:234）；这里把本页当 owner 传进去，拖入与按钮走同一条路，
        // 不再自己拼一套安装逻辑。失败由按钮外层的 Run(..., "导入整合包失败") 兜底成 toast。
        await FileDrop.ImportModpackAsync(this, file);
    }

    private async Task CreateAsync()
    {
        string? name = await Dlg.Prompt(I18nCore.Tr("新建实例"), I18nCore.Tr("实例名称（会创建独立的 .minecraft）"), "", I18nCore.Tr("例如：1.20.1 生存"));
        if (!string.IsNullOrWhiteSpace(name))
        {
            await Api.CallAsync<object>("create_instance", new { name });
            await LoadAsync();
            Toast(I18nCore.Tr("已创建"), name, ToastKind.Success);
        }
    }

    /// <summary>
    /// 导入官方启动器（对齐 Windows 版 windos/src/TipCL/Pages/LibraryPage.cs:1186）：
    /// 探测 → 展示目录与可导入版本 → 选落到哪个实例 → 任务化迁移。
    /// 探测与目录解析都问后端（detect_official_launcher / official_launcher_dir），
    /// 不再自己拼 ~/.minecraft 路径：Windows/macOS 的候选目录和「目录存在但没有 versions」
    /// 这类判断只有 Core 的 OfficialMigrate 说了算，本地再来一份必然走岔。
    /// </summary>
    private async Task MigrateAsync()
    {
        if (!await Api.TryCallAsync("detect_official_launcher", false))
        {
            Toast(I18nCore.Tr("没找到官方启动器"), I18nCore.Tr("未检测到 .minecraft 目录"), ToastKind.Warning);
            return;
        }
        string dir = await Api.TryCallAsync("official_launcher_dir", "") ?? "";
        List<string> versions = (await Api.TryCallAsync<List<object?>>("scan_official_versions", new()) ?? new())
            .Select(v => Py.S(v ?? "")).Where(v => v.Length > 0).ToList();
        if (versions.Count == 0)
        {
            Toast(I18nCore.Tr("没有可导入的版本"), dir, ToastKind.Warning);
            return;
        }

        List<string> targets = _instances.Select(i => i.Name).ToList();
        if (!targets.Contains("default")) targets.Add("default");
        ComboBox target = UiClass.Combo(targets, targets.Contains(_folder) ? _folder : "default");

        // 版本可以只勾一部分：后端 migrate_official_launcher 的 versions 参数非空就只搬这几份，
        // 不传才是整份搬（旧行为）。默认全选 —— 多数人是从官方启动器整体搬家。
        var picks = new List<(string Name, CheckBox Box)>();
        var list = UiClass.V(4);
        foreach (string v in versions)
        {
            CheckBox box = UiClass.Check(v, true);
            picks.Add((v, box));
            list.Children.Add(box);
        }
        var scroll = new ScrollViewer
        {
            Content = list,
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var body = UiClass.V(8,
            UiClass.Muted(Py.Fmt(I18nCore.Tr("检测到：{0}"), dir)).Wrap(),
            UiClass.Small(Py.Fmt(I18nCore.Tr("可导入 {0} 个版本，勾选要搬过来的："), (long)versions.Count)).Wrap(),
            UiClass.Field(I18nCore.Tr("版本"), scroll, I18nCore.Tr("依赖库与资源会一起搬过来"), 78),
            UiClass.Field(I18nCore.Tr("导入到实例"), target, I18nCore.Tr("版本与依赖库会导入该实例，原有版本不受影响"), 78));
        if (!await Dlg.Ask(I18nCore.Tr("导入官方启动器"), body, I18nCore.Tr("开始导入"))) return;

        List<string> selected = picks.Where(p => p.Box.IsChecked == true).Select(p => p.Name).ToList();
        if (selected.Count == 0)
        {
            Toast(I18nCore.Tr("没有勾选任何版本"), I18nCore.Tr("至少要选一个版本"), ToastKind.Warning);
            return;
        }
        string instance = target.SelectedItem as string ?? "default";
        // 后端自己起任务（返回 task_id），所以这里不用 StartTaskAsync 再包一层 ——
        // 多包一层只会得到一个立刻结束的父任务，进度与失败都落在子任务上。
        string taskId = await Api.CallAsync<string>("migrate_official_launcher", new { instance, versions = selected }) ?? "";
        WatchTask(taskId, I18nCore.Tr("导入完成"));
        Toast(I18nCore.Tr("已开始导入"), I18nCore.Tr("进度看「下载任务」"), ToastKind.Success);
    }

    /// <summary>
    /// 盯一个后台任务：收尾时给结果 toast 并刷新实例列表。
    /// 为什么用事件而不是轮询：后端任务结束本来就发 finished 事件（带 taskId），与 Windows 版
    /// 「任务结束回刷页面」同一语义；订阅是一次性的，拿到结论立即摘钩，不会把页面钉在静态事件上。
    /// </summary>
    private void WatchTask(string taskId, string okTitle)
    {
        if (string.IsNullOrEmpty(taskId)) return;
        bool done = false;
        void OnFinished(ApiEvent ev)
        {
            if (done || ev.Event != "finished" || ev.TaskId != taskId) return;
            done = true;
            Api.BridgeEvent -= OnFinished;
            if (ev.Success) Toast(okTitle, ev.Message, ToastKind.Success);
            else Toast(I18nCore.Tr("导入失败"), ev.Message, ToastKind.Error);
            Run(LoadAsync);
        }
        Api.BridgeEvent += OnFinished;
        // 先订阅再补查：极短的任务（比如目录不合法、后端立刻抛错）可能在拿到 taskId 之前就收尾，
        // finished 事件已经过去；只靠订阅会永远等不到，实例列表也就不会刷新。
        TaskRow? row = TaskStore.Get(taskId);
        if (row is { Finished: true })
            OnFinished(new ApiEvent { Event = "finished", TaskId = taskId, Success = row.Success, Message = row.Status });
    }

    // ———————————————— 跨平台工具 ————————————————

    /// <summary>跨平台打开文件夹：Windows explorer / macOS open / Linux xdg-open。</summary>
    // [audit/B i18n] 形参默认值必须是编译期常量,不能写 Tr(...);这个标题只在内部提示里用,
    // 实际调用方都显式传了已翻译的标题。
    public static void OpenInFileManager(string path, string errTitle = "打开失败")
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            ToastHost.Show(errTitle, "目录不存在：" + path, ToastKind.Error);
            return;
        }
        try
        {
            ShellOpen.Folder(path); // AI2-integration:统一入口(测试进程里不真打开)
        }
        catch (Exception ex)
        {
            ToastHost.Show(errTitle, ex.Message, ToastKind.Error);
        }
    }

    // ———————————————— 小工具 ————————————————

    private async void Run(Func<Task> work, string? errTitle = null)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            ToastHost.Show(errTitle ?? I18nCore.Tr("操作失败"), ex.Message, ToastKind.Error);
        }
    }

    // 命中测试：点在按钮/菜单等交互控件上时不算行点击
    private static bool HitButton(Control? source)
    {
        while (source != null)
        {
            if (source is Button || source is ToggleButton || source is MenuItem || source is ComboBox)
                return true;
            source = source.GetVisualParent() as Control;
        }
        return false;
    }
}
