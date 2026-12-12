// AI-acct-layout-mp:AI 排版工具(layout_get / layout_apply)的 Linux 版。
// 来源: Windows 版参考仓库 windos/src/TipCL/Core/Launcher/Ai/LayoutTools.cs(工具名、参数名、返回文案逐字对齐)。
//
// 与 Windows 版的差异(都是「更严」,不是「更松」):
//   1. D-30 门禁在 layout_apply 里**同样执行**:web 只允许 https(禁 file:// / javascript: / data: / http),
//      button 只允许内部动作白名单 page / launch / folder:data / rpc:<只读 RPC>。判定与
//      App 侧 Pages/Layout/Widgets/WidgetCommon 逐字等价(Core 不能引用 App,这里复刻一份;
//      两份结果一致由 AiAcctLayoutMpTests 的对照用例锁死)。不合法 → 整次拒绝,不落盘。
//   2. AI 新写入 / 改过目标的 web / button 一律 enabled=false(与 4277a02「导入危险件默认关闭」同一口径):
//      D-30 要求开启必须由用户在设置里显式勾选并二次确认,AI 不能替用户打开。
//      用户自己早已开启、且这次没改网址/动作的那块保持原样。
//   3. mode 取值不合法直接报错(Windows 版交给 Sanitize 静默改回 stack,模型会以为改成功了)。
//   4. 方案已满(LayoutSchema.MaxProfiles)时拒绝,而不是让 Sanitize 把刚做的「AI 备份」悄悄丢掉。
//   5. 「先算再写」拆成 Plan / Apply 两步:确认卡上的「改前改后」预览与真正执行走同一份 Plan,不会两套语义。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

internal interface ILayoutAutomation
{
    string Get();
    string Apply(PyDict? args);
    PyDict Summary(LayoutV2 doc);
    LayoutTools.LayoutPlan Plan(PyDict? args);
    string? GuardDangerousWidgets(LayoutV2 current, LayoutV2 next, List<string>? notes);
}

/// <summary>AI 布局工具:读当前布局、改布局(改之前自动备份成「AI 备份 &lt;时间&gt;」方案)。</summary>
public static class LayoutTools
{
    /// <summary>只读工具名。</summary>
    public const string GetName = "layout_get";

    /// <summary>写工具名(ro=false,走确认通道)。</summary>
    public const string ApplyName = "layout_apply";

    /// <summary>自动备份用的方案名前缀(与 Windows 版一致)。</summary>
    public const string BackupPrefix = "AI 备份 ";

    /// <summary>最多保留几份 AI 备份(避免 profiles 无限膨胀)。</summary>
    public const int MaxBackups = 5;

    /// <summary>button 允许触发的只读 RPC(与 WidgetCommon.RpcAllowList 同值)。</summary>
    public static readonly string[] RpcAllowList = { "get_launcher_state", "list_instances", "plugins_list" };

    /// <summary>button 允许的动作前缀(与 WidgetCommon.ActionKinds 同值)。</summary>
    public static readonly string[] ActionKinds = { "page", "launch", "folder", "rpc" };

    private const string SchemasJson = """
    [
      {
        "type": "function",
        "function": {
          "name": "layout_get",
          "description": "查看当前界面布局:每个页面的区块顺序与显隐、页面布局模式、自建区块(note/shortcut/clock/divider/playtime)、分栏比例、顶栏页签、命名方案。改布局之前先看它,不要凭记忆改。",
          "parameters": { "type": "object", "properties": {} }
        }
      },
      {
        "type": "function",
        "function": {
          "name": "layout_apply",
          "description": "修改界面布局。改之前会自动把当前布局备份成一个命名方案(profiles 里的「AI 备份 …」),用户可以随时切回去。可组合使用:page + blocks 改某一页的区块顺序与显隐;profile 应用一份已保存的方案;json 提交整份布局文档;widgets 新增或覆盖自建区块;shell_tabs 改顶栏页签。改完要告诉用户改了什么、备份叫什么名字。",
          "parameters": {
            "type": "object",
            "properties": {
              "page": { "type": "string", "description": "要改的页面 id,如 launch / tasks / settings:general" },
              "blocks": {
                "type": "array",
                "description": "该页区块的新顺序;每项 {id, hidden}。没列出的内置区块会按默认可见性补到末尾",
                "items": {
                  "type": "object",
                  "properties": {
                    "id": { "type": "string" },
                    "hidden": { "type": "boolean" }
                  }
                }
              },
              "mode": { "type": "string", "description": "该页布局模式:stack / grid / canvas" },
              "cols": { "type": "integer", "description": "该页列数:{2,3,4,6,12}" },
              "gap": { "type": "number", "description": "该页块间距 0..32,默认 10" },
              "profile": { "type": "string", "description": "应用一份已保存的命名方案(layout_get 里有方案名)" },
              "json": { "type": "object", "description": "整份 v2 布局文档(kind=tipcl-layout,version=2)" },
              "widgets": {
                "type": "array",
                "description": "新增或覆盖自建区块定义:每项 {id, type, title, settings};type 首选 note/shortcut/clock/divider/playtime。web(settings.url 只允许 https)与 button(settings.action 只允许 page:<页面> / launch:<实例> / folder:data / rpc:<只读接口>)属危险类型,写入后一律默认关闭,要用户自己到 设置 → 布局 → 自建区块 开启",
                "items": { "type": "object" }
              },
              "shell_tabs": {
                "type": "array",
                "description": "顶栏页签的顺序与显隐,取值只能是 launch/library/download/plugins/settings",
                "items": { "type": "string" }
              }
            }
          }
        }
      }
    ]
    """;

    /// <summary>两个工具的 schema(由 AcctLayoutMpTools.Schemas() 合并进工具表)。</summary>
    public static List<object> Schemas() => Py.ListOr(PyJson.Loads(SchemasJson));

    /// <summary>是否本模块负责的工具名。</summary>
    public static bool Handles(string? name) => name == GetName || name == ApplyName;

    /// <summary>分发。</summary>
    public static string Run(string name, PyDict? args) => !Handles(name) || !OptionalTools.Available(name)
        ? "布局扩展未启用" : name == GetName ? Get() : Apply(args);

    // Keep schema metadata available to the registry without loading the optional implementation.
    private static ILayoutAutomation? Feature => PlayerPack.Open<ILayoutAutomation>(ExtensionPacks.Layout, "LayoutPack");
    private const string Unavailable = "布局扩展未启用";

    public static string Get() => Feature?.Get() ?? Unavailable;
    public static string Apply(PyDict? args) => Feature?.Apply(args) ?? Unavailable;
    public static PyDict Summary(LayoutV2 doc) => Feature?.Summary(doc) ?? PyDict.Of("error", Unavailable);
    public static LayoutPlan Plan(PyDict? args) => Feature?.Plan(args) ?? new LayoutPlan { Error = Unavailable };
    public static string? GuardDangerousWidgets(LayoutV2 current, LayoutV2 next, List<string>? notes = null)
        => Feature is { } feature ? feature.GuardDangerousWidgets(current, next, notes) : Unavailable;

    /// <summary>一次「先算不写」的结果:改前文档、改后文档(已过 Sanitize,尚未加备份)、改动说明、错误原因。</summary>
    public sealed class LayoutPlan
    {
        public LayoutV2 Current = new LayoutV2();
        public LayoutV2 Next = new LayoutV2();
        public List<string> Changes = new List<string>();
        public List<string> Notes = new List<string>();
        public string? Error;
    }

    // Pure input validation is also used by the core self-test, with no layout pack installed.
    /// <summary>单个 web / button 定义的 D-30 判定:合法返回 null,否则返回中文原因(与 WidgetCommon 同文案)。</summary>
    public static string? DangerousWidgetError(WidgetDef widget)
    {
        if (widget == null || !LayoutSchema.IsDangerousWidgetType(widget.Type))
        {
            return null;
        }
        if (string.Equals(widget.Type, LayoutSchema.WidgetWeb, StringComparison.Ordinal))
        {
            return TryAcceptWebUrl(Str(widget.Settings, "url"), out _, out string reason) ? null : reason;
        }
        return TryParseAction(Str(widget.Settings, "action"), out _, out _, out _, out string why) ? null : why;
    }

    /// <summary>web 地址准入(与 WidgetCommon.TryAcceptWebUrl 逐字等价):只允许 https,必须有主机名。</summary>
    public static bool TryAcceptWebUrl(string? url, out string normalized, out string reason)
    {
        normalized = "";
        reason = "";
        string text = (url ?? "").Trim();
        if (text.Length == 0)
        {
            reason = I18nCore.Tr("没有填写网页地址");
            return false;
        }
        if (text.Length > 2048)
        {
            reason = I18nCore.Tr("网页地址太长");
            return false;
        }
        if (text.IndexOf("://", StringComparison.Ordinal) < 0)
        {
            reason = I18nCore.Tr("网页地址必须以 https:// 开头");
            return false;
        }
        if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            reason = I18nCore.Tr("只允许 https 网页,禁止本地文件与脚本地址");
            return false;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri == null)
        {
            reason = I18nCore.Tr("网页地址格式不对");
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            reason = I18nCore.Tr("只允许 https 网页(http 与其它协议一律拒绝)");
            return false;
        }
        if (string.IsNullOrEmpty(uri.Host))
        {
            reason = I18nCore.Tr("网页地址缺少主机名");
            return false;
        }
        normalized = uri.AbsoluteUri;
        return true;
    }

    /// <summary>button 内部动作白名单解析(与 WidgetCommon.TryParseAction 逐字等价)。</summary>
    public static bool TryParseAction(string? action, out string kind, out string arg1, out string arg2, out string reason)
    {
        kind = "";
        arg1 = "";
        arg2 = "";
        reason = "";
        string text = (action ?? "").Trim();
        if (text.Length == 0)
        {
            reason = I18nCore.Tr("没有填写按钮动作");
            return false;
        }
        int sep = text.IndexOf(':');
        if (sep <= 0)
        {
            reason = I18nCore.Tr("按钮动作要写成 类型:参数(例如 page:launch)");
            return false;
        }
        string head = text.Substring(0, sep);
        string rest = text.Substring(sep + 1).Trim();
        if (Array.IndexOf(ActionKinds, head) < 0)
        {
            reason = Py.Fmt(I18nCore.Tr("不支持的按钮动作:{0}(只允许 page / launch / folder / rpc)"), head);
            return false;
        }
        if (rest.Length == 0)
        {
            reason = I18nCore.Tr("按钮动作缺少参数");
            return false;
        }
        switch (head)
        {
            case "page":
                if (!IsKnownPageTarget(rest))
                {
                    reason = I18nCore.Tr("按钮不能打开这个页面");
                    return false;
                }
                kind = head;
                arg1 = rest;
                return true;
            case "folder":
                if (!string.Equals(rest, "data", StringComparison.OrdinalIgnoreCase))
                {
                    reason = I18nCore.Tr("只允许打开启动器数据目录(folder:data)");
                    return false;
                }
                kind = head;
                arg1 = rest;
                return true;
            case "rpc":
                if (Array.IndexOf(RpcAllowList, rest) < 0)
                {
                    reason = Py.Fmt(I18nCore.Tr("这个 RPC 不在白名单里:{0}"), rest);
                    return false;
                }
                kind = head;
                arg1 = rest;
                return true;
            default:
            {
                int bar = rest.IndexOf('|');
                kind = head;
                if (bar > 0)
                {
                    arg1 = rest.Substring(0, bar).Trim();
                    arg2 = rest.Substring(bar + 1).Trim();
                }
                else
                {
                    arg1 = rest;
                }
                if (arg1.Length == 0)
                {
                    reason = I18nCore.Tr("按钮动作缺少实例名");
                    return false;
                }
                return true;
            }
        }
    }

    // 与 WidgetCommon.IsKnownPageTarget / MainWindow.GetPage 能打开的页面一致
    private static bool IsKnownPageTarget(string id)
    {
        switch (id)
        {
            case "launch":
            case "library":
            case "instance":
            case "download":
            case "plugins":
            case "settings":
            case "multiplayer":
            case "ai":
            case "account":
            case "tasks":
                return true;
            default:
                return id.StartsWith("plugin:", StringComparison.Ordinal) && id.Length > "plugin:".Length;
        }
    }

    internal static string Str(Dictionary<string, object?>? settings, string key)
        => settings != null && settings.TryGetValue(key, out object? value) && value is string text ? text : "";
}
