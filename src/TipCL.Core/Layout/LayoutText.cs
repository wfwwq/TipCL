using TipCL.Core.Launcher;

namespace TipCL.Core.Layout;

/// <summary>
/// 文案门面:保留给同程序集内既有的 v1 调用点(<see cref="PageLayoutStore"/> 的两条错误消息),
/// 实现改为真正转调 <see cref="I18nCore.Tr"/> —— 不再是"键即文案"的假门面,英文界面能翻出来。
/// </summary>
public static class LayoutText
{
	public static string L(string key)
	{
		return I18nCore.Tr(key ?? "");
	}

	public static string L(string key, params object[] args)
	{
		string text = I18nCore.Tr(key ?? "");
		return args == null || args.Length == 0 ? text : Py.Fmt(text, args);
	}
}

public enum ToastKind
{
	Success,
	Error,
	Warning,
	Info
}
