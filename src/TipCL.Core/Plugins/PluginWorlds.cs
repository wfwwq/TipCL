// i18n:ignore-file（扩展协议错误文案；界面文案不在这里）
//
// worlds.*（契约 §1.3）：把「存档在哪、锁没锁、游戏在不在跑」算准，扩展不用自己猜目录。
//
// 目录口径与启动链一致：
//   · version 给了就按版本隔离算（VersionSettings.GameDir：versions/<id>），没给就是实例根；
//   · worldDir = <gameDir>/saves/<name>；
//   · levelName / DataVersion 读 level.dat（gzip NBT；读不出来给空串 / 0，不报错）；
//   · locked 看 session.lock 能不能独占打开（不存在 = 没锁，绝不为了探测去创建它）；
//   · running 只看本启动器登记的、还活着的游戏进程（LaunchedGames）。
//
// 目录大小要遍历整棵存档树，大存档动辄几十万文件，所以整次调用共享 5 秒预算：到点就带着
// 已统计的部分返回，不把扩展请求（Node 宿主在等回复）拖死。遍历跑在宿主 RPC 的工作线程上，
// 不碰界面线程。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Plugins;

/// <summary>worlds.* 的实现（纯 Core：实例目录、版本隔离、level.dat 与进程登记表都在 Core）。</summary>
public sealed class PluginWorlds
{
	/// <summary>算存档目录大小的总预算。</summary>
	public static readonly TimeSpan SizeBudget = TimeSpan.FromSeconds(5.0);

	/// <summary>
	/// 「这个实例的游戏进程还活着」。默认查 <see cref="LaunchedGames"/>（LaunchCore 每拉起一局就登记）；
	/// 单测可以换掉，不必真起进程。
	/// </summary>
	public Func<string, string, bool> IsRunning = DefaultRunning;

	public List<object> List(PyDict prm)
	{
		(string instance, string gameDir) = Resolve(prm);
		bool running = IsRunning(instance, Py.Strip(Py.S(prm.Get("version"))));
		Stopwatch budget = Stopwatch.StartNew();
		List<(string Name, PyDict Row)> rows = new List<(string Name, PyDict Row)>();
		foreach (string name in WorldNames(gameDir))
		{
			rows.Add((name, Row(instance, gameDir, name, running, budget)));
		}
		rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
		// 回 List<object>：宿主 JSON 序列化与 Py.ListOr 都只认 List<object>（List<PyDict> 不是它的子类型）
		return rows.Select(x => (object)x.Row).ToList();
	}

	public PyDict Info(PyDict prm)
	{
		(string instance, string gameDir) = Resolve(prm);
		string name = RequireWorld(gameDir, prm);
		bool running = IsRunning(instance, Py.Strip(Py.S(prm.Get("version"))));
		return Row(instance, gameDir, name, running, Stopwatch.StartNew());
	}

	public PyDict State(PyDict prm)
	{
		(string instance, string gameDir) = Resolve(prm);
		string name = RequireWorld(gameDir, prm);
		string worldDir = WorldDir(gameDir, name);
		return PyDict.Of(
			"locked", IsLocked(worldDir),
			"running", IsRunning(instance, Py.Strip(Py.S(prm.Get("version")))));
	}

	/// <summary>实例名 → 规范名字 + 游戏目录；找不到实例/版本非法都按 invalid_args 回。</summary>
	private static (string Instance, string GameDir) Resolve(PyDict prm)
	{
		string requested = Py.Strip(Py.S(prm.Get("instance")));
		if (requested.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 instance");
		}
		string instance = CanonicalInstance(requested);
		string version = Py.Strip(Py.S(prm.Get("version")));
		Instance inst;
		try
		{
			inst = new Instance(instance);
		}
		catch (Exception ex)
		{
			throw new PluginRpcException("invalid_args", "实例不可用：" + instance + "（" + Py.ExcStr(ex) + "）");
		}
		string gameDir;
		try
		{
			gameDir = version.Length == 0 ? inst.GameDataPath : VersionSettings.GameDir(inst, version);
		}
		catch (Exception ex) when (ex is ValueError || ex is InstanceError || ex is ArgumentException)
		{
			throw new PluginRpcException("invalid_args", "版本不可用：" + version + "（" + Py.ExcStr(ex) + "）");
		}
		return (instance, gameDir);
	}

	/// <summary>扩展给的实例名必须是启动器认识的（大小写按平台习惯收敛到列表里的写法）。</summary>
	private static string CanonicalInstance(string requested)
	{
		List<string> all = Instances.ListInstances().Select(Py.S).ToList();
		return MatchName(all, requested) ?? throw new PluginRpcException("invalid_args", "实例不存在：" + requested);
	}

	private static string? MatchName(List<string> names, string requested)
	{
		string? exact = names.FirstOrDefault(x => string.Equals(x, requested, StringComparison.Ordinal));
		if (exact != null || (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())) return exact;
		// Case-sensitive volumes can contain both Birch and birch. Never guess which BIRCH names.
		var folded = names.Where(x => string.Equals(x, requested, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.Ordinal).Take(2).ToArray();
		if (folded.Length == 2) throw new PluginRpcException("invalid_args", "名称大小写不明确，请使用准确名称：" + requested);
		return folded.FirstOrDefault();
	}

	/// <summary>saves 下有 level.dat 的目录才算存档（与 RollbackService.ListWorlds 同一判据）。</summary>
	internal static List<string> WorldNames(string gameDir)
	{
		List<string> names = new List<string>();
		string saves = Path.Combine(gameDir, "saves");
		if (!Directory.Exists(saves))
		{
			return names;
		}
		foreach (string dir in Directory.EnumerateDirectories(saves))
		{
			try
			{
				if (File.Exists(Path.Combine(dir, "level.dat")))
				{
					names.Add(Path.GetFileName(dir));
				}
			}
			catch (Exception)
			{
				// 单个目录读不了就跳过：不能让一个坏目录把整张存档列表打空。
			}
		}
		return names;
	}

	/// <summary>worlds.info/state 的 world 必须是真实存在的存档；找不到 → invalid_args。</summary>
	private static string RequireWorld(string gameDir, PyDict prm)
	{
		string requested = Py.Strip(Py.S(prm.Get("world")));
		if (requested.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 world");
		}
		return MatchName(WorldNames(gameDir), requested) ?? throw new PluginRpcException("invalid_args", "存档不存在：" + requested);
	}

	private static string WorldDir(string gameDir, string name)
	{
		try
		{
			return Utils.SafeChildPath(Path.Combine(gameDir, "saves"), name, "存档名");
		}
		catch (ValueError ex)
		{
			throw new PluginRpcException("invalid_args", Py.ExcStr(ex));
		}
	}

	private static PyDict Row(string instance, string gameDir, string name, bool running, Stopwatch budget)
	{
		string worldDir = WorldDir(gameDir, name);
		(string levelName, int dataVersion) = ReadLevel(worldDir);
		return PyDict.Of(
			"name", name,
			"worldDir", worldDir,
			"gameDir", gameDir,
			"levelName", levelName,
			"dataVersion", dataVersion,
			"sizeBytes", SizeOf(worldDir, budget),
			"lastWriteMs", LastWriteMs(worldDir),
			"locked", IsLocked(worldDir),
			"running", running);
	}

	/// <summary>
	/// level.dat 是 gzip 压缩的大端 NBT；Data.LevelName / Data.DataVersion。
	/// 少数工具写的是未压缩 NBT，顺手兜一下；两种都读不出就按契约给空串 / 0。
	/// </summary>
	private static (string LevelName, int DataVersion) ReadLevel(string worldDir)
	{
		string path = Path.Combine(worldDir, "level.dat");
		byte[] bytes;
		try
		{
			bytes = File.ReadAllBytes(path);
		}
		catch (Exception)
		{
			return ("", 0);
		}
		NbtTag? root = null;
		try
		{
			root = NbtIo.ReadGzip(bytes);
		}
		catch (Exception)
		{
			try
			{
				root = NbtIo.Read(bytes);
			}
			catch (Exception)
			{
				return ("", 0);
			}
		}
		if (root is NbtCompound compound && compound.GetCompound("Data") is NbtCompound data)
		{
			return (data.GetString("LevelName", ""), data.GetInt("DataVersion", 0));
		}
		return ("", 0);
	}

	/// <summary>Use the same non-mutating lock check as ordinary save management.</summary>
	private static bool IsLocked(string worldDir)
		=> TipCL.Core.Launcher.Sync.WorldSessionLock.IsLocked(worldDir);

	private static long LastWriteMs(string worldDir)
	{
		try
		{
			return new DateTimeOffset(Directory.GetLastWriteTimeUtc(worldDir), TimeSpan.Zero).ToUnixTimeMilliseconds();
		}
		catch (Exception)
		{
			return 0L;
		}
	}

	/// <summary>
	/// 目录总大小。整次 worlds 调用共享一只秒表：到 5 秒就停，返回已经算出来的部分——
	/// 存档里有几十万个 region 时，扩展要的是「大概多大」，不是卡住五秒以上。
	/// </summary>
	private static long SizeOf(string dir, Stopwatch budget)
	{
		long total = 0L;
		Stack<string> pending = new Stack<string>();
		pending.Push(dir);
		// Enumeration gives us the names actually present on this volume, including any case-distinct directories.
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		while (pending.Count > 0)
		{
			if (budget.Elapsed >= SizeBudget)
			{
				break;
			}
			string current = pending.Pop();
			string full;
			try
			{
				full = Path.GetFullPath(current);
			}
			catch (Exception)
			{
				continue;
			}
			// 版本隔离会用 junction 把 saves 指回实例根；记下走过的真实路径，避免绕圈重复统计。
			if (!seen.Add(full))
			{
				continue;
			}
			try
			{
				foreach (string file in Directory.EnumerateFiles(current))
				{
					if (budget.Elapsed >= SizeBudget)
					{
						break;
					}
					try
					{
						total += new FileInfo(file).Length;
					}
					catch (Exception)
					{
						// 文件在遍历途中被删/占用：跳过，不影响整张表。
					}
				}
				foreach (string child in Directory.EnumerateDirectories(current))
				{
					pending.Push(child);
				}
			}
			catch (Exception)
			{
				// 权限/竞态：这一层跳过。
			}
		}
		return total;
	}

	private static bool DefaultRunning(string instance, string version)
	{
		try
		{
			var active = LaunchedGames.Alive().Select(entry => entry.Instance).ToArray();
			if (active.Contains(instance, StringComparer.Ordinal)) return true;
			if ((!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows())
				|| !active.Contains(instance, StringComparer.OrdinalIgnoreCase)) return false;
			// A case-only alias from an older launch record is valid only for a unique instance.
			return Instances.ListInstances().Select(Py.S).Distinct(StringComparer.Ordinal)
				.Count(name => string.Equals(name, instance, StringComparison.OrdinalIgnoreCase)) == 1;
		}
		catch (Exception)
		{
			// 进程登记表查询失败按「没在跑」处理：真正写存档前还有 session.lock 那一层守着。
		}
		return false;
	}
}
