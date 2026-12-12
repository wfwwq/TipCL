// 混合方案（A+B）：统一来源接口与枚举。
// 来源只负责「世界变了什么、怎么切成操作」，快照、规划、写回、时间线、界面、AI 工具只有一套。
using System;
using System.Collections.Generic;
using System.Threading;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>这个会话的数据从哪来。</summary>
public enum SourceKind
{
    SnapshotDiff = 0,
    CompanionLog = 1,
}

/// <summary>操作的可信度：日志=High，A 聚类=Medium，零散/未记录=Low。</summary>
public enum Confidence
{
    Low = 0,
    Medium = 1,
    High = 2,
}

public enum OperationKind
{
    Mixed = 0,
    Build = 1,
    Farm = 2,
    Dig = 3,
    Redstone = 4,
    Explosion = 5,
    Command = 6,
    Scattered = 7,
    Natural = 8,
    Rollback = 9,
}

public enum SessionHealth
{
    /// <summary>快照 diff 的正常结果（界面标「自动识别」）。</summary>
    Unverified = 0,
    /// <summary>日志完整且有 end。</summary>
    Complete = 1,
    /// <summary>日志不完整（崩溃 / 无 end），已用快照补差。</summary>
    Incomplete = 2,
    /// <summary>日志与快照对过账。</summary>
    Reconciled = 3,
}

/// <summary>启动 / 退出挂接时记下的最少信息。</summary>
public sealed class SessionStub
{
    public string SessionId = "";
    public string WorldId = "";
    public string WorldName = "";
    public string WorldPath = "";
    public long StartMs;
    public long EndMs;

    /// <summary>会话开始前的快照清单 id（两种来源都有）。</summary>
    public string BaseSnapshot = "";

    /// <summary>退出时的快照清单 id（混合方案新增，用来对账与事后切换来源）。</summary>
    public string HeadSnapshot = "";

    /// <summary>这次启动是否注入了伴生模组。</summary>
    public bool CompanionInjected;

    /// <summary>没注入的原因（界面显示）。</summary>
    public string CompanionReason = "";
}

/// <summary>一个世界的引用。</summary>
public sealed class WorldRef
{
    public string GameDir = "";
    public string WorldName = "";
    public string WorldPath = "";
    public string WorldId = "";
}

public sealed class SourceAvailability
{
    public bool Available;
    public string Reason = "";

    public static SourceAvailability Yes(string reason = "") => new SourceAvailability { Available = true, Reason = reason };
    public static SourceAvailability No(string reason) => new SourceAvailability { Available = false, Reason = reason };
}

/// <summary>可插拔的变化来源。</summary>
public interface IOperationSource
{
    SourceKind Kind { get; }

    /// <summary>这个会话能不能用本来源？</summary>
    SourceAvailability Probe(WorldRef world, SessionStub stub);

    /// <summary>产出该会话的操作（不落盘，落盘由 RollbackService 做）。</summary>
    SessionRecord Build(WorldRef world, SessionStub stub, Action<double>? progress, CancellationToken ct);
}
