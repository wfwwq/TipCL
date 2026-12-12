using System;
using System.Linq;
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
		if (File.Exists(p))
		{
			try
			{
				using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
				{
				}
			}
			catch (IOException)
			{
				return true;
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
		// P2:Linux 上 Java 的 FileChannel.lock() 用 fcntl(POSIX) 锁，.NET 的 FileShare.None 走 flock，
		// 两套锁互不冲突，上面的独占打开在游戏开着时也会成功。改用 /proc/<pid>/fd 扫描：
		// 进程名像 java、且有文件描述符指向该世界目录或其下文件，就认为世界正在游戏里打开。
		return OperatingSystem.IsLinux() && IsLockedByProc(worldDir);
	}

	/// <summary>Linux：按「进程名 + 打开的文件」判断世界是否被 Java 进程占着。</summary>
	private static bool IsLockedByProc(string worldDir)
	{
		string dir;
		try
		{
			dir = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar);
		}
		catch (Exception)
		{
			return false;
		}
		string prefix = dir + Path.DirectorySeparatorChar;
		string[] procs;
		try
		{
			procs = Directory.GetDirectories("/proc");
		}
		catch (Exception)
		{
			return false;
		}
		foreach (string proc in procs)
		{
			string name = Path.GetFileName(proc);
			if (name.Length == 0 || !name.All(char.IsDigit) || !IsJavaProcess(proc))
			{
				continue;
			}
			try
			{
				foreach (string fd in Directory.EnumerateFileSystemEntries(Path.Combine(proc, "fd")))
				{
					string target;
					try
					{
						target = new FileInfo(fd).LinkTarget;
					}
					catch (Exception)
					{
						continue;
					}
					if (target == null)
					{
						continue;
					}
					// 已删除的文件在 /proc 里会带 " (deleted)" 后缀
					const string deleted = " (deleted)";
					if (target.EndsWith(deleted, StringComparison.Ordinal))
					{
						target = target.Substring(0, target.Length - deleted.Length);
					}
					if (target == dir || target.StartsWith(prefix, StringComparison.Ordinal))
					{
						return true;
					}
				}
			}
			catch (Exception)
			{
				// 进程刚退出 / 无权限读 fd —— 跳过
			}
		}
		return false;
	}

	/// <summary>进程名是不是 Java（comm 会截断到 15 字符，再用 cmdline 第一段兜底）。</summary>
	private static bool IsJavaProcess(string procDir)
	{
		try
		{
			string comm = File.ReadAllText(Path.Combine(procDir, "comm")).Trim();
			if (comm.StartsWith("java", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			string cmdline = File.ReadAllText(Path.Combine(procDir, "cmdline"));
			int nul = cmdline.IndexOf('\0');
			string exe = nul >= 0 ? cmdline.Substring(0, nul) : cmdline;
			return Path.GetFileName(exe).StartsWith("java", StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception)
		{
			return false;
		}
	}
}
