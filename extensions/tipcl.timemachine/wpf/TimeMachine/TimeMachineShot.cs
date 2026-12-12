// i18n:ignore-file  dev-only 截图假数据：给 DevShot --tm 出图用的假会话，不是面向用户的文案，
// 所以这个文件里的中文字面量不进词表（I18nCheck 按文件忽略）。生产路径永远不碰这里。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.Pages.Version.TimeMachine;

/// <summary>截时光机界面用的假时间线（两块建筑 + 一条矿道 + 一次回滚 + 一组未记录变化）。</summary>
public static class TimeMachineShot
{
	public static List<SessionRecord> DemoSessions()
	{
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		List<SessionRecord> list = new List<SessionRecord>();
		SessionRecord newest = new SessionRecord
		{
			Id = "s-demo-3",
			WorldName = "DemoWorld",
			StartedAt = now - 2400,
			EndedAt = now - 1200,
			Analyzed = true,
			ChangeCount = 640,
			Source = SourceKind.CompanionLog,
			Health = SessionHealth.Complete
		};
		newest.Operations.Add(Op(newest.Id, "op-1", "盖了座两层小屋", BlockCategory.Building, 40, -24, 84, 20, 64, 9, 7, "Steve"));
		WorldOperation mine = Op(newest.Id, "op-2", "挖了条矿道", BlockCategory.Terrain, 96, -8, 148, 30, 34, 12, 11, "Steve");
		mine.Confidence = Confidence.Low;
		newest.Operations.Add(mine);
		newest.Unrecorded.Add(Op(newest.Id, "op-u1", "零散改动", BlockCategory.Decor, 20, 40, 44, 60, 64, 3, 5, "Steve"));
		list.Add(newest);

		SessionRecord older = new SessionRecord
		{
			Id = "s-demo-2",
			WorldName = "DemoWorld",
			StartedAt = now - 9000,
			EndedAt = now - 7800,
			Analyzed = true,
			ChangeCount = 210,
			Source = SourceKind.SnapshotDiff,
			Health = SessionHealth.Unverified
		};
		older.Operations.Add(Op(older.Id, "op-1", "红石线路", BlockCategory.Redstone, 100, -30, 140, -6, 64, 4, 9, null));
		older.Operations.Add(Op(older.Id, "op-2", "农田扩建", BlockCategory.Farming, 30, 40, 70, 70, 63, 3, 13, null));
		list.Add(older);

		SessionRecord undo = new SessionRecord
		{
			Id = "s-demo-1",
			WorldName = "DemoWorld",
			StartedAt = now - 20000,
			EndedAt = now - 19000,
			Analyzed = true,
			IsRollback = true,
			Note = "这次回滚自身，可撤销",
			Source = SourceKind.SnapshotDiff,
			Health = SessionHealth.Unverified
		};
		undo.Operations.Add(Op(undo.Id, "op-1", "撤销：盖了座两层小屋", BlockCategory.Building, 40, -24, 84, 20, 64, 9, 7, null));
		list.Add(undo);
		return list;
	}

	private static WorldOperation Op(string sessionId, string id, string name, BlockCategory category,
		int minX, int minZ, int maxX, int maxZ, int baseY, int span, int seed, string? player)
	{
		WorldOperation op = new WorldOperation
		{
			Id = id,
			Name = name,
			Category = category,
			SessionId = sessionId,
			Dimension = Dimensions.Overworld,
			Confidence = Confidence.Medium,
			PlayerName = player,
			StartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 3600000L
		};
		Random rnd = new Random(seed);
		for (int x = minX; x <= maxX; x += 3)
		{
			for (int z = minZ; z <= maxZ; z += 3)
			{
				if (rnd.Next(100) < 40)
				{
					continue;
				}
				int y = baseY + rnd.Next(span);
				op.Changes.Add(Change(x, y, z));
				if (rnd.Next(4) == 0)
				{
					op.Changes.Add(Change(x, y + 1, z));
				}
			}
		}
		op.Recompute();
		return op;
	}

	private static BlockChange Change(int x, int y, int z)
	{
		return new BlockChange
		{
			Dimension = Dimensions.Overworld,
			X = x,
			Y = y,
			Z = z,
			Before = 0,
			After = 2
		};
	}
}
