#nullable enable
using System;
using System.Threading.Tasks;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using Kit = TipCL.App.Ui.Ui;
#endif

namespace TipCL.ExtensionUi;

/// <summary>One settings row. Choosing a draft never edits the active graph, and
/// committing it never calls the legacy settings form's Save or rebuilds the page.</summary>
internal sealed class BundlePicker : Border
{
    private static string Tr(string key) =>
#if NETFRAMEWORK
        I18n.L(key);
#else
        I18nCore.Tr(key);
#endif

    private readonly CompositionHost _host;
    private readonly Func<string, string, Task<bool>> _confirm;
    private readonly Func<string, Task> _copyToClipboard;
    private readonly Func<Task<string?>> _pickFile;
    private readonly string[] _ids = { "default", "minimal", "replacement" };
    private readonly string[] _titles = { Tr("默认方案"), Tr("轻量方案"), Tr("替换示例") };
    private readonly string[] _details =
    {
        Tr("保留原有页面、新闻来源和搜索策略。"),
        Tr("快速主页，新闻只读本地缓存。"),
        Tr("轻量方案加下载来源引导、Modrinth 搜索、串行传输和实例排序。")
    };
    private readonly ComboBox _draft;
    private readonly Button _apply;
    private readonly Button _reset;
    private readonly Button _copy;
    private readonly Button _import;
    private readonly TextBlock _status;
    private bool _attached;
    private bool _busy;
    private bool _copying;
    private int _active = -1;

    internal BundlePicker() : this(CompositionHost.Current, (title, text) =>
        Dlg.Confirm(title, text, Tr("应用方案"))) { }

    internal BundlePicker(CompositionHost host, Func<string, string, Task<bool>> confirm, Func<string, Task>? copy = null,
        Func<Task<string?>>? pickFile = null)
    {
        _host = host;
        _confirm = confirm;
        _copyToClipboard = copy ?? CopyToClipboard;
        _pickFile = pickFile ?? PickProfileFile;
        Name = "CompositionProfilePicker";
        _draft = Kit.Combo(_titles, width: 162);
        _draft.Name = "CompositionProfileDraft";
        AutomationProperties.SetName(_draft, Tr("组合方案"));
        _apply = Kit.Btn(Tr("应用方案"), BtnKind.Soft, async (_, _) => await ApplyAsync(_draft.SelectedIndex));
        _apply.Name = "ApplyCompositionProfile";
        _reset = Kit.Btn(Tr("恢复默认方案"), BtnKind.Chip, async (_, _) => await ApplyAsync(0));
        _reset.Name = "RestoreCompositionProfile";
        _copy = Kit.Btn(Tr("复制当前方案"), BtnKind.Chip, async (_, _) => await CopyAsync());
        _copy.Name = "CopyCompositionProfile";
        _import = Kit.Btn(Tr("导入方案…"), BtnKind.Chip, async (_, _) => await ImportAsync());
        _import.Name = "ImportCompositionProfile";
        AutomationProperties.SetName(_import, Tr("导入方案…"));
        _status = Kit.Small("");
        _status.Name = "CompositionProfileStatus";
        _status.TextWrapping = TextWrapping.Wrap;
        var row = new WrapPanel();
        _draft.Margin = _apply.Margin = _reset.Margin = _copy.Margin = _import.Margin = new Thickness(0, 0, 6, 4);
        row.Children.Add(_draft);
        row.Children.Add(_apply);
        row.Children.Add(_reset);
        row.Children.Add(_copy);
        row.Children.Add(_import);
        Child = Kit.V(2, row, _status);
        _draft.SelectionChanged += (_, _) => UpdateActions();
#if NETFRAMEWORK
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
#else
        AttachedToVisualTree += (_, _) => Attach();
        DetachedFromVisualTree += (_, _) => Detach();
#endif
        Refresh();
    }

    private void Attach()
    {
        _attached = true;
        _host.Changed -= Changed;
        _host.Changed += Changed;
        Refresh();
    }

    private void Detach()
    {
        _attached = false;
        _host.Changed -= Changed;
        UpdateActions();
    }

    private void Changed(string _)
    {
        void Render() { if (_attached && !_busy) Refresh(); }
#if NETFRAMEWORK
        if (Dispatcher.CheckAccess()) Render();
        else Dispatcher.BeginInvoke((Action)Render);
#else
        if (Dispatcher.UIThread.CheckAccess()) Render();
        else Dispatcher.UIThread.Post(Render);
#endif
    }

    private void UpdateActions()
    {
        _apply.IsEnabled = !_busy && _draft.IsEnabled && _draft.SelectedIndex >= 0 && _draft.SelectedIndex != _active;
        _reset.IsEnabled = !_busy && _draft.IsEnabled && _active != 0;
        _copy.IsEnabled = _attached && !_busy && !_copying && !_host.SafeMode;
        _import.IsEnabled = _attached && !_busy && !_copying && !_host.SafeMode;
    }

    private void Refresh(string? message = null, bool keepDraft = false)
    {
        try
        {
            string current = BundleProfiles.Active(_host);
            _active = Array.IndexOf(_ids, current);
            if (!keepDraft) _draft.SelectedIndex = _active;
            _draft.IsEnabled = !_host.SafeMode && !_busy;
            string status = current switch
            {
                "safe" => Tr("安全模式：仅使用内置默认项，不写入组合配置。"),
                "pending" => Tr("部分组件暂不可用，已回退到内置实现。"),
                _ => Tr("当前方案：") + (_active < 0 ? Tr("自定义组合") : _titles[_active])
            };
            _status.Text = keepDraft && message != null ? status + " · " + message : message ?? status;
        }
        catch (Exception)
        {
            _draft.IsEnabled = false;
            _status.Text = Tr("组合资源未通过校验，暂不可切换。");
        }
        UpdateActions();
    }

    private Task CopyToClipboard(string text)
    {
#if NETFRAMEWORK
        Clipboard.SetText(text);
        return Task.CompletedTask;
#else
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException();
        return clipboard.SetTextAsync(text);
#endif
    }

    private async Task CopyAsync()
    {
        if (!_copy.IsEnabled) return;
        _copying = true;
        UpdateActions();
        string note;
        try
        {
            await _copyToClipboard(_host.ExportJson());
            note = Tr("已复制");
        }
        catch (Exception)
        {
            note = Tr("复制失败");
        }
        finally
        {
            _copying = false;
            UpdateActions();
        }
        if (_attached) Refresh(note, keepDraft: true);
    }

    private Task<string?> PickProfileFile()
    {
#if NETFRAMEWORK
        return Task.FromResult(Dlg.PickFile("组合方案 (*.json)|*.json", Tr("导入组合方案")));
#else
        return Dlg.PickFile(Tr("导入组合方案"), "*.json");
#endif
    }

    private async Task ImportAsync()
    {
        if (!_attached || _busy || _copying || _host.SafeMode) return;
        string? file;
        try { file = await _pickFile(); }
        catch (Exception) { file = null; }
        if (string.IsNullOrEmpty(file) || !_attached) return;
        _busy = true;
        UpdateActions();
        string note;
        try
        {
            BundleProfiles.Import(_host, file);
            note = Tr("已导入方案");
        }
        catch (Exception)
        {
            note = Tr("导入失败：不是有效的组合方案文件");
        }
        finally
        {
            _busy = false;
        }
        if (_attached) Refresh(note);
    }

    private async Task ApplyAsync(int index)
    {
        if (!_attached || _busy || !_draft.IsEnabled || index < 0 || index >= _ids.Length || _active == index) return;
        long generation = _host.Generation;
        _busy = true;
        _draft.IsEnabled = false;
        UpdateActions();
        string? note = null;
        try
        {
            string detail = _titles[index] + "\n" + _details[index] + "\n\n" +
                Tr("将替换当前页面与服务选择。不会安装扩展、授予权限或删除原有设置。");
            if (!await _confirm(Tr("切换组合方案？"), detail) || !_attached) return;
            if (_host.Generation != generation)
            {
                note = Tr("方案切换期间组件发生变化，请重新选择。");
                return;
            }
            BundleProfiles.Apply(_host, _ids[index]);
        }
        catch (Exception)
        {
            note = Tr("组合方案未更改。请等待任务结束，检查配置文件或重新打开启动器。");
        }
        finally
        {
            _busy = false;
            Refresh(note);
        }
    }
}
