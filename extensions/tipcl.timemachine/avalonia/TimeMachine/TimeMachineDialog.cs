// 时光机对话框（§13 界面 / 混合方案 §9 来源标签）。
//
// 入口：版本管理 → 存档管理 → 世界行「时光机」。
// 左侧时间线（会话 → 操作，勾选 / 类别色点 / 低置信标记），右侧俯视预览（§13：按操作包围盒、
// 每列取最高的变化方块、类别上色、红框标将被回滚的范围），底部「预览 / 回档所选 / 撤销上次回滚」。
// 顶部来源切换「自动 / 自动识别 / 精确记录」读写 config.json 的 timemachine.source，切换后刷新列表；
// 精确记录需要 Fabric + 伴生模组，不支持时按钮禁用并给出原因。游戏运行中顶部提示并禁止写回。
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
internal sealed class TimeMachineDialog
{
    private static readonly TimeMachineSourceMode[] Modes =
        { TimeMachineSourceMode.Auto, TimeMachineSourceMode.Snapshot, TimeMachineSourceMode.Companion };

    private static readonly string[] ModeNames = { "TimeMachineSourceAuto", "TimeMachineSourceSnapshot", "TimeMachineSourceCompanion" };

    private readonly string _version;
    private readonly string _worldName;

    /// <summary>真实实例（用来判断 Fabric / 伴生模组）。</summary>
    private readonly Instance _instance;

    /// <summary>写回与备份用的实例：path 指向实际的 gameDir（版本隔离时是 versions/&lt;id&gt;）。</summary>
    private readonly Instance _applyInstance;

    private readonly string _gameDir;
    private readonly string _worldDir;
    private readonly SourceAvailability _companion;

    private readonly StackPanel _timeline = UiClass.V(6);
    private readonly StackPanel _sourceRail = UiClass.H(0);
    private readonly TextBlock _sourceNote = UiClass.Muted("");
    private readonly TextBlock _sessionCount = UiClass.Small("");
    private readonly TextBlock _bbox = UiClass.Small("");
    private readonly TextBlock _status = UiClass.Small("");
    private readonly TopDownPreview _preview = new();
    private readonly ToggleButton[] _modeButtons = new ToggleButton[3];
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SessionRecord> _loaded = new(StringComparer.Ordinal);
    private readonly List<SessionRecord> _sessions = new();
    private readonly List<PreviewOperation> _previewOps = new();

    private Border? _banner;
    private TextBlock? _bannerText;
    private ToggleButton? _aiToggle;
    private Control? _aiRow;
    private TextBox? _aiInput;
    private Button? _aiButton;
    private Button? _previewButton;
    private Button? _applyButton;
    private Button? _undoButton;
    private Control? _root;
    private BlockStateTable? _table;
    private TimeMachineSourceMode _mode;
    private bool _gameRunning;
    private string _runningHint = "";
    private int _renderedOperations;

    public TimeMachineDialog(string instance, string version, string world, string? gameDirOverride = null)
    {
        _version = version ?? "";
        _worldName = world;
        _instance = new Instance(instance);
        _gameDir = gameDirOverride ?? (_version.Length == 0 ? _instance.path : VersionSettings.GameDir(_instance, _version));
        _worldDir = Path.Combine(_gameDir, "saves", _worldName);
        _applyInstance = new Instance(instance);
        _applyInstance.path = _gameDir;
        _companion = TimeMachineSource.ProbeCompanion(_instance, _version, _worldDir);
        _mode = TimeMachineSource.Read();
    }

    /// <summary>测试 / 视觉巡检用：不弹窗直接拿内容（生产入口是 <see cref="ShowAsync"/>）。</summary>
    internal Control Root => Build();

    internal int RenderedOperationCount => _renderedOperations;

    /// <summary>打开对话框。</summary>
    public static async Task ShowAsync(string instance, string version, string world, Window? owner = null)
    {
        var dialog = new TimeMachineDialog(instance, version, world);
        dialog.Refresh();
        await Dlg.Panel(I18nCore.Tr("时光机 · {world}").Replace("{world}", world), dialog.Build(), 1040, owner);
    }

    // ─────────────────────────────── 组装 ───────────────────────────────

    internal Control Build()
    {
        if (_root != null) return _root;

        BuildSourceBar();
        BuildAiBar();
        _bannerText = UiClass.Txt("", 12.5, bold: true, fg: "B.WarnInk");
        var bannerLine = UiClass.V(1,
            _bannerText,
            UiClass.Small(I18nCore.Tr("时光机只在游戏退出后写存档；请先退出游戏再回档。")));
        _banner = UiClass.Pane(UiClass.H(8, UiClass.Icon("Warning", 16, "B.Warn"), bannerLine), "B.WarnSoft", 8, 10);
        _banner.IsVisible = false;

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
        var left = UiClass.Card(UiClass.V(8, timelineHead, scroll), 10);
        left.Width = 400;

        var previewHead = UiClass.H(8,
            UiClass.Txt(I18nCore.Tr("俯视预览"), 13, bold: true),
            UiClass.Spring(),
            UiClass.Small(I18nCore.Tr("红框 = 将被回滚")));
        _preview.Height = 340;
        _preview.MinWidth = 440;
        _bbox.VCenter();
        _bbox.TextWrapping = TextWrapping.Wrap;
        var right = UiClass.Card(UiClass.V(8, previewHead, _preview, _bbox, BuildLegend()), 10);

        var main = UiClass.G(null, "Auto,12,*");
        main.Add(left, 0, 0);
        main.Add(right, 0, 2);

        _status.VCenter();
        _previewButton = UiClass.Btn(I18nCore.Tr("预览"), BtnKind.Soft, (_, _) => _ = RunAsync(PreviewPlanAsync));
        _previewButton.Name = "TimeMachinePreviewButton";
        _applyButton = UiClass.Btn(I18nCore.Tr("回档所选"), BtnKind.Primary, (_, _) => _ = RunAsync(() => RollbackSelectedAsync()));
        _applyButton.Name = "TimeMachineApplyButton";
        _undoButton = UiClass.Btn(I18nCore.Tr("撤销上次回滚"), BtnKind.Normal, (_, _) => _ = RunAsync(UndoLastAsync));
        _undoButton.Name = "TimeMachineUndoButton";
        var actions = UiClass.G(null, "*,Auto");
        actions.Add(_status, 0, 0);
        actions.Add(UiClass.H(8, _previewButton, _applyButton, _undoButton), 0, 1);

        _root = UiClass.V(10, UiClass.V(6, _sourceRail, _aiRow, _sourceNote), _banner, main, actions);
        UpdateSourceUi();
        UpdateAiUi();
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
        if (_aiButton != null) _aiButton.IsEnabled = on;
        if (_aiInput != null) _aiInput.IsEnabled = on;
    }

    /// <summary>
    /// 把当前时间线里可回滚的操作喂给模型。只送 id/名字/类别/块数/维度/时间 ——
    /// 不送逐块明细，几万块的操作也就是一行字，省 token 也避免模型被坐标带跑。
    /// </summary>
    private void CollectAiCandidates(List<object> candidates, HashSet<string> known, Dictionary<string, (SessionRecord, WorldOperation)> byId)
    {
        foreach (SessionRecord session in _sessions)
        {
            if (session.IsRollback) continue;
            foreach (WorldOperation op in session.Operations)
            {
                known.Add(op.Id);
                byId[op.Id] = (session, op);
                string time = op.StartMs is long ms && ms > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture)
                    : "";
                candidates.Add(PyDict.Of(
                    "id", op.Id,
                    "name", op.Name,
                    "category", TimeMachineColors.Label(op.Category),
                    "blocks", op.BlockCount,
                    "dimension", DimensionName(op.Dimension),
                    "time", time,
                    "session", session.Id));
            }
        }
    }

    private async Task SuggestAsync()
    {
        string intent = (_aiInput?.Text ?? "").Trim();
        if (intent.Length == 0)
        {
            _status.Text = I18nCore.Tr("先写一句你想撤销什么");
            return;
        }

        var candidates = new List<object>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        var byId = new Dictionary<string, (SessionRecord Session, WorldOperation Op)>(StringComparer.Ordinal);
        CollectAiCandidates(candidates, known, byId);
        if (candidates.Count == 0)
        {
            _status.Text = I18nCore.Tr("时间线里还没有可以回滚的操作");
            return;
        }

        string json = PyJson.Dumps(candidates, null, ensureAscii: false);
        _status.Text = I18nCore.Tr("AI 正在挑操作…");
        TimeMachineSuggestion suggestion;
        try
        {
            suggestion = await Task.Run(() => TimeMachineAi.Suggest(intent, json));
        }
        catch (Exception ex)
        {
            _status.Text = I18nCore.Tr("AI 调用失败：") + ex.Message;
            return;
        }

        var picked = suggestion.OperationIds.Where(known.Contains).Distinct(StringComparer.Ordinal).ToList();
        var usable = new List<string>();
        foreach (string id in picked)
        {
            (SessionRecord session, WorldOperation op) = byId[id];
            if (!LoadChanges(session, op)) continue;
            usable.Add(id);
            _preview.UpdateChanges(id, op.Changes);
        }
        if (usable.Count == 0)
        {
            string why = suggestion.Reason.Length > 0 ? suggestion.Reason : I18nCore.Tr("模型没有给出理由");
            _status.Text = I18nCore.Tr("AI 没挑出可回滚的操作：") + why;
            return;
        }

        _selected.Clear();
        foreach (string id in usable) _selected.Add(id);
        _preview.SetSelected(_selected);
        RebuildTimeline();
        UpdateActions();
        _status.Text = I18nCore.Tr("AI 选了 {n} 个操作：{reason}")
            .Replace("{n}", usable.Count.ToString(CultureInfo.InvariantCulture))
            .Replace("{reason}", suggestion.Reason);
    }

    private Control BuildLegend()
    {
        var row = UiClass.H(10);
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

    /// <summary>重读会话索引并重建左右两栏（来源切换、回档完成、刷新时调用）。</summary>
    internal void Refresh()
    {
        Build();
        try
        {
            _table = RollbackService.TableFor(RollbackService.StoreFor(_gameDir, _worldName));
        }
        catch (Exception)
        {
            _table = new BlockStateTable();
        }

        _sessions.Clear();
        try
        {
            _sessions.AddRange(RollbackService.Sessions(_gameDir, _worldName));
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机: 读取会话失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
        }
        _loaded.Clear();
        PreloadChanges();

        var present = new HashSet<string>(_sessions.SelectMany(s => s.Operations.Concat(s.Unrecorded).Select(o => o.Id)), StringComparer.Ordinal);
        _selected.RemoveWhere(id => !present.Contains(id));

        RebuildPreviewOps();
        _preview.SetData(_previewOps, PreferredDimension(), _table);
        _preview.SetSelected(_selected);
        FitNewestSession();
        _bbox.Text = I18nCore.Tr("点一个操作，这里显示它的包围盒");

        RebuildTimeline();
        UpdateRunningState();
        UpdateSourceUi();
        UpdateActions();
        _sessionCount.Text = _sessions.Count == 0
            ? I18nCore.Tr("还没有会话")
            : I18nCore.Tr("{n} 个会话").Replace("{n}", _sessions.Count.ToString(CultureInfo.InvariantCulture));
        if (_sessions.Count == 0)
        {
            _status.Text = I18nCore.Tr("启动一次游戏并退出后，这里会出现按操作拆分的时间线");
        }
    }

    /// <summary>
    /// 打开时把体积可控的会话明细一起读进来，俯视预览才是「每列最高方块」而不是包围盒色块。
    /// 单个会话超过 4 MB 或总量超过 12 MB 就只留索引，点中/勾选时再按需读（见 LoadChanges）。
    /// </summary>
    private void PreloadChanges()
    {
        long budget = 12L * 1024 * 1024;
        SnapshotStore store = RollbackService.StoreFor(_gameDir, _worldName);
        foreach (SessionRecord session in _sessions)
        {
            string changes = Path.Combine(store.ChangesDir, session.Id + ".json");
            long size;
            try
            {
                if (!File.Exists(changes)) continue;
                size = new FileInfo(changes).Length;
            }
            catch (Exception)
            {
                continue;
            }
            if (size <= 0 || size > 4L * 1024 * 1024 || size > budget) continue;
            budget -= size;
            SessionRecord? full = TimelineStore.LoadFull(store, session.Id);
            if (full == null) continue;
            session.Operations = full.Operations;
            session.Unrecorded = full.Unrecorded;
            session.NaturalChanges = full.NaturalChanges;
            _loaded[session.Id] = full;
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
            AddPreviewOps(session.Operations);
            AddPreviewOps(session.Unrecorded);
        }
    }

    private void AddPreviewOps(IEnumerable<WorldOperation> operations)
    {
        foreach (WorldOperation op in operations)
        {
            // 玩家数据没有空间位置，画在地图上会误导（0,0 处冒出个框）。
            if (op.Category == BlockCategory.PlayerData) continue;
            List<BlockChange>? changes = null;
            if (op.Changes.Count > 0) changes = op.Changes;
            _previewOps.Add(new PreviewOperation
            {
                Id = op.Id,
                Dimension = op.Dimension,
                MinX = op.MinX,
                MinZ = op.MinZ,
                MaxX = op.MaxX,
                MaxZ = op.MaxZ,
                Category = op.Category,
                Changes = changes,
                Selected = _selected.Contains(op.Id),
            });
        }
    }

    private void RebuildTimeline()
    {
        _timeline.Children.Clear();
        _renderedOperations = 0;
        if (_sessions.Count == 0)
        {
            _timeline.Children.Add(UiClass.Empty("Clock",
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
        var line = UiClass.H(8,
            new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x9B, 0x6B)),
                VerticalAlignment = VerticalAlignment.Center,
            },
            UiClass.Txt(TimeRange(session.StartedAt, session.EndedAt), 12.5, bold: true),
            UiClass.Small(I18nCore.Tr("{n} 个操作 · {k} 块").Replace("{n}", session.Operations.Count.ToString(CultureInfo.InvariantCulture)).Replace("{k}", blocks.ToString("N0", CultureInfo.InvariantCulture))),
            UiClass.Spring(),
            UiClass.Tag(tag, fg, bg));
        var box = UiClass.V(3, line);
        if (session.IsRollback)
            box.Children.Add(UiClass.H(8, UiClass.Tag(I18nCore.Tr("回滚"), "B.WarnInk", "B.WarnSoft"),
                UiClass.Small(session.Note)));
        return box;
    }

    private Control OperationRow(SessionRecord session, WorldOperation op, bool unrecorded)
    {
        bool low = unrecorded || op.Confidence == Confidence.Low;
        bool companion = TimeMachineSource.Effective(session, _mode) == SourceKind.CompanionLog;

        var check = UiClass.Check("", _selected.Contains(op.Id));
        check.Name = "TmOpCheck_" + op.Id;
        check.VCenter();
        if (unrecorded)
        {
            check.IsEnabled = false;
            ToolTip.SetTip(check, I18nCore.Tr("未记录的变化没有逐格明细，暂不支持回档"));
            ToolTip.SetShowOnDisabled(check, true);
        }
        else
        {
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                {
                    if (!LoadChanges(session, op))
                    {
                        check.IsChecked = false;
                        _status.Text = I18nCore.Tr("这个操作的变更明细读不出来，不能回档");
                        return;
                    }
                    _selected.Add(op.Id);
                    _preview.UpdateChanges(op.Id, op.Changes);
                }
                else
                {
                    _selected.Remove(op.Id);
                }
                _preview.SetSelected(_selected);
                UpdateActions();
            };
        }

        var name = UiClass.Txt(op.Name.Length > 0 ? op.Name : I18nCore.Tr("未命名操作"), 12.5, bold: !low);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var meta = new List<string> { ItemCountLabel(op) };
        if (op.Category == BlockCategory.PlayerData) meta.Add(I18nCore.Tr("默认不勾选"));
        if (op.Dimension != Dimensions.Overworld) meta.Add(DimensionName(op.Dimension));
        if (companion)
        {
            string time = op.StartMs is long ms && ms > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)
                : "";
            if (time.Length > 0) meta.Add(time);
            if (!string.IsNullOrWhiteSpace(op.PlayerName)) meta.Add(op.PlayerName!);
        }
        if (low) meta.Add(I18nCore.Tr("低置信"));

        var row = UiClass.G(null, "Auto,Auto,*,Auto");
        row.Add(check, 0, 0);
        var dot = Dot(op.Category);
        dot.Margin = new Thickness(2, 0, 4, 0);
        row.Add(dot, 0, 1);
        row.Add(name, 0, 2);
        var metaText = UiClass.Small(string.Join(" · ", meta));
        metaText.VCenter();
        row.Add(metaText, 0, 3);

        var card = UiClass.RowCard(row, (_, _) => FocusOperation(session, op), 7);
        card.Margin = new Thickness(0);
        if (low) card.Opacity = 0.68;
        if (unrecorded) card.Opacity = 0.55;
        if (op.Category == BlockCategory.PlayerData)
            ToolTip.SetTip(card, I18nCore.Tr("会影响玩家本人：背包/位置/进度"));
        return card;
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

    /// <summary>会话明细按需读；超过 12 MB 的 changes 直接跳过，避免点一下卡住界面。</summary>
    private bool LoadChanges(SessionRecord session, WorldOperation op)
    {
        // 实体 / 玩家数据操作没有方块明细，但各自的改动已经在索引或会话里，能直接回滚。
        if (op.Changes.Count > 0 || op.EntityChanges.Count > 0 || op.FileChanges.Count > 0) return true;
        if (_loaded.TryGetValue(session.Id, out SessionRecord? full))
        {
            WorldOperation? hit = full.Operations.Concat(full.Unrecorded).FirstOrDefault(o => o.Id == op.Id);
            if (hit != null && HasDetails(hit))
            {
                op.Changes = hit.Changes;
                op.EntityChanges = hit.EntityChanges;
                op.FileChanges = hit.FileChanges;
                return true;
            }
            return false;
        }
        try
        {
            string changes = Path.Combine(RollbackService.StoreFor(_gameDir, _worldName).ChangesDir, session.Id + ".json");
            if (File.Exists(changes) && new FileInfo(changes).Length > 12L * 1024 * 1024) return false;
        }
        catch (Exception)
        {
        }
        SessionRecord? loaded = RollbackService.Session(_gameDir, _worldName, session.Id);
        if (loaded == null) return false;
        _loaded[session.Id] = loaded;
        WorldOperation? found = loaded.Operations.Concat(loaded.Unrecorded).FirstOrDefault(o => o.Id == op.Id);
        if (found == null || !HasDetails(found)) return false;
        op.Changes = found.Changes;
        op.EntityChanges = found.EntityChanges;
        op.FileChanges = found.FileChanges;
        return true;
    }

    private static bool HasDetails(WorldOperation op)
        => op.Changes.Count > 0 || op.EntityChanges.Count > 0 || op.FileChanges.Count > 0;

    private void FocusOperation(SessionRecord session, WorldOperation op)
    {
        if (op.BlockCount == 0 && op.Changes.Count == 0) LoadChanges(session, op);
        _preview.UpdateChanges(op.Id, op.Changes);
        PreviewOperation? layer = _previewOps.Find(o => string.Equals(o.Id, op.Id, StringComparison.Ordinal));
        if (layer != null)
        {
            _preview.FocusOn(layer);
        }
        _bbox.Text = BboxText(op);
    }

    // ─────────────────────────────── 来源切换 ───────────────────────────────

    private void OnSourceClicked(TimeMachineSourceMode mode)
    {
        if (mode == TimeMachineSourceMode.Companion && !_companion.Available)
        {
            UpdateSourceUi();
            return;
        }
        if (mode != _mode)
        {
            _mode = mode;
            try
            {
                TimeMachineSource.Write(mode);
            }
            catch (Exception ex)
            {
                AppLog.Warn("时光机: 保存来源模式失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
            }
            Refresh();
            _status.Text = I18nCore.Tr("来源已切换：{label}（已写入 config.json）").Replace("{label}", ModeLabel(mode));
        }
        else
        {
            UpdateSourceUi();
        }
    }

    private void UpdateSourceUi()
    {
        for (int i = 0; i < _modeButtons.Length; i++)
        {
            if (_modeButtons[i] == null) continue;
            _modeButtons[i].IsChecked = Modes[i] == _mode;
            _modeButtons[i].IsEnabled = Modes[i] != TimeMachineSourceMode.Companion || _companion.Available;
        }
        var companionButton = _modeButtons[2];
        if (companionButton != null)
        {
            if (_companion.Available)
            {
                ToolTip.SetTip(companionButton, _companion.Reason);
            }
            else
            {
                ToolTip.SetTip(companionButton, _companion.Reason);
                ToolTip.SetShowOnDisabled(companionButton, true);
            }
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

    // ─────────────────────────────── 游戏运行 / 按钮状态 ───────────────────────────────

    private void UpdateRunningState()
    {
        _gameRunning = SavesRestore.GameRunning();
        _runningHint = _gameRunning ? I18nCore.Tr("游戏运行中，请先退出游戏") : "";
        if (!_gameRunning && WorldLocked(out string lockHint))
        {
            _gameRunning = true;
            _runningHint = lockHint;
        }
        if (_banner != null) _banner.IsVisible = _gameRunning;
        if (_bannerText != null) _bannerText.Text = _runningHint;
    }

    /// <summary>世界的 session.lock 被占着也说明游戏/别的进程在写，和 LaunchCore 的判定互相兜底。</summary>
    private bool WorldLocked(out string hint)
    {
        hint = "";
        try
        {
            string path = Path.Combine(_worldDir, "session.lock");
            if (!File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception)
        {
            hint = I18nCore.Tr("存档正被占用（session.lock 锁不住），请先退出游戏");
            return true;
        }
    }

    private void UpdateActions()
    {
        int selectedOps = _selected.Count;
        int selectedBlocks = CountSelectedBlocks();
        if (_applyButton != null) _applyButton.IsEnabled = selectedOps > 0 && !_gameRunning;
        if (_previewButton != null) _previewButton.IsEnabled = selectedOps > 0;
        if (_undoButton != null) _undoButton.IsEnabled = !_gameRunning && _sessions.Any(s => s.IsRollback);
        if (_applyButton != null && _gameRunning)
        {
            ToolTip.SetTip(_applyButton, _runningHint);
            ToolTip.SetShowOnDisabled(_applyButton, true);
        }
        if (_undoButton != null && !_undoButton.IsEnabled && _gameRunning)
        {
            ToolTip.SetTip(_undoButton, _runningHint);
            ToolTip.SetShowOnDisabled(_undoButton, true);
        }
        if (_status.Text.Length == 0 || _selected.Count > 0)
        {
            _status.Text = selectedOps == 0
                ? I18nCore.Tr("勾选左侧操作后可以预览或回档")
                : I18nCore.Tr("已选 {n} 个操作 · {k} 项").Replace("{n}", selectedOps.ToString(CultureInfo.InvariantCulture))
                    .Replace("{k}", selectedBlocks.ToString("N0", CultureInfo.InvariantCulture));
        }
    }

    private int CountSelectedBlocks()
    {
        int n = 0;
        foreach (SessionRecord session in _sessions)
        {
            foreach (WorldOperation op in session.Operations)
                if (_selected.Contains(op.Id)) n += op.ItemCount;
        }
        return n;
    }

    private List<string> SelectedIds()
    {
        var list = new List<string>();
        foreach (SessionRecord session in _sessions)
        {
            foreach (WorldOperation op in session.Operations)
                if (_selected.Contains(op.Id)) list.Add(op.Id);
        }
        return list;
    }

    // ─────────────────────────────── 动作 ───────────────────────────────

    private async Task PreviewPlanAsync()
    {
        List<string> ids = SelectedIds();
        if (ids.Count == 0) return;
        _status.Text = I18nCore.Tr("正在生成预览…");
        try
        {
            RollbackPlan plan = await Task.Run(() => RollbackService.Preview(_gameDir, _worldName, ids, "skip"));
            _status.Text = I18nCore.Tr("预览：方块 {n} 块 · 实体 {e} 个区块 · 玩家数据 {f} 个文件 · 冲突 {c} 处 · 影响 {k} 个区块 · 已是目标状态 {d} 处")
                .Replace("{n}", plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{e}", plan.EntityWrites.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{f}", plan.FileWrites.Count.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{c}", plan.ConflictCount.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{k}", plan.AffectedChunks.ToString("N0", CultureInfo.InvariantCulture))
                .Replace("{d}", plan.AlreadyDone.ToString("N0", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            _status.Text = I18nCore.Tr("预览失败：") + ex.Message;
        }
    }

    private async Task RollbackSelectedAsync()
    {
        List<string> ids = SelectedIds();
        if (ids.Count == 0) return;
        await RollbackAsync(ids, I18nCore.Tr("回档所选"));
    }

    /// <summary>预览 → 冲突对话框 → 确认卡 → 进度 → 完成提示。</summary>
    private async Task RollbackAsync(List<string> ids, string action)
    {
        if (_gameRunning)
        {
            await Dlg.Alert(I18nCore.Tr("游戏运行中"), _runningHint, HostWindow());
            return;
        }
        RollbackPlan plan;
        try
        {
            plan = await Task.Run(() => RollbackService.Preview(_gameDir, _worldName, ids, "skip"));
        }
        catch (Exception ex)
        {
            await Dlg.Alert(I18nCore.Tr("预览失败"), ex.Message, HostWindow());
            return;
        }
        if (!plan.HasWork)
        {
            await Dlg.Alert(I18nCore.Tr("没有可回档的改动"),
                plan.AlreadyDone > 0
                    ? I18nCore.Tr("选中的操作已经是回档后的状态（{n} 处不需要写）。").Replace("{n}", plan.AlreadyDone.ToString(CultureInfo.InvariantCulture))
                    : I18nCore.Tr("选中的操作没有可写入的方块、实体或玩家数据变化。"),
                HostWindow());
            return;
        }

        if (plan.Conflicts.Count > 0)
        {
            var body = UiClass.V(6,
                UiClass.Txt(I18nCore.Tr("有 {n} 处冲突：这些位置在会话之后又被改过。").Replace("{n}", plan.Conflicts.Count.ToString("N0", CultureInfo.InvariantCulture)), 13),
                UiClass.Muted(I18nCore.Tr("跳过冲突格会保留现在世界里的样子；强制写回会按会话结束时的样子覆盖。")),
                UiClass.Muted(I18nCore.Tr("推荐默认跳过，之后可以再单独处理。")));
            int choice = await Dlg.Choose(I18nCore.Tr("发现冲突"), body,
                new[] { I18nCore.Tr("取消"), I18nCore.Tr("强制写回"), I18nCore.Tr("跳过冲突格（默认）") },
                560, HostWindow());
            if (choice == 0 || choice < 0) return;
            if (choice == 1)
            {
                try
                {
                    plan = await Task.Run(() => RollbackService.Preview(_gameDir, _worldName, ids, "force"));
                }
                catch (Exception ex)
                {
                    await Dlg.Alert(I18nCore.Tr("预览失败"), ex.Message, HostWindow());
                    return;
                }
            }
        }

        string conflicts = plan.ConflictMode == "force"
            ? I18nCore.Tr("{n} 处冲突将被强制覆盖").Replace("{n}", plan.Conflicts.Count.ToString("N0", CultureInfo.InvariantCulture))
            : I18nCore.Tr("{n} 处冲突将被跳过").Replace("{n}", plan.Conflicts.Count.ToString("N0", CultureInfo.InvariantCulture));
        var card = UiClass.V(6,
            UiClass.Txt(I18nCore.Tr("将写入 {n} 块，涉及 {k} 个区块。").Replace("{n}", plan.Writes.Count.ToString("N0", CultureInfo.InvariantCulture)).Replace("{k}", plan.AffectedChunks.ToString(CultureInfo.InvariantCulture)), 13),
            plan.EntityWrites.Count > 0 || plan.FileWrites.Count > 0
                ? UiClass.Muted(I18nCore.Tr("另外：实体 {e} 个区块、玩家数据 {f} 个文件。")
                    .Replace("{e}", plan.EntityWrites.Count.ToString(CultureInfo.InvariantCulture))
                    .Replace("{f}", plan.FileWrites.Count.ToString(CultureInfo.InvariantCulture)))
                : null,
            plan.Conflicts.Count > 0 ? UiClass.Muted(conflicts) : null,
            UiClass.Muted(I18nCore.Tr("写入前会自动整档备份；完成后可在时间线里用「撤销上次回滚」恢复。")),
            UiClass.Muted(I18nCore.Tr("玩家数据会影响玩家本人：背包/位置/进度。")));
        if (!await Dlg.Ask(action, card, I18nCore.Tr("开始回档"), I18nCore.Tr("取消"), width: 520, owner: HostWindow())) return;

        var bar = UiClass.Prog(0);
        var line = UiClass.Small(I18nCore.Tr("正在备份…"));
        var panel = Dlg.OpenPanel(I18nCore.Tr("正在回档"), UiClass.V(8, line, bar), 440, HostWindow());
        RollbackApplyResult result;
        try
        {
            result = await Task.Run(() => RollbackService.Apply(_applyInstance, _worldName, plan,
                (msg, done, total) => Dispatcher.UIThread.Post(() =>
                {
                    line.Text = msg;
                    bar.Value = total > 0 ? Math.Clamp(done * 100.0 / total, 0, 100) : 0;
                }), null));
        }
        catch (Exception ex)
        {
            panel.Close();
            await Dlg.Alert(I18nCore.Tr("回档失败"), ex.Message, HostWindow());
            Refresh();
            return;
        }
        panel.Close();
        Refresh();
        if (result.Errors.Count > 0)
        {
            await Dlg.Alert(I18nCore.Tr("回档失败"), string.Join("\n", result.Errors), HostWindow());
            return;
        }
        string summary = I18nCore.Tr("已备份，可在时间线里撤销。\n写入 {n} 块，涉及 {k} 个区块。")
            .Replace("{n}", result.BlocksWritten.ToString("N0", CultureInfo.InvariantCulture))
            .Replace("{k}", result.RegionsTouched.ToString(CultureInfo.InvariantCulture))
            .Replace("\\n", "\n");
        if (result.EntityChunksWritten > 0 || result.FilesWritten > 0)
        {
            summary += "\n" + I18nCore.Tr("实体 {e} 个区块、玩家数据 {f} 个文件。")
                .Replace("{e}", result.EntityChunksWritten.ToString(CultureInfo.InvariantCulture))
                .Replace("{f}", result.FilesWritten.ToString(CultureInfo.InvariantCulture));
        }
        await Dlg.Alert(I18nCore.Tr("回档完成"), summary, HostWindow());
    }

    private async Task UndoLastAsync()
    {
        SessionRecord? last = _sessions.FirstOrDefault(s => s.IsRollback);
        if (last == null)
        {
            await Dlg.Alert(I18nCore.Tr("没有可撤销的回滚"), I18nCore.Tr("时间线里还没有回滚记录。"), HostWindow());
            return;
        }
        SessionRecord? full = await Task.Run(() => RollbackService.Session(_gameDir, _worldName, last.Id));
        List<string> ids = (full ?? last).Operations.Select(o => o.Id).ToList();
        if (ids.Count == 0)
        {
            await Dlg.Alert(I18nCore.Tr("没有可撤销的回滚"), I18nCore.Tr("上一次回滚没有产生可逆的方块变化。"), HostWindow());
            return;
        }
        await RollbackAsync(ids, I18nCore.Tr("撤销上次回滚"));
    }

    private Window? HostWindow() => TopLevel.GetTopLevel(_root) as Window;

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            AppLog.Warn("时光机操作失败: " + ex.Message); // i18n:ignore(日志,不面向用户)
            await Dlg.Alert(I18nCore.Tr("操作失败"), ex.Message, HostWindow());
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

    private static string TimeRange(long startSeconds, long endSeconds)
    {
        if (startSeconds <= 0) return "";
        DateTimeOffset a = DateTimeOffset.FromUnixTimeSeconds(startSeconds).ToLocalTime();
        DateTimeOffset b = endSeconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(endSeconds).ToLocalTime() : a;
        return a.Date == b.Date
            ? a.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + "–" + b.ToString("HH:mm", CultureInfo.InvariantCulture)
            : a.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + " – " + b.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
    }
}
