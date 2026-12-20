// 设置页（移植自 Windows 版 src/TipCL/Pages/SettingsPage.cs，M2-B5）：
// 左导航 7 项（通用/账号/Java/下载与网络/服务器/游戏时长/反馈与关于，选中白底胶囊粗体）
// + 右侧视图区。「通用」「下载与网络」「反馈与关于」走 B4 的 BlockHost 布局自定义；
// 账号/Java/服务器/游戏时长是本页自持的子页实例（不与 MainWindow 共享，避免同一控件两个父级）。
// 所有控件变更 → QueueSave → 500ms 防抖 DispatcherTimer → save_settings 全量字典（照
// Windows 版 SaveAsync ~L1549 的键表）；文本框 LostFocus/回车才存，防半截路径。
using System;
using TipCL.Core.Plugins;
using System.Collections.Generic;
using System.IO;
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
using TipCL.App.Common;
using TipCL.App.Controls;
using TipCL.App.Pages.Layout;
using TipCL.App.Shell;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using ToastKind = TipCL.App.Common.ToastKind;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Layout;

namespace TipCL.App.Pages.Settings;

public sealed partial class SettingsPage : PageBase
{
    internal const int LayoutView = 7;
    internal const string LayoutViewPageId = "settings:layout";
    private ILayoutSettings? _layoutSettings;
    public void OpenLayoutView() => Select(LayoutView);
    public void OpenLayoutAdvanced() => _layoutSettings?.OpenLayoutAdvanced();
    internal bool ApplyLayoutLive() => _layoutSettings?.ApplyLayoutLive() == true;
    internal int LayoutLiveRefreshCount => _layoutSettings?.LayoutLiveRefreshCount ?? 0;

    private const string DefaultColor = ThemeService.DefaultAccent;

    private static readonly (string Key, string Label)[] IsoOpts =
    {
        ("none", I18nCore.Tr("关闭（共用实例目录）")),
        ("saves", I18nCore.Tr("隔离存档")),
        ("mods", I18nCore.Tr("隔离 Mod 与配置")),
        ("all", I18nCore.Tr("隔离全部")),
    };

    private static readonly (string Key, string Label)[] GcOpts =
    {
        ("auto", I18nCore.Tr("G1（推荐）")),
        ("g1", "G1"),
        ("g1_tuned", I18nCore.Tr("调优 G1")),
        ("zgc", "ZGC"),
        ("serial", I18nCore.Tr("Serial(老电脑)")),
        ("none", I18nCore.Tr("不指定")),
    };

    private static readonly (string Key, string Label)[] VisOpts =
    {
        ("keep", I18nCore.Tr("保持显示")),
        ("minimize", I18nCore.Tr("最小化")),
        ("hide", I18nCore.Tr("隐藏")),
        ("hide_reopen", I18nCore.Tr("隐藏，退出后重开")),
        ("close", I18nCore.Tr("关闭启动器")),
    };

    private static readonly (string Key, string Label)[] HomeOpts =
    {
        ("news", I18nCore.Tr("Minecraft 新闻")),
        ("custom", I18nCore.Tr("本地 HTML")),
        ("blank", I18nCore.Tr("空白")),
    };

    private static readonly (string Key, string Label)[] WinOpts =
    {
        ("window", I18nCore.Tr("窗口")),
        ("maximize", I18nCore.Tr("全屏")),
    };

    private static readonly (string Key, string Label)[] SrcOpts =
    {
        ("auto", I18nCore.Tr("自动（官方慢则走 BMCLAPI）")),
        ("official", I18nCore.Tr("仅官方")),
        ("bmclapi", I18nCore.Tr("仅 BMCLAPI")),
    };

    private static readonly (string Key, string Label)[] CommOpts =
    {
        ("auto", I18nCore.Tr("自动")),
        ("official", I18nCore.Tr("仅官方")),
        ("mcim", I18nCore.Tr("仅 MCIM")),
    };

    private static readonly (string Key, string Label)[] BgOpts =
    {
        ("default", I18nCore.Tr("默认")),
        ("eye", I18nCore.Tr("护眼绿")),
        ("warm", I18nCore.Tr("暖米")),
        ("mist", I18nCore.Tr("雾蓝")),
    };

    private static readonly (string Key, string Label)[] AiModeOpts =
    {
        ("builtin", I18nCore.Tr("内置网关（免配置）")),
        ("custom", I18nCore.Tr("自定义 OpenAI 兼容端点")),
    };

    private static readonly (string Name, string Hex)[] Palette =
    {
        (I18nCore.Tr("松绿"), "#2E9B6B"),
        (I18nCore.Tr("湛蓝"), "#2F72C4"),
        (I18nCore.Tr("紫罗兰"), "#7C5CFC"),
        (I18nCore.Tr("暖橙"), "#D68A17"),
        (I18nCore.Tr("绯红"), "#D64545"),
        (I18nCore.Tr("青碧"), "#149B9B"),
    };

    // ── 外观 ──
    private readonly CheckBox _dark = UiClass.Switch();
    private readonly CheckBox _motion = UiClass.Switch(value: true);
    private readonly CheckBox _fly = UiClass.Switch(value: true);
    private readonly Slider _flyDur = UiClass.Sld(200, 1200, 620, 20);
    private readonly TextBlock _flyDurLbl = UiClass.Txt("620 ms", 12, bold: true);
    private readonly StackPanel _swatches = UiClass.H(8);
    private readonly ComboBox _bg = KeyCombo(BgOpts);

    // ── 壁纸 ──
    private readonly TextBox _bgPath = UiClass.Input(I18nCore.Tr("图片或视频路径，留空则不用壁纸"));
    private readonly TextBox _bgFolder = UiClass.Input(I18nCore.Tr("壁纸文件夹（设了就轮播，优先于上面那张）"));
    private readonly CheckBox _bgShuffle = UiClass.Switch();
    private readonly Slider _bgInterval = UiClass.Sld(1, 120, 10);
    private readonly TextBlock _bgIntervalLbl = UiClass.Txt(I18nCore.Tr("10 分钟"), 12, bold: true);
    private readonly Slider _bgBlur = UiClass.Sld(0, 40, 0);
    private readonly TextBlock _bgBlurLbl = UiClass.Txt("0 px", 12, bold: true);
    private readonly Slider _bgDim = UiClass.Sld(0, 80, 0);
    private readonly TextBlock _bgDimLbl = UiClass.Txt("0 %", 12, bold: true);
    private readonly TextBlock _bgInfo = UiClass.Small("");
    private readonly Button _bgUndo;

    // ── 主题包 ──
    private readonly ComboBox _themePack = UiClass.Combo(null, null, 200);
    private readonly TextBlock _themeInfo = UiClass.Small("");

    // ── 下载与网络 ──
    private readonly Slider _threads = UiClass.Sld(1, 64, 8);
    private readonly TextBlock _threadsLbl = UiClass.Txt("8", 12, bold: true);
    private readonly Slider _segs = UiClass.Sld(1, 16, 4);
    private readonly TextBlock _segsLbl = UiClass.Txt("4", 12, bold: true);
    private readonly ComboBox _src = KeyCombo(SrcOpts);
    private readonly ComboBox _comm = KeyCombo(CommOpts);
    private readonly CheckBox _proxy = UiClass.Switch(value: true);
    private readonly TextBox _limit = UiClass.Input("0", "0", 110);
    private readonly TextBox _cfKey = UiClass.Input(I18nCore.Tr("CurseForge API Key（留空用内置）"));
    private readonly Button _cfReset;

    // ── 游戏 ──
    private readonly Slider _mem = UiClass.Sld(512, 32768, 4096, 256);
    private readonly TextBlock _memLbl = UiClass.Txt("4096 MB", 12, bold: true);
    private readonly TextBox _w = UiClass.Input("854", "854", 80);
    private readonly TextBox _h = UiClass.Input("480", "480", 80);
    private readonly ComboBox _inst = UiClass.Combo(null, null, 200);
    private readonly ComboBox _iso = KeyCombo(IsoOpts);
    private readonly ComboBox _gc = KeyCombo(GcOpts);
    private readonly ComboBox _win = KeyCombo(WinOpts);
    private readonly TextBox _jvm = UiClass.Input(I18nCore.Tr("例如 -XX:+UseG1GC（可空）"));
    private readonly CheckBox _shareLib = UiClass.Switch();
    private readonly CheckBox _shareAssets = UiClass.Switch();
    private readonly CheckBox _multi = UiClass.Switch();
    private readonly TextBox _gameDir = UiClass.Input(I18nCore.Tr("游戏目录（.minecraft 的落脚处）"));
    private readonly TextBlock _cleanInfo = UiClass.Small(I18nCore.Tr("还没扫描"));
    private readonly Button _clean;
    private readonly Button _rec;
    // R36-F5:清理应用数据(缓存/日志/临时;不动游戏目录与存档)
    private readonly TextBlock _cleanAppInfo = UiClass.Small("");
    private readonly Button _cleanApp;

    // ── 启动器 ──
    private readonly ComboBox _vis = KeyCombo(VisOpts);
    private readonly ComboBox _home = KeyCombo(HomeOpts);
    private readonly TextBox _homePath = UiClass.Input(I18nCore.Tr("本地 .html 文件路径（主页选「本地 HTML」时生效）"));
    private readonly CheckBox _autoUpdate = UiClass.Switch(value: true);
    private readonly ComboBox _lang = KeyCombo(Array.Empty<(string, string)>());
    private readonly TextBlock _langPreview = UiClass.Small("");

    // ── AI ──
    private readonly ComboBox _aiMode = KeyCombo(AiModeOpts);
    private readonly TextBox _aiBase = UiClass.Input("https://api.openai.com/v1");
    private readonly TextBox _aiKey = UiClass.Input("sk-…");
    private readonly ComboBox _aiModel = new ComboBox { Width = 220 };
    private readonly TextBox _aiCtx = UiClass.Input("204800");
    // AI6-A1(任务书 §2.5/§2.7):输出上限(token)——默认 8192,夹在 512–32768;端点不支持时会自动降级重试。
    private readonly TextBox _aiMaxTokens = UiClass.Input("8192");
    private readonly TextBox _aiFallback = UiClass.Input(I18nCore.Tr("留空不启用"));
    private readonly Button _aiKeyReset;
    private readonly List<Control> _aiCustomRows = new();
    // 内置网关那条线现在走哪条(CF / 直连)+ 探到的出口 IP:只读状态行,自定义模式下不显示
    private readonly TextBlock _aiLine = UiClass.Small("");
    private readonly List<Control> _aiBuiltinRows = new();

    /// <summary>AI6:自定义模式下的窗口设置值(内置模式显示只读的 264,192,不能把它写回配置)</summary>
    private string _aiCtxCustom = "204800";

    // ── 角落:排障小开关(埋在左导航栏最底部,不占任何设置区块、不进布局方案) ──
    private readonly CheckBox _fps = UiClass.Switch();

    // ── 状态 ──
    private string _lang0 = "";
    private string _gameDir0 = "";
    private string _color = DefaultColor;
    private string _cfHint = "";
    private string _aiKeyHint = "";
    private bool _cfSet;
    private bool _aiKeySet;
    private bool _cfClear;
    private bool _aiKeyClear;
    private bool _sync;
    private bool _loaded;

    private readonly TextBlock _saveState = UiClass.Small("");
    private DispatcherTimer? _saveTimer;
    private bool _saving;
    private bool _savePending;

    private readonly List<(Border Pill, TextBlock Text)> _nav = new();
    // R32-LINMORE:7 → 8 —— 第 8 个内层视图「布局」对标 Windows SettingsPage.LayoutView(SettingsLayoutPage.cs)
    // PLUGIN-UI-EXT:8 → 9 —— 第 9 个内层视图「插件设置」(SettingsPage.PluginSettings.cs,对齐 Windows PluginSettingsView=8)
    internal readonly Control?[] _views = new Control?[9];
    internal readonly ContentControl _view = new() { Focusable = false };
    private PageBase? _sub;

    // 页标题由基类 PageTitle（"设置"）承担

    public SettingsPage() : base("settings", I18nCore.Tr("设置"))
    {
        _bgUndo = UiClass.Btn(I18nCore.Tr("撤销上一次"), BtnKind.Chip, (_, _) => Toast(I18nCore.Tr("撤销失败"), "壁纸历史后端 M3 接入", ToastKind.Warning));
        _clean = UiClass.Btn(I18nCore.Tr("扫描并清理"), BtnKind.Chip, (_, _) => Run(CleanAsync, I18nCore.Tr("清理失败")));
        _cleanApp = UiClass.Btn(I18nCore.Tr("清理应用数据"), BtnKind.Chip, (_, _) => Run(CleanAppDataAsync, I18nCore.Tr("清理失败")));
        _rec = UiClass.Btn(I18nCore.Tr("查看推荐"), BtnKind.Chip, (_, _) => Run(RecommendAsync, I18nCore.Tr("检测失败")));

        // 滑块联动标签
        _flyDur.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _flyDurLbl.Text = $"{(int)_flyDur.Value} ms"; };
        _threads.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _threadsLbl.Text = ((int)_threads.Value).ToString(); };
        _segs.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(Slider.Value)) return;
            int n = (int)_segs.Value;
            _segsLbl.Text = n <= 1 ? I18nCore.Tr("关") : n.ToString();
        };
        _mem.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _memLbl.Text = $"{(int)_mem.Value} MB"; };
        _bgInterval.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _bgIntervalLbl.Text = $"{(int)_bgInterval.Value} 分钟"; };
        _bgBlur.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _bgBlurLbl.Text = $"{(int)_bgBlur.Value} px"; };
        _bgDim.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) _bgDimLbl.Text = $"{(int)_bgDim.Value} %"; };

        // 外观即时生效
        _dark.IsCheckedChanged += (_, _) => { if (!_sync) ApplyDark(_dark.IsChecked == true); };
        _bg.SelectionChanged += (_, _) => { if (!_sync) ApplyVisuals(); };
        _motion.IsCheckedChanged += (_, _) => Motion.Enabled = _motion.IsChecked == true;

        // 帧率角标:立即生效 + 立即落盘(不走 500ms 防抖 —— 用户点完就关窗口也不该丢)。
        // 装载回填发生在 _sync=true 的窗口里,那种改动不写盘(见 SettingsPage.SaveLoad.LoadAsync)。
        _fps.IsCheckedChanged += (_, _) =>
        {
            if (_sync) return;
            FpsOverlay.SetEnabled(_fps.IsChecked == true);
        };

        // 主题色联动（B0 ThemeService 派生 24+3 键）
        ThemeService.VisualsChanged += SyncAppearanceControls;

        // 秘密行
        _cfReset = UiClass.Btn(I18nCore.Tr("恢复内置"), BtnKind.Chip, (_, _) =>
        {
            _cfClear = true;
            _cfKey.Text = "";
            SyncSecretBoxes();
            QueueSave();
        });
        _aiKeyReset = UiClass.Btn(I18nCore.Tr("清除"), BtnKind.Chip, (_, _) =>
        {
            _aiKeyClear = true;
            _aiKey.Text = "";
            SyncSecretBoxes();
            QueueSave();
        });
        _cfKey.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(TextBox.Text) && !string.IsNullOrWhiteSpace(_cfKey.Text)) _cfClear = false; };
        _aiKey.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(TextBox.Text) && !string.IsNullOrWhiteSpace(_aiKey.Text)) _aiKeyClear = false; };

        // 自定义 AI 行显隐
        _aiMode.SelectionChanged += (_, _) => SyncAiRows();

        // ── 通用视图：9 区块 ──
        var appearanceCard = UiClass.Card(Rows(
            SearchField(SearchLabel.Tr("深色模式", "dark mode night 深色主题 暗色 夜间 黑色"), _dark, I18nCore.Tr("立即生效")),
            SearchField(SearchLabel.Tr("主题色", "accent color colour 配色"), _swatches, I18nCore.Tr("点一下就换")),
            SearchField(SearchLabel.Tr("界面背景"), _bg, I18nCore.Tr("预设色调，立即生效")),
            SearchField(SearchLabel.Tr("界面动画", "motion animations 动效"), _motion, I18nCore.Tr("换页、进度条、悬浮动效")),
            SearchField(SearchLabel.Tr("下载飞入动画"), _fly, I18nCore.Tr("安装时飞入底部任务条")),
            SearchField(SearchLabel.Tr("飞入动画时长"), SliderRow(_flyDur, _flyDurLbl), I18nCore.Tr("毫秒，建议 400–800"))));
        BuildSwatches();

        var wallpaperCard = UiClass.Card(UiClass.V(4, TrackSearchPanel(SearchLabel.Tr("分时壁纸", "timed wallpaper"), TimedWallpaper.Settings()),
            TrackSearchPanel(SearchLabel.Tr("动态壁纸", "dynamic wallpaper"), TimedWallpaper.Dynamic(background: false)),
            Rows(
                SearchField(SearchLabel.Tr("壁纸文件", "图片 视频 background image wallpaper"), _bgPath, I18nCore.Tr("留空就不用壁纸")),
                SearchField(SearchLabel.Tr("轮播文件夹", "slideshow directory 壁纸目录"), _bgFolder, I18nCore.Tr("设了文件夹就按间隔换图，优先于上面那张单图")),
                SearchField(SearchLabel.Tr("随机顺序"), _bgShuffle, I18nCore.Tr("关掉则按文件名顺序轮")),
                SearchField(SearchLabel.Tr("轮播间隔"), SliderRow(_bgInterval, _bgIntervalLbl), I18nCore.Tr("分钟")),
                SearchField(SearchLabel.Tr("模糊"), SliderRow(_bgBlur, _bgBlurLbl), I18nCore.Tr("把壁纸推远一点，文字更好读")),
                SearchField(SearchLabel.Tr("遮罩浓度"), SliderRow(_bgDim, _bgDimLbl), I18nCore.Tr("按当前主题压淡 / 压暗壁纸")),
                UiClass.Field("", UiClass.H(8, _bgUndo, _bgInfo.VCenter())))));

        var themePackCard = UiClass.Card(UiClass.V(4, UiClass.Small(I18nCore.Tr("和上面的「外观」用的是同一套配色与背景:这里把它连同窗口、主页设置整包存成多个方案,方便在不同风格之间来回切(只负责存 / 取,不改「外观」里的当前选择)")).Wrap(),
            Rows(
                SearchField(SearchLabel.Tr("已保存", "保存为主题包 导入 导出 load import export"), _themePack, I18nCore.Tr("从这里挑一个加载或删除")),
                UiClass.Field("", UiClass.H(7,
                    UiClass.Btn(I18nCore.Tr("保存为主题包"), BtnKind.Soft, (_, _) => Run(ThemeOpAsync("save_theme"), I18nCore.Tr("保存失败"))),
                    UiClass.Btn(I18nCore.Tr("加载"), BtnKind.Chip, (_, _) => Run(ThemeOpAsync("load_theme"), I18nCore.Tr("加载失败"))),
                    UiClass.Btn(I18nCore.Tr("删除"), BtnKind.Ghost, (_, _) => Run(ThemeOpAsync("delete_theme"), I18nCore.Tr("删除失败"))),
                    UiClass.Btn(I18nCore.Tr("导入"), BtnKind.Chip, (_, _) => Run(ThemeOpAsync("import_theme"), I18nCore.Tr("导入失败"))),
                    UiClass.Btn(I18nCore.Tr("导出"), BtnKind.Chip, (_, _) => Run(ThemeOpAsync("export_theme"), I18nCore.Tr("导出失败"))))),
                _themeInfo)));

        var launcherCard = UiClass.Card(Rows(
            SearchField(SearchLabel.Tr("启动器可见性", "hide minimize 隐藏 最小化 启动后"), _vis, I18nCore.Tr("游戏启动后启动器窗口怎么处理")),
            SearchField(SearchLabel.Tr("组合方案", "composition profile bundle 轻量 替换 恢复默认"), new TipCL.ExtensionUi.BundlePicker()),
            SearchField(SearchLabel.Tr("启动页主页", "home page homepage 新闻"), _home, I18nCore.Tr("新闻、自定义 HTML 或留空")),
            SearchField(SearchLabel.Tr("自定义主页", "html 本地路径"), _homePath, I18nCore.Tr("本地 .html 文件路径")),
            SearchField(SearchLabel.Tr("自动检查更新", "auto update 检查更新"), UiClass.H(8, _autoUpdate, UiClass.Btn(I18nCore.Tr("检查更新"), BtnKind.Chip, (_, _) => Run(CheckUpdateAsync, I18nCore.Tr("检查更新失败")))), I18nCore.Tr("启动时检查启动器更新")),
            SearchField(SearchLabel.Tr("语言", "language locale english 中文 英文"), _lang, I18nCore.Tr("切换界面语言，重启后完全生效")),
            UiClass.Field("", _langPreview)));

        var gameCard = UiClass.Card(Rows(
            SearchField(SearchLabel.Tr("游戏目录", "game directory minecraft folder 路径 实例目录"), GameDirRow(), I18nCore.Tr("所有实例的落脚处；切换会校验可写性")),
            SearchField(SearchLabel.Tr("默认内存", "ram memory heap xmx 分配内存 JVM"), SliderRow(_mem, _memLbl), I18nCore.Tr("新实例的默认 JVM 内存")),
            UiClass.Field("", UiClass.H(8, _rec, UiClass.Small(I18nCore.Tr("按本机内存 / CPU 给一组推荐值")).VCenter())),
            SearchField(SearchLabel.Tr("默认分辨率", "screen resolution width height 宽度 高度"), UiClass.H(6, _w, UiClass.Txt("×").VCenter(), _h), I18nCore.Tr("游戏窗口的默认宽高")),
            SearchField(SearchLabel.Tr("默认实例", "default instance"), _inst, I18nCore.Tr("安装与启动缺省使用的实例")),
            SearchField(SearchLabel.Tr("新版本默认隔离", "isolation 版本隔离 存档隔离"), _iso, I18nCore.Tr("安装新版本时写入，可在版本设置里改")),
            SearchField(SearchLabel.Tr("内存回收器", "gc g1 zgc garbage collector 垃圾回收"), _gc, I18nCore.Tr("启动时写入 JVM，版本设置可覆盖")),
            SearchField(SearchLabel.Tr("默认游戏窗口", "window fullscreen 全屏"), _win, I18nCore.Tr("可被版本设置覆盖")),
            SearchField(SearchLabel.Tr("默认 JVM 参数", "jvm args arguments java 虚拟机参数"), _jvm, I18nCore.Tr("所有版本都会带上，版本设置可再追加")),
            SearchField(SearchLabel.Tr("允许多开", "multi instance multiple games 多窗口"), _multi, I18nCore.Tr("关掉则游戏已在运行时不再启动第二个"))));

        var storageCard = UiClass.Card(Rows(
            SearchField(SearchLabel.Tr("共享 libraries", "libraries shared 依赖库"), _shareLib, I18nCore.Tr("所有实例共享依赖库（节省空间，降低隔离性）")),
            SearchField(SearchLabel.Tr("共享 assets 资源", "assets shared 资源文件"), _shareAssets, I18nCore.Tr("所有实例共享资源文件（节省空间，降低隔离性）")),
            SearchField(SearchLabel.Tr("空间清理", "disk cleanup disk space 扫描"), UiClass.H(8, _clean, _cleanInfo.VCenter()), I18nCore.Tr("扫描未引用的依赖库、残留 .part 与更新缓存,确认后再删")),
            SearchField(SearchLabel.Tr("应用数据", "cache logs temporary 缓存 日志 临时文件"), UiClass.H(8, _cleanApp, _cleanAppInfo.VCenter()), I18nCore.Tr("清理缓存 / 日志 / 临时文件;不动游戏目录与存档"))));

        var aiBaseRow = SearchField(SearchLabel.Tr("端点地址", "api endpoint base url OpenAI 接口地址"), _aiBase, I18nCore.Tr("OpenAI 兼容的 base_url，到 /v1 为止"));
        var aiKeyRow = SearchField(SearchLabel.Tr("API Key", "token api key 密钥 令牌"), SecretRow(_aiKey, _aiKeyReset), I18nCore.Tr("留空不修改；本地端点不需要可不填"));
        var aiModelRow = SearchField(SearchLabel.Tr("模型", "model"), UiClass.H(8, _aiModel), "填好地址和令牌后到 AI 对话里测试；拉不到可直接手填");
        var aiCtxRow = SearchField(SearchLabel.Tr("上下文窗口(token)"), _aiCtx, I18nCore.Tr("内置网关固定 258K(264,192 tokens);自定义模式可编辑,设大了会在超限时报错或被自动压小"));
        var aiMaxRow = SearchField(SearchLabel.Tr("输出上限(token)"), _aiMaxTokens, I18nCore.Tr("默认 8192;接口不支持时会自动降到 4096 / 2048 重试"));
        var aiFallbackRow = SearchField(SearchLabel.Tr("备用模型(可选)"), _aiFallback, I18nCore.Tr("主模型连续 429/5xx 时本回合自动切到它;留空不启用"));
        // AI6-A1(§2.0 裁决 2):输出上限只在自定义模式暴露;窗口行内置模式也显示(只读的 264,192)
        _aiCustomRows.AddRange(new Control[] { aiBaseRow, aiKeyRow, aiModelRow, aiFallbackRow, aiMaxRow });
        // 内置线路只读状态行:两条内置线(国际出口走 CF、大陆出口走直连)按出口 IP 自动择优,
        // 这里显示当前选择 + 探到的出口 IP,省得用户遇到"今天特别慢"时无从判断。
        var aiLineRow = SearchField(SearchLabel.Tr("内置网关"), _aiLine, I18nCore.Tr("自动"));
        _aiBuiltinRows.Add(aiLineRow);
        var aiCard = UiClass.Card(UiClass.V(4, UiClass.Small(I18nCore.Tr("对话里下游戏、装模组、读崩溃日志")).Wrap(),
            Rows(
                SearchField(SearchLabel.Tr("接入方式", "AI provider custom OpenAI 自定义 模式"), _aiMode),
                aiLineRow,
                aiBaseRow, aiKeyRow, aiModelRow, aiFallbackRow, aiCtxRow, aiMaxRow,
                SearchField(SearchLabel.Tr("权限"), UiClass.Muted(I18nCore.Tr("在 AI 对话界面的输入框上方设置"))),
                AiPreflightField(),
                UiClass.Field("", UiClass.Btn(I18nCore.Tr("测试 AI 连接"), BtnKind.Chip, (_, _) => Run(TestAiAsync, I18nCore.Tr("AI 连接失败"))).Left()))));

        // 「通用」= BlockHost("settings:general")，9 个区块（照 Windows 版 _views[0]）
        var generalBlocks = new List<BlockSpec>
        {
            new() { Id = "appearance", Title = I18nCore.Tr("外观"), Content = UiClass.V(10, PTitle(I18nCore.Tr("通用")), Gt(I18nCore.Tr("外观")), appearanceCard) },
            new() { Id = "wallpaper", Title = I18nCore.Tr("壁纸"), Content = UiClass.V(10, Gt(I18nCore.Tr("壁纸")), wallpaperCard) },
            new() { Id = "themePack", Title = I18nCore.Tr("主题包"), Content = UiClass.V(10, Gt(I18nCore.Tr("主题包")), themePackCard) },
            new() { Id = "launcher", Title = I18nCore.Tr("启动器"), Content = UiClass.V(10, Gt(I18nCore.Tr("启动器")), launcherCard) },
            new() { Id = "game", Title = I18nCore.Tr("游戏"), Content = UiClass.V(10, Gt(I18nCore.Tr("游戏")), gameCard) },
            new() { Id = "storage", Title = I18nCore.Tr("存储"), Content = UiClass.V(10, Gt(I18nCore.Tr("存储")), storageCard) },
            new() { Id = "ai", Title = I18nCore.Tr("AI 助手"), Content = UiClass.V(10, Gt(I18nCore.Tr("AI 助手")), aiCard) },
            new() { Id = "memory", Title = I18nCore.Tr("记忆"), Content = UiClass.V(10, Gt(I18nCore.Tr("记忆")), BuildMemoryCard()) },
        };
        generalBlocks.Add(new BlockSpec
        {
            Id = "mcp", Title = "MCP Server",
            Content = TrackSearchPanel(SearchLabel.Tr("MCP Server", "mcp https loopback"),
                new TipCL.ExtensionUi.ServiceSlot(ExtensionPacks.Mcp, () =>
                    AdvancedExtensions.Create<Control>(ExtensionPacks.Mcp, "TipCL.App.Pages.Settings.McpSettings") is { } view
                        ? UiClass.V(10, Gt("MCP Server"), view) : null))
        });
        generalBlocks.Add(new BlockSpec
        {
            Id = "phoneSync", Title = I18nCore.Tr("手机同步"),
            Content = TrackSearchPanel(SearchLabel.Tr("手机同步", "phone sync usb adb"),
                new TipCL.ExtensionUi.ServiceSlot(ExtensionPacks.PhoneSync, () =>
                    AdvancedExtensions.Create<Control>(ExtensionPacks.PhoneSync, "TipCL.App.Pages.Settings.PhoneSyncSettings") is { } view
                        ? UiClass.V(10, Gt(I18nCore.Tr("手机同步")), view) : null))
        });
        var general = new BlockHost("settings:general", generalBlocks).Root;

        // 「下载与网络」= BlockHost("settings:network") 单块
        var networkCard = UiClass.Card(Rows(
            SearchField(SearchLabel.Tr("下载并发线程数", "threads parallel concurrent downloads 并行 并发数"), SliderRow(_threads, _threadsLbl), I18nCore.Tr("同时下载的文件数量")),
            SearchField(SearchLabel.Tr("单文件分片数", "segments chunks 分段"), SliderRow(_segs, _segsLbl), I18nCore.Tr("8MB 以上的大文件拆成几段同时下；1 为关闭")),
            SearchField(SearchLabel.Tr("文件下载源", "source mirror BMCLAPI 镜像"), _src, I18nCore.Tr("自动测速，官方慢于 4 秒改走 BMCLAPI")),
            SearchField(SearchLabel.Tr("社区资源源", "community MCIM mods 模组 整合包 资源镜像"), _comm, I18nCore.Tr("模组 / 整合包：MCIM 国内镜像，挂了可改官方")),
            SearchField(SearchLabel.Tr("跟随系统代理", "network proxy http 系统代理"), _proxy, I18nCore.Tr("默认开。关掉才强制直连")),
            SearchField(SearchLabel.Tr("下载限速 (KB/s)", "speed limit bandwidth 下载速度 带宽"), _limit.Left(), I18nCore.Tr("0 表示不限制")),
            SearchField(SearchLabel.Tr("CurseForge Key", "curseforge api key cf key 密钥"), SecretRow(_cfKey, _cfReset), I18nCore.Tr("留空不修改；不填用内置 Key"))));
        var networkBlocks = new List<BlockSpec>
        {
            new() { Id = "network", Title = I18nCore.Tr("下载与网络"), Content = UiClass.V(10, PTitle(I18nCore.Tr("下载与网络")), Gt(I18nCore.Tr("下载")), networkCard) },
        };
        var network = new BlockHost("settings:network", networkBlocks).Root;

        // 「反馈与关于」= Windows FeedbackPage(2026-11-12 M4-H P4 由内联卡片换成真页:
        // 提交反馈 / 我提交过的 / 常见问题 / 关于四块都在 FeedbackView 里,index 6 懒建)
        _views[0] = general;
        _views[3] = network;
        // R32-LINMORE:「布局」是第 8 个视图(自带内容边距,见 SettingsPage.Layout.cs 的 BuildLayoutView)
        _layoutSettings = LayoutExtension.Open()?.Settings(this);
        _views[LayoutView] = _layoutSettings?.BuildLayoutView();

        // 左导航:0 通用 / 1 账号 / 2 Java / 3 下载与网络 / 4 服务器 / 5 游戏时长 / 6 反馈与关于 / 7 布局
        var nav = UiClass.V(2,
            NavBtn(0, I18nCore.Tr("通用")), NavBtn(1, I18nCore.Tr("账号")), NavBtn(2, "Java"), NavBtn(3, I18nCore.Tr("下载与网络")),
            NavBtn(4, I18nCore.Tr("服务器")), NavBtn(5, I18nCore.Tr("游戏时长")), NavBtn(6, I18nCore.Tr("反馈与关于")), NavBtn(LayoutView, I18nCore.Tr("布局")),
            PluginSettingsNavBtn(), // PLUGIN-UI-EXT:第 9 项「扩展设置」,无扩展分区时隐藏
            new TipCL.App.Pages.Plugins.PluginSlotHost(TipCL.Core.Plugins.PluginSlots.SettingsToolbar, () => TipCL.Core.PyDict.Of("section", _navSelected)) { Margin = new Thickness(8, 6, 0, 0) }, // PLUGIN-UI-EXT:settings.toolbar
            _saveState.M(12, 10, 0, 0));
        nav.Margin = new Thickness(12, 16, 0, 12);

        // 「显示帧率」埋在左下角(默认关):排障用,刻意不做成设置区块 —— 不占 BlockHost 布局、
        // 不进主题包 / 布局方案,也不在任何页签的正文里,只有往左栏底下看一眼才发现。
        var fpsRow = UiClass.H(6, _fps, UiClass.Small(I18nCore.Tr("Settings.Search.FrameRate")).VCenter());
        fpsRow.Margin = new Thickness(12, 4, 8, 4);
        ToolTip.SetTip(_fps, "在窗口右下角显示界面帧率(排障用)");
        var navColumn = UiClass.G("*,Auto");
        navColumn.Name = "SettingsNavigation";
        navColumn.Add(new ScrollViewer
        {
            Content = nav,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, 0, 0);
        navColumn.Add(fpsRow, 1, 0);

        // R32-LINSPLIT:左导航 168px(现状值)+ 18px 分隔条 + 视图。
        // 分隔条占住视图本来就有的 18px 左留白(_view 左移 18px 回到原位)⇒ 首屏逐像素不变。
        // **[Linux 与 Windows 的唯一差别】Windows 的 `_views[]` 顶层没有外边距(18px 在 SettingsPage
        // 自己身上,故 Windows 能直接给 _view 加 -18);Linux 的 18px 在视图**内部**
        // (LayoutEditor 的 `_list.Margin` = PadDefault 左 18,见 LayoutEditor.cs:216)。
        // 所以这里改的是**同一件事的另一头**:把承载视图的 ContentControl 整体左移 18,
        // 视图内部那 18px 原样不动 ⇒ 内容 x 坐标与改动前一致(168 + 18 = 186)。
        // 不做成 Mac 那种 "gap=0 + 命中宽度" 的原因:gap=18 让分隔条自带 18px 命中带、不与内容重叠,
        // 与 Windows 的机制一致(见 R32-LINSPLIT.md 的知情降级表 D-08)。
        // 比例存 v2 splits["settings"]["nav"];双击分隔条复位。
        var root = new PageLayoutHost("settings", "nav", new GridLength(168.0), new GridLength(1.0, GridUnitType.Star));
        _view.Margin = new Thickness(-18.0, 0.0, 0.0, 0.0);
        root.SetLeft(navColumn);
        TipCL.Presentation.SimpleLayoutHost.Bind(nav, "settings.nav", _saveState, this);
        root.SetRight(WithSettingsSearch(_view, generalBlocks, networkBlocks));
        Body = root;

        WireAutoSave();
        Select(0);
        AttachedToVisualTree += (_, _) => Run(LoadAsync, "设置加载失败");
        AttachedToVisualTree += (_, _) => RefreshPluginSettingsNav(); // PLUGIN-UI-EXT
        DetachedFromVisualTree += (_, _) => FlushSave();
    }

    // ───────────────────────────── 左导航 ─────────────────────────────

    private Border NavBtn(int i, string label)
    {
        // 选中白底胶囊 + 粗体（对照 settings2.png 左栏）；自绘 Border 避开 ToggleButton 模板干扰
        // 尺寸对齐 Windows SettingsPage.NavBtn:文案块定宽 120、内距 12/8、无外边距 →
        // 选中胶囊 156×33(此前 12/9 + 外边距 1 让它变成 146×36,整列节奏跟着变松)
        var text = new TextBlock { Text = label, FontSize = 13.5, Width = 120 };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(8),
            MinWidth = 156,
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = text,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        pill.PointerReleased += (_, e) => { Select(i); e.Handled = true; };
        pill.PointerEntered += (_, _) => { if (_navSelected != i) pill.Opacity = 0.75; };
        pill.PointerExited += (_, _) => pill.Opacity = 1;
        if (i == LayoutView) pill.IsVisible = _layoutSettings != null;
        _nav.Add((pill, text));
        return pill;
    }

    protected override void OnDeactivate()
    {
        _sub?.ShellDetach();
        FlushSave();
    }

    private int _navSelected;

    /// <summary>切到某个内层导航项(0 通用 / 1 账号 / 2 Java / 3 下载与网络 / 4 服务器 / 5 游戏时长 / 6 反馈与关于);冒烟脚本按 SMOKE_SETTINGS_TAB 调它。</summary>
    public void SelectTab(int i) => Select(i);

    internal void Select(int i)
    {
        if (i < 0 || i >= _views.Length) return;
        if (i == LayoutView && _layoutSettings == null) return;
        ResetSearch(false);
        _navSelected = i;
        for (int k = 0; k < _nav.Count; k++)
        {
            bool on = k == i;
            var (pill, text) = _nav[k];
            if (on)
            {
                pill[!Border.BackgroundProperty] = pill.GetResourceObservable("B.Paper").ToBinding();
                pill.BorderThickness = new Thickness(1);
                pill[!Border.BorderBrushProperty] = pill.GetResourceObservable("B.Line").ToBinding();
            }
            else
            {
                pill.Background = Brushes.Transparent;
                pill.BorderThickness = new Thickness(0);
            }
            pill.Opacity = 1;
            text.FontWeight = on ? FontWeight.Bold : FontWeight.Normal;
            text[!TextBlock.ForegroundProperty] = pill.GetResourceObservable(on ? "B.Ink" : "B.InkMuted").ToBinding();
        }
        // 子页是本页自持的 PageBase 实例，懒创建 + 生命周期转发（照 Windows 版 Select）
        PageBase? sub = i switch
        {
            1 => (PageBase)(_views[1] ??= new AccountView()),
            2 => (PageBase)(_views[2] ??= new JavaView()),
            4 => (PageBase)(_views[4] ??= new ServersView()),
            5 => (PageBase)(_views[5] ??= new PlaytimeView()),
            // 「反馈与关于」= Windows FeedbackPage(2026-11-12 由内联卡片换成真页:M4-H P4)
            6 => (PageBase)(_views[6] ??= new TipCL.App.Pages.Feedback.FeedbackView()),
            _ => null,
        };
        if (!ReferenceEquals(sub, _sub))
        {
            _sub?.ShellDetach();
            _sub = sub;
            sub?.ShellAttach(null);
        }
        // R32-LINMORE:切到「布局」时重建视图(对齐 Windows SettingsPage.Select:`if (i == LayoutView) _views[LayoutView] = BuildLayoutView();`)
        // —— 保证每次进来都读到最新的页签 / 区块 / 方案状态。
        if (i == LayoutView)
        {
            _views[LayoutView] = _layoutSettings?.BuildLayoutView();
        }
        // PLUGIN-UI-EXT:「插件设置」每次进来按当前运行中插件的注册重建
        if (i == PluginSettingsView)
        {
            _views[PluginSettingsView] = BuildPluginSettingsView();
        }
        _view.Content = _views[i];
        SectionSelected?.Invoke(i, _sectionTarget);
    }

    // ───────────────────────────── 构建小工具 ─────────────────────────────

    internal TextBlock PTitle(string t) => new()
    {
        Text = t,
        FontSize = 21,
        FontWeight = FontWeight.Bold,
        Margin = new Thickness(0, 0, 0, 2),
        [!TextBlock.ForegroundProperty] = this.GetResourceObservable("B.Ink").ToBinding(),
    };

    internal static TextBlock Gt(string t) => UiClass.GroupTitle(t);

    // settings2 贴图：设置行 = 上下行之间一条通到卡片两端的分隔线
    internal static StackPanel Rows(params Control[] rows)
    {
        var p = UiClass.V(0);
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0)
            {
                var sep = new Border { Height = 1, Margin = new Thickness(-12, 1, -12, 1) };
                sep[!Border.BackgroundProperty] = sep.GetResourceObservable("B.SegRail").ToBinding();
                p.Children.Add(sep);
            }
            if (rows[i] is Layoutable l) l.MinHeight = 40;
            p.Children.Add(rows[i]);
        }
        return p;
    }

    private static Control SliderRow(Slider s, TextBlock label)
    {
        var g = UiClass.G(null, "*,Auto");
        g.Add(s.VCenter(), 0);
        g.Add(label.M(10, 0, 0, 0).VCenter(), 0, 1);
        return g;
    }

    private static Control SecretRow(TextBox box, Button reset)
    {
        var g = UiClass.G(null, "*,Auto");
        g.Add(box, 0);
        reset.Margin = new Thickness(8, 0, 0, 0);
        reset.VerticalAlignment = VerticalAlignment.Center;
        g.Add(reset, 0, 1);
        return g;
    }

    private Control GameDirRow()
    {
        var browse = UiClass.Btn(I18nCore.Tr("浏览…"), BtnKind.Chip, (_, _) => Run(BrowseGameDirAsync, I18nCore.Tr("切换失败")));
        var g = UiClass.G(null, "*,Auto");
        g.Add(_gameDir, 0);
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.VerticalAlignment = VerticalAlignment.Center;
        g.Add(browse, 0, 1);
        return g;
    }

    private static ComboBox KeyCombo(IEnumerable<(string Key, string Label)> items, double width = 200)
    {
        var c = new ComboBox { Width = width };
        foreach (var (key, label) in items)
            c.Items.Add(new Opt(key, label));
        if (c.Items.Count > 0)
            c.SelectedIndex = 0;
        return c;
    }

    private sealed class Opt(string key, string label)
    {
        public string Key => key;
        public override string ToString() => label;
    }

    private static void SelectKey(ComboBox c, string? key)
    {
        foreach (var item in c.Items)
        {
            if (item is Opt opt && opt.Key == key)
            {
                c.SelectedItem = item;
                return;
            }
        }
        if (c.Items.Count > 0)
            c.SelectedIndex = 0;
    }

    private static string KeyOf(ComboBox c) => (c.SelectedItem as Opt)?.Key ?? (c.SelectedItem as string) ?? "";
}
