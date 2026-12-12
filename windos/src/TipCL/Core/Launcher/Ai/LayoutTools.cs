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
	PyDict PreviewPlan(PyDict? args);
}

/// <summary>
/// AI 布局工具(L6):让 AI 读当前布局、改布局。
/// <list type="bullet">
/// <item><c>layout_get</c>(ro=true):返回布局摘要 —— 每个页面的区块顺序与显隐、页面模式、自建区块、分栏比例、顶栏页签、命名方案。</item>
/// <item><c>layout_apply</c>(ro=false, side_effect=write_local):**写**布局。改之前自动把当前布局备份成
/// <c>profiles["AI 备份 &lt;时间&gt;"]</c>(只留最近 5 份),再走 LayoutStoreV2.Save(v2 真源 + 单向写通 v1)。</item>
/// </list>
/// 支持的写法(可组合;至少要给一个):
/// <c>page</c>+<c>blocks</c>(某页顺序/显隐)、<c>mode</c>/<c>cols</c>/<c>gap</c>(该页页级参数)、<c>profile</c>(应用方案)、
/// <c>json</c>(整份 v2 文档)、<c>widgets</c>(新增/覆盖自建块)、<c>shell_tabs</c>(顶栏页签)。
/// 校验失败一律返回中文原因(不把异常抛给模型),成功时返回值里带备份方案名。
/// </summary>
public static class LayoutTools
{
	/// <summary>只读工具名。</summary>
	public const string GetName = "layout_get";

	/// <summary>写工具名(ro=false,走确认通道)。</summary>
	public const string ApplyName = "layout_apply";

	/// <summary>自动备份用的方案名前缀(§4.F / R12)。</summary>
	public const string BackupPrefix = "AI 备份 ";

	/// <summary>最多保留几份 AI 备份(避免 profiles 无限膨胀)。</summary>
	public const int MaxBackups = 5;

	/// <summary>收到 <c>mode=canvas</c> 时附在结果里的提示(R34 / D-81 Q1:自由画布已从界面上去掉,按 grid 处理)。</summary>
	public const string CanvasNotice = "提示:自由画布(canvas)模式已停用,已按网格(grid)处理";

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
	          "mode": { "type": "string", "description": "该页布局模式:stack(列表,上下排列)/ grid(网格,可并排、可跨列)" },
	          "cols": { "type": "integer", "description": "该页列数:{2,3,4,6,12}" },
	          "gap": { "type": "number", "description": "该页块间距 0..32,默认 10" },
	          "profile": { "type": "string", "description": "应用一份已保存的命名方案(layout_get 里有方案名)" },
	          "json": { "type": "object", "description": "整份 v2 布局文档(kind=tipcl-layout,version=2)" },
	          "widgets": {
	            "type": "array",
	            "description": "新增或覆盖自建区块定义:每项 {id, type, title, settings};type 只能是 note/shortcut/clock/divider/playtime(web/button 属危险类型,必须 settings.enabled=true)",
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

	/// <summary>两个工具的 schema(由 ExtraTools.Schemas() 合并进工具表)。</summary>
	public static List<object> Schemas()
	{
		return (List<object>)PyJson.Loads(SchemasJson);
	}

	/// <summary>是否本模块负责的工具名。</summary>
	public static bool Handles(string name)
	{
		return name == GetName || name == ApplyName;
	}

	/// <summary>分发(由 ExtraTools.Run 调用)。</summary>
	public static string Run(string name, PyDict args)
	{
		if (!Handles(name) || !OptionalTools.Available(name)) return "布局扩展未启用";
		return (name == GetName) ? Get() : Apply(args);
	}

	// Keep schema metadata available to the registry without loading the optional implementation.
	private static ILayoutAutomation? Feature => PlayerPack.Open<ILayoutAutomation>(ExtensionPacks.Layout, "LayoutPack");
	private const string Unavailable = "布局扩展未启用";

	public static string Get() => Feature?.Get() ?? Unavailable;
	public static string Apply(PyDict? args) => Feature?.Apply(args) ?? Unavailable;
	public static PyDict PreviewPlan(PyDict? args) => Feature?.PreviewPlan(args) ?? PyDict.Of("error", Unavailable);
}
