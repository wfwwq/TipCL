namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 微压缩配置。触发与保留都按 **token 预算**:占用到 <see cref="trigger_ratio"/> × 有效窗口
/// 或闲置够久才动手,保留最近工具结果的 token 不超过 <see cref="keep_tool_tokens"/>。
/// <c>keep_recent_tool_results</c> 只为兼容旧引用保留,不再参与判定。
/// </summary>
public sealed class MicroConfig
{
	public bool enabled = true;

	/// <summary>@deprecated 只保留符号,不再参与判定。</summary>
	public long? threshold_tokens;

	/// <summary>@deprecated 只保留符号,不再参与判定;改用 <see cref="keep_tool_tokens"/>。</summary>
	public long keep_recent_tool_results = 5L;

	/// <summary>保留最近工具结果的 token 预算(0 = 按 max(4096, 有效窗口/20) 算)。至少保留最近 1 条。</summary>
	public long keep_tool_tokens;

	/// <summary>触发比例:占用 ≥ 有效窗口 × 这个值就微压缩。</summary>
	public double trigger_ratio = 0.6;

	public long min_token_savings = 2000L;

	public long idle_threshold_minutes = 30L;
}