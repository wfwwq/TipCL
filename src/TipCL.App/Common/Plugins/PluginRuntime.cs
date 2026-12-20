// M3-C1 扩展宿主 App 侧门面：包一层 Core.Plugins.PluginHost，给页面提供启停 / 事件 /
// UI 贡献 kind 分发的唯一入口。Core 侧现在有 Node 运行时(PluginRuntime 的宿主子进程)，
// 本门面只做转发；页面渲染扩展网页仍是后续阶段。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using CorePlugins = TipCL.Core.Plugins;
using PyDict = TipCL.Core.PyDict;

namespace TipCL.App.Common.Plugins;

/// <summary>
/// 扩展运行时门面（进程内宿主，最小版）。Changed 事件在宿主线程触发，订阅方自行调度到 UI 线程。
/// </summary>
public static class PluginRuntime
{
    private static readonly Lazy<CorePlugins.PluginHost> _host =
        new Lazy<CorePlugins.PluginHost>(() => new CorePlugins.PluginHost());

    public static CorePlugins.PluginHost Host => _host.Value;

    /// <summary>扩展状态变化（id；"" 表示全量刷新）。</summary>
    public static event Action<string> Changed
    {
        add { Host.Changed += value; }
        remove { Host.Changed -= value; }
    }

    public static List<CorePlugins.PluginInstanceInfo> Discover() => Host.Discover();

    public static CorePlugins.PluginInstanceInfo Info(string id) => Host.Info(id);

    public static PyDict Start(string id) => Host.Start(id);

    public static PyDict Stop(string id) => Host.Stop(id);

    /// <summary>
    /// 启用 / 禁用：禁用会卸载正在跑的扩展；启用会真的把它跑起来（runnable=false 时只落盘状态，
    /// reason 说明运行时为什么不支持）。<paramref name="granted"/> 是启用前逐项确认过的权限。
    /// 启动 Node 宿主有几百毫秒，界面请在后台线程上调用。
    /// </summary>
    public static PyDict SetEnabled(string id, bool enabled, IList<string>? granted = null)
        => Host.SetEnabled(id, enabled, granted);

    /// <summary>
    /// 启动时把已启用、能跑的扩展全部拉起来。每个 Node 扩展要起子进程，必须放在后台线程上。
    /// 返回真的被拉起来的扩展 id。
    ///
    /// 拉完之后广播一次 app.ready：契约要求「UI 起来后」且扩展要收得到，太早发（Init 阶段）
    /// 没有任何扩展订阅，等于白发。
    /// </summary>
    public static List<string> LoadEnabled()
    {
        try
        {
            return Host.LoadEnabled();
        }
        finally
        {
            // 扩展加载失败也要广播：UI 已经起来了，别的扩展可能正等着 app.ready 做对账。
            PluginHostBridge.AnnounceAppReady();
        }
    }

    /// <summary>退出时收起所有扩展宿主（杀掉 node 子进程，别留孤儿）。</summary>
    public static void Shutdown()
    {
        if (!_host.IsValueCreated)
        {
            return;
        }
        try
        {
            _host.Value.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("扩展宿主关闭失败: " + ex.Message);
        }
    }

    /// <summary>市场安装 / 更新(下载 + 校验 + 原子替换,见 Core PluginInstaller)。</summary>
    public static CorePlugins.PluginManifest InstallFromMarket(PyDict entry, IList<string>? granted = null, Action<string>? log = null)
        => Host.InstallFromMarket(entry, granted ?? new List<string>(), log ?? Noop);

    /// <summary>本地安装(zip / 文件夹)或开发链接(dev=true)。</summary>
    public static CorePlugins.PluginManifest InstallLocal(string path, bool dev = false, IList<string>? granted = null, Action<string>? log = null)
        => Host.InstallLocal(path, dev, granted ?? new List<string>(), log ?? Noop);

    private static readonly Action<string> Noop = _ => { };

    /// <summary>卸载(deleteData 时连数据目录一起删)。</summary>
    public static PyDict Uninstall(string id, bool deleteData) => Host.Uninstall(id, deleteData);

    /// <summary>重读落盘状态;正在跑的扩展会卸载后重新加载。</summary>
    public static PyDict Reload(string id) => Host.Reload(id);
    public static bool CanReload(string id) => Host.CanReload(id);
    public static Task ReloadReviewedAsync(string id) => Task.Run(() =>
    {
        var result = Host.Reload(id);
        if (!Py.Truthy(result.Get("ok"))) throw new InvalidOperationException(Py.S(result.Get("error")));
    });

    /// <summary>扩展在 Linux 上跑不起来的原因;返回空串表示能跑(Node 扩展现在能跑,.NET/WPF 不能)。</summary>
    public static string NoRuntimeReason(CorePlugins.PluginManifest? m) => CorePlugins.PluginHost.NoRuntimeReason(m!);

    public static bool IsRunning(string id) => Host.IsRunning(id);

    public static string ReadLog(string id) => Host.ReadLog(id);

    /// <summary>已启用扩展的 UI 贡献汇总（plugin/kind/id/spec）。</summary>
    public static List<PyDict> UiContributions() => Host.UiContributions();

    /// <summary>
    /// 某个动作槽当前要渲染的按钮（v2 §1.1）：已启用扩展的 manifest contributes.actions +
    /// ui.actions.register（以及老的 ui.register kind=action），按 order 升序。
    /// </summary>
    public static List<PyDict> ActionsForSlot(string slot) => Host.ActionsForSlot(slot);

    // ───────────────────────── PLUGIN-UI-EXT ─────────────────────────

    /// <summary>
    /// 按钮挂载点该重画了：扩展启停（Host.Changed）或运行时按钮增删改（PluginActions.Changed）。
    /// 宿主线程触发，订阅方自己调度到 UI 线程。
    /// </summary>
    public static event Action<string> ActionsChanged
    {
        add { Host.Changed += value; CorePlugins.PluginActions.Changed += value; }
        remove { Host.Changed -= value; CorePlugins.PluginActions.Changed -= value; }
    }

    /// <summary>扩展设置值变化（plugin id）。</summary>
    public static event Action<string> SettingsChanged
    {
        add { Host.SettingsChanged += value; }
        remove { Host.SettingsChanged -= value; }
    }

    /// <summary>设置页「扩展设置」：每项 {plugin, name, section, values(已脱敏)}。</summary>
    public static List<PyDict> SettingsSectionRows() => Host.SettingsSectionRows();

    /// <summary>独立设置窗口：{plugin, name, page, values(已脱敏)}；不该显示时为 null。</summary>
    public static PyDict? SettingsPage(string plugin) => Host.SettingsPage(plugin);

    /// <summary>设置界面保存（fromUi：只认已声明字段，disabled 不许改，password 占位 = 不修改）。返回保存后的值（明文，界面别直接显示）。</summary>
    public static PyDict SaveSettings(string plugin, PyDict changes) => Host.SetSettings(plugin, changes, fromUi: true);

    /// <summary>设置界面里 type=button 的字段被点击。</summary>
    public static void InvokeSettingsButton(string plugin, string key, string section) => Host.InvokeSettingsButton(plugin, key, section);

    /// <summary>设置页导航「扩展设置」要不要出现。</summary>
    public static bool HasSettingsSections() => Host.HasSettingsSections();

    /// <summary>扩展卡片「⋯ → 扩展设置」要不要出现（运行中 + 注册了 settingsPage）。</summary>
    public static bool HasStandaloneSettings(string plugin) => Host.HasStandaloneSettings(plugin);

    /// <summary>
    /// 扩展卡片「⋯ → 配置」要不要出现：manifest 有 config / credentials，或注册了 kind=settings 视图
    /// （与 Windows 版内核 hasSettings 同一口径）。
    /// </summary>
    public static bool HasConfig(string plugin)
    {
        CorePlugins.PluginManifest? m;
        try { m = Host.Info(plugin)?.Manifest; }
        catch (Exception ex) when (ex is ValueError or System.IO.IOException or UnauthorizedAccessException)
        {
            // A damaged manifest has no editable schema. Keep the rest of the card menu usable.
            return false;
        }
        if (m == null)
        {
            return false;
        }
        if (m.Config.Count > 0 || m.Credentials.Count > 0)
        {
            return true;
        }
        return Host.UiContributions().Any(c => Py.S(c.Get("plugin")) == plugin && Py.S(c.Get("kind")) == "settings");
    }

    /// <summary>测试用出口：不为空时动作通知只交给它（不碰扩展宿主）。</summary>
    internal static Action<string, string, string, PyDict>? ActionSink;

    /// <summary>
    /// 点了动作槽按钮：向扩展发 ui.action 通知（宿主不等待返回）。
    /// 扩展端收不到时静默 —— 按钮本来就只在扩展启用时渲染。
    /// </summary>
    public static void DispatchAction(string plugin, string actionId, string slot, PyDict context)
    {
        if (ActionSink is { } sink)
        {
            sink(plugin, actionId, slot, context);
            return;
        }
        Host.DispatchAction(plugin, actionId, slot, context);
    }

    /// <summary>
    /// UI 贡献 kind 分发表（对齐 B4 PluginModels.UiDispatch 的五类口径）：
    /// page / aiView / overlay 走浏览器降级（返回 null 表示无原生承载）；dashCard / action
    /// 的网页承载还没做（第一阶段只到运行时内核）。返回非空 PyDict 时带 target 信息。
    /// </summary>
    public static PyDict? Dispatch(PyDict contribution)
    {
        string kind = Py.S(contribution.Get("kind"));
        PyDict spec = contribution.Get("spec") as PyDict ?? new PyDict();
        string url = Py.S(spec.Get("url"));
        switch (kind)
        {
            case "page":
            case "aiView":
            case "overlay":
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return PyDict.Of("kind", kind, "openInBrowser", url);
                return null;
            default:
                return null;
        }
    }
}
