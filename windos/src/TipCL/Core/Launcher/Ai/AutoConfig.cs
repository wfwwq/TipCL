namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 自动压缩配置。窗口与预留由 <see cref="Compact.AutoConfigFromSettings"/> 按设置填好
/// (窗口走 <see cref="ContextWindow.Resolve"/>,<c>buffer_tokens</c> = 输出上限 + 1024)。
/// <c>keep_recent_messages</c> 只为兼容旧引用保留,**不再参与任何判定**(尾部保留按 token 预算)。
/// </summary>
public sealed class AutoConfig
{
	public bool enabled = true;

	/// <summary>有效上下文窗口(<see cref="ContextWindow.Resolve"/> 解析出来的那份)。</summary>
	public long context_window = ContextWindow.DefaultCustomTokens;

	/// <summary>压缩预留:触发线 = context_window − buffer_tokens。</summary>
	public long buffer_tokens = 13000L;

	public long max_consecutive_failures = 3L;

	public long max_consecutive_rapid_refills = 3L;

	public long tool_turn_threshold = 3L;

	/// <summary>@deprecated 只保留符号,不再参与判定;尾部保留改用 <see cref="keep_tail_tokens"/>。</summary>
	public long keep_recent_messages = 6L;

	/// <summary>压缩后保留原文的 token 预算(0 = 按窗口的 25% 算,不低于 4,096)。</summary>
	public long keep_tail_tokens;

	/// <summary>无论 token 预算多小,至少留这么多条原文(至少 1)。</summary>
	public long keep_tail_min_messages = 4L;
}