// 插件事件的主题规则（DESIGN §4 events.*）：主题 → 所需权限、通配符匹配、公开主题表。
//
// 规则与 Node 宿主的 host.mjs permittedTopic() 逐条对齐（宿主那边也会自己再过滤一遍，
// 两边是「双保险」而不是「二选一」）：
//   · theme.changed / plugins.changed / app.ready 公开；
//   · ai.* 要 ai.sessions；
//   · tasks.cancel（宿主发给插件的定向取消通知）要 tasks；
//   · credentials.updated / config.changed / ui.action 只定向投递（订阅了也收不到广播）；
//   · 其余（launcher 自己的 game.* / task.* / instances.* …）要 launcher。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TipCL.Core.Plugins;

public static class PluginTopics
{
	/// <summary>不需要权限就能订阅的主题。</summary>
	public static readonly string[] Public = { "theme.changed", "plugins.changed", "app.ready" };

	/// <summary>只做定向投递、不参与广播的主题（host.mjs 的 permittedTopic 里恒为 false）。</summary>
	/// <remarks>
	/// ui.action 在这里是因为动作槽点击只发给「拥有这个按钮的那一个插件」，而且声明门槛是
	/// ui 权限而不是 launcher —— 放进广播表会让只有 ui 权限的插件订阅时被误拒。
	/// </remarks>
	// PLUGIN-UI-EXT：settings.changed / settings.button 是宿主发给「拥有这份设置的那一个插件」的定向通知（ctx.settings.onChange / onButton）。
	public static readonly string[] Targeted = { "credentials.updated", "config.changed", "ui.action", "settings.changed", "settings.button" };

	/// <summary>主题所需权限；null 表示公开。未列出的主题按 launcher 处理（与宿主同一口径）。</summary>
	public static string PermissionFor(string topic)
	{
		if (string.IsNullOrEmpty(topic))
		{
			return PluginPermissions.Launcher;
		}
		if (Array.IndexOf(Public, topic) >= 0)
		{
			return null;
		}
		if (Array.IndexOf(Targeted, topic) >= 0)
		{
			return null;
		}
		if (topic.StartsWith("ai.", StringComparison.Ordinal))
		{
			return PluginPermissions.AiSessions;
		}
		if (topic == "tasks.cancel")
		{
			return PluginPermissions.Tasks;
		}
		return PluginPermissions.Launcher;
	}

	/// <summary>定向主题不能通过 events.subscribe 拿到广播（host.mjs 同样过滤掉）。</summary>
	public static bool IsTargetedOnly(string topic)
	{
		return Array.IndexOf(Targeted, topic) >= 0;
	}

	/// <summary>
	/// 主题模式匹配：<c>*</c> 匹配任意一段字符（<c>game.*</c> 匹配 <c>game.log</c>，<c>*</c> 匹配全部），
	/// 其余字符按字面比较。与 host-util.mjs 的 topicMatches() 同一套语义。
	/// </summary>
	public static bool Matches(string pattern, string topic)
	{
		if (string.IsNullOrEmpty(pattern) || topic == null)
		{
			return false;
		}
		if (pattern == "*" || pattern == topic)
		{
			return true;
		}
		if (pattern.IndexOf('*') < 0)
		{
			return false;
		}
		string rx = "^" + string.Join(".*", pattern.Split('*').Select(Regex.Escape)) + "$";
		return Regex.IsMatch(topic, rx, RegexOptions.CultureInvariant);
	}
}
