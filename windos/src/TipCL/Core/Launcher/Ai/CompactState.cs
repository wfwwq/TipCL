namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 单个会话的压缩状态。以前只有「加」没有「清零」:同一会话累计 3 次「压完又满」之后,
/// 此后每次触发压缩都直接熔断,直到进程重启。现在提供 <see cref="Reset"/>(新回合 / 用户新消息时调),
/// 且 <c>rapid_refills</c> 由 <see cref="Compact.CheckRapidRefill"/> 按「压完是否跑够工具轮」复位。
/// </summary>
public sealed class CompactState
{
	public long consecutive_failures;

	public long rapid_refills;

	public long tool_turns_since_compact = 1000000000L;

	/// <summary>
	/// 新回合 / 用户新消息时复位:清失败连击与连击计数。
	/// <c>tool_turns_since_compact</c> **刻意不清** —— 它是「距上次压缩跑了多少工具轮」的时钟,
	/// <see cref="Compact.CheckRapidRefill"/> 靠它区分「刚压完又满」和「跑够了才满」;每次新回合都归零
	/// 会让熔断永远触发不了。
	/// </summary>
	public void Reset()
	{
		consecutive_failures = 0L;
		rapid_refills = 0L;
	}
}