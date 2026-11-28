using System;

namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 上下文窗口的唯一真源(与 Linux 树同名同语义)。改造前窗口有五处分头兜底:配置种子 200000、
/// 读路径 131072、<c>Compact.AutoConfigFromSettings</c> 131072、设置页 131072、占用环硬编码 131072 ——
/// 压缩按哪一份算全靠运气。现在只认这里:内置网关强制 <see cref="BuiltinGatewayTokens"/>(258 × 1024),
/// 自定义提供商走用户设置并夹在 8,192–2,000,000 之间。
/// </summary>
public static class ContextWindow
{
	/// <summary>内置网关唯一允许的窗口:258 × 1024 = 264,192。用户填什么都不作数。</summary>
	public const long BuiltinGatewayTokens = 258L * 1024L;

	/// <summary>自定义提供商没填(或填了个认不出来的)时的保守默认:200 × 1024 = 204,800(用户 2026-11-28 裁决)。</summary>
	public const long DefaultCustomTokens = 200L * 1024L;

	public const long MinTokens = 8192L;

	public const long MaxTokens = 2000000L;

	/// <summary>内置网关(builtin)还是自定义端点(custom)。口径与 <see cref="Client.Mode"/> 完全一致。</summary>
	public static bool IsBuiltin(PyDict settings)
	{
		return Client.Mode(settings) != "custom";
	}

	/// <summary>解析出本次要用的窗口:内置 → 264,192;自定义 → 用户设置夹取后的值。</summary>
	public static long Resolve(PyDict settings)
	{
		if (IsBuiltin(settings))
		{
			return BuiltinGatewayTokens;
		}
		object raw = (settings ?? new PyDict()).Get("ai_context_window");
		if (raw == null)
		{
			return DefaultCustomTokens;
		}
		long value;
		try
		{
			value = Py.Int(raw);
		}
		catch (Exception ex) when (ex is TypeError || ex is ValueError)
		{
			return DefaultCustomTokens;
		}
		return Clamp(value);
	}

	/// <summary>夹到 [8,192, 2,000,000];<= 0 或认不出来按自定义默认 <see cref="DefaultCustomTokens"/>(204,800)。</summary>
	public static long Clamp(long v)
	{
		if (v <= 0L)
		{
			return DefaultCustomTokens;
		}
		if (v < MinTokens)
		{
			return MinTokens;
		}
		if (v > MaxTokens)
		{
			return MaxTokens;
		}
		return v;
	}
}