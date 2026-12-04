// 时光机：把多个会话的预览计划合并成一份。
// Core 的 RollbackService.Preview 带 sessionId 过滤，是因为不同会话的操作 id 会重名（都是 op-1、op-2）：
// 不带这层会回滚到别的会话去。界面允许跨会话勾选，所以按会话各算一份计划再合并。
// 同一坐标被多个会话改过时保留「最早那次操作」的 before —— 把这些操作全部撤销后，
// 世界本来就该回到最早那次之前的样子（保留最新那次会得到中途状态）。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.Pages.Version.TimeMachine;

/// <summary>合并后的计划 + 被多个会话改过的坐标数（确认卡里要告诉用户）。</summary>
public sealed class MergedPlan
{
	public RollbackPlan Plan = new RollbackPlan();

	/// <summary>被多个所选操作改过的坐标数；只按最早那次回档，其余忽略。</summary>
	public int Overlaps;
}

public static class TimeMachinePlan
{
	/// <summary>
	/// 合并多个会话的计划。<paramref name="plansOldestFirst"/> 必须按会话时间从早到晚：
	/// 同一坐标先到先得（最早的操作决定回档后的样子）。
	/// </summary>
	public static MergedPlan Merge(IReadOnlyList<RollbackPlan> plansOldestFirst)
	{
		MergedPlan result = new MergedPlan();
		RollbackPlan merged = result.Plan;
		if (plansOldestFirst == null || plansOldestFirst.Count == 0)
		{
			return result;
		}
		merged.ConflictMode = plansOldestFirst[0].ConflictMode;
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> chunks = new HashSet<string>(StringComparer.Ordinal);
		foreach (RollbackPlan plan in plansOldestFirst)
		{
			merged.AlreadyDone += plan.AlreadyDone;
			foreach (PlannedWrite write in plan.Writes)
			{
				BlockChange c = write.Change;
				if (!seen.Add(BlockKey(c)))
				{
					result.Overlaps++;
					continue;
				}
				merged.Writes.Add(write);
				chunks.Add("b|" + c.Dimension + "|" + c.ChunkX + "|" + c.ChunkZ);
			}
			foreach (RollbackConflict conflict in plan.Conflicts)
			{
				if (seen.Add(BlockKey(conflict.Change)))
				{
					merged.Conflicts.Add(conflict);
				}
			}
			foreach (PlannedEntityWrite write2 in plan.EntityWrites)
			{
				EntityChange c2 = write2.Change;
				string key = "e|" + c2.Dimension + "|" + c2.ChunkX + "|" + c2.ChunkZ;
				if (!seen.Add(key))
				{
					result.Overlaps++;
					continue;
				}
				merged.EntityWrites.Add(write2);
				chunks.Add(key);
			}
			foreach (EntityRollbackConflict conflict2 in plan.EntityConflicts)
			{
				EntityChange c3 = conflict2.Change;
				if (seen.Add("e|" + c3.Dimension + "|" + c3.ChunkX + "|" + c3.ChunkZ))
				{
					merged.EntityConflicts.Add(conflict2);
				}
			}
			foreach (PlannedFileWrite write3 in plan.FileWrites)
			{
				string key = "f|" + write3.Change.RelativePath;
				if (!seen.Add(key))
				{
					result.Overlaps++;
					continue;
				}
				merged.FileWrites.Add(write3);
			}
			foreach (FileRollbackConflict conflict3 in plan.FileConflicts)
			{
				if (seen.Add("f|" + conflict3.Change.RelativePath))
				{
					merged.FileConflicts.Add(conflict3);
				}
			}
		}
		merged.AffectedChunks = chunks.Count;
		return result;
	}

	private static string BlockKey(BlockChange c)
	{
		return "b|" + c.Dimension + "|" + c.X + "|" + c.Y + "|" + c.Z;
	}
}
