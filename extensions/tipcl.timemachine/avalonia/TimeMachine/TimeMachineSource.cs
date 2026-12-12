// 时光机界面：来源模式（自动 / 自动识别 / 精确记录）的读写、会话标签与「精确记录」能力探测。
// 配置键 timemachine.source 由本页独占：auto 按会话自身来源显示，snapshot 一律按快照显示，
// companion 尽量按伴生日志显示。来源本身由 Core 的 SourceSelector 决定，界面只决定展示口径。
using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.App.Pages.Version.TimeMachine;

internal enum TimeMachineSourceMode
{
    Auto = 0,
    Snapshot = 1,
    Companion = 2,
}

/// <summary>来源模式的配置读写与展示规则。</summary>
internal static class TimeMachineSource
{
    public const string ConfigKey = "timemachine.source";

    /// <summary>「AI 助手」开关（on / off）：只影响界面里那行输入框，不影响默认来源。</summary>
    public const string AiKey = "timemachine.ai";

    public static bool ReadAi() => ParseAi(Py.S(Config.CONFIG.Get(AiKey, "off")));

    public static bool ParseAi(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "on" => true,
        "1" => true,
        "true" => true,
        _ => false,
    };

    public static void WriteAi(bool on)
    {
        Config.CONFIG.Set(AiKey, on ? "on" : "off");
        Config.CONFIG.Save();
    }

    /// <summary>伴生模组由启动器从 &lt;TIPCL_HOME&gt;/runtime/companion 注入，不进实例 mods。</summary>
    public static string CompanionDir => Path.Combine(Utils.ROOT, "runtime", "companion");

    public static TimeMachineSourceMode Read()
        => Parse(Py.S(Config.CONFIG.Get(ConfigKey, "auto")));

    public static TimeMachineSourceMode Parse(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "snapshot" => TimeMachineSourceMode.Snapshot,
        "companion" => TimeMachineSourceMode.Companion,
        _ => TimeMachineSourceMode.Auto,
    };

    public static string ToConfig(TimeMachineSourceMode mode) => mode switch
    {
        TimeMachineSourceMode.Snapshot => "snapshot",
        TimeMachineSourceMode.Companion => "companion",
        _ => "auto",
    };

    /// <summary>写回 config.json。写盘失败只记日志（LauncherConfig.Save 自己会重试），界面继续可用。</summary>
    public static void Write(TimeMachineSourceMode mode)
    {
        Config.CONFIG.Set(ConfigKey, ToConfig(mode));
        Config.CONFIG.Save();
    }

    /// <summary>会话在某个展示口径下按哪种来源显示。</summary>
    public static SourceKind Effective(SessionRecord session, TimeMachineSourceMode mode)
    {
        if (mode == TimeMachineSourceMode.Snapshot) return SourceKind.SnapshotDiff;
        if (session.Source == SourceKind.CompanionLog) return SourceKind.CompanionLog;
        return SourceKind.SnapshotDiff;
    }

    /// <summary>会话标签：「精确记录」/「部分记录」/「自动识别」。</summary>
    public static string SessionLabel(SessionRecord session, TimeMachineSourceMode mode)
    {
        if (Effective(session, mode) != SourceKind.CompanionLog) return I18nCore.Tr("自动识别");
        return session.Health == SessionHealth.Incomplete ? I18nCore.Tr("部分记录") : I18nCore.Tr("精确记录");
    }

    /// <summary>
    /// 会话头的一行来源说明：精确记录带玩家与开始时间（「精确记录 · Steve · 14:03」），
    /// 快照只有「自动识别」。玩家名在会话里按操作分散，取第一个有名字的操作。
    /// </summary>
    public static string SessionTag(SessionRecord session, TimeMachineSourceMode mode)
    {
        string label = SessionLabel(session, mode);
        if (Effective(session, mode) != SourceKind.CompanionLog) return label;
        WorldOperation? first = session.Operations.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.PlayerName));
        string time = first?.StartMs is long ms && ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(TimeUnits.ToMs(ms)).ToLocalTime().ToString("HH:mm")
            : "";
        string player = first?.PlayerName ?? "";
        if (player.Length > 0 && time.Length > 0) return label + " · " + player + " · " + time;
        if (player.Length > 0) return label + " · " + player;
        if (time.Length > 0) return label + " · " + time;
        return label;
    }

    /// <summary>Inspect installed, user-managed companions and existing journals only.</summary>
    public static SourceAvailability ProbeCompanion(Instance instance, string version, string worldDir = "")
    {
        try
        {
            if (string.IsNullOrEmpty(worldDir))
            {
                string gameDir = string.IsNullOrEmpty(version) ? instance.path : VersionSettings.GameDir(instance, version);
                if (CompanionHandshake.Installed(gameDir, instance.VersionJson(version) as PyDict))
                    return SourceAvailability.Yes(I18nCore.Tr("已检测到 Fabric 与伴生模组"));
            }
            else if (CompanionHandshake.Available(instance, version, worldDir))
                return SourceAvailability.Yes(I18nCore.Tr("已检测到 Fabric 与伴生模组"));
        }
        catch (Exception) { }
        return SourceAvailability.No(I18nCore.Tr("精确记录：请在对应游戏目录的 mods 中自行安装适用于 Fabric 1.21.1 的 TipCL Companion。没有可用日志时使用快照。"));
    }
}
