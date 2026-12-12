using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;
using UiClass = TipCL.Services.Ui;
using PanelStack = TipCL.Services.SPanel;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using UIElement = Avalonia.Controls.Control;
using PanelStack = Avalonia.Controls.StackPanel;
#endif
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;

#if NETFRAMEWORK
namespace TipCL.Pages.Version.TimeMachine;
public sealed partial class TimeMachineDialog
#else
namespace TipCL.App.Pages.Version.TimeMachine;
internal sealed partial class TimeMachineDialog
#endif
{
    private bool _simpleMode, _simpleChoosing, _simpleLoaded, _simpleUndoDismissed;
    private int _simpleLimit = 6;
    private string _simpleMessage = "", _simpleFailure = "", _simpleLoadError = "", _simpleWorking = "", _simpleUndoId = "";
    private SimpleSaveList _simpleSaves = new SimpleSaveList();
    private UIElement? _advancedView, _simpleView, _simpleHome, _simpleHistory, _simpleRecovery, _simpleProgress;
    private Button? _simpleModeButton, _advancedModeButton, _simpleSave, _simpleBrowse, _simpleBack, _simpleMore;
    private Button? _simpleRetry, _simpleDetails, _simpleUndo, _simpleRecoverButton;
    private TextBlock? _simpleStatus, _simpleLatest, _simpleEmpty, _simpleProgressText;
    private PanelStack? _simpleRows;
    private readonly List<Button> _simpleRestoreButtons = new List<Button>();

    private static void SimpleVisible(UIElement? control, bool visible)
    {
        if (control == null) return;
#if NETFRAMEWORK
        control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
#else
        control.IsVisible = visible;
#endif
    }

    private Button SimpleButton(string name, string title, BtnKind kind, Func<Task> work)
    {
        Button button = UiClass.Btn(title, kind);
        button.Name = name;
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled || _gate.Closed) return;
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (_gate.Closed) return;
                _simpleFailure = ex.Message;
                _simpleMessage = I18nCore.Tr("这次没有完成，请查看原因后再试。");
                UpdateSimpleActions();
            }
        };
        return button;
    }

    private static TextBlock SimpleText(string text, double size = 14, bool bold = false, string color = "B.Ink")
        => UiClass.Txt(text, size, bold, color);

    private Button SimpleBigButton(string name, string title, string hint, BtnKind kind, Func<Task> work)
    {
        Button button = SimpleButton(name, title, kind, work);
        string color = kind == BtnKind.Primary ? "B.OnAccentStrong" : "B.Ink";
        button.Content = UiClass.V(6, SimpleText(title, 22, true, color).Wrap(), SimpleText(hint, 13, false, color).Wrap());
        button.Padding = new Thickness(24, 18, 24, 18);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 96;
        return button;
    }

    private UIElement BuildModeShell(UIElement advanced)
    {
        _advancedView = advanced;
        _simpleMode = SimpleTimeMachine.ReadSimple();
        _simpleModeButton = SimpleButton("TmModeSimple", I18nCore.Tr("极简"), BtnKind.Soft, () => SetSimpleModeAsync(true));
        _advancedModeButton = SimpleButton("TmModeAdvanced", I18nCore.Tr("高级"), BtnKind.Ghost, () => SetSimpleModeAsync(false));
        var switcher = UiClass.H(6, _simpleModeButton, _advancedModeButton);
        switcher.HorizontalAlignment = HorizontalAlignment.Right;

        _simpleStatus = SimpleText(I18nCore.Tr("正在查看保存记录…"), 14).Wrap();
        _simpleLatest = UiClass.Small("").Wrap();
        _simpleSave = SimpleBigButton("TmSimpleSave", I18nCore.Tr("保存现在"),
            I18nCore.Tr("把现在的世界留一份，之后随时能回来。"), BtnKind.Primary, SimpleSaveAsync);
        _simpleBrowse = SimpleBigButton("TmSimpleBrowse", I18nCore.Tr("回到以前"),
            I18nCore.Tr("选一个时间，把世界恢复到那时。"), BtnKind.Normal, () =>
            {
                if (!CanInteract) return Task.CompletedTask;
                _simpleChoosing = true;
                RebuildSimplePoints();
                UpdateSimpleActions();
                return Task.CompletedTask;
            });
        _simpleHome = UiClass.V(12, _simpleSave, _simpleBrowse, _simpleLatest);

        _simpleBack = SimpleButton("TmSimpleBack", I18nCore.Tr("返回"), BtnKind.Ghost, () =>
        {
            if (CanInteract) { _simpleChoosing = false; UpdateSimpleActions(); }
            return Task.CompletedTask;
        });
        _simpleRows = UiClass.V(8);
        _simpleEmpty = SimpleText("", 14).Wrap();
        _simpleMore = SimpleButton("TmSimpleMore", I18nCore.Tr("更早的记录"), BtnKind.Ghost, () =>
        {
            if (CanInteract) { _simpleLimit += 6; RebuildSimplePoints(); UpdateSimpleActions(); }
            return Task.CompletedTask;
        });
        _simpleHistory = UiClass.V(12, _simpleBack, SimpleText(I18nCore.Tr("想回到哪个时候？"), 22, true).Wrap(),
            UiClass.Small(I18nCore.Tr("点一个时间，确认后再恢复。")).Wrap(),
            _simpleEmpty, new ScrollViewer { Content = _simpleRows, MaxHeight = 330 }, _simpleMore);

        _simpleUndo = SimpleButton("TmSimpleUndo", I18nCore.Tr("撤销这次恢复"), BtnKind.Soft, SimpleUndoAsync);
        _simpleRetry = SimpleButton("TmSimpleRetry", I18nCore.Tr("重新查看"), BtnKind.Ghost, async () =>
        {
            if (!CanInteract) return;
            _simpleFailure = ""; _simpleMessage = "";
            await RefreshAsync();
        });
        _simpleDetails = SimpleButton("TmSimpleDetails", I18nCore.Tr("查看原因"), BtnKind.Ghost, async () =>
        {
            if (!TryBeginAction("preview")) return;
            try { await SimpleAlertAsync(I18nCore.Tr("没有完成的原因"),
                _simpleFailure.Length > 0 ? _simpleFailure : _simpleLoadError.Length > 0 ? _simpleLoadError : _loadError); }
            finally { _gate.Exit(); }
        });
        _simpleRecoverButton = SimpleButton("TmSimpleRecover", I18nCore.Tr("继续修复"), BtnKind.Primary, SimpleRecoverAsync);
        _simpleRecovery = UiClass.Pane(UiClass.V(10,
            SimpleText(I18nCore.Tr("上次恢复还没完成"), 16, true).Wrap(),
            UiClass.Small(I18nCore.Tr("先点“继续修复”，完成后再保存或恢复。")).Wrap(), _simpleRecoverButton), "B.WarnSoft", 10, 16);
        _simpleProgressText = SimpleText("", 14, true).Wrap();
        var bar = UiClass.Prog(0);
        bar.IsIndeterminate = true;
        _simpleProgress = UiClass.V(10, _simpleProgressText, bar);
        var simple = UiClass.V(18,
            UiClass.V(6, SimpleText(_worldName, 14, false, "B.InkMuted").Wrap(),
                SimpleText(I18nCore.Tr("安心玩，随时回到以前。"), 28, true).Wrap()),
            _simpleStatus, _simpleRecovery, _simpleProgress, _simpleHome, _simpleHistory,
            UpgradeRow(_simpleUndo, _simpleRetry, _simpleDetails));
        simple.MaxWidth = 640;
        simple.Margin = new Thickness(8, 12, 8, 18);
        simple.HorizontalAlignment = HorizontalAlignment.Stretch;
        _simpleView = simple;
        simple.Name = "TmSimpleView";
#if NETFRAMEWORK
        if (advanced is FrameworkElement advancedElement) advancedElement.Name = "TmAdvancedView";
#else
        advanced.Name = "TmAdvancedView";
#endif
        UpdateSimpleActions();
        return UiClass.V(8, switcher, simple, advanced);
    }

    private Task SetSimpleModeAsync(bool simple)
    {
        if (!CanInteract || _simpleWorking.Length > 0) return Task.CompletedTask;
        SimpleTimeMachine.WriteSimple(simple);
        _simpleMode = simple;
        _simpleChoosing = false;
        UpdateSimpleActions();
        return Task.CompletedTask;
    }

    private void ApplySimpleLoad(SimpleSaveList list, string error)
    {
        _simpleSaves = list;
        _simpleLoadError = error;
        _simpleLoaded = true;
        if (!_simpleUndoDismissed) _simpleUndoId = list.UndoSessionId;
        RebuildSimplePoints();
    }

    private void RebuildSimplePoints()
    {
        if (_simpleRows == null) return;
        _simpleRows.Children.Clear();
        _simpleRestoreButtons.Clear();
        foreach (SimpleSavePoint point in _simpleSaves.Points.Take(_simpleLimit))
        {
            string time = SimpleTimeMachine.TimeLabel(point.CreatedAt, DateTimeOffset.Now);
            Button row = SimpleButton("TmSimpleRestore_" + _simpleRestoreButtons.Count, time, BtnKind.Normal, () => SimpleRestoreAsync(point));
            row.Tag = point.Id;
            var title = SimpleText(time, 17, true).Wrap();
            string caption = point.Kind;
            if (point.Name.Length > 0) caption += " · " + point.Name;
            row.Content = UiClass.V(4, title, UiClass.Small(caption).Wrap());
            row.Padding = new Thickness(16, 12, 16, 12);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            _simpleRows.Children.Add(row);
            _simpleRestoreButtons.Add(row);
        }
        if (_simpleEmpty != null)
            _simpleEmpty.Text = _simpleSaves.UnavailableCount > 0
                ? I18nCore.Tr("这里还没有完整保存。旧版或不完整的记录可在高级模式查看。")
                : I18nCore.Tr("还没有保存过。点“返回”，先保存现在吧。");
        SimpleVisible(_simpleEmpty, _simpleSaves.Points.Count == 0);
    }

    private void UpdateSimpleActions()
    {
        if (_simpleView == null) return;
        bool idle = CanInteract && _simpleWorking.Length == 0;
        bool writable = idle && _simpleLoaded && !_state.Blocked && !_state.Busy && _pendingApply == null;
        SimpleVisible(_simpleView, _simpleMode);
        SimpleVisible(_advancedView, !_simpleMode);
        _simpleModeButton!.IsEnabled = idle && !_simpleMode;
        _advancedModeButton!.IsEnabled = idle && _simpleMode;
        _simpleSave!.IsEnabled = writable;
        _simpleBrowse!.IsEnabled = idle && _simpleLoaded && _pendingApply == null;
        _simpleBack!.IsEnabled = idle;
        _simpleMore!.IsEnabled = idle;
        _simpleRetry!.IsEnabled = idle && !_state.Busy;
        _simpleDetails!.IsEnabled = idle;
        _simpleUndo!.IsEnabled = writable && _simpleUndoId.Length > 0;
        _simpleRecoverButton!.IsEnabled = idle && !_state.Blocked && !_state.Busy && _pendingApply != null;
        foreach (Button row in _simpleRestoreButtons) row.IsEnabled = writable && _simpleLoadError.Length == 0;

        SimpleVisible(_simpleHome, !_simpleChoosing && _simpleWorking.Length == 0 && _pendingApply == null);
        SimpleVisible(_simpleHistory, _simpleChoosing && _simpleWorking.Length == 0 && _pendingApply == null);
        SimpleVisible(_simpleRecovery, _pendingApply != null && _simpleWorking.Length == 0);
        SimpleVisible(_simpleProgress, _simpleWorking.Length > 0);
        SimpleVisible(_simpleUndo, _simpleUndoId.Length > 0 && _simpleWorking.Length == 0 && _pendingApply == null);
        SimpleVisible(_simpleMore, _simpleSaves.Points.Count > _simpleLimit);
        bool failed = _simpleFailure.Length > 0 || _simpleLoadError.Length > 0 || _loadError.Length > 0;
        SimpleVisible(_simpleDetails, failed);
        SimpleVisible(_simpleRetry, _state.Blocked || failed);
        _simpleProgressText!.Text = _simpleWorking;
        _simpleStatus!.Text = _simpleWorking.Length > 0 ? I18nCore.Tr("请稍等，完成前不要启动游戏。")
            : _state.GameRunning || _state.InUse ? I18nCore.Tr("先退出游戏，再保存或恢复。")
            : _state.IdUnsafe ? I18nCore.Tr("这个世界的记录需要检查，请到高级模式处理。")
            : _pendingApply != null ? I18nCore.Tr("先完成上次恢复，就可以继续使用。")
            : _state.Busy ? I18nCore.Tr("正在整理这个世界，完成后就能操作。")
            : _loading || !_simpleLoaded ? I18nCore.Tr("正在查看保存记录…")
            : _simpleFailure.Length > 0 ? I18nCore.Tr("这次没有完成，请查看原因后再试。")
            : _simpleLoadError.Length > 0 || _loadError.Length > 0 ? I18nCore.Tr("保存记录暂时读不出来，请重新查看。")
            : _simpleMessage.Length > 0 ? _simpleMessage
            : I18nCore.Tr("保存一份现在，回错了也能撤销。");
        _simpleLatest!.Text = _simpleSaves.Points.Count > 0
            ? I18nCore.Tr("最近保存：{time}").Replace("{time}", SimpleTimeMachine.TimeLabel(_simpleSaves.Points[0].CreatedAt, DateTimeOffset.Now))
            : I18nCore.Tr("还没有保存记录，先点“保存现在”。");
    }

    private Task<bool> SimpleConfirmAsync(string title, string message, string ok)
    {
#if NETFRAMEWORK
        return Dlg.Ask(title, SimpleText(message, 14).Wrap(), ok, I18nCore.Tr("取消"), width: 480);
#else
        return Dlg.Ask(title, SimpleText(message, 14).Wrap(), ok, I18nCore.Tr("取消"), width: 480, owner: HostWindow());
#endif
    }

    private Task SimpleAlertAsync(string title, string message)
    {
#if NETFRAMEWORK
        return Dlg.Alert(title, message);
#else
        return Dlg.Alert(title, message, HostWindow());
#endif
    }

    private void StartSimpleWork(string message)
    {
        _simpleFailure = ""; _simpleMessage = ""; _simpleWorking = message;
        UpdateSimpleActions();
    }

    private void FinishSimpleWork()
    {
        _simpleWorking = "";
        _gate.Exit();
        UpdateSimpleActions();
    }

    private async Task SimpleSaveAsync()
    {
        if (!TryBeginAction("simple-save")) return;
        try
        {
            if (!await RecheckAsync()) return;
            StartSimpleWork(I18nCore.Tr("正在保存现在…"));
            string name = SimpleTimeMachine.AutomaticName(DateTimeOffset.Now);
            await Task.Run(() => RollbackService.CreateCheckpoint(_gameDir, _worldName, name));
            if (_gate.Closed) return;
            _simpleChoosing = false;
            _simpleMessage = I18nCore.Tr("已保存，可以放心继续玩。");
            await RefreshAsync();
        }
        finally { FinishSimpleWork(); }
    }

    private async Task SimpleRestoreAsync(SimpleSavePoint point)
    {
        if (!TryBeginAction("simple-restore")) return;
        try
        {
            if (!await RecheckAsync()) return;
            string when = SimpleTimeMachine.TimeLabel(point.CreatedAt, DateTimeOffset.Now);
            string text = I18nCore.Tr("世界和背包将回到 {time}。现在的进度会先备份，回错了也能撤销。").Replace("{time}", when);
            if (!await SimpleConfirmAsync(I18nCore.Tr("回到这个时间？"), text, I18nCore.Tr("确认恢复"))) return;
            if (_gate.Closed || !await RecheckAsync()) return;
            StartSimpleWork(I18nCore.Tr("正在回到以前…"));
            var result = await Task.Run(() => SimpleTimeMachine.Restore(_instance, _gameDir, _worldName, point.Id));
            if (_gate.Closed) return;
            if (result.Ok)
            {
                _simpleUndoDismissed = result.UndoSessionId.Length == 0;
                _simpleUndoId = result.UndoSessionId;
                _simpleChoosing = false;
                _simpleMessage = I18nCore.Tr("已恢复，可以进入游戏了。");
            }
            else _simpleFailure = TimeMachineText.ApplyFailure(result, null);
            await RefreshAsync();
        }
        finally { FinishSimpleWork(); }
    }

    private async Task SimpleUndoAsync()
    {
        string id = _simpleUndoId;
        if (id.Length == 0 || !TryBeginAction("simple-undo")) return;
        try
        {
            if (!await RecheckAsync()) return;
            if (!await SimpleConfirmAsync(I18nCore.Tr("撤销这次恢复？"), I18nCore.Tr("世界会回到恢复之前，刚才恢复后的改动也会被撤掉。"), I18nCore.Tr("确认撤销"))) return;
            if (_gate.Closed || !await RecheckAsync()) return;
            StartSimpleWork(I18nCore.Tr("正在撤销这次恢复…"));
            var result = await Task.Run(() => RollbackService.UndoRollback(_instance, _gameDir, _worldName, id));
            if (_gate.Closed) return;
            if (result.Ok)
            {
                _simpleUndoId = ""; _simpleUndoDismissed = true;
                _simpleMessage = I18nCore.Tr("已撤销，回到恢复之前了。");
                _simpleChoosing = false;
            }
            else _simpleFailure = TimeMachineText.ApplyFailure(result, null);
            await RefreshAsync();
        }
        finally { FinishSimpleWork(); }
    }

    private async Task SimpleRecoverAsync()
    {
        if (!TryBeginAction("recover")) return;
        try
        {
            if (!await RecheckAsync(allowPending: true)) return;
            StartSimpleWork(I18nCore.Tr("正在继续修复…"));
            var result = await Task.Run(() => RollbackService.RecoverPendingApply(_instance, _gameDir, _worldName));
            if (_gate.Closed) return;
            if (result.Ok) _simpleMessage = I18nCore.Tr("已修复，可以继续使用了。");
            else _simpleFailure = TimeMachineText.ApplyFailure(result, null);
            await RefreshAsync();
        }
        finally { FinishSimpleWork(); }
    }
}
