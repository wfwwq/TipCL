// i18n:ignore-file（任务状态文案都走 I18nCore.Tr，本文件没有裸中文）
//
// tasks.* 的 App 侧落点：Core 的 PluginTasks 管协议与权限，这里把任务真的塞进 TaskStore，
// 让插件任务和下载/安装任务并排显示、共用同一套进度条与取消按钮。
//
// 取消是双向的：
//   · 用户在任务列表点取消 → 行上的 Cancel 动作 → PluginTasks.CancelFromHost → 给插件发 tasks.cancel；
//   · 插件自己调 tasks.cancel → Cancelled 直接把行标成已取消。
// 插件卸载/崩溃时 Core 会调 Finish(..., "插件已退出")，所以这里不需要另写崩溃路径。
using System;
using System.Collections.Generic;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.App.Common.Plugins;

/// <summary>把插件任务接到 <see cref="TaskStore"/>（标题、进度、取消、收尾）。</summary>
public sealed class PluginTaskBackend : IPluginTaskBackend
{
    private readonly PluginTasks _host;

    private readonly object _gate = new();

    /// <summary>taskId → 插件 id（取消时要按插件定向通知；Finish/FailPlugin 后清掉）。</summary>
    private readonly Dictionary<string, string> _plugins = new(StringComparer.Ordinal);

    public PluginTaskBackend(PluginTasks host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public void Start(string plugin, string taskId, string title, string detail, bool indeterminate, long total)
    {
        lock (_gate)
        {
            _plugins[taskId] = plugin;
        }
        TaskRow row = TaskStore.Add(taskId, title);
        // 插件任务从 apply/回调里直接开始，不是排队；没给 detail 时也别显示「排队中…」。
        row.Status = string.IsNullOrEmpty(detail) ? I18nCore.Tr("进行中") : detail;
        row.Indeterminate = indeterminate;
        if (!indeterminate && total > 0)
        {
            row.Progress = 0;
        }
        row.Cancel = () => _host.CancelFromHost(plugin, taskId);
        row.CancelRequested = false;
        TaskStore.Update(row);
    }

    public void Progress(string plugin, string taskId, double? progress, long? done, long? total, string detail)
    {
        TaskRow? row = TaskStore.Get(taskId);
        if (row == null || row.Finished)
        {
            return;
        }
        if (!string.IsNullOrEmpty(detail))
        {
            row.Status = detail;
        }
        if (progress.HasValue)
        {
            row.Progress = Clamp(progress.Value * 100.0);
            row.Indeterminate = false;
        }
        else if (done.HasValue && total.HasValue && total.Value > 0)
        {
            row.Progress = Clamp(done.Value * 100.0 / total.Value);
            row.Indeterminate = false;
        }
        TaskStore.Update(row);
    }

    public void Finish(string plugin, string taskId, bool success, string message)
    {
        lock (_gate)
        {
            _plugins.Remove(taskId);
        }
        TaskRow? row = TaskStore.Get(taskId);
        if (row != null)
        {
            row.CancelRequested = false;
            TaskStore.Finish(row, success, string.IsNullOrEmpty(message) ? null : message);
        }
    }

    public void Cancelled(string plugin, string taskId)
    {
        Finish(plugin, taskId, false, I18nCore.Tr("已取消"));
    }

    public void CancelPending(string plugin, string taskId)
    {
        TaskRow? row = TaskStore.Get(taskId);
        if (row == null || row.Finished)
        {
            return;
        }
        // 插件收尾可能还要几秒（比如正在写回文件）；先让用户看到取消已经送达。
        row.CancelRequested = true;
        row.Status = I18nCore.Tr("取消中…");
        TaskStore.Update(row);
    }

    private static double Clamp(double value)
    {
        return value < 0.0 ? 0.0 : (value > 100.0 ? 100.0 : value);
    }
}
