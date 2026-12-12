// 时光机对话框（§13 界面 / 混合方案 §9 来源标签）。
//
// 入口：版本管理 → 存档管理 → 世界行「时光机」。
// 左侧时间线（会话 → 操作，勾选 / 类别色点 / 低置信标记 / 风险提示），右侧俯视预览（每列最高的变化方块、
// 类别上色、每个勾选操作一个红框），底部「预览 / 回档所选 / 撤销上次回滚」。
//
// 约定：
//   · 勾选一律按「会话/操作」复合键（不同会话的操作 id 都叫 op-1、op-2），预览 / 回滚一律走 RollbackService.PreviewSelection；
//   · 所有写入口第一句过 TimeMachineGate（双击不重入），确认后、写之前再探一次游戏 / 占用 / 时光机忙碌 / world-id；
//   · 读时间线、读明细、算计划都在后台；关窗取消未完成的计算，关窗后不再弹冲突框 / 确认卡；并发刷新只用最后一次；
//   · 时光机正在整理 / 回滚（WorldLocks）时显示「正在…」并禁用写入口，忙完或收到 timemachine_sessions / 游戏启停事件后自动刷新。
// 顶部「自动 / 自动识别 / 精确记录」只决定时间线怎么显示（存在 config.json 的 timemachine.source），不影响记录与回档。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using Res = TipCL.App.Common.Res;
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Version.TimeMachine;

/// <summary>「时光机」对话框。</summary>
internal sealed partial class TimeMachineDialog
{
    private static readonly TimeMachineSourceMode[] Modes =
        { TimeMachineSourceMode.Auto, TimeMachineSourceMode.Snapshot, TimeMachineSourceMode.Companion };

    private static readonly string[] ModeNames = { "TimeMachineSourceAuto", "TimeMachineSourceSnapshot", "TimeMachineSourceCompanion" };

    private readonly string _version;
    private readonly string _worldName;

    /// <summary>实例（判断 Fabric / 伴生模组；写回时只用来标识实例名，游戏目录由 _gameDir 显式给出）。</summary>
    private readonly Instance _instance;

    /// <summary>世界所在的游戏目录（版本隔离时是 versions/&lt;id&gt;）。仓库由 Core 按世界真实路径定位（StoreFor → TimeMachineRootForWorld）。</summary>
    private readonly string _gameDir;
    private readonly string _worldDir;
    private readonly string _lockKey;
    private readonly SourceAvailability _companion;
    private readonly TimeMachineGate _gate = new();

    private readonly StackPanel _timeline = UiClass.V(6);
    private readonly StackPanel _sourceRail = UiClass.H(0);
    private readonly TextBlock _sourceNote = UiClass.Muted("");
    private readonly TextBlock _sessionCount = UiClass.Small("");
    private readonly TextBlock _bbox = UiClass.Small("");
    private readonly TextBlock _status = UiClass.Small("");
    private readonly TopDownPreview _preview = new();
    private readonly ToggleButton[] _modeButtons = new ToggleButton[3];

    /// <summary>勾选：「会话/操作」复合键（<see cref="TimeMachineKeys.Of"/>）。</summary>
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SessionRecord> _loaded = new(StringComparer.Ordinal);
    private readonly List<SessionRecord> _sessions = new();
    private readonly List<PreviewOperation> _previewOps = new();
    private readonly List<Button> _restoreButtons = new();
    private readonly List<Button> _cleanupButtons = new();
    private readonly StackPanel _notices = UiClass.V(6);
    private readonly StackPanel _snapshots = UiClass.V(4);

    private Border? _banner;
    private TextBlock? _bannerText;
    private TextBlock? _bannerDetail;
    private Border? _busyBanner;
    private TextBlock? _busyText;
    private ToggleButton? _aiToggle;
    private Control? _aiRow;
    private TextBox? _aiInput;
    private Button? _aiButton;
    private Button? _previewButton;
    private Button? _applyButton;
    private Button? _undoButton;
    private Button? _recover;
    private Control? _root;
    private BlockStateTable? _table;
    private TimeMachineSourceMode _mode;
    private TimeMachineWorldState _state = new();
    private PendingApplyInfo? _pendingApply;
    private string _loadError = "";
    private long _diskUsage = -1;
    private List<SnapshotManifest> _manual = new();
    private bool _loading;
    private bool _refreshQueued;
    private bool _attached;
    private int _renderedOperations;

    public TimeMachineDialog(string instance, string version, string world, string? gameDirOverride = null)
    {
        _version = version ?? "";
        _worldName = world;
        _instance = new Instance(instance);
        _gameDir = gameDirOverride ?? (_version.Length == 0 ? _instance.path : VersionSettings.GameDir(_instance, _version));
        _worldDir = Path.Combine(_gameDir, "saves", _worldName);
        _lockKey = WorldLocks.Key(_worldDir);
        _companion = TimeMachineSource.ProbeCompanion(_instance, _version, _worldDir);
        _mode = TimeMachineSource.Read();
        _gate.Changed += OnGateChanged;
    }

    /// <summary>测试 / 视觉巡检用：不弹窗直接拿内容（生产入口是 <see cref="ShowAsync"/>）。</summary>
    internal Control Root => Build();

    internal int RenderedOperationCount => _renderedOperations;

    internal TimeMachineGate Gate => _gate;

    internal TopDownPreview Preview => _preview;

    /// <summary>测试用：当前勾选拍平成 (会话, 操作)。</summary>
    internal List<(string SessionId, string OperationId)> SelectedPairs => TimeMachineKeys.Flatten(_sessions, _selected);

    /// <summary>打开对话框。</summary>
    public static async Task ShowAsync(string instance, string version, string world, Window? owner = null)
    {
        var dialog = new TimeMachineDialog(instance, version, world);
        dialog.Build();
        dialog.Attach();
        _ = dialog.RefreshAsync();
        try
        {
            await Dlg.Panel(I18nCore.Tr("时光机 · {world}").Replace("{world}", world), dialog.Build(), 1040, owner);
        }
        finally
        {
            dialog.Detach();
        }
    }

    /// <summary>订阅游戏启停 / 时间线整理完 / 世界忙碌变化。关窗时 <see cref="Detach"/> 退订（都是静态事件，不退订会泄漏整个对话框）。</summary>
    internal void Attach()
    {
        if (_attached) return;
        _attached = true;
        InProcessApi.Instance.BridgeEvent += OnApiEvent;
        WorldLocks.Changed += OnLocksChanged;
    }

    internal void Detach()
    {
        if (_attached)
        {
            _attached = false;
            InProcessApi.Instance.BridgeEvent -= OnApiEvent;
            WorldLocks.Changed -= OnLocksChanged;
        }
        _gate.Close();
    }

    private void OnApiEvent(ApiEvent ev)
    {
        if (_gate.Closed) return;
        switch (ev.Event)
        {
            case "game_started":
            case "game_exited":
                RequestRefresh();
                break;
            case "timemachine_sessions":
                // Message = 世界名（空 = 这一批整理完了）
                if (ev.Message.Length == 0 || string.Equals(ev.Message, _worldName, StringComparison.Ordinal)) RequestRefresh();
                break;
        }
    }

    /// <summary>WorldLocks.Changed 在加锁 / 解锁的线程上触发：切回 UI 线程，只管本世界。</summary>
    private void OnLocksChanged(string key)
    {
        if (_gate.Closed || !string.Equals(key, _lockKey, StringComparison.OrdinalIgnoreCase)) return;
        bool externalChange = !_loading && _detailReads == 0 && !_gate.Busy;
        Dispatcher.UIThread.Post(() =>
        {
            if (_gate.Closed) return;
            bool wasBusy = _state.Busy;
            TimeMachineWorldState.ReadBusy(_state, _worldDir);
            ShowState();
            UpdateActions();
            // 别处的整理 / 回滚刚忙完：时间线多半变了
            if (externalChange && wasBusy && !_state.Busy && !_gate.Busy) RequestRefresh();
        });
    }

    private void RequestRefresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RequestRefresh);
            return;
        }
        if (_gate.Closed) return;
        if (_gate.Busy)
        {
            _refreshQueued = true;
            return;
        }
        _ = RefreshAsync();
    }

    private void OnGateChanged()
    {
        UpdateActions();
        if (!_gate.Busy && _refreshQueued && !_gate.Closed)
        {
            _refreshQueued = false;
            _ = RefreshAsync();
        }
    }

    // ─────────────────────────────── 组装 ───────────────────────────────

    internal Control Build()
    {
        if (_root != null) return _root;

        BuildSourceBar();
        BuildAiBar();
        _bannerText = UiClass.Txt("", 12.5, bold: true, fg: "B.WarnInk");
        _bannerDetail = UiClass.Small(I18nCore.Tr("时光机只在游戏退出后写存档；请先退出游戏再回档。"));
        _bannerDetail.TextWrapping = TextWrapping.Wrap;
        _banner = UiClass.Pane(UiClass.H(8, UiClass.Icon("Warning", 16, "B.Warn"), UiClass.V(1, _bannerText, _bannerDetail)), "B.WarnSoft", 8, 10);
        _banner.IsVisible = false;

        _busyText = UiClass.Txt("", 12.5, bold: true, fg: "B.Info");
        _busyText.Name = "TimeMachineBusyText";
        _busyBanner = UiClass.Pane(UiClass.H(8, UiClass.Icon("Clock", 16, "B.Info"), UiClass.V(1, _busyText, UiClass.Small(TimeMachineText.BusyDetail()))), "B.InfoSoft", 8, 10);
        _busyBanner.IsVisible = false;
        _notices.IsVisible = false;

        var timelineHead = UiClass.H(8,
            UiClass.Txt(I18nCore.Tr("时间线"), 13, bold: true),
            UiClass.Spring(),
            _sessionCount.VCenter());
        var scroll = new ScrollViewer
        {
            Content = _timeline,
            MaxHeight = 372,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var left = UiClass.Card(UiClass.V(8, timelineHead, scroll, _snapshots), 10);
        left.MinWidth = 0;

        var previewHead = UiClass.H(8,
            UiClass.Txt(I18nCore.Tr("俯视预览"), 13, bold: true),
            UiClass.Spring(),
            UiClass.Small(I18nCore.Tr("红框 = 将被回滚")));
        _preview.Height = 340;
        _preview.MinWidth = 0;
        _bbox.VCenter();
        _bbox.TextWrapping = TextWrapping.Wrap;
        var right = UiClass.Card(UiClass.V(8, previewHead, _preview, _bbox, BuildLegend()), 10);

        var main = UiClass.G(null, "5*,12,6*");
        main.Add(left, 0, 0);
        main.Add(right, 0, 2);

        _status.VCenter();
        _status.TextWrapping = TextWrapping.Wrap;
        _previewButton = UiClass.Btn(I18nCore.Tr("预览"), BtnKind.Soft, (_, _) => _ = RunAsync(PreviewPlanAsync));
        _previewButton.Name = "TimeMachinePreviewButton";
        _applyButton = UiClass.Btn(I18nCore.Tr("回档所选"), BtnKind.Primary, (_, _) => _ = RunAsync(RollbackSelectedAsync));
        _applyButton.Name = "TimeMachineApplyButton";
        _undoButton = UiClass.Btn(I18nCore.Tr("撤销上次回滚"), BtnKind.Normal, (_, _) => _ = RunAsync(UndoUpgradeAsync));
        _undoButton.Name = "TimeMachineUndoButton";
        var actionButtons = UpgradeRow(_previewButton, _applyButton, _undoButton);
        actionButtons.HorizontalAlignment = HorizontalAlignment.Right;
        var actions = UiClass.V(6, _status, actionButtons);

        _root = BuildModeShell(UiClass.V(10, UiClass.V(6, _sourceRail, _aiRow, _sourceNote), _busyBanner, _banner, _notices, BuildUpgradeBar(), main, actions));
        UpdateSourceUi();
        UpdateAiUi();
        UpdateActions();
        return _root;
    }

    private static string ModeLabel(TimeMachineSourceMode mode) => mode switch
    {
        TimeMachineSourceMode.Snapshot => I18nCore.Tr("自动识别"),
        TimeMachineSourceMode.Companion => I18nCore.Tr("精确记录"),
        _ => I18nCore.Tr("自动"),
    };

    private void BuildSourceBar()
    {
        _sourceRail.Children.Clear();
        for (int i = 0; i < Modes.Length; i++)
        {
            TimeMachineSourceMode mode = Modes[i];
            var button = new ToggleButton
            {
                Theme = UiClass.Theme("Seg.Item"),
                Content = UiClass.Txt(ModeLabel(mode), 13),
                Name = ModeNames[i],
            };
            button.Click += (_, _) => OnSourceClicked(mode);
            _modeButtons[i] = button;
            _sourceRail.Children.Add(button);
        }
        _sourceNote.TextWrapping = TextWrapping.Wrap;
        _sourceNote.MaxWidth = 760;
        _sourceNote.HorizontalAlignment = HorizontalAlignment.Left;
    }

    /// <summary>
    /// 「AI 助手」开关：开着时多一行输入框，用一句话让模型挑操作。
    /// 它只是一条更省事的勾选方式 —— 挑完照样要用户按「回档所选」，模型碰不到存档。
    /// </summary>
    private void BuildAiBar()
    {
        _aiToggle = new ToggleButton
        {
            Theme = UiClass.Theme("Seg.Item"),
            Content = UiClass.Txt(I18nCore.Tr("AI 助手"), 13),
            Name = "TimeMachineAiToggle",
            IsChecked = TimeMachineSource.ReadAi(),
        };
        _aiToggle.Click += (_, _) => OnAiToggled();
        _sourceRail.Children.Add(_aiToggle);

        _aiInput = UiClass.Input(I18nCore.Tr("一句话说你要撤销什么，例如：把昨天盖的房子撤了"), "", 420);
        _aiInput.Name = "TimeMachineAiInput";
        _aiButton = UiClass.Btn(I18nCore.Tr("让 AI 选"), BtnKind.Soft, (_, _) => _ = RunAsync(SuggestAsync));
        _aiButton.Name = "TimeMachineAiButton";
        _aiRow = UiClass.H(8, _aiInput, _aiButton);
        _aiRow.IsVisible = _aiToggle.IsChecked == true;
    }

    private void OnAiToggled()
    {
        if (!CanInteract) return;
        bool on = _aiToggle?.IsChecked == true;
        try
        {
            TimeMachineSource.WriteAi(on);
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机: 保存 AI 开关失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
        }
        UpdateAiUi();
        _status.Text = on
            ? I18nCore.Tr("AI 助手已开启：写一句话，再点「让 AI 选」")
            : I18nCore.Tr("AI 助手已关闭");
    }

    private void UpdateAiUi()
    {
        bool on = _aiToggle?.IsChecked == true;
        if (_aiRow != null) _aiRow.IsVisible = on;
        if (_aiToggle != null) _aiToggle.IsEnabled = CanInteract;
        if (_aiButton != null) _aiButton.IsEnabled = on && CanInteract;
        if (_aiInput != null) _aiInput.IsEnabled = on && CanInteract;
    }

    /// <summary>
    /// 把当前时间线里可回滚的操作喂给模型。id 用「会话#操作」复合 id（不同会话的操作 id 会重名）。
    /// 只送 id/名字/类别/块数/维度/时间 —— 不送逐块明细，几万块的操作也就是一行字。
    /// </summary>
    internal List<object> CollectAiCandidates(Dictionary<string, (SessionRecord Session, WorldOperation Op)> byId)
    {
        var candidates = new List<object>();
        foreach (SessionRecord session in _sessions)
        {
            if (session.IsRollback || session.External) continue;
            foreach (WorldOperation op in session.Operations)
            {
                string id = TimeMachineKeys.AiId(session.Id, op.Id);
                byId[id] = (session, op);
                string time = op.StartMs is long ms && ms > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(TimeUnits.ToMs(ms)).ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture)
                    : "";
                candidates.Add(PyDict.Of(
                    "id", id,
                    "name", op.Name,
                    "category", TimeMachineColors.Label(op.Category),
                    "blocks", op.BlockCount,
                    "dimension", DimensionName(op.Dimension),
                    "time", time,
                    "session", TimeMachineText.TimeRange(session.StartedAt, session.EndedAt)));
            }
        }
        return candidates;
    }

    private async Task SuggestAsync()
    {
        string intent = (_aiInput?.Text ?? "").Trim();
        if (intent.Length == 0)
        {
            _status.Text = I18nCore.Tr("先写一句你想撤销什么");
            return;
        }
        if (!TryBeginAction("ai")) return;
        try
        {
            var byId = new Dictionary<string, (SessionRecord Session, WorldOperation Op)>(StringComparer.Ordinal);
            List<object> candidates = CollectAiCandidates(byId);
            if (candidates.Count == 0)
            {
                _status.Text = I18nCore.Tr("时间线里还没有可以回滚的操作");
                return;
            }

            string json = PyJson.Dumps(candidates, null, ensureAscii: false);
            _status.Text = I18nCore.Tr("AI 正在挑操作…");
            TimeMachineSuggestion suggestion;
            CancellationToken token = _gate.Token;
            try
            {
                suggestion = await Task.Run(() => TimeMachineAi.Suggest(intent, json, token), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!_gate.Closed) _status.Text = I18nCore.Tr("AI 调用失败：") + ex.Message;
                return;
            }
            if (_gate.Closed) return;

            var usable = new List<string>();
            foreach (string id in suggestion.OperationIds.Distinct(StringComparer.Ordinal))
            {
                if (!byId.TryGetValue(id, out var hit)) continue;
                if (!await EnsureDetailsAsync(hit.Session, hit.Op)) continue;
                if (_gate.Closed) return;
                string key = TimeMachineKeys.Of(hit.Session.Id, hit.Op.Id);
                usable.Add(key);
                _preview.UpdateChanges(key, hit.Op.Changes);
            }
            if (usable.Count == 0)
            {
                string why = suggestion.Reason.Length > 0 ? suggestion.Reason : I18nCore.Tr("模型没有给出理由");
                _status.Text = I18nCore.Tr("AI 没挑出可回滚的操作：") + why;
                return;
            }

            InvalidateVisualPreview();
            _selected.Clear();
            foreach (string key in usable) _selected.Add(key);
            _preview.SetSelected(_selected);
            RebuildTimeline();
            UpdateActions();
            _status.Text = I18nCore.Tr("AI 选了 {n} 个操作：{reason}")
                .Replace("{n}", usable.Count.ToString(CultureInfo.InvariantCulture))
                .Replace("{reason}", suggestion.Reason);
        }
        finally
        {
            _gate.Exit();
        }
    }

    private Control BuildLegend()
    {
        var row = new WrapPanel();
        foreach (BlockCategory category in new[]
                 {
                     BlockCategory.Building, BlockCategory.Farming, BlockCategory.Redstone,
                     BlockCategory.Terrain, BlockCategory.Decor, BlockCategory.Entity,
                     BlockCategory.PlayerData, BlockCategory.Other,
                 })
        {
            row.Children.Add(UiClass.H(4, Dot(category), UiClass.Small(TimeMachineColors.Label(category))));
        }
        row.Children.Add(UiClass.H(4,
            new Border
            {
                Width = 12,
                Height = 8,
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0x45, 0x45)),
                VerticalAlignment = VerticalAlignment.Center,
            },
            UiClass.Small(I18nCore.Tr("回滚范围"))));
        foreach (Control child in row.Children) child.Margin = new Thickness(0, 0, 10, 4);
        return row;
    }

    private static Border Dot(BlockCategory category) => new()
    {
        Width = 9,
        Height = 9,
        CornerRadius = new CornerRadius(4.5),
        Background = new SolidColorBrush(TimeMachineColors.Of(category)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    // ─────────────────────────────── 数据 ───────────────────────────────

    /// <summary>一次读盘的结果（后台线程算好，UI 线程一次性应用）。</summary>
    internal sealed class LoadResult
    {
        public List<SessionRecord> Sessions = new();
        public Dictionary<string, SessionRecord> Full = new(StringComparer.Ordinal);
        public BlockStateTable Table = new();
        public TimeMachineWorldState State = new();
        public PendingApplyInfo? Pending;
        public string Error = "";
        public long DiskUsage = -1;
        public List<SnapshotManifest> Manual = new();
        public SimpleSaveList Simple = new SimpleSaveList();
        public string SimpleError = "";

    }

    /// <summary>同步刷新（测试 / 巡检用；生产路径是 <see cref="RefreshAsync"/>，不在 UI 线程读大 JSON）。</summary>
    internal void Refresh()
    {
        if (_gate.Closed) return;
        Build();
        _gate.NextGeneration();
        _loading = false;
        ApplyLoad(Load(_gameDir, _worldName, _worldDir, SavesRestore.GameRunning(), CancellationToken.None));
    }

    /// <summary>后台重读会话索引与世界状态；并发的刷新只用最后一次，关窗后丢弃。</summary>
    internal async Task RefreshAsync()
    {
        Build();
        if (_gate.Closed) return;
        int generation = _gate.NextGeneration();
        InvalidateVisualPreview();
        _loading = true;
        UpdateActions();
        _status.Text = I18nCore.Tr("正在读取时间线…");
        bool running = SavesRestore.GameRunning();
        string gameDir = _gameDir, world = _worldName, worldDir = _worldDir;
        CancellationToken token = _gate.Token;
        LoadResult load;
        try
        {
            load = await Task.Run(() => Load(gameDir, world, worldDir, running, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            load = new LoadResult { Error = ex.Message };
        }
        if (!_gate.IsCurrent(generation)) return;
        _loading = false;
        ApplyLoad(load);
    }

    /// <summary>
    /// 读会话索引 + 体积可控的会话明细（俯视预览才是「每列最高方块」而不是包围盒色块）、世界状态、未完成的回滚标记、占用与手动快照。
    /// 单个会话超过 4 MB 或总量超过 12 MB 就只留索引，点中 / 勾选时再在后台按需读。会读盘：不要在 UI 线程上调（测试除外）。
    /// </summary>
    internal static LoadResult Load(string gameDir, string world, string worldDir, bool gameRunning, CancellationToken ct)
    {
        LoadResult r = new() { State = TimeMachineWorldState.Probe(worldDir, gameRunning) };
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        try
        {
            r.Table = RollbackService.TableFor(store);
        }
        catch (Exception)
        {
            r.Table = new BlockStateTable();
        }
        try
        {
            r.Sessions = TimelineStore.LoadSessions(store);
        }
        catch (Exception ex)
        {
            // 时间线读不出来（IOException 等）：界面照样打开并如实提示，不当成「还没有会话」
            r.Error = I18nCore.Tr("时间线读不出来：{error}").Replace("{error}", ex.Message);
        }
        long budget = 12L * 1024 * 1024;
        foreach (SessionRecord session in r.Sessions)
        {
            ct.ThrowIfCancellationRequested();
            long size = ChangesSize(store, session.Id);
            if (size <= 0 || size > 4L * 1024 * 1024 || size > budget) continue;
            budget -= size;
            SessionRecord full;
            try
            {
                full = TimelineStore.LoadFull(store, session);
            }
            catch (Exception)
            {
                continue;
            }
            session.Operations = full.Operations;
            session.Unrecorded = full.Unrecorded;
            session.NaturalChanges = full.NaturalChanges;
            r.Full[session.Id] = full;
        }
        ct.ThrowIfCancellationRequested();
        try { r.Pending = RollbackService.PendingApply(gameDir, world); } catch (Exception) { r.Pending = null; }
        try { r.DiskUsage = store.DiskUsage(); } catch (Exception) { r.DiskUsage = -1; }
        try
        {
            r.Manual = TimelineSnapshots.CompleteSnapshots(store)
                .Where(m => m.Id.StartsWith("manual-", StringComparison.Ordinal))
                .Take(5)
                .ToList();
        }
        catch (Exception)
        {
            r.Manual = new List<SnapshotManifest>();
        }
        try { r.Simple = SimpleTimeMachine.Load(store, r.Sessions, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { r.SimpleError = ex.Message; }
        return r;
    }

    /// <summary>会话明细文件的大小：按 Core 的仓库读路径（ReadRoots，含旧目录回退）找，不自己拼仓库位置。</summary>
    private static long ChangesSize(SnapshotStore store, string sessionId)
    {
        if (sessionId.Length == 0 || sessionId.IndexOfAny(new[] { '/', '\\' }) >= 0 || sessionId.Contains("..")) return 0;
        foreach (string root in store.ReadRoots)
        {
            try
            {
                string path = Path.Combine(root, "changes", sessionId + ".json");
                if (File.Exists(path)) return new FileInfo(path).Length;
            }
            catch (Exception)
            {
            }
        }
        return 0;
    }

    private void ApplyLoad(LoadResult load)
    {
        _visual = null;
        _cellDetail.Text = "";
        _sessions.Clear();
        _sessions.AddRange(load.Sessions);
        _table = load.Table;
        _loaded.Clear();
        foreach (KeyValuePair<string, SessionRecord> kv in load.Full) _loaded[kv.Key] = kv.Value;
        _state = load.State;
        TimeMachineWorldState.ReadBusy(_state, _worldDir);
        _pendingApply = load.Pending;
        _loadError = load.Error;
        _diskUsage = load.DiskUsage;
        _manual = load.Manual;
        ApplySimpleLoad(load.Simple, load.SimpleError);

        var present = new HashSet<string>(_sessions.SelectMany(s => s.Operations.Select(o => TimeMachineKeys.Of(s.Id, o.Id))), StringComparer.Ordinal);
        _selected.RemoveWhere(k => !present.Contains(k));

        RebuildPreviewOps();
        _preview.SetData(_previewOps, PreferredDimension(), _table);
        _preview.SetSelected(_selected);
        FitNewestSession();
        _bbox.Text = I18nCore.Tr("点一个操作，这里显示它的包围盒");

        RebuildTimeline();
        RebuildSnapshots();
        ShowState();
        UpdateSourceUi();
        _status.Text = "";
        UpdateActions();
        string count = _sessions.Count == 0
            ? I18nCore.Tr("还没有会话")
            : I18nCore.Tr("{n} 个会话").Replace("{n}", _sessions.Count.ToString(CultureInfo.InvariantCulture));
        if (_diskUsage >= 0) count += " · " + I18nCore.Tr("占用 {size}").Replace("{size}", TimeMachineText.Size(_diskUsage));
        _sessionCount.Text = count;
        if (_sessions.Count == 0 && _loadError.Length == 0)
        {
            _status.Text = I18nCore.Tr("启动一次游戏并退出后，这里会出现按操作拆分的时间线");
        }
    }

    /// <summary>打开时先铺满最近一次会话（否则相隔很远的旧操作会把新房子压成几个像素）。</summary>
    private void FitNewestSession()
    {
        if (_sessions.Count == 0) return;
        // 玩家数据没有空间位置，不参与取景，否则会把地图缩到 0,0。
        List<WorldOperation> ops = _sessions[0].Operations.Where(o => o.Category != BlockCategory.PlayerData).ToList();
        if (ops.Count == 0) return;
        string dimension = ops[0].Dimension;
        List<WorldOperation> same = ops.Where(o => string.Equals(o.Dimension, dimension, StringComparison.Ordinal)).ToList();
        if (same.Count == 0) return;
        _preview.FitArea(dimension,
            same.Min(o => o.MinX), same.Min(o => o.MinZ),
            same.Max(o => o.MaxX), same.Max(o => o.MaxZ));
    }

    private string PreferredDimension()
    {
        if (_previewOps.Count == 0) return Dimensions.Overworld;
        return _previewOps[0].Dimension;
    }

    private void RebuildPreviewOps()
    {
        _previewOps.Clear();
        foreach (SessionRecord session in _sessions)
        {
            AddPreviewOps(session, session.Operations);
            AddPreviewOps(session, session.Unrecorded);
        }
    }

    private void AddPreviewOps(SessionRecord session, IEnumerable<WorldOperation> operations)
    {
        foreach (WorldOperation op in operations)
        {
            // 玩家数据没有空间位置，画在地图上会误导（0,0 处冒出个框）。
            if (op.Category == BlockCategory.PlayerData) continue;
            string key = TimeMachineKeys.Of(session.Id, op.Id);
            _previewOps.Add(new PreviewOperation
            {
                Key = key,
                Id = op.Id,
                Dimension = op.Dimension,
                MinX = op.MinX,
                MinZ = op.MinZ,
                MaxX = op.MaxX,
                MaxZ = op.MaxZ,
                Category = op.Category,
                Changes = op.Changes.Count > 0 ? op.Changes : null,
                Selected = _selected.Contains(key),
            });
        }
    }

    private void RebuildTimeline()
    {
        _timelineRevision++;
        _selectionChecks.Clear();
        _pendingSelection.Clear();
        _timeline.Children.Clear();
        _restoreButtons.Clear();
        _cleanupButtons.Clear();
        _renderedOperations = 0;
        if (_sessions.Count == 0)
        {
            _timeline.Children.Add(_loadError.Length > 0
                ? UiClass.Empty("Warning", I18nCore.Tr("时间线读不出来"), _loadError)
                : UiClass.Empty("Clock",
                    I18nCore.Tr("还没有会话记录"),
                    I18nCore.Tr("启动一次游戏并退出后，变化会被自动拆成操作出现在这里")));
            return;
        }

        foreach (SessionRecord session in _sessions)
        {
            _timeline.Children.Add(SessionHeader(session));
            foreach (WorldOperation op in session.Operations)
            {
                _timeline.Children.Add(OperationRow(session, op, unrecorded: false));
                _renderedOperations++;
            }
            if (session.Unrecorded.Count > 0)
            {
                _timeline.Children.Add(UiClass.Small(I18nCore.Tr("未记录的变化（对账发现，暂不支持回档）")));
                foreach (WorldOperation op in session.Unrecorded)
                {
                    _timeline.Children.Add(OperationRow(session, op, unrecorded: true));
                    _renderedOperations++;
                }
            }
        }
    }

    private Control SessionHeader(SessionRecord session)
    {
        string tag = TimeMachineSource.SessionTag(session, _mode);
        string label = TimeMachineSource.SessionLabel(session, _mode);
        (string fg, string bg) = label switch
        {
            var l when l == I18nCore.Tr("精确记录") => ("B.AccentText", "B.AccentSoft"),
            var l when l == I18nCore.Tr("部分记录") => ("B.WarnInk", "B.WarnSoft"),
            _ => ("B.Info", "B.InfoSoft"),
        };
        int blocks = session.Operations.Sum(o => o.BlockCount);
        var line = UpgradeRow(
            new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                [!Border.BackgroundProperty] = Res.Bind(session.Crashed ? "B.Danger" : "B.Accent"),
                VerticalAlignment = VerticalAlignment.Center,
            },
            UiClass.Txt(TimeMachineText.TimeRange(session.StartedAt, session.EndedAt), 12.5, bold: true, fg: session.Crashed ? "B.Danger" : null),
            UiClass.Small(I18nCore.Tr("{n} 个操作 · {k} 块").Replace("{n}", session.Operations.Count.ToString(CultureInfo.InvariantCulture)).Replace("{k}", blocks.ToString("N0", CultureInfo.InvariantCulture))),
            UiClass.Spring(),
            UiClass.Tag(tag, fg, bg));
        var box = UiClass.V(3, line);
        var tags = UiClass.H(6);
        if (session.Crashed) tags.Children.Add(UiClass.Tag(I18nCore.Tr("异常退出"), "B.Danger", "B.DangerSoft"));
        if (session.DiffIncomplete) tags.Children.Add(UiClass.Tag(I18nCore.Tr("变化不完整"), "B.WarnInk", "B.WarnSoft"));
        if (session.VersionChanged) tags.Children.Add(UiClass.Tag(I18nCore.Tr("版本变过"), "B.WarnInk", "B.WarnSoft"));
        if (session.IsRollback) tags.Children.Add(UiClass.Tag(I18nCore.Tr("回滚"), "B.WarnInk", "B.WarnSoft"));
        if (tags.Children.Count > 0) box.Children.Add(tags);
        if (session.IsRollback && session.Note.Length > 0) box.Children.Add(UiClass.Small(session.Note).Wrap());
        if (session.External) box.Children.Add(UiClass.Small(I18nCore.Tr("外部会话：没有会话前的快照，只能查看")).Wrap());
        List<string> warnings = TimeMachineText.SessionWarnings(session);
        for (int i = 0; i < warnings.Count; i++)
        {
            // 异常退出那条（总在第一条）标红，其余按警告色
            box.Children.Add(UiClass.Txt(warnings[i], 11.5, false, session.Crashed && i == 0 ? "B.Danger" : "B.WarnInk").Wrap());
        }

        var ops = UiClass.H(6);
        if (!session.External && session.SnapshotId.Length > 0)
        {
            Button restore = UiClass.Btn(I18nCore.Tr("恢复本局开始前"), session.Crashed ? BtnKind.Danger : BtnKind.Ghost,
                (_, _) => _ = RunAsync(() => RestoreSnapshotAsync(session.SnapshotId,
                    I18nCore.Tr("这一局（{time}）开始前").Replace("{time}", TimeMachineText.TimeRange(session.StartedAt, session.EndedAt)))));
            restore.Name = "TmRestoreSession_" + session.Id;
            ToolTip.SetTip(restore, I18nCore.Tr("用这一局的启动前基线快照把整个世界退回去（方块、实体、玩家数据、level.dat）。"));
            _restoreButtons.Add(restore);
            ops.Children.Add(restore);
        }
        Button delete = UiClass.Btn(I18nCore.Tr("删除会话"), BtnKind.Ghost, (_, _) => _ = RunAsync(() => DeleteSessionAsync(session)));
        delete.Name = "TmDeleteSession_" + session.Id;
        _cleanupButtons.Add(delete);
        ops.Children.Add(delete);
        box.Children.Add(ops);
        return box;
    }

    private Control OperationRow(SessionRecord session, WorldOperation op, bool unrecorded)
    {
        bool low = unrecorded || op.Confidence == Confidence.Low;
        bool companion = TimeMachineSource.Effective(session, _mode) == SourceKind.CompanionLog;
        bool selectable = !unrecorded && !session.External;
        string key = TimeMachineKeys.Of(session.Id, op.Id);

        var check = UiClass.Check("", _selected.Contains(key));
        check.Name = "TmOpCheck_" + op.Id;
        check.Tag = key;
        if (selectable) _selectionChecks.Add(check);
        check.VCenter();
        if (!selectable)
        {
            check.IsEnabled = false;
            ToolTip.SetTip(check, unrecorded
                ? I18nCore.Tr("未记录的变化没有逐格明细，暂不支持回档")
                : I18nCore.Tr("外部会话只能查看：没有会话前的快照，回不到会话开始前"));
            ToolTip.SetShowOnDisabled(check, true);
        }
        else
        {
            check.IsCheckedChanged += (_, _) => _ = ToggleAsync(session, op, check);
        }

        string shown = op.Name;
        var name = UiClass.Txt(shown.Length > 0 ? shown : I18nCore.Tr("未命名操作"), 12.5, bold: !low);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var meta = new List<string> { ItemCountLabel(op) };
        if (op.Category == BlockCategory.PlayerData) meta.Add(I18nCore.Tr("默认不勾选"));
        if (op.Dimension != Dimensions.Overworld) meta.Add(DimensionName(op.Dimension));
        if (companion)
        {
            string time = op.StartMs is long ms && ms > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(TimeUnits.ToMs(ms)).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : "";
            if (time.Length > 0) meta.Add(time);
            if (!string.IsNullOrWhiteSpace(op.PlayerName)) meta.Add(op.PlayerName!);
        }
        if (low) meta.Add(I18nCore.Tr("低置信"));

        var row = UiClass.G(null, "Auto,Auto,*");
        row.Add(check, 0, 0);
        var dot = Dot(op.Category);
        dot.Margin = new Thickness(2, 0, 4, 0);
        row.Add(dot, 0, 1);

        var metaText = UiClass.Small(string.Join(" · ", meta));
        metaText.VCenter();
        metaText.TextWrapping = TextWrapping.Wrap;
        row.Add(UiClass.V(2, name, metaText), 0, 2);

        Control content = row;
        if (op.Note.Length > 0)
        {
            // 操作级风险提示（游戏升级后回滚会写回旧数据、level.dat 会同时回滚房主背包等）：醒目显示
            var note = UiClass.Txt("⚠ " + op.Note, 11.5, false, "B.WarnInk").Wrap();
            note.Name = "TmOpNote_" + op.Id;
            content = UiClass.V(2, row, note);
        }

        var card = UiClass.RowCard(content, (_, _) => FocusOperation(session, op), 7);
        card.Margin = new Thickness(0);
        if (low) card.Opacity = 0.68;
        if (unrecorded) card.Opacity = 0.55;
        if (op.Category == BlockCategory.PlayerData)
            ToolTip.SetTip(card, I18nCore.Tr("会影响玩家本人：背包/位置/进度"));
        return card;
    }

    private void RebuildSnapshots()
    {
        _snapshots.Children.Clear();
        if (_manual.Count == 0)
        {
            _snapshots.IsVisible = false;
            return;
        }
        _snapshots.IsVisible = true;
        _snapshots.Children.Add(UiClass.Txt(I18nCore.Tr("手动快照"), 12.5, bold: true));
        foreach (SnapshotManifest m in _manual)
        {
            string when = m.CreatedAt > 0
                ? DateTimeOffset.FromUnixTimeSeconds(TimeUnits.ToSeconds(m.CreatedAt)).ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture)
                : m.Id;
            string id = m.Id;
            Button restore = UiClass.Btn(I18nCore.Tr("还原到此快照"), BtnKind.Ghost,
                (_, _) => _ = RunAsync(() => RestoreSnapshotAsync(id, I18nCore.Tr("手动快照 {time}").Replace("{time}", when))));
            restore.Name = "TmRestoreSnapshot_" + id;
            _restoreButtons.Add(restore);
            var row = UiClass.G(null, "*,Auto");
            row.Add(UiClass.Small((m.Pinned ? "★ " : "") + (m.Name.Length > 0 ? m.Name + " · " : "") + when + (m.GameVersion.Length > 0 ? " · " + m.GameVersion : "")).Wrap().VCenter(), 0, 0);
            row.Add(restore, 0, 1);
            _snapshots.Children.Add(row);
        }
    }

    private static string ItemCountLabel(WorldOperation op)
    {
        return op.Category switch
        {
            BlockCategory.Entity => I18nCore.Tr("{n} 只").Replace("{n}", op.EntityCount.ToString("N0", CultureInfo.InvariantCulture)),
            BlockCategory.PlayerData => I18nCore.Tr("{n} 个文件").Replace("{n}", op.FileCount.ToString("N0", CultureInfo.InvariantCulture)),
            _ => I18nCore.Tr("{n} 块").Replace("{n}", op.BlockCount.ToString("N0", CultureInfo.InvariantCulture)),
        };
    }

    private async Task ToggleAsync(SessionRecord session, WorldOperation op, CheckBox check)
    {
        if (_syncingChecks) return;
        string key = TimeMachineKeys.Of(session.Id, op.Id);
        if (!CanInteract || !_selectionChecks.Contains(check))
        {
            _syncingChecks = true;
            try { check.IsChecked = _selected.Contains(key); }
            finally { _syncingChecks = false; }
            return;
        }
        int revision = _timelineRevision, generation = _gate.Generation;
        try
        {
            InvalidateVisualPreview();
            _status.Text = "";
            if (check.IsChecked != true)
            {
                _selected.Remove(key);
                _preview.SetSelected(_selected);
                return;
            }
            if (!HasDetails(op) && !FillFromLoaded(session, op))
            {
                _pendingSelection.Add(check);
                UpdateActions();
                _status.Text = I18nCore.Tr("正在读取这个操作的明细…");
                bool ok = await EnsureDetailsAsync(session, op);
                if (!_gate.IsCurrent(generation) || revision != _timelineRevision || _loading) return;
                if (!ok)
                {
                    _syncingChecks = true;
                    try { check.IsChecked = false; }
                    finally { _syncingChecks = false; }
                    _status.Text = I18nCore.Tr("这个操作的变更明细读不出来，不能回档");
                    return;
                }
                if (check.IsChecked != true) return;
            }
            if (_selected.Count == 0 && _areaEnabled.IsChecked != true)
                _viewDimension.Text = op.Dimension;
            _selected.Add(key);
            _preview.UpdateChanges(key, op.Changes);
            _preview.SetSelected(_selected);
            _status.Text = "";
        }
        finally
        {
            _pendingSelection.Remove(check);
            if (!_gate.Closed && revision == _timelineRevision) UpdateActions();
        }
    }

    /// <summary>已经预读过这个会话的明细就直接填回操作（同步，不读盘）。</summary>
    private bool FillFromLoaded(SessionRecord session, WorldOperation op)
    {
        if (!_loaded.TryGetValue(session.Id, out SessionRecord? full)) return false;
        WorldOperation? hit = full.Operations.Concat(full.Unrecorded).FirstOrDefault(o => o.Id == op.Id);
        if (hit == null || !HasDetails(hit)) return false;
        op.Changes = hit.Changes;
        op.EntityChanges = hit.EntityChanges;
        op.FileChanges = hit.FileChanges;
        return true;
    }

    /// <summary>按需读会话明细（后台线程，不卡界面；关窗取消）。实体 / 玩家数据操作没有方块明细，但各自的改动在明细里。</summary>
    private async Task<bool> EnsureDetailsAsync(SessionRecord session, WorldOperation op)
    {
        int generation = _gate.Generation;
        if (_gate.Closed || !_sessions.Contains(session)) return false;
        if (HasDetails(op) || FillFromLoaded(session, op)) return true;
        if (_loaded.ContainsKey(session.Id)) return false;
        string gameDir = _gameDir, world = _worldName;
        SessionRecord? full;
        _detailReads++;
        UpdateActions();
        try
        {
            full = await Task.Run(() => TimelineStore.LoadFull(RollbackService.StoreFor(gameDir, world), session), _gate.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception)
        {
            full = null;
        }
        finally
        {
            _detailReads--;
            if (!_gate.Closed) UpdateActions();
        }
        if (!_gate.IsCurrent(generation) || !_sessions.Contains(session) || full == null) return false;
        _loaded[session.Id] = full;
        return FillFromLoaded(session, op);
    }

    private static bool HasDetails(WorldOperation op)
        => op.Changes.Count > 0 || op.EntityChanges.Count > 0 || op.FileChanges.Count > 0;

    private void FocusOperation(SessionRecord session, WorldOperation op)
    {
        if (!CanInteract) return;
        InvalidateVisualPreview();
        if (_viewDimension.Text != op.Dimension) _areaEnabled.IsChecked = false;
        _viewDimension.Text = op.Dimension;
        string key = TimeMachineKeys.Of(session.Id, op.Id);
        PreviewOperation? layer = _previewOps.Find(o => string.Equals(o.Key, key, StringComparison.Ordinal));
        if (layer != null) _preview.FocusOn(layer);
        _bbox.Text = BboxText(op);
        if (op.Changes.Count == 0 && !HasDetails(op))
        {
            _ = LoadForFocusAsync(session, op, key);
        }
        else
        {
            _preview.UpdateChanges(key, op.Changes);
        }
    }

    private async Task LoadForFocusAsync(SessionRecord session, WorldOperation op, string key)
    {
        try
        {
            if (await EnsureDetailsAsync(session, op) && !_gate.Closed && _visual == null) _preview.UpdateChanges(key, op.Changes);
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机: 读取操作明细失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
        }
    }

    // ─────────────────────────────── 来源切换 ───────────────────────────────

    /// <summary>来源三档只决定时间线怎么显示：切换不重读盘，只重画标签。写入口在跑时不让切。</summary>
    private void OnSourceClicked(TimeMachineSourceMode mode)
    {
        if (!CanInteract || (mode == TimeMachineSourceMode.Companion && !_companion.Available) || mode == _mode)
        {
            UpdateSourceUi();
            return;
        }
        _mode = mode;
        try
        {
            TimeMachineSource.Write(mode);
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机: 保存来源模式失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
        }
        RebuildTimeline();
        RebuildSnapshots();
        ShowState();
        UpdateSourceUi();
        UpdateActions();
        _status.Text = I18nCore.Tr("显示方式已切换：{label}").Replace("{label}", ModeLabel(mode));
    }

    private void UpdateSourceUi()
    {
        for (int i = 0; i < _modeButtons.Length; i++)
        {
            if (_modeButtons[i] == null) continue;
            _modeButtons[i].IsChecked = Modes[i] == _mode;
            _modeButtons[i].IsEnabled = CanInteract && (Modes[i] != TimeMachineSourceMode.Companion || _companion.Available);
        }
        var companionButton = _modeButtons[2];
        if (companionButton != null)
        {
            ToolTip.SetTip(companionButton, _companion.Reason);
            ToolTip.SetShowOnDisabled(companionButton, true);
        }
        string note = _mode switch
        {
            TimeMachineSourceMode.Snapshot => I18nCore.Tr("自动识别：全部会话按快照对比显示（不需要伴生模组）。"),
            TimeMachineSourceMode.Companion when !_companion.Available
                => I18nCore.Tr("精确记录不可用：") + _companion.Reason + I18nCore.Tr("；现在按自动识别显示。"),
            TimeMachineSourceMode.Companion
                => I18nCore.Tr("精确记录：优先显示伴生日志；没有日志的会话仍按自动识别显示。"),
            _ => I18nCore.Tr("自动：有伴生日志的会话显示精确记录，其余按快照显示。"),
        };
        _sourceNote.Text = note;
        _sourceNote[!TextBlock.ForegroundProperty] = Res.Bind(
            _mode == TimeMachineSourceMode.Companion && !_companion.Available ? "B.WarnInk" : "B.InkMuted");
    }

    // ─────────────────────────────── 世界状态 / 按钮状态 ───────────────────────────────

    /// <summary>横幅：不能写存档的原因 / 时光机忙碌 / 未完成的回滚 / 时间线读不出来。</summary>
    private void ShowState()
    {
        if (_banner != null) _banner.IsVisible = _state.Blocked;
        if (_bannerText != null) _bannerText.Text = _state.Blocked ? _state.Hint : "";
        if (_bannerDetail != null)
        {
            _bannerDetail.Text = _state.IdUnsafe && !_state.GameRunning && !_state.InUse
                ? I18nCore.Tr("这份世界和另一个目录共用同一个世界编号：先启动一次这份世界（会自动换新编号），或处理掉另一份后再回档。")
                : I18nCore.Tr("时光机只在游戏退出后写存档；请先退出游戏再回档。");
        }
        if (_busyBanner != null) _busyBanner.IsVisible = _state.Busy;
        if (_busyText != null) _busyText.Text = _state.Busy ? TimeMachineText.BusyTitle(_state.BusyPurpose) : "";

        _notices.Children.Clear();
        if (_pendingApply != null)
        {
            string when = _pendingApply.StartedMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(_pendingApply.StartedMs).ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture)
                : "";
            Button recover = UiClass.Btn(I18nCore.Tr("恢复到回档前"), BtnKind.Primary, (_, _) => _ = RunAsync(RecoverPendingAsync));
            recover.Name = "TimeMachineRecoverButton";
            _restoreButtons.Remove(_recover!);
            _recover = recover;
            _restoreButtons.Add(recover);
            var text = UiClass.V(2,
                UiClass.Txt(I18nCore.Tr("上次回档没有完成（{time} 开始）：存档可能停在写了一半的状态。").Replace("{time}", when), 12.5, true, "B.Danger").Wrap(),
                UiClass.Small(I18nCore.Tr("点「恢复到回档前」用写前快照把动过的文件还原。") +
                              (_pendingApply.BackupZip.Length > 0 ? " " + I18nCore.Tr("回档前的整档备份在：{path}").Replace("{path}", _pendingApply.BackupZip) : "")).Wrap());
            var row = UiClass.G(null, "*,Auto");
            row.Add(text, 0, 0);
            row.Add(recover.VCenter(), 0, 1);
            _notices.Children.Add(UiClass.Pane(row, "B.DangerSoft", 8, 10));
        }
        if (_loadError.Length > 0)
        {
            _notices.Children.Add(UiClass.Pane(UiClass.Txt(_loadError, 12.5, false, "B.WarnInk").Wrap(), "B.WarnSoft", 8, 10));
        }
        _notices.IsVisible = _notices.Children.Count > 0;
    }

    private void UpdateActions()
    {
        UpdateUpgradeActions();
        UpdateSimpleActions();
        foreach (CheckBox check in _selectionChecks) check.IsEnabled = CanInteract;
        int selectedOps = TimeMachineKeys.Flatten(_sessions, _selected).Count;
        TimeMachineActionState st = TimeMachineActions.Compute(selectedOps,
            _sessions.Any(s => s.IsRollback && !s.External), _state.Blocked, _state.Busy, _gate.Busy || _gate.Closed || _pendingSelection.Count > 0 || _detailReads > 0, _loading);
        string why = _state.Busy && !_state.Blocked ? TimeMachineText.BusyTitle(_state.BusyPurpose) : _state.Hint;
        SetEnabled(_applyButton, st.Apply && _pendingApply == null, why);
        SetEnabled(_previewButton, st.Preview, why);
        SetEnabled(_undoButton, st.Undo && _pendingApply == null, why);
        foreach (Button b in _restoreButtons) SetEnabled(b, st.Restore && (_pendingApply == null || ReferenceEquals(b, _recover)), why);
        foreach (Button b in _cleanupButtons) SetEnabled(b, st.Cleanup && _pendingApply == null, why);
        UpdateAiUi();
        for (int i = 0; i < _modeButtons.Length; i++)
        {
            if (_modeButtons[i] != null)
                _modeButtons[i].IsEnabled = CanInteract && (Modes[i] != TimeMachineSourceMode.Companion || _companion.Available);
        }
        if (_gate.Busy || _loading) return;
        if (_status.Text.Length == 0 || _status.Text == _selectionStatus)
        {
            _status.Text = _selectionStatus = selectedOps == 0
                ? I18nCore.Tr("勾选左侧操作后可以预览或回档")
                : I18nCore.Tr("已选 {n} 个操作 · {k} 项").Replace("{n}", selectedOps.ToString(CultureInfo.InvariantCulture))
                    .Replace("{k}", CountSelectedItems().ToString("N0", CultureInfo.InvariantCulture));
        }
    }

    private static void SetEnabled(Button? button, bool enabled, string why)
    {
        if (button == null) return;
        button.IsEnabled = enabled;
        if (!enabled && why.Length > 0)
        {
            ToolTip.SetTip(button, why);
            ToolTip.SetShowOnDisabled(button, true);
        }
        else
        {
            ToolTip.SetTip(button, null);
        }
    }

    private int CountSelectedItems()
    {
        int n = 0;
        foreach (SessionRecord session in _sessions)
        {
            foreach (WorldOperation op in session.Operations)
                if (_selected.Contains(TimeMachineKeys.Of(session.Id, op.Id))) n += op.ItemCount;
        }
        return n;
    }

    /// <summary>写之前（确认后）再探一次：确认卡开着的时候游戏可能启动了、时光机可能开始整理了。不能写就弹原因并返回 false。</summary>
    private async Task<bool> RecheckAsync(bool allowPending = false)
    {
        bool running = SavesRestore.GameRunning();
        string worldDir = _worldDir;
        TimeMachineWorldState st;
        try
        {
            var probe = await Task.Run(() => (State: TimeMachineWorldState.Probe(worldDir, running),
                Pending: RollbackService.PendingApply(_gameDir, _worldName)), _gate.Token);
            st = probe.State;
            if (_gate.Closed) return false;
            _pendingApply = probe.Pending;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        if (_gate.Closed) return false;
        _state = st;
        ShowState();
        UpdateActions();
        if (!allowPending && _pendingApply != null) return false;
        if (!st.Blocked && !st.Busy) return true;
        await Dlg.Alert(I18nCore.Tr("现在不能写存档"), st.Hint, HostWindow());
        return false;
    }

    // ─────────────────────────────── 动作 ───────────────────────────────

    private async Task<(RollbackPlan Plan, int Overlaps)> BuildPlanAsync(List<(string SessionId, string OperationId)> pairs, string mode, bool useArea = true)
    {
        if (useArea) ValidateView();
        RollbackArea? area = useArea ? ReadArea() : null;
        var visual = await Task.Run(() => RollbackService.VisualPreview(_gameDir, _worldName, pairs, mode, area), _gate.Token);
        if (!_gate.Closed) _visual = visual;
        return (visual.Plan, visual.Changes.Overlaps);
    }

    private async Task PreviewPlanAsync()
    {
        List<(string SessionId, string OperationId)> pairs = TimeMachineKeys.Flatten(_sessions, _selected);
        if (pairs.Count == 0) return;
        if (!TryBeginAction("preview")) return;
        try
        {
            _status.Text = I18nCore.Tr("正在生成预览…");
            (RollbackPlan plan, int overlaps) = await BuildPlanAsync(pairs, "skip");
            if (_gate.Closed) return;
            string text = I18nCore.Tr("预览：方块 {n} 块 · 实体 {e} 个区块 · 玩家数据 {f} 个文件 · 冲突 {c} 处 · 影响 {k} 个区块 · 已是目标状态 {d} 处")
                .Replace("{n}", plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{e}", plan.EntityWrites.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{f}", plan.FileWrites.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{c}", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{k}", plan.AffectedChunks.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{d}", plan.AlreadyDone.ToString("N0", CultureInfo.InvariantCulture));
            if (overlaps > 0)
                text += " " + I18nCore.Tr("（{n} 处位置被多个所选操作改过，按最早那次回档）").Replace("{n}", overlaps.ToString(CultureInfo.InvariantCulture));
            foreach (string note in plan.Notes) text += " " + note;
            _status.Text = text;
            RenderVisual();
            _cellDetail.Text = text;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_gate.Closed) _status.Text = I18nCore.Tr("预览失败：") + ex.Message;
        }
        finally
        {
            _gate.Exit();
        }
    }

    private Task RollbackSelectedAsync()
        => RollbackAsync(TimeMachineKeys.Flatten(_sessions, _selected), I18nCore.Tr("回档所选"));

    /// <summary>
    /// 预览 → 冲突对话框 → 确认卡（写明哪个会话的哪些操作、计划说明）→ 再查一次能不能写 → 进度 → 如实的完成 / 失败提示。
    /// 不改动用户的勾选（撤销回滚直接传撤销会话自己的 (会话, 操作)，取消后原勾选还在）。
    /// </summary>
    private async Task RollbackAsync(List<(string SessionId, string OperationId)> pairs, string action, bool useArea = true)
    {
        if (pairs.Count == 0) return;
        if (!TryBeginAction(action)) return;
        try
        {
            if (!await RecheckAsync()) return;
            (RollbackPlan plan, int overlaps) = await BuildPlanAsync(pairs, "skip", useArea);
            if (_gate.Closed) return;
            if (!plan.HasWork && plan.ConflictCount == 0)
            {
                await Dlg.Alert(I18nCore.Tr("没有可回档的改动"),
                    plan.AlreadyDone > 0
                        ? I18nCore.Tr("选中的操作已经是回档后的状态（{n} 处不需要写）。").Replace("{n}", plan.AlreadyDone.ToString(CultureInfo.InvariantCulture))
                        : I18nCore.Tr("选中的操作没有可写入的方块、实体或玩家数据变化。"),
                    HostWindow());
                return;
            }

            if (plan.ConflictCount > 0)
            {
                var body = UiClass.V(6,
                    UiClass.Txt(I18nCore.Tr("有 {n} 处冲突：这些位置在会话之后又被改过。").Replace("{n}", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture)), 13).Wrap(),
                    UiClass.Muted(I18nCore.Tr("跳过冲突格会保留现在世界里的样子；强制写回会恢复为操作之前的状态。")).Wrap(),
                    UiClass.Muted(I18nCore.Tr("推荐默认跳过，之后可以再单独处理。")).Wrap());
                int choice = await Dlg.Choose(I18nCore.Tr("发现冲突"), body,
                    new[] { I18nCore.Tr("取消"), I18nCore.Tr("强制写回"), I18nCore.Tr("跳过冲突格（默认）") },
                    560, HostWindow());
                if (_gate.Closed || choice <= 0) return;
                if (choice == 1)
                {
                    (plan, overlaps) = await BuildPlanAsync(pairs, "force", useArea);
                    if (_gate.Closed) return;
                }
            }

            if (!plan.HasWork)
            {
                await Dlg.Alert(I18nCore.Tr("没有可回档的改动"), I18nCore.Tr("跳过冲突后没有可写入的变化。"));
                return;
            }
            RenderVisual();
            if (!await Dlg.Ask(action, ConfirmCard(plan, overlaps, pairs), useArea ? I18nCore.Tr("开始回档") : I18nCore.Tr("撤销"), I18nCore.Tr("取消"), width: 560, owner: HostWindow())) return;
            if (_gate.Closed || !await RecheckAsync()) return;

            var logs = new List<string>();
            RollbackApplyResult result = await WithProgressAsync(I18nCore.Tr("正在回档"), (progress) =>
                RollbackService.Apply(_instance, _gameDir, _worldName, plan, progress, msg =>
                {
                    lock (logs) logs.Add(msg);
                }));
            await RefreshAsync();
            List<string> shownLogs;
            lock (logs) shownLogs = logs.ToList();
            await ShowResultAsync(result, shownLogs, useArea ? I18nCore.Tr("回档完成") : I18nCore.Tr("撤销完成"), I18nCore.Tr("回档失败"));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _gate.Exit();
        }
    }

    private Control ConfirmCard(RollbackPlan plan, int overlaps, List<(string SessionId, string OperationId)> pairs)
    {
        string conflicts = plan.ConflictMode == "force"
            ? I18nCore.Tr("{n} 处冲突将被强制覆盖").Replace("{n}", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture))
            : I18nCore.Tr("{n} 处冲突将被跳过").Replace("{n}", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture));
        var card = UiClass.V(6,
            UiClass.Txt(I18nCore.Tr("将写入 {n} 块，涉及 {k} 个区块。").Replace("{n}", plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture)).Replace("{k}", plan.AffectedChunks.ToString(CultureInfo.InvariantCulture)), 13).Wrap());
        foreach (string line in TimeMachineText.SelectionLines(_sessions, pairs))
            card.Children.Add(UiClass.Small(line).Wrap());
        if (plan.EntityWrites.Count > 0 || plan.FileWrites.Count > 0)
        {
            card.Children.Add(UiClass.Muted(I18nCore.Tr("另外：实体 {e} 个区块、玩家数据 {f} 个文件。")
                .Replace("{e}", plan.EntityWrites.Count.ToString(CultureInfo.InvariantCulture))
                .Replace("{f}", plan.FileWrites.Count.ToString(CultureInfo.InvariantCulture))).Wrap());
        }
        if (overlaps > 0)
            card.Children.Add(UiClass.Muted(I18nCore.Tr("{n} 处位置被多个所选操作改过，按最早那次回档。").Replace("{n}", overlaps.ToString(CultureInfo.InvariantCulture))).Wrap());
        if (plan.ConflictCount > 0) card.Children.Add(UiClass.Muted(conflicts).Wrap());
        foreach (string note in plan.Notes)
            card.Children.Add(UiClass.Txt(note, 12, false, "B.WarnInk").Wrap());
        card.Children.Add(UiClass.Muted(I18nCore.Tr("写入前会自动整档备份；完成后可在时间线里用「撤销上次回滚」恢复。")).Wrap());
        if (plan.FileWrites.Count > 0)
            card.Children.Add(UiClass.Muted(I18nCore.Tr("玩家数据会影响玩家本人：背包/位置/进度。")).Wrap());
        return card;
    }

    /// <summary>「撤销上次回滚」：按最近一个回滚会话自己的 sessionId 把它的全部操作再回滚一次（不碰用户的勾选）。</summary>
    private Task UndoLastAsync()
    {
        return UndoUpgradeAsync();
    }

    /// <summary>整体还原到一个快照（手动快照 / 某一局的启动前基线）。</summary>
    private async Task RestoreSnapshotAsync(string snapshotId, string what)
    {
        if (!TryBeginAction("restore")) return;
        try
        {
            if (!await RecheckAsync()) return;
            var body = UiClass.V(6,
                UiClass.Txt(I18nCore.Tr("整个世界（方块、实体、玩家数据、level.dat）会回到「{what}」的样子，之后的改动都会被撤掉。").Replace("{what}", what), 13).Wrap(),
                UiClass.Muted(I18nCore.Tr("写入前会自动整档备份；完成后可在时间线里用「撤销上次回滚」恢复。")).Wrap());
            if (!await Dlg.Ask(I18nCore.Tr("还原到快照"), body, I18nCore.Tr("开始还原"), I18nCore.Tr("取消"), danger: true, width: 520, owner: HostWindow())) return;
            if (_gate.Closed || !await RecheckAsync()) return;
            RollbackApplyResult result = await WithProgressAsync(I18nCore.Tr("正在还原"), progress =>
                RollbackService.RestoreSnapshot(_instance, _gameDir, _worldName, snapshotId, progress));
            await RefreshAsync();
            await ShowResultAsync(result, null, I18nCore.Tr("还原完成"), I18nCore.Tr("还原失败"));
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>上次回档写到一半进程被杀 / 断电：用写前快照把动过的文件还原（RecoverPendingApply）。</summary>
    private async Task RecoverPendingAsync()
    {
        if (!TryBeginAction("recover")) return;
        try
        {
            if (!await RecheckAsync(allowPending: true)) return;
            RollbackApplyResult result = await WithProgressAsync(I18nCore.Tr("正在恢复"), progress =>
                RollbackService.RecoverPendingApply(_instance, _gameDir, _worldName, progress));
            await RefreshAsync();
            if (_gate.Closed) return;
            if (result.Ok)
                await Dlg.Alert(I18nCore.Tr("已恢复"), (result.Restored ? I18nCore.Tr("已把上次没写完的文件还原成回档前的样子（{n} 个文件）。").Replace("{n}", result.FilesWritten.ToString(CultureInfo.InvariantCulture)) : I18nCore.Tr("回档写入已完成，已补登记撤销记录；可以继续使用时光机。")), HostWindow());
            else
                await ShowResultAsync(result, null, "", I18nCore.Tr("恢复失败"));
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>删除一个会话（确认）：Core 在世界锁下删条目，再按保留规则 GC。时光机忙时禁用，拿不到锁就拒绝。</summary>
    private async Task DeleteSessionAsync(SessionRecord session)
    {
        if (!TryBeginAction("delete")) return;
        try
        {
            string what = TimeMachineText.TimeRange(session.StartedAt, session.EndedAt);
            bool ok = await Dlg.Confirm(I18nCore.Tr("删除会话"),
                I18nCore.Tr("从时间线里删掉「{time}」这一局？它的操作将不能再回档，不再被用到的快照会被清理。存档本身不会被改动。").Replace("{time}", what),
                I18nCore.Tr("删除"), I18nCore.Tr("取消"), danger: true, owner: HostWindow());
            if (!ok || _gate.Closed) return;
            string gameDir = _gameDir, world = _worldName, id = session.Id;
            long freed;
            try
            {
                freed = await Task.Run(() => RollbackService.DeleteSession(gameDir, world, id));
            }
            catch (Exception ex)
            {
                if (!_gate.Closed) await Dlg.Alert(I18nCore.Tr("删除失败"), ex.Message, HostWindow());
                return;
            }
            foreach (string k in _selected.Where(k => k.StartsWith(id + "/", StringComparison.Ordinal)).ToList()) _selected.Remove(k);
            await RefreshAsync();
            if (_gate.Closed) return;
            _status.Text = I18nCore.Tr("已删除会话 {time}，释放 {size}").Replace("{time}", what).Replace("{size}", TimeMachineText.Size(freed));
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>开进度面板、后台跑写入、关面板。写回不接受取消（写一半停下更糟）；异常变成带错误的结果。</summary>
    private async Task<RollbackApplyResult> WithProgressAsync(string title, Func<Action<string, long, long>, RollbackApplyResult> work)
    {
        var bar = UiClass.Prog(0);
        var line = UiClass.Small(I18nCore.Tr("正在备份…"));
        var panel = Dlg.OpenPanel(title, UiClass.V(8, line, bar), 440, HostWindow());
        try
        {
            void Progress(string msg, long done, long total) => Dispatcher.UIThread.Post(() =>
            {
                if (_gate.Closed) return;
                line.Text = msg;
                bar.Value = total > 0 ? Math.Clamp(done * 100.0 / total, 0, 100) : 0;
            });
            return await Task.Run(() => work(Progress));
        }
        catch (Exception ex)
        {
            RollbackApplyResult failed = new();
            failed.Errors.Add(ex.Message);
            return failed;
        }
        finally
        {
            panel.Close();
        }
    }

    /// <summary>如实展示写入结果：失败列出全部错误、是否已自动还原、备份 zip 路径，并可打开备份所在文件夹。</summary>
    private async Task ShowResultAsync(RollbackApplyResult result, List<string>? logs, string okTitle, string failTitle)
    {
        if (_gate.Closed) return;
        if (result.Ok)
        {
            await Dlg.Alert(okTitle, TimeMachineText.ApplySuccess(result), HostWindow());
            return;
        }
        var body = new TextBlock { Text = TimeMachineText.ApplyFailure(result, logs), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        string? folder = BackupFolder(result.BackupPath);
        if (folder == null)
        {
            await Dlg.Alert(failTitle, body.Text, HostWindow());
            return;
        }
        int choice = await Dlg.Choose(failTitle, body, new[] { I18nCore.Tr("打开备份所在文件夹"), I18nCore.Tr("知道了") }, 560, HostWindow());
        if (choice == 0 && !_gate.Closed)
        {
            try
            {
                Crash.ShellOpen(folder);
            }
            catch (Exception ex)
            {
                AppLog.Warn("时光机: 打开备份文件夹失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
            }
        }
    }

    internal static string? BackupFolder(string backupPath)
    {
        if (string.IsNullOrEmpty(backupPath)) return null;
        try
        {
            string? dir = Directory.Exists(backupPath) ? backupPath : Path.GetDirectoryName(backupPath);
            return string.IsNullOrEmpty(dir) || !Directory.Exists(dir) ? null : dir;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Window? HostWindow() => TopLevel.GetTopLevel(_root) as Window;

    /// <summary>按钮入口的异常兜底（不让 async 异常变成未观察的任务）；关窗后不弹窗。</summary>
    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机操作失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
            if (!_gate.Closed) await Dlg.Alert(I18nCore.Tr("操作失败"), ex.Message, HostWindow());
        }
    }

    // ─────────────────────────────── 文案 ───────────────────────────────

    private static string BboxText(WorldOperation op)
    {
        int w = op.MaxX - op.MinX + 1;
        int h = op.MaxY - op.MinY + 1;
        int d = op.MaxZ - op.MinZ + 1;
        return I18nCore.Tr("包围盒 X {x0} ~ {x1} · Y {y0} ~ {y1} · Z {z0} ~ {z1} · 尺寸 {w}×{h}×{d} · {dim}")
            .Replace("{x0}", op.MinX.ToString(CultureInfo.InvariantCulture))
            .Replace("{x1}", op.MaxX.ToString(CultureInfo.InvariantCulture))
            .Replace("{y0}", op.MinY.ToString(CultureInfo.InvariantCulture))
            .Replace("{y1}", op.MaxY.ToString(CultureInfo.InvariantCulture))
            .Replace("{z0}", op.MinZ.ToString(CultureInfo.InvariantCulture))
            .Replace("{z1}", op.MaxZ.ToString(CultureInfo.InvariantCulture))
            .Replace("{w}", w.ToString(CultureInfo.InvariantCulture))
            .Replace("{h}", h.ToString(CultureInfo.InvariantCulture))
            .Replace("{d}", d.ToString(CultureInfo.InvariantCulture))
            .Replace("{dim}", DimensionName(op.Dimension));
    }

    private static string DimensionName(string dimension) => dimension switch
    {
        Dimensions.Nether => I18nCore.Tr("下界"),
        Dimensions.End => I18nCore.Tr("末地"),
        Dimensions.Overworld => I18nCore.Tr("主世界"),
        _ => dimension,
    };
}
