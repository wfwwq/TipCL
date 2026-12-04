using System;
using System.Collections.Generic;

namespace TipCL.Pages.Plugins;

/// <summary>
/// 老名字：插件动作按钮条（kind "action"，spec.where ∈ instance / launch / ai.input / tray）。
/// PLUGIN-UI-EXT 之后就是 <see cref="PluginSlotHost"/>：where 老值按别名归一（instance → instance.toolbar、launch → launch.actions），
/// 已有调用点（AiPage、VersionManagePage）不用改。
/// </summary>
public sealed class PluginActionBar : PluginSlotHost
{
	public PluginActionBar(string where, Func<Dictionary<string, object?>>? context = null)
		: base(where, context)
	{
	}
}
