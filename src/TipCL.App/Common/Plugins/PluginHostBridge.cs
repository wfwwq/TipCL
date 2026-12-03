// i18n:ignore-file（事件桥的日志文案）
// 插件宿主 API 的 App 侧接线：把「启动器里真实发生的事」喂进插件事件总线，
// 并把 launcher / ui 两个后端注入 Core 的 PluginHostApi。
//
// 事件源（都是 Linux 侧已有的、真实发生的点，不是编出来的）：
//   · 任务进度     —— TaskStore 的 Added / Updated（Finished 由 row.Finished 判一次）
//   · 实例增删     —— IApi 的 ui_changed 事件里做一次实例名快照比对（只报真正的增删）
//   · 游戏启动/退出 —— InProcessApi 的 game_started / game_exited / crash
//   · 插件启停     —— App 门面 PluginRuntime.Changed → plugins.changed
//   · 主题变化     —— ThemeService.VisualsChanged → theme.changed
//   · 启动完成     —— LoadEnabled 拉完启动插件 → AnnounceAppReady() → app.ready（一次）
//
// 所有推送都走一条后台线程 + 有界队列：TaskStore 的事件是在 UI 线程上触发的，
// 直接在 UI 线程里往 node 子进程的 stdin 写会卡界面；队列满时丢弃（插件事件是尽力而为的）。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Common.Plugins;

/// <summary>插件事件桥 + 后端注入。启动时调用一次 <see cref="Init"/>。</summary>
public static class PluginHostBridge
{
    /// <summary>队列上限：任务进度在压测里能刷到每秒几十条，512 条足够而且不会攒出内存。</summary>
    public const int QueueMax = 512;

    private sealed class Queued
    {
        public string Topic = "";
        public object? Data;
        public IList<string>? Only;
    }

    private static readonly object Gate = new();

    private static BlockingCollection<Queued>? _queue;

    private static bool _installed;

    /// <summary>上一次看到的实例名（ui_changed 时用来算增删）。</summary>
    private static HashSet<string>? _instances;

    private static readonly HashSet<string> FinishedTasks = new(StringComparer.Ordinal);

    /// <summary>app.ready 只广播一次（句柄 0/1）。延迟到插件加载完再发，见 <see cref="AnnounceAppReady"/>。</summary>
    private static int _appReady;

    /// <summary>测试用出口：不为空时事件只交给它（不进队列、不碰插件宿主）。</summary>
    internal static Action<string, object?, IList<string>?>? Sink;

    /// <summary>注入 launcher / ui 后端并挂上事件源。重复调用只生效一次。</summary>
    public static void Init()
    {
        lock (Gate)
        {
            if (_installed)
            {
                return;
            }
            _installed = true;
            try
            {
                PluginFacade.Host.Runtime.Api.Launcher = new PluginLauncherBackend(InProcessApi.Instance);
                PluginFacade.Host.Runtime.Api.Ui = new PluginUiBackend();
                // tasks.* 真的落到任务列表：插件任务和下载/安装任务并排显示，取消按钮走同一条行内动作。
                PluginFacade.Host.Runtime.Api.Tasks.Backend = new PluginTaskBackend(PluginFacade.Host.Runtime.Api.Tasks);
                // host.hello 的 theme：宿主启动时的初始视图用当前主题（此后由 theme.changed 更新）
                PluginFacade.Host.Runtime.HelloTheme = () => PyDict.Of(
                    "mode", TipCL.App.Ui.Ui.IsDark ? "dark" : "light",
                    "colors", PyDict.Of("accent", ThemeService.CurrentColor));
                // 插件 AI 会话的工具后端：与 AI 页同一套 IApi；写操作确认由 PluginHostApi 走 Ui.Confirm。
                PluginFacade.Host.Runtime.Api.Sessions.RunnerFactory = () => new ToolRunner(new PluginApiToolBackend())
                {
                    Instance = Py.S(Instances.EffectiveDefault()),
                    Log = line => AppLog.Info("插件 AI 会话：" + line),
                };
            }
            catch (Exception ex)
            {
                AppLog.Warn("插件宿主 API 注入失败: " + ex.Message);
            }
            StartPump();
            SubscribeSources();
            SeedInstances();
        }
    }

    /// <summary>
    /// UI 起来后广播一次 <c>app.ready {version, home}</c>（契约 §1.4，公开主题，不要权限）。
    ///
    /// 为什么不放在 <see cref="Init"/> 里直接发：Init 在窗口还没建、插件一个都没加载时就跑了，
    /// 那时候 Publish 出去没人订阅，等于没发。真正的调用点是 App 门面 LoadEnabled 把启动时
    /// 该跑的插件拉起来之后（App.axaml.cs 建完主窗口才调它）。重复调用只有第一次生效。
    /// </summary>
    public static void AnnounceAppReady()
    {
        if (Interlocked.Exchange(ref _appReady, 1) != 0)
        {
            return;
        }
        Publish("app.ready", PyDict.Of(
            "version", TipCL.Core.Launcher.AppInfo.APP_VERSION,
            "home", PluginFacade.Host.Dirs.Home));
    }

    /// <summary>用例复位「只广播一次」的句柄（生产不调用）。</summary>
    internal static void ResetAppReadyForTests() => Interlocked.Exchange(ref _appReady, 0);

    /// <summary>把一条事件排进推送队列（任何线程都可以调）。</summary>
    public static void Publish(string topic, object? data, IList<string>? only = null)
    {
        if (Sink is { } sink)
        {
            sink(topic, data, only);
            return;
        }
        BlockingCollection<Queued>? q = _queue;
        if (q == null || q.IsAddingCompleted)
        {
            return;
        }
        try
        {
            q.TryAdd(new Queued { Topic = topic, Data = data, Only = only });
        }
        catch (Exception)
        {
            // 队列已关闭（进程退出中）/ 满：插件事件是尽力而为的，丢掉不报错
        }
    }

    /// <summary>高频事件（game.log）先问一句有没有订阅者，再决定要不要入队。</summary>
    public static void PublishIfAny(string topic, object? data)
    {
        try
        {
            if (PluginFacade.Host.AnySubscriber(topic))
            {
                Publish(topic, data);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void StartPump()
    {
        BlockingCollection<Queued> q = new BlockingCollection<Queued>(new ConcurrentQueue<Queued>(), QueueMax);
        _queue = q;
        Thread t = new Thread(() =>
        {
            try
            {
                foreach (Queued item in q.GetConsumingEnumerable())
                {
                    try
                    {
                        PluginFacade.Host.Publish(item.Topic, item.Data ?? new PyDict(), item.Only);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
        })
        {
            IsBackground = true,
            Name = "plugin-event-pump",
        };
        t.Start();
    }

    private static void SubscribeSources()
    {
        InProcessApi.Instance.BridgeEvent += OnApiEvent;
        TaskStore.Added += OnTaskAdded;
        TaskStore.Updated += OnTaskUpdated;
        PluginFacade.Changed += OnPluginChanged;
        ThemeService.VisualsChanged += OnThemeChanged;
    }

    private static void SeedInstances()
    {
        try
        {
            _instances = new HashSet<string>(Instances.ListInstances().Select(Py.S), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            _instances = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    // ───────────────────────────── 事件源 ─────────────────────────────

    private static void OnApiEvent(ApiEvent ev)
    {
        switch (ev.Event)
        {
            case "game_started":
                Publish("game.started", PyDict.Of("instance", ev.Message, "version", ev.Text, "pid", ev.Current));
                break;
            case "game_exited":
                Publish("game.exited", PyDict.Of("instance", ev.Message, "version", ev.Text, "pid", ev.Current));
                break;
            case "crash":
                Publish("game.crash", PyDict.Of("taskId", ev.TaskId, "message", ev.Message));
                break;
            case "ui_changed":
                DiffInstances();
                break;
        }
    }

    /// <summary>ui_changed 里比一次实例名单：只有真的增删才发 instances.changed（别的 ui_changed 不发）。</summary>
    private static void DiffInstances()
    {
        HashSet<string> now;
        try
        {
            now = new HashSet<string>(Instances.ListInstances().Select(Py.S), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return;
        }
        HashSet<string>? before = _instances;
        _instances = now;
        if (before == null)
        {
            return;
        }
        List<string> added = now.Except(before, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        List<string> removed = before.Except(now, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            return;
        }
        Publish("instances.changed", PyDict.Of(
            "added", added.Cast<object>().ToList(),
            "removed", removed.Cast<object>().ToList(),
            "instances", now.OrderBy(x => x, StringComparer.Ordinal).Cast<object>().ToList()));
    }

    private static void OnTaskAdded(TaskRow row)
    {
        Publish("task.added", PyDict.Of("id", row.Id, "title", row.Title));
    }

    private static void OnTaskUpdated(TaskRow row)
    {
        bool finished = row.Finished;
        lock (Gate)
        {
            if (finished)
            {
                if (!FinishedTasks.Add(row.Id))
                {
                    return;      // 同一行的 Finished 会被 Updated 触发多次，只发一条
                }
                if (FinishedTasks.Count > 256)
                {
                    // 任务表本身最多留 60 行，这里按「还在表里」清一次，别让这个集合无限涨
                    FinishedTasks.RemoveWhere(id => TaskStore.Get(id) == null);
                }
            }
            else if (FinishedTasks.Contains(row.Id))
            {
                return;
            }
        }
        if (finished)
        {
            Publish("task.finished", PyDict.Of(
                "id", row.Id,
                "title", row.Title,
                "success", row.Success,
                "message", row.Status));
            return;
        }
        Publish("task.progress", PyDict.Of(
            "id", row.Id,
            "title", row.Title,
            "status", row.Status,
            "progress", row.Progress,
            "indeterminate", row.Indeterminate,
            "speed", row.Speed));
    }

    private static void OnPluginChanged(string id)
    {
        Publish("plugins.changed", PyDict.Of("id", id ?? ""));
    }

    private static void OnThemeChanged()
    {
        Publish("theme.changed", PyDict.Of(
            "mode", TipCL.App.Ui.Ui.IsDark ? "dark" : "light",
            "colors", PyDict.Of("accent", ThemeService.CurrentColor)));
    }

    /// <summary>插件 AI 回合的工具后端：与 AI 页同样的 IApi 门面。</summary>
    private sealed class PluginApiToolBackend : ToolRunner.IBackend
    {
        public System.Threading.Tasks.Task<T?> CallAsync<T>(string method, object? args = null, System.Threading.CancellationToken ct = default)
            => InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }
}
