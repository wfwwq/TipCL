namespace TipCL.Core.Launcher.Sync;

/// <summary>基础存档备份、还原也要检查游戏占用，不依赖手机同步。</summary>
public static class WorldSessionLock
{
    public const string LockFile = "session.lock";

    public static bool IsLocked(string worldDir) => Rollback.WorldInUse.Check(worldDir, null, out _);
}
