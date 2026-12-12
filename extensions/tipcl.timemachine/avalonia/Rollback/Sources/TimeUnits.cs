// 时间单位约定（C-P1-5）：时光机里同时存在「秒」和「毫秒」两种时间戳，统一在这里换算。
//
// 字段单位一览（以此为准）：
//   秒  ：SessionRecord.StartedAt / EndedAt、pending.json 的 started、快照清单 CreatedAt、时间线 JSON 的 started/ended
//   毫秒：BlockChange.TimeMs、WorldOperation.StartMs / EndMs、日志里的 ts / start / end、JournalSummary.StartMs / EndMs、
//         SessionStub.StartMs / EndMs（历史上调用方把 pending 的「秒」直接塞进来，读取端一律经 ToMs 容错）
// 判别规则：小于 1e11 的正数按秒（即 5138 年以前的秒 / 1973 年以后的毫秒不会混淆）。
using System;

namespace TipCL.Core.Launcher.Rollback;

public static class TimeUnits
{
    /// <summary>小于它的正数是秒，大于等于它的是毫秒。</summary>
    public const long MillisecondThreshold = 100_000_000_000L;

    /// <summary>秒或毫秒 → 毫秒；0 / 负数返回 0。</summary>
    public static long ToMs(long value)
    {
        if (value <= 0) return 0;
        return value < MillisecondThreshold ? value * 1000L : value;
    }

    /// <summary>秒或毫秒 → 秒；0 / 负数返回 0。</summary>
    public static long ToSeconds(long value)
    {
        if (value <= 0) return 0;
        return value >= MillisecondThreshold ? value / 1000L : value;
    }

    public static bool LooksLikeMs(long value) => value >= MillisecondThreshold;

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
