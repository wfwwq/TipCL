// 来源: Windows 版参考仓库 src/TipCL/Core\Launcher\Sync\SaveSync.cs（M2-B0 续搬）
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TipCL.Core.Launcher.Sync;

/// <summary>同步决策结果，手机端和电脑端用同一套规则。</summary>
public enum SyncDecision
{
	/// <summary>两边一样，什么都不用做。</summary>
	Same,
	/// <summary>只有本端改过：把本端推给对端。</summary>
	Push,
	/// <summary>只有对端改过：把对端拉到本端。</summary>
	Pull,
	/// <summary>两边都改过：交给玩家选。</summary>
	Conflict,
	/// <summary>只有本端有这个世界。</summary>
	OnlyLocal,
	/// <summary>只有对端有这个世界。</summary>
	OnlyRemote
}

/// <summary>
/// 存档同步的核心逻辑：世界指纹、同步决策、导入导出。和手机通信在 <see cref="PhoneLink"/>。
/// </summary>
public static class SaveSync
{
	public const string LockFile = WorldSessionLock.LockFile;

	/// <summary>
	/// 世界指纹：对世界目录下除 session.lock 外的每个文件生成一行 "相对路径\t大小\tsha256\n"，
	/// 按相对路径的 UTF-16 码元顺序（C# string.CompareOrdinal / Java String.compareTo）排序后拼起来，
	/// 再取整体 UTF-8 的 sha256（小写十六进制）。路径分隔符统一用 "/"。
	/// </summary>
	public static string WorldHash(string worldDir)
	{
		return Sha256Hex(Encoding.UTF8.GetBytes(Manifest(worldDir)));
	}

	public static string Manifest(string worldDir)
	{
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("读取存档指纹"), worldDir);
        SaveManager.EnsureNotLocked(worldDir);
		string root = Path.GetFullPath(worldDir);
		List<(string rel, string full)> files = new List<(string, string)>();
		foreach (string f in SaveSafety.Files(root))
		{
			string rel = f.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
			if (SaveSafety.Transient(rel))
			{
				continue;
			}
			files.Add((rel, f));
		}
		files.Sort((a, b) => string.CompareOrdinal(a.rel, b.rel));
		StringBuilder sb = new StringBuilder();
		foreach ((string rel, string full) in files)
		{
			FileInfo fi = new FileInfo(full);
			sb.Append(rel).Append('\t').Append(fi.Length).Append('\t').Append(FileSha(fi)).Append('\n');
		}
		return sb.ToString();
	}

	private static string FileSha(FileInfo fi)
	{
        // Restore can preserve both length and mtime. Metadata-only caching would then
        // report the old fingerprint and silently skip a required synchronization.
        string sha;
        using (FileStream fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (SHA256 h = SHA256.Create()) sha = Hex(h.ComputeHash(fs));
		return sha;
	}

	public static string Sha256Hex(byte[] data)
	{
		using SHA256 h = SHA256.Create();
		return Hex(h.ComputeHash(data));
	}

	private static string Hex(byte[] b)
	{
		StringBuilder sb = new StringBuilder(b.Length * 2);
		foreach (byte x in b)
		{
			sb.Append(x.ToString("x2"));
		}
		return sb.ToString();
	}

	/// <summary>
	/// 三方比较：base 是上次两边同步成功时的指纹（没同步过传 null）。
	/// local / remote 为 null 表示那一端没有这个世界。
	/// </summary>
	public static SyncDecision Decide(string local, string remote, string baseHash)
	{
		bool hasL = !string.IsNullOrEmpty(local);
		bool hasR = !string.IsNullOrEmpty(remote);
		if (!hasL && !hasR)
		{
			return SyncDecision.Same;
		}
		if (!hasR)
		{
			return SyncDecision.OnlyLocal;
		}
		if (!hasL)
		{
			return SyncDecision.OnlyRemote;
		}
		if (local == remote)
		{
			return SyncDecision.Same;
		}
		if (string.IsNullOrEmpty(baseHash))
		{
			return SyncDecision.Conflict;
		}
		if (remote == baseHash)
		{
			return SyncDecision.Push;
		}
		if (local == baseHash)
		{
			return SyncDecision.Pull;
		}
		return SyncDecision.Conflict;
	}

	/// <summary>游戏正在用这个世界时 session.lock 会被占住（Windows 上独占打开会失败）。</summary>
	public static bool IsLocked(string worldDir)
    {
        try { return WorldSessionLock.IsLocked(worldDir); }
        catch (Exception) { return true; }
    }

	/// <summary>世界文件夹名是否安全（不能带路径、不能是隐藏目录）。</summary>
	public static bool SafeWorldName(string name)
	{
        return SaveManager.ValidateFolderName(name).Length == 0;
	}

	/// <summary>一个可同步的位置：实例，或开了版本隔离的某个版本。</summary>
	public sealed class Target
	{
		public string Instance = "";

		public string Version = "";

		public string SavesDir = "";

		public string Label => Version.Length == 0 ? Instance : Instance + " / " + Version;
	}

	public static List<Target> Targets()
	{
        return SaveManager.Groups().Select(g => new Target
        {
            Instance = g.Instance, Version = g.VersionId, SavesDir = g.SavesDir
        }).ToList();
	}

	public static Target FindTarget(string instance, string version)
	{
		instance = instance ?? "";
		version = version ?? "";
		List<Target> all = Targets();
		if (instance.Length == 0)
		{
			string def = Py.Str(Py.Or(Config.CONFIG.Get("default_instance", ""), ""));
			instance = all.Any((Target t) => t.Instance == def) ? def : all.FirstOrDefault()?.Instance ?? "";
		}
		return all.FirstOrDefault((Target t) => t.Instance == instance && t.Version == version);
	}

	public static PyDict WorldInfo(string worldDir, bool withHash = true)
	{
		LevelDat ld = LevelDat.ReadFile(Path.Combine(worldDir, "level.dat"));
		long bytes = 0L;
		long mtime = 0L;
		try
		{
			foreach (FileInfo fi in SaveSafety.Files(worldDir).Select(f => new FileInfo(f)))
			{
				bytes += fi.Length;
			}
			mtime = new DateTimeOffset(Directory.GetLastWriteTimeUtc(worldDir)).ToUnixTimeMilliseconds();
		}
		catch (Exception)
		{
		}
		bool locked = IsLocked(worldDir) || Rollback.WorldLocks.IsBusy(worldDir);
		PyDict d = PyDict.Of("name", Path.GetFileName(worldDir), "level_name", ld?.LevelName ?? "", "last_played", ld?.LastPlayed ?? 0L, "data_version", (long)(ld?.DataVersion ?? 0), "game_version", ld?.VersionName ?? "", "bytes", bytes, "mtime", mtime, "locked", locked);
		if (withHash && !locked)
		{
			d["hash"] = WorldHash(worldDir);
		}
		return d;
	}

	public static List<object> ListWorlds(Target t, bool withHash = true)
	{
		List<object> list = new List<object>();
		if (!Directory.Exists(t.SavesDir))
		{
			return list;
		}
		foreach (string d in Directory.GetDirectories(t.SavesDir).OrderBy((string x) => x, StringComparer.OrdinalIgnoreCase))
		{
			string name = Path.GetFileName(d);
			if (!SafeWorldName(name) || !File.Exists(Path.Combine(d, "level.dat")))
			{
				continue;
			}
			list.Add(WorldInfo(d, withHash));
		}
		return list;
	}

	/// <summary>把世界打成 zip（根目录为世界文件夹名，不含 session.lock）。</summary>
	public static void ExportZip(string worldDir, Stream output)
	{
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("导出存档"), worldDir);
        SaveManager.EnsureNotLocked(worldDir);
		string root = Path.GetFullPath(worldDir);
		string top = Path.GetFileName(root);
		using ZipArchive zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
		foreach (string f in SaveSafety.Files(root))
		{
			string rel = f.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
			if (SaveSafety.Transient(rel))
			{
				continue;
			}
			ZipArchiveEntry e = zip.CreateEntry(top + "/" + rel, CompressionLevel.Optimal);
			DateTime t = File.GetLastWriteTime(f);
			e.LastWriteTime = t.Year < 1980 ? new DateTime(1980, 1, 1) : t.Year > 2107 ? new DateTime(2107, 12, 31) : t;
			using Stream dst = e.Open();
			using FileStream src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read);
			src.CopyTo(dst);
		}
	}

	/// <summary>检查上传的 zip：要有 level.dat（在根目录或唯一的顶层文件夹里），且没有越界路径。</summary>
	public static string CheckZip(string zipPath)
	{
		try
		{
			using ZipArchive zip = ZipFile.OpenRead(zipPath);
            SaveSafety.ValidateArchive(zip);
			bool level = false;
			foreach (ZipArchiveEntry e in zip.Entries)
			{
				string n = e.FullName.Replace('\\', '/');
				if (n.StartsWith("/") || n.Split('/').Contains("..") || (n.Length > 1 && n[1] == ':'))
				{
					return "压缩包包含非法路径: " + n;
				}
				string[] parts = n.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
				if ((parts.Length == 1 && parts[0] == "level.dat") || (parts.Length == 2 && parts[1] == "level.dat"))
				{
					level = true;
				}
			}
			return level ? null : "压缩包里没有 level.dat，不是 Minecraft 存档";
		}
		catch (InvalidDataException)
		{
			return "不是有效的 zip 文件";
		}
	}

	/// <summary>
	/// 把上传的 zip 导入为指定世界。已有同名世界时先自动备份再覆盖。
	/// zipPath 会被移动进备份目录，作为"来自手机的版本"保留。返回导入后的世界信息。
	/// </summary>
	public static PyDict ImportZip(Target t, string world, string zipPath)
	{
        if (!SafeWorldName(world)) throw new SaveError("非法存档名: " + world);
        Target actual = FindTarget(t.Instance, t.Version) ?? throw new SaveError("同步目标已不存在");
        if (!string.Equals(Rollback.WorldLocks.Key(actual.SavesDir), Rollback.WorldLocks.Key(t.SavesDir), SaveSafety.PathComparison))
            throw new SaveError("同步目标路径已改变，请刷新后重试");
        string error = CheckZip(zipPath);
        if (error != null) throw new SaveError(error);
        Instance inst = new Instance(actual.Instance);
        object ver = actual.Version.Length == 0 ? null : actual.Version;
        string worldDir = SaveSafety.Child(actual.SavesDir, world);
        using IDisposable worldLock = SaveSafety.Lock(I18nCore.Tr("导入存档"), worldDir);
        if (Directory.Exists(worldDir)) SaveManager.EnsureNotLocked(worldDir);
		string bdir = Saves.BackupsDir(inst, ver);
		Utils.EnsureDir(bdir);
		string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
		string dest;
		int n = 1;
		do
		{
			dest = Path.Combine(bdir, world + "-" + stamp + "-" + n + ".zip");
			n++;
		}
		while (File.Exists(dest));
		File.Move(zipPath, dest);
		PyDict restored = Saves.RestoreBackup(inst, Path.GetFileName(dest), ver, world, overwrite: true);
		PyDict info = WorldInfo(worldDir, withHash: false);
        info["locked"] = false;
        info["hash"] = WorldHash(worldDir);
		info["backup"] = restored.Get("safety_backup") ?? "";
		info["received"] = Path.GetFileName(dest);
		return info;
	}
}
