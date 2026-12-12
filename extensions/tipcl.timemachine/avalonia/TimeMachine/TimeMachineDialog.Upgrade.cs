using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using UIElement = Avalonia.Controls.Control;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.App.Pages.Version.TimeMachine;

internal sealed partial class TimeMachineDialog
{
    private readonly TextBox _sliceMin = UiClass.Input("", "-2048", 76);
    private readonly TextBox _sliceMax = UiClass.Input("", "2047", 76);
    private readonly TextBox _viewDimension = UiClass.Input("", Dimensions.Overworld, 180);
    private readonly TextBox _areaText = UiClass.Input("x1,z1,x2,z2", "", 215);
    private readonly CheckBox _areaEnabled = UiClass.Check(I18nCore.Tr("仅回档选区方块"));
    private readonly ComboBox _viewMode = UiClass.Combo(new[] { I18nCore.Tr("操作前"), I18nCore.Tr("现在"), I18nCore.Tr("回档后") }, I18nCore.Tr("回档后"), 120);
    private readonly TextBlock _cellDetail = UiClass.Small("").Wrap();
    private RollbackVisualPreview? _visual;
    private Task _upgradeWork = Task.CompletedTask;
    private bool _upgradeBusy, _upgradePanelOpen, _syncingChecks;
    private int _timelineRevision, _detailReads;
    private string _selectionStatus = "";
    private readonly HashSet<CheckBox> _selectionChecks = new();
    private readonly HashSet<CheckBox> _pendingSelection = new();
    private readonly List<(Button Button, bool Nested, Func<bool> Enabled)> _upgradeButtons = new();
    private readonly List<UIElement> _upgradeInputs = new();

    private bool CanInteract => !_gate.Closed && !_gate.Busy && !_loading && _pendingSelection.Count == 0 && _detailReads == 0;
    private bool PanelAlive => !_gate.Closed && _upgradePanelOpen;

    private bool TryBeginAction(string action)
    {
        if (!CanInteract || _state.Busy) return false;
        if (_pendingApply != null && action != "recover" && action != "snapshots" && action != "preview" && action != "visual")
            return false;
        return _gate.TryEnter(action);
    }

    private void UpdateUpgradeActions()
    {
        foreach (var entry in _upgradeButtons) entry.Button.IsEnabled = entry.Enabled();
        bool edit = CanInteract;
        _viewMode.IsEnabled = edit;
        _viewDimension.IsEnabled = edit;
        _sliceMin.IsEnabled = edit;
        _sliceMax.IsEnabled = edit;
        _areaEnabled.IsEnabled = edit;
        _areaText.IsEnabled = edit && _areaEnabled.IsChecked == true;
        if (_preview != null) _preview.IsEnabled = edit;
        foreach (UIElement input in _upgradeInputs) input.IsEnabled = PanelAlive && !_upgradeBusy && !_state.Busy;
    }

    private Button UpgradeButton(string text, Func<Task> action, bool panel = false, Func<bool>? enabled = null)
    {
        bool nested = _upgradePanelOpen;
        Button button = UiClass.Btn(text, BtnKind.Soft);
        bool CanRun() => (nested ? PanelAlive && !_upgradeBusy && !_state.Busy : CanInteract)
            && (enabled?.Invoke() ?? true);
        _upgradeButtons.Add((button, nested, CanRun));
        button.Click += async (_, _) =>
        {
            if (!CanRun()) return;
            // Publish the pending task before invoking the delegate: even a synchronous
            // exception or a closing panel must observe and drain this exact action.
            var done = new TaskCompletionSource<bool>();
            if (!panel) _upgradeWork = done.Task;
            if (nested) _upgradeBusy = true;
            UpdateUpgradeActions();
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_gate.Closed && (!nested || PanelAlive))
                    await Dlg.Alert(I18nCore.Tr("时光机"), ex.Message);
            }
            finally
            {
                if (nested) _upgradeBusy = false;
                UpdateActions();
                done.TrySetResult(true);
            }
        };
        return button;
    }

    private static WrapPanel UpgradeRow(params UIElement[] controls)
    {
        var row = new WrapPanel();
        foreach (UIElement control in controls)
        {
            control.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(control);
        }
        return row;
    }

    private void InvalidateVisualPreview()
    {
        bool rendered = _visual != null;
        _visual = null;
        _cellDetail.Text = "";
        if (rendered && _table != null && _preview != null)
        {
            _preview.SetData(_previewOps, _viewDimension.Text, _table, preserveView: true);
            _preview.SetSelected(_selected);
        }
    }

    private UIElement BuildUpgradeBar()
    {
        _viewMode.SelectionChanged += (_, _) => RenderVisual();
        void ViewChanged()
        {
            if (_areaEnabled.IsChecked == true) InvalidateVisualPreview();
            else RenderVisual();
        }
        // Avalonia TextChanged is deferred until rendering. Invalidate synchronously
        // so an older queued edit cannot clear a newly computed preview or area hint.
        _viewDimension.TextChanging += (_, _) => ViewChanged();
        _sliceMin.TextChanging += (_, _) => ViewChanged();
        _sliceMax.TextChanging += (_, _) => ViewChanged();
        _areaText.TextChanging += (_, _) => { if (_areaEnabled.IsChecked == true) InvalidateVisualPreview(); };
        _areaEnabled.IsCheckedChanged += (_, _) => { InvalidateVisualPreview(); UpdateActions(); };
        _preview.PointPicked += (x, z) =>
        {
            if (!CanInteract || _visual == null) return;
            _cellDetail.Text = string.Join("\n", _visual.Cells.Where(c => c.Dimension == _preview.Dimension && c.X == x && c.Z == z)
                .Where(c => int.TryParse(_sliceMin.Text, out int low) && int.TryParse(_sliceMax.Text, out int high) && c.Y >= low && c.Y <= high)
                .OrderByDescending(c => c.Y).Take(8).Select(c => c.Details));
        };
        _preview.AreaPicked += (x1, z1, x2, z2) =>
        {
            if (!CanInteract) return;
            string dimension = _preview.Dimension;
            _areaText.Text = string.Join(",", new[] { x1, z1, x2, z2 }.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            _viewDimension.Text = dimension;
            _areaEnabled.IsChecked = true;
            _cellDetail.Text = I18nCore.Tr("已框选。点击预览检查关联方块；区域回档不包含实体整区块和玩家整文件。");
        };
        return UiClass.V(5,
            UpgradeRow(
                UpgradeButton(I18nCore.Tr("存档点与容量"), ManageSnapshotsAsync, panel: true, enabled: () => !_state.Busy),
                UpgradeButton(I18nCore.Tr("编辑所选操作"), EditOperationsAsync, panel: true,
                    enabled: () => !_state.Busy && _pendingApply == null && TimeMachineKeys.Flatten(_sessions, _selected).Count > 0),
                _viewMode, _viewDimension, UiClass.Small("Y"), _sliceMin, _sliceMax,
                UpgradeButton(I18nCore.Tr("显示结果"), ShowVisualAsync,
                    enabled: () => !_state.Busy && TimeMachineKeys.Flatten(_sessions, _selected).Count > 0)),
            UpgradeRow(_areaEnabled, _areaText, UiClass.Small(I18nCore.Tr("范围 x1,z1,x2,z2 · Shift 拖动框选 · 紫色为冲突")),
                UpgradeButton(I18nCore.Tr("取消选区"), () => { _areaEnabled.IsChecked = false; return Task.CompletedTask; },
                    enabled: () => _areaEnabled.IsChecked == true)),
            new ScrollViewer { Content = _cellDetail, MaxHeight = 110 });
    }

    private static int ReadNumber(TextBox input)
        => int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            ? n : throw new ArgumentException(I18nCore.Tr("坐标必须是整数"));

    private void ValidateView()
    {
        if (string.IsNullOrWhiteSpace(_viewDimension.Text)) throw new ArgumentException(I18nCore.Tr("请选择维度"));
        if (ReadNumber(_sliceMin) > ReadNumber(_sliceMax)) throw new ArgumentException(I18nCore.Tr("最低高度不能大于最高高度"));
    }

    private RollbackArea? ReadArea()
    {
        if (_areaEnabled.IsChecked != true) return null;
        string[] p = (_areaText.Text ?? "").Split(',');
        if (p.Length != 4) throw new ArgumentException(I18nCore.Tr("范围格式：x1,z1,x2,z2"));
        int[] n = p.Select(s => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value : throw new ArgumentException(I18nCore.Tr("坐标必须是整数"))).ToArray();
        var area = new RollbackArea { Dimension = (_viewDimension.Text ?? "").Trim(), MinX = Math.Min(n[0], n[2]), MaxX = Math.Max(n[0], n[2]),
            MinZ = Math.Min(n[1], n[3]), MaxZ = Math.Max(n[1], n[3]), MinY = ReadNumber(_sliceMin), MaxY = ReadNumber(_sliceMax) };
        area.Validate();
        return area;
    }

    private async Task ShowVisualAsync()
    {
        var pairs = TimeMachineKeys.Flatten(_sessions, _selected);
        if (pairs.Count == 0 || !TryBeginAction("visual")) return;
        try
        {
            ValidateView();
            RollbackArea? area = ReadArea();
            var visual = await Task.Run(() => RollbackService.VisualPreview(_gameDir, _worldName, pairs, "skip", area), _gate.Token);
            if (_gate.Closed) return;
            _visual = visual;
            RenderVisual();
            _cellDetail.Text = I18nCore.Tr("当前预览采用跳过冲突；点击地图查看逐格详情。");
            if (visual.Details.Count > 0)
                await UpgradePanel(I18nCore.Tr("实体与玩家数据详情（当前恢复粒度）"),
                    new ScrollViewer { Content = UiClass.Txt(string.Join("\n\n", visual.Details), 12).Wrap(), MaxHeight = 520 }, 760);
        }
        finally { _gate.Exit(); }
    }

    private void RenderVisual()
    {
        if (_visual == null || _table == null || _gate.Closed) return;
        if (!int.TryParse(_sliceMin.Text, out int low) || !int.TryParse(_sliceMax.Text, out int high) || low > high)
        {
            _cellDetail.Text = I18nCore.Tr("请输入有效的高度范围，再点击预览。");
            return;
        }
        _preview.SetVisual(_visual, _viewMode.SelectedIndex, (_viewDimension.Text ?? Dimensions.Overworld).Trim(), low, high, _table);
    }

    private async Task ManageSnapshotsAsync()
    {
        if (!TryBeginAction("snapshots")) return;
        _upgradePanelOpen = true;
        try
        {
            SnapshotStore store = RollbackService.StoreFor(_gameDir, _worldName);
            List<SnapshotManifest> manifests = new();
            ComboBox list = UiClass.Combo();
            TextBox name = UiClass.Input();
            TextBox note = UiClass.Multi(height: 65);
            CheckBox pin = UiClass.Check(I18nCore.Tr("锁定保留（不自动清理）"));
            TextBlock state = UiClass.Small(I18nCore.Tr("未校验")).Wrap();
            TextBlock capacity = UiClass.Small("").Wrap();
            TextBox quota = UiClass.Input("", "", 120);
            _upgradeInputs.AddRange(new UIElement[] { list, name, note, pin, quota });
            bool filling = false;
            bool HasCurrent() => list.SelectedIndex >= 0 && list.SelectedIndex < manifests.Count;
            SnapshotManifest Current() => HasCurrent() ? manifests[list.SelectedIndex]
                : throw new InvalidOperationException(I18nCore.Tr("请先选择存档点"));
            bool Mutable() => _pendingApply == null;
            void Fill()
            {
                if (filling) return;
                if (!HasCurrent())
                {
                    name.Text = note.Text = "";
                    pin.IsChecked = false;
                    state.Text = I18nCore.Tr("请先选择存档点");
                }
                else
                {
                    SnapshotManifest m = Current();
                    name.Text = m.Name; note.Text = m.Note; pin.IsChecked = m.Pinned;
                    state.Text = (m.FullCoverage ? I18nCore.Tr("完整世界快照") : I18nCore.Tr("旧版局部快照"))
                        + " · " + m.Files.Count + " " + I18nCore.Tr("个文件") + " · " + I18nCore.Tr("未校验");
                }
                UpdateUpgradeActions();
            }
            async Task Reload()
            {
                string selected = HasCurrent() ? Current().Id : "";
                var data = await Task.Run(() =>
                {
                    var currentStore = RollbackService.StoreFor(_gameDir, _worldName);
                    var currentManifests = currentStore.ListManifests();
                    var plan = RollbackService.PreviewCleanup(_gameDir, _worldName);
                    long backupBytes = Saves.ListBackups(_instance, _worldName, _version.Length == 0 ? null : _version)
                        .OfType<PyDict>().Sum(item => Py.Int(item.Get("bytes")));
                    return (Store: currentStore, Manifests: currentManifests, Plan: plan, BackupBytes: backupBytes, Limit: currentStore.CapacityLimit());
                }, _gate.Token);
                if (!PanelAlive) return;
                store = data.Store;
                filling = true;
                try
                {
                    manifests = data.Manifests;
                    list.ItemsSource = manifests.Select(m => (m.Pinned ? "★ " : "") + (m.Name.Length > 0 ? m.Name : m.Id)).ToList();
                    list.SelectedIndex = manifests.Count == 0 ? -1 : Math.Max(0, manifests.FindIndex(m => m.Id == selected));
                }
                finally { filling = false; }
                Fill();
                quota.Text = (data.Limit / (1024L * 1024L)).ToString(CultureInfo.InvariantCulture);
                SnapshotRetentionPlan p = data.Plan;
                capacity.Text = I18nCore.Tr("独立 ZIP 备份") + " " + Size(data.BackupBytes) + " · " + I18nCore.Tr("仓库") + " " + Size(p.UsageBytes)
                    + " · " + I18nCore.Tr("对象") + " " + Size(p.ObjectBytes)
                    + " · " + I18nCore.Tr("去重节省") + " " + Size(Math.Max(0, p.LogicalBytes - p.ObjectBytes))
                    + " · " + I18nCore.Tr("锁定对象") + " " + Size(p.PinnedBytes)
                    + "\n" + I18nCore.Tr("预计释放") + " " + Size(p.ReclaimableBytes) + " · " + string.Join(" ", p.Notes);
            }
            list.SelectionChanged += (_, _) => Fill();
            var create = UpgradeButton(I18nCore.Tr("新建命名存档点"), async () =>
            {
                if (!await RecheckAsync() || !PanelAlive) return;
                TextBox title = UiClass.Input("", I18nCore.Tr("新的存档点"), 360);
                if (!await Dlg.Ask(I18nCore.Tr("命名存档点"), UiClass.V(6, UiClass.Small(I18nCore.Tr("创建后默认锁定保留")), title), I18nCore.Tr("创建"), I18nCore.Tr("取消"))) return;
                if (!PanelAlive || !await RecheckAsync() || !PanelAlive) return;
                if (string.IsNullOrWhiteSpace(title.Text)) throw new ArgumentException(I18nCore.Tr("名称不能为空"));
                string checkpointName = title.Text!;
                string createdId = await Task.Run(() => RollbackService.CreateCheckpoint(_gameDir, _worldName, checkpointName));
                if (!PanelAlive) return;
                await Reload();
                if (PanelAlive) list.SelectedIndex = manifests.FindIndex(m => m.Id == createdId);
            }, enabled: () => Mutable() && !_state.Blocked);
            var save = UpgradeButton(I18nCore.Tr("保存名称/备注/锁定"), async () =>
            {
                string id = Current().Id, title = name.Text ?? "", memo = note.Text ?? ""; bool locked = pin.IsChecked == true;
                await Task.Run(() => store.UpdateMetadata(id, title, memo, locked));
                await Reload();
            }, enabled: () => HasCurrent() && Mutable());
            var verify = UpgradeButton(I18nCore.Tr("校验内容"), async () =>
            {
                SnapshotManifest m = Current();
                state.Text = I18nCore.Tr("正在校验…");
                SnapshotVerification check = await Task.Run(() => store.Verify(m), _gate.Token);
                if (!PanelAlive || !HasCurrent() || Current().Id != m.Id) return;
                state.Text = check.Ok ? I18nCore.Tr("内容校验通过") + " · " + DateTime.Now.ToString("HH:mm:ss")
                    : I18nCore.Tr("损坏或缺失：") + string.Join("\n", check.Errors);
            }, enabled: HasCurrent);
            var copy = UpgradeButton(I18nCore.Tr("恢复为独立世界"), async () =>
            {
                string id = Current().Id;
                string path = await Task.Run(() => store.RestoreCopy(id, Path.Combine(_gameDir, "saves")));
                if (PanelAlive) state.Text = I18nCore.Tr("副本已创建，原世界未改动：") + path;
            }, enabled: () => HasCurrent() && Current().FullCoverage && Mutable());
            var restore = UpgradeButton(I18nCore.Tr("还原原世界"), async () =>
            {
                string id = Current().Id;
                if (!await RecheckAsync() || !PanelAlive) return;
                if (!await Dlg.Ask(I18nCore.Tr("还原原世界"), UiClass.Small(I18nCore.Tr("将替换当前世界；写入前会备份，并登记可撤销记录。")).Wrap(), I18nCore.Tr("还原"), I18nCore.Tr("取消"))) return;
                if (!PanelAlive || !await RecheckAsync() || !PanelAlive) return;
                RollbackApplyResult result = await WithProgressAsync(I18nCore.Tr("正在还原"),
                    progress => RollbackService.RestoreSnapshot(_instance, _gameDir, _worldName, id, progress));
                if (!PanelAlive) return;
                await Reload();
                if (!PanelAlive) return;
                if (result.Ok) state.Text = TimeMachineText.ApplySuccess(result);
                else await ShowResultAsync(result, null, "", I18nCore.Tr("还原失败"));
            }, enabled: () => HasCurrent() && Mutable() && !_state.Blocked);
            var delete = UpgradeButton(I18nCore.Tr("删除存档点"), async () =>
            {
                string id = Current().Id;
                if (!await Dlg.Ask(I18nCore.Tr("删除存档点"), UiClass.Small(I18nCore.Tr("只删除这个恢复点，不改动世界；锁定或仍被引用的恢复点会被保护。")).Wrap(), I18nCore.Tr("删除"), I18nCore.Tr("取消"))) return;
                if (!PanelAlive) return;
                await Task.Run(() => RollbackService.DeleteCheckpoint(_gameDir, _worldName, id));
                await Reload();
            }, enabled: () => HasCurrent() && !Current().Pinned && Mutable()
                && !_sessions.Any(s => s.SnapshotId == Current().Id || s.HeadSnapshotId == Current().Id));
            var limit = UpgradeButton(I18nCore.Tr("保存容量上限"), async () =>
            {
                if (!long.TryParse(quota.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long mb) || mb < 0 || mb > long.MaxValue / (1024 * 1024))
                    throw new ArgumentException(I18nCore.Tr("容量必须为非负整数"));
                await Task.Run(() => store.SetCapacityLimit(mb * 1024 * 1024));
                await Reload();
            }, enabled: Mutable);
            var clean = UpgradeButton(I18nCore.Tr("预览并清理"), async () =>
            {
                SnapshotRetentionPlan p = await Task.Run(() => RollbackService.PreviewCleanup(_gameDir, _worldName), _gate.Token);
                if (!PanelAlive) return;
                if (p.Blocked) throw new IOException(string.Join("\n", p.Notes));
                if (p.RemoveSnapshots.Count == 0 && p.ReclaimableBytes == 0)
                {
                    state.Text = I18nCore.Tr("没有可清理的恢复点或内容块。");
                    return;
                }
                string message = I18nCore.Tr("将清理恢复点：") + "\n" + string.Join("\n", p.RemoveSnapshots)
                    + "\n" + I18nCore.Tr("预计释放") + " " + Size(p.ReclaimableBytes) + "\n" + string.Join("\n", p.Notes);
                if (!await Dlg.Ask(I18nCore.Tr("确认清理"), new ScrollViewer { Content = UiClass.Small(message).Wrap(), MaxHeight = 300 }, I18nCore.Tr("清理"), I18nCore.Tr("取消"))) return;
                if (!PanelAlive) return;
                await Task.Run(() => RollbackService.Cleanup(_gameDir, _worldName, p.Token));
                await Reload();
            }, enabled: Mutable);
            await Reload();
            if (!PanelAlive) return;
            await UpgradePanel(I18nCore.Tr("存档点与容量"), UiClass.V(8, create, list, name, note, pin,
                UpgradeRow(save, verify, copy, restore, delete), state, capacity,
                UpgradeRow(UiClass.Small(I18nCore.Tr("容量上限 MiB，0 为不限")), quota, limit, clean)), 800);
        }
        finally { await FinishUpgradePanelAsync(); }
    }

    private async Task FinishUpgradePanelAsync()
    {
        _upgradePanelOpen = false;
        UpdateUpgradeActions();
        try { await _upgradeWork; } catch (Exception) { }
        _upgradeButtons.RemoveAll(b => b.Nested);
        _upgradeInputs.Clear();
        // Refresh before releasing the gate so commands never use the pre-edit timeline.
        try { if (!_gate.Closed) await RefreshAsync(); }
        finally { _gate.Exit(); }
    }

    private Task UpgradePanel(string title, UIElement content, double width)
        => Dlg.Panel(title, content, width, HostWindow());

    private static string Size(long bytes) => (bytes / 1048576d).ToString("0.00", CultureInfo.InvariantCulture) + " MiB";

    private async Task EditOperationsAsync()
    {
        var pairs = TimeMachineKeys.Flatten(_sessions, _selected);
        if (pairs.Count == 0) return;
        if (pairs.Select(p => p.SessionId).Distinct().Count() != 1)
            throw new InvalidOperationException(I18nCore.Tr("编辑合并限同一会话；跨会话仍可一起勾选回档"));
        if (!TryBeginAction("edit")) return;
        _upgradePanelOpen = true;
        bool changed = false, regrouped = false;
        try
        {
            SnapshotStore store = RollbackService.StoreFor(_gameDir, _worldName);
            string sid = pairs[0].SessionId;
            TextBox name = UiClass.Input("", I18nCore.Tr("自定义操作"), 380);
            TextBlock state = UiClass.Small("").Wrap();
            _upgradeInputs.Add(name);
            bool Editable() => !regrouped && _pendingApply == null;
            void Edited(bool structural)
            {
                changed = true;
                regrouped |= structural;
                if (PanelAlive) state.Text = I18nCore.Tr("已保存，关闭面板后时间线将刷新。");
            }
            var rename = UpgradeButton(I18nCore.Tr("重命名"), async () =>
            {
                string title = name.Text ?? "";
                await Task.Run(() => OperationEditing.Rename(store, sid, pairs[0].OperationId, title));
                Edited(false);
            }, enabled: () => Editable() && pairs.Count == 1);
            var merge = UpgradeButton(I18nCore.Tr("合并所选"), async () =>
            {
                string title = name.Text ?? "";
                await Task.Run(() => OperationEditing.Merge(store, sid, pairs.Select(p => p.OperationId), title));
                Edited(true);
            }, enabled: () => Editable() && pairs.Count > 1);
            var split = UpgradeButton(I18nCore.Tr("按地图选区拆分"), async () =>
            {
                RollbackArea area = ReadArea() ?? throw new InvalidOperationException(I18nCore.Tr("请先关闭此面板，在地图上 Shift 拖动框选"));
                await Task.Run(() => OperationEditing.Split(store, sid, pairs[0].OperationId, area));
                Edited(true);
            }, enabled: () => Editable() && pairs.Count == 1 && _areaEnabled.IsChecked == true);
            var reset = UpgradeButton(I18nCore.Tr("恢复本会话原始划分"), async () =>
            {
                if (!await Dlg.Ask(I18nCore.Tr("恢复原始划分"), UiClass.Small(I18nCore.Tr("只删除自定义编辑层，不改世界，也不删除原始变化记录。")), I18nCore.Tr("恢复"), I18nCore.Tr("取消"))) return;
                if (!PanelAlive) return;
                await Task.Run(() => OperationEditing.Reset(store, sid));
                Edited(true);
            }, enabled: () => _pendingApply == null);
            UpdateUpgradeActions();
            await UpgradePanel(I18nCore.Tr("编辑操作"), UiClass.V(8,
                UiClass.Small(I18nCore.Tr("原始记录保留。拆分会检查门、床、双箱关联。")).Wrap(), name,
                UpgradeRow(rename, merge, split), reset, state), 680);
        }
        finally
        {
            _upgradePanelOpen = false;
            try { await _upgradeWork; } catch (Exception) { }
            if (changed) _selected.Clear();
            await FinishUpgradePanelAsync();
        }
    }

    private async Task UndoUpgradeAsync()
    {
        if (!CanInteract) return;
        SessionRecord? session = _sessions.Where(s => s.IsRollback && !s.External)
            .OrderByDescending(s => TimeUnits.ToMs(s.StartedAt)).FirstOrDefault();
        if (session == null) return;
        if (!session.IsSnapshotRestore)
        {
            // Undo applies to the complete rollback, never the user's current map crop.
            await RollbackAsync(session.Operations.Select(o => (session.Id, o.Id)).ToList(), I18nCore.Tr("撤销上次回档"), useArea: false);
            return;
        }
        if (!TryBeginAction("undo")) return;
        try
        {
            if (!await RecheckAsync()) return;
            if (!await Dlg.Ask(I18nCore.Tr("撤销上次回档"), UiClass.Small(I18nCore.Tr("恢复到上次回档之前；完整世界恢复会连同附加文件一起撤销。")).Wrap(), I18nCore.Tr("撤销"), I18nCore.Tr("取消"))) return;
            if (_gate.Closed || !await RecheckAsync()) return;
            var result = await WithProgressAsync(I18nCore.Tr("正在回档"),
                progress => RollbackService.UndoRollback(_instance, _gameDir, _worldName, session.Id, progress: progress));
            await RefreshAsync();
            await ShowResultAsync(result, null, I18nCore.Tr("撤销完成"), I18nCore.Tr("回档失败"));
        }
        finally { _gate.Exit(); }
    }
}
