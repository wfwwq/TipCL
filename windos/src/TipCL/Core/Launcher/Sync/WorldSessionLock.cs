using System;
using System.IO;

namespace TipCL.Core.Launcher.Sync;

/// <summary>基础存档备份、还原也要检查游戏占用，不依赖手机同步。</summary>
public static class WorldSessionLock
{
	public const string LockFile = "session.lock";

	/// <summary>游戏正在用这个世界时 session.lock 会被占住（Windows 上独占打开会失败）。</summary>
	public static bool IsLocked(string worldDir)
	{
		string p = Path.Combine(worldDir, LockFile);
		if (!File.Exists(p))
		{
			return false;
		}
		try
		{
			using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
			{
			}
			return false;
		}
		catch (IOException)
		{
			return true;
		}
		catch (UnauthorizedAccessException)
		{
			return false;
		}
	}
}
