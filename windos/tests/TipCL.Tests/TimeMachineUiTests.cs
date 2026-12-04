// 时光机界面的纯逻辑：跨会话计划合并、俯视预览取「每列最高方块」、来源档位与会话标签。
// 界面本身在 net8 宿主里不实例化（WPF 控件要 STA + 窗口），这里只钉住不依赖渲染的部分。
using System.Collections.Generic;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Pages.Version.TimeMachine;
using TipCL.Services;
using Xunit;

namespace TipCL.Tests;

public class TimeMachineUiTests
{
	// —— 跨会话计划合并 ——

	[Fact]
	public void MergeKeepsTheEarliestBeforeForASharedCoordinate()
	{
		// 同一个方块先被旧会话改成 2、又被新会话改成 9；两个都撤销后应该回到旧会话之前的样子（1），
		// 而不是新会话之前的中途状态（7）。
		RollbackPlan older = PlanWithWrite(0, 64, 0, before: 1, after: 2);
		RollbackPlan newer = PlanWithWrite(0, 64, 0, before: 7, after: 9);
		MergedPlan merged = TimeMachinePlan.Merge(new RollbackPlan[2] { older, newer });
		Assert.Single(merged.Plan.Writes);
		Assert.Equal(1, merged.Plan.Writes[0].Change.Before);
		Assert.Equal(1, merged.Overlaps);
	}

	[Fact]
	public void MergeSumsAlreadyDoneAndCountsDistinctChunks()
	{
		RollbackPlan older = PlanWithWrite(0, 64, 0, before: 1, after: 2);
		older.Writes.Add(new PlannedWrite
		{
			Change = Change(1, 64, 0, before: 1, after: 2)
		});
		older.AlreadyDone = 2;
		RollbackPlan newer = PlanWithWrite(20, 64, 0, before: 1, after: 2);
		newer.AlreadyDone = 3;
		MergedPlan merged = TimeMachinePlan.Merge(new RollbackPlan[2] { older, newer });
		Assert.Equal(3, merged.Plan.Writes.Count);
		Assert.Equal(2, merged.Plan.AffectedChunks);
		Assert.Equal(5, merged.Plan.AlreadyDone);
		Assert.Equal(0, merged.Overlaps);
	}

	[Fact]
	public void MergeDropsALaterWriteWhenAnEarlierConflictAlreadyCoversTheCoordinate()
	{
		RollbackPlan older = new RollbackPlan();
		older.Conflicts.Add(new RollbackConflict
		{
			Change = Change(5, 64, 5, before: 1, after: 2),
			HeadState = 4
		});
		RollbackPlan newer = PlanWithWrite(5, 64, 5, before: 1, after: 2);
		MergedPlan merged = TimeMachinePlan.Merge(new RollbackPlan[2] { older, newer });
		Assert.Empty(merged.Plan.Writes);
		Assert.Single(merged.Plan.Conflicts);
		Assert.Equal(1, merged.Overlaps);
		Assert.True(merged.Plan.HasWork);
	}

	[Fact]
	public void MergeSeparatesEntityAndFileWritesFromBlocks()
	{
		RollbackPlan older = new RollbackPlan();
		older.EntityWrites.Add(new PlannedEntityWrite { Change = new EntityChange { Dimension = Dimensions.Overworld, ChunkX = 0, ChunkZ = 0 } });
		older.FileWrites.Add(new PlannedFileWrite { Change = new PlayerDataChange { RelativePath = "level.dat", BeforeSha = "a", AfterSha = "b" } });
		RollbackPlan newer = PlanWithWrite(0, 64, 0, before: 1, after: 2);
		MergedPlan merged = TimeMachinePlan.Merge(new RollbackPlan[2] { older, newer });
		Assert.Single(merged.Plan.EntityWrites);
		Assert.Single(merged.Plan.FileWrites);
		Assert.Single(merged.Plan.Writes);
		Assert.Equal(2, merged.Plan.AffectedChunks);
	}

	// —— 俯视预览 ——

	[Fact]
	public void BuildColumnsKeepsOnlyTheHighestChangePerColumn()
	{
		BlockStateTable table = new BlockStateTable();
		List<BlockChange> changes = new List<BlockChange>
		{
			Change(0, 10, 0, before: 0, after: 2),
			Change(0, 20, 0, before: 0, after: 2),
			Change(1, 5, 0, before: 0, after: 2)
		};
		Dictionary<long, PreviewColumn> columns = TopDownColumns.Build(changes, table, BlockCategory.Building);
		Assert.Equal(2, columns.Count);
		Assert.Equal(20, columns[Key(0, 0)].Y);
		Assert.Equal(5, columns[Key(1, 0)].Y);
	}

	[Fact]
	public void BuildColumnsFallsBackToTheOperationCategoryForUnknownStates()
	{
		// 没有 states.idx 的老时间线：状态表里查不到类别，至少按操作类别上色，而不是一律灰。
		BlockStateTable table = new BlockStateTable();
		List<BlockChange> changes = new List<BlockChange> { Change(3, 40, 7, before: 0, after: 99) };
		Dictionary<long, PreviewColumn> columns = TopDownColumns.Build(changes, table, BlockCategory.Redstone);
		Assert.Equal(BlockCategory.Redstone, columns[Key(3, 7)].Category);
	}

	[Fact]
	public void BuildColumnsUsesBeforeWhenTheBlockWasRemoved()
	{
		BlockStateTable table = new BlockStateTable();
		List<BlockChange> changes = new List<BlockChange> { Change(0, 1, 0, before: 5, after: 0) };
		Dictionary<long, PreviewColumn> columns = TopDownColumns.Build(changes, table, BlockCategory.Terrain);
		Assert.Equal(BlockCategory.Terrain, columns[Key(0, 0)].Category);
	}

	// —— 来源档位 ——

	[Theory]
	[InlineData("auto", SourcePreference.Auto)]
	[InlineData("AUTO", SourcePreference.Auto)]
	[InlineData("snapshot", SourcePreference.Snapshot)]
	[InlineData("companion", SourcePreference.Companion)]
	[InlineData("", SourcePreference.Auto)]
	[InlineData("nonsense", SourcePreference.Auto)]
	public void ParseMapsUnknownValuesToAuto(string raw, SourcePreference expected)
	{
		Assert.Equal(expected, TimeMachineSource.Parse(raw));
	}

	[Fact]
	public void ToConfigRoundTripsEveryMode()
	{
		foreach (SourcePreference mode in new SourcePreference[3]
		{
			SourcePreference.Auto,
			SourcePreference.Snapshot,
			SourcePreference.Companion
		})
		{
			Assert.Equal(mode, TimeMachineSource.Parse(TimeMachineSource.ToConfig(mode)));
		}
	}

	[Fact]
	public void SessionLabelFollowsTheModeAndTheSessionHealth()
	{
		SessionRecord session = new SessionRecord
		{
			Source = SourceKind.CompanionLog,
			Health = SessionHealth.Complete
		};
		Assert.Equal(I18n.L("精确记录"), TimeMachineSource.SessionLabel(session, SourcePreference.Auto));
		Assert.Equal(I18n.L("自动识别"), TimeMachineSource.SessionLabel(session, SourcePreference.Snapshot));
		session.Health = SessionHealth.Incomplete;
		Assert.Equal(I18n.L("部分记录"), TimeMachineSource.SessionLabel(session, SourcePreference.Auto));
	}

	[Fact]
	public void EffectiveForcesSnapshotWhenTheUserPicksAutoDetect()
	{
		SessionRecord session = new SessionRecord { Source = SourceKind.CompanionLog };
		Assert.Equal(SourceKind.CompanionLog, TimeMachineSource.Effective(session, SourcePreference.Auto));
		Assert.Equal(SourceKind.SnapshotDiff, TimeMachineSource.Effective(session, SourcePreference.Snapshot));
		Assert.Equal(SourceKind.SnapshotDiff, TimeMachineSource.Effective(new SessionRecord { Source = SourceKind.SnapshotDiff }, SourcePreference.Companion));
	}

	// —— 工具 ——

	private static RollbackPlan PlanWithWrite(int x, int y, int z, int before, int after)
	{
		RollbackPlan plan = new RollbackPlan();
		plan.Writes.Add(new PlannedWrite
		{
			Change = Change(x, y, z, before, after)
		});
		return plan;
	}

	private static BlockChange Change(int x, int y, int z, int before, int after)
	{
		return new BlockChange
		{
			Dimension = Dimensions.Overworld,
			X = x,
			Y = y,
			Z = z,
			Before = before,
			After = after
		};
	}

	private static long Key(int x, int z)
	{
		return ((long)x << 32) | (uint)z;
	}
}
