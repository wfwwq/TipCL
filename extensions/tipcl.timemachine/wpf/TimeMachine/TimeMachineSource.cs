// 时光机：来源三档（自动 / 自动识别 / 精确记录）的读写、会话标签与「精确记录」能力探测。
// 配置键 timemachine.source 由本页独占：auto 按会话自身来源显示，snapshot 一律按快照显示，
// companion 尽量按伴生日志显示。来源本身由 Core 的 SourceSelector 决定，界面只决定展示口径。
using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using TipCL.Services;

namespace TipCL.Pages.Version.TimeMachine;

/// <summary>来源模式的配置读写与展示规则。</summary>
public static class TimeMachineSource
{
	public const string ConfigKey = "timemachine.source";

	public static SourcePreference Read()
	{
		try
		{
			return Parse(Py.Str(Config.CONFIG.Get(ConfigKey, "auto")));
		}
		catch (Exception)
		{
			// config 读不出来就按默认档：时光机不该因为配置损坏打不开。
			return SourcePreference.Auto;
		}
	}

	public static SourcePreference Parse(string? raw)
	{
		return (raw ?? "").Trim().ToLowerInvariant() switch
		{
			"snapshot" => SourcePreference.Snapshot,
			"companion" => SourcePreference.Companion,
			_ => SourcePreference.Auto,
		};
	}

	public static string ToConfig(SourcePreference mode)
	{
		return mode switch
		{
			SourcePreference.Snapshot => "snapshot",
			SourcePreference.Companion => "companion",
			_ => "auto",
		};
	}

	/// <summary>写回 config.json。写盘失败只提示一次，界面继续可用。</summary>
	public static void Write(SourcePreference mode)
	{
		Config.CONFIG.Set(ConfigKey, ToConfig(mode));
		Config.CONFIG.Save();
	}

	public static string Label(SourcePreference mode)
	{
		return mode switch
		{
			SourcePreference.Snapshot => I18n.L("自动识别"),
			SourcePreference.Companion => I18n.L("精确记录"),
			_ => I18n.L("自动"),
		};
	}

	/// <summary>会话在某个展示口径下按哪种来源显示。</summary>
	public static SourceKind Effective(SessionRecord session, SourcePreference mode)
	{
		if (mode == SourcePreference.Snapshot)
		{
			return SourceKind.SnapshotDiff;
		}
		if (session.Source == SourceKind.CompanionLog)
		{
			return SourceKind.CompanionLog;
		}
		return SourceKind.SnapshotDiff;
	}

	/// <summary>会话标签：「精确记录」/「部分记录」/「自动识别」。</summary>
	public static string SessionLabel(SessionRecord session, SourcePreference mode)
	{
		if (Effective(session, mode) != SourceKind.CompanionLog)
		{
			return I18n.L("自动识别");
		}
		return (session.Health == SessionHealth.Incomplete) ? I18n.L("部分记录") : I18n.L("精确记录");
	}

	/// <summary>
	/// 会话头的一行来源说明：精确记录带玩家与开始时间（「精确记录 · Steve · 14:03」），
	/// 快照只有「自动识别」。玩家名在会话里按操作分散，取第一个有名字的操作。
	/// </summary>
	public static string SessionTag(SessionRecord session, SourcePreference mode)
	{
		string label = SessionLabel(session, mode);
		if (Effective(session, mode) != SourceKind.CompanionLog)
		{
			return label;
		}
		WorldOperation first = null;
		foreach (WorldOperation op in session.Operations)
		{
			if (!string.IsNullOrWhiteSpace(op.PlayerName))
			{
				first = op;
				break;
			}
		}
		string time = ((first != null && first.StartMs.HasValue && first.StartMs.Value > 0) ? DateTimeOffset.FromUnixTimeMilliseconds(first.StartMs.Value).ToLocalTime().ToString("HH:mm") : "");
		string player = ((first != null) ? first.PlayerName : "");
		if (player.Length > 0 && time.Length > 0)
		{
			return label + " · " + player + " · " + time;
		}
		if (player.Length > 0)
		{
			return label + " · " + player;
		}
		if (time.Length > 0)
		{
			return label + " · " + time;
		}
		return label;
	}

	public static SourceAvailability ProbeCompanion(Instance instance, string version, string worldDir)
        => CompanionHandshake.Available(instance, version, worldDir)
            ? SourceAvailability.Yes(I18n.L("已检测到 Fabric 与伴生模组"))
            : SourceAvailability.No(I18n.L("精确记录：请在对应游戏目录的 mods 中自行安装适用于 Fabric 1.21.1 的 TipCL Companion。没有可用日志时使用快照。"));
}
