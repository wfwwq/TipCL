// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/VersionSettings.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace TipCL.Core.Launcher;

public static partial class VersionSettings
{
	public const string FILE_NAME = "tipcl.json";

	public const string ISOLATION_NONE = "none";

	public const string ISOLATION_SAVES = "saves";

	public const string ISOLATION_MODS = "mods";

	public const string ISOLATION_ALL = "all";

	public static readonly PyDict ISOLATION_LABELS = PyDict.Of("none", "大锅饭（与其他版本共用）", "saves", "隔离存档", "mods", "隔离 Mod 与配置", "all", "完全独立");

	public static readonly string[] SHARED_LINKS = new string[5] { "mods", "config", "resourcepacks", "shaderpacks", "downloads" };

	public static readonly string[] SAVES_LINKS = new string[1] { "saves" };

	public const string ISOLATED_DEFAULT = "all";

	public static readonly string[] SEED_DIRS = new string[4] { "mods", "config", "resourcepacks", "shaderpacks" };

	public static readonly string[] FULLSCREEN_MODES = new string[2] { "maximize", "fullscreen" };

	public static PyDict DEFAULTS => PyDict.Of("isolation", "none", "memory_mb", null, "java", "自动选择", "jvm_args", "", "game_args", "", "pre_launch", "", "post_launch", "", "pre_launch_wait", true, "server", "", "port", "", "process_priority", "normal", "icon", "", "hidden", false, "login_account", "", "auth_server", "", "auth_server_name", "", "nide8_id", "", "gc", "", "window_title", "", "window_mode", "window", "window_width", null, "window_height", null, "skip_assets", false, "offline_skin", "default");

	private static bool IsIsoLabel(object v)
	{
		if (v is string key)
		{
			return ISOLATION_LABELS.ContainsKey(key);
		}
		return false;
	}

	public static string _file(Instance instance, object version_id)
	{
		string name = Utils.SafeVersionId(version_id);
		if (instance.IsExternal) return PPath.Join(ExternalInstances.StateDirectory(instance), name + ".json");
		string text = Utils.SafeChildPath(instance.VersionsDir(), name);
		return PPath.Join(text, "tipcl.json");
	}

	public static PyDict Load(Instance instance, object version_id)
		=> Load(instance, version_id, forEdit: false);

	internal static PyDict Load(Instance instance, object version_id, bool forEdit)
	{
		PyDict settings = ReadStored(_file(instance, version_id));
		object saved = settings.Get("isolation");
		// Unset uses the editor's "follow global"; an unknown nonempty setting
		// displays the same safe mode it resolves to at runtime.
		settings["isolation"] = forEdit && !instance.IsExternal && !Py.Truthy(saved)
			? "" : ResolveIsolation(instance, saved);
		return settings;
	}

	private static PyDict ReadStored(string path)
	{
		PyDict settings = DEFAULTS;
		// Do not introduce a version-level override from the runtime defaults.
		settings.Remove("isolation");
		if (Utils.ReadJson(path) is PyDict stored)
			settings.Update(stored);
		return settings;
	}

	private static object ResolveIsolation(Instance instance, object value)
	{
		if (instance.IsExternal)
		{
			var external = instance.External;
			return LauncherDiscovery.SamePath(instance.path, Py.S(external.Get("game_dir"))) ? ISOLATION_NONE : ISOLATION_ALL;
		}
		value = Py.Or(value, Config.CONFIG.Get("default_isolation"), ISOLATION_NONE);
		return IsIsoLabel(value) ? value : ISOLATION_NONE;
	}


	public static PyDict Save(Instance instance, object version_id, object data)
        => SaveTo(instance, version_id, data, settings => Utils.WriteJson(_file(instance, version_id), settings));

    private static PyDict SaveTo(Instance instance, object version_id, object data, Action<PyDict> persist)
    {
        string path = _file(instance, version_id);
		PyDict settings = ReadStored(path);
		bool changesIsolation = false;
		if (Py.Truthy(data))
		{
			if (!(data is PyDict other))
			{
				throw new ValueError("dictionary update sequence element #0 has length 1; 2 is required");
			}
			changesIsolation = other.ContainsKey("isolation");
			settings.Update(other);
		}
		// Only an explicit reset removes the saved choice. In particular, an
		// older unrecognized value must not change the game directory on a partial edit.
		if (changesIsolation && !IsIsoLabel(settings.Get("isolation")))
			settings.Remove("isolation");
		persist(settings);
		if (!changesIsolation)
			settings["isolation"] = ResolveIsolation(instance, settings.Get("isolation"));
		return settings;
	}


	public static bool IsIsolated(PyDict settings)
	{
		object a = Py.Or((settings ?? new PyDict())["isolation"], "none");
		if (!Py.Eq(a, "mods"))
		{
			return Py.Eq(a, "all");
		}
		return true;
	}

	public static PyDict SetIsolation(Instance instance, object version_id, object mode, bool seed = false)
	{
		ExternalInstances.RequireManaged(instance);
		if (!IsIsoLabel(mode))
		{
			throw new ValueError(Py.Fmt("未知的隔离模式: {0!r}", mode));
		}
		PyDict settings = Load(instance, version_id);
		PyDict pyDict = Save(instance, version_id, PyDict.Of("isolation", mode));
		ApplyIsolation(instance, version_id, pyDict);
		if (seed && IsIsolated(pyDict) && !IsIsolated(settings))
		{
			_seed_from_shared(instance, Py.Str(version_id));
		}
		return pyDict;
	}

	private static void _seed_from_shared(Instance instance, string version_id)
	{
		string path = instance.path;
		string text = PPath.Join(instance.VersionsDir(), version_id);
		string[] sEED_DIRS = SEED_DIRS;
		foreach (string text2 in sEED_DIRS)
		{
			string text3 = PPath.Join(path, text2);
			if (!LocalFs.IsDir(text3))
			{
				continue;
			}
			string text4 = PPath.Join(text, text2);
			Utils.EnsureDir(text4);
			foreach (string item in LocalFs.Children(text3))
			{
				string text5 = PPath.Join(text4, new PPath(item).Name);
				if (LocalFs.Exists(text5) || SingleRoot.IsSymlink(item))
				{
					continue;
				}
				try
				{
					if (LocalFs.IsDir(item))
					{
						LocalFs.CopyTree(item, text5, dirsExistOk: true);
					}
					else
					{
						LocalFs.Copy2(item, text5);
					}
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is OSError)
				{
				}
			}
		}
	}

	public static string GameDir(Instance instance, object version_id, PyDict settings = null)
	{
		Utils.SafeVersionId(version_id);
		if (instance.IsExternal) return ExternalInstances.GameDirectory(instance, version_id);
		settings = (Py.Truthy(settings) ? settings : Load(instance, version_id));
		object a = Py.Or(settings["isolation"], "none");
		if (Py.Eq(a, "all") || Py.Eq(a, "saves") || Py.Eq(a, "mods"))
		{
			return Utils.SafeChildPath(instance.VersionsDir(), version_id, "版本 ID");
		}
		return instance.path;
	}

	public static string ModsDir(Instance instance, object version_id, PyDict settings = null)
	{
		return PPath.Join(GameDir(instance, version_id, settings), "mods");
	}

	private static void _junction(string link, string target)
	{
		if (LocalFs.Exists(link) || SingleRoot.IsSymlink(link))
		{
			if (LocalFs.IsDir(link) && !SingleRoot.IsSymlink(link) && LocalFs.Children(link).Count > 0)
			{
				return;
			}
			try
			{
				if (SingleRoot.IsSymlink(link) || LocalFs.IsFile(link))
				{
					LocalFs.Unlink(link);
				}
				else if (LocalFs.IsDir(link) && LocalFs.Children(link).Count == 0)
				{
					Directory.Delete(PPath.Abs(link), recursive: false);
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				return;
			}
		}
		CreateSharedLink(link, target);
	}

	private static void CreateSharedLink(string link, string target)
	{
		Utils.EnsureDir(target);
		Utils.EnsureDir(new PPath(link).Parent.ToString());
		if (Utils.IS_WINDOWS)
		{
			_win_dir_link(link, target);
			return;
		}
		try
		{
			CreateDirSymlink(link, target);
		}
		catch (Exception ex)
		{
			Utils.log.Warning("创建目录链接失败: %s -> %s (%s)", link, target, ex.Message); // i18n:ignore(日志,不面向用户)
		}
	}

	private static void CreateDirSymlink(string link, string target)
	{
		if (Utils.IS_WINDOWS)
		{
			if (!CreateSymbolicLinkW(PPath.Abs(link), target, 1u))
			{
				throw new IOException("symlink failed");
			}
			return;
		}
		// 非 Windows 走 symlink(2):CreateSymbolicLinkW 是 kernel32 专有入口,在这里必抛 DllNotFoundException。
		Directory.CreateSymbolicLink(PPath.Abs(link), PPath.Abs(target));
	}

	private static void _win_dir_link(string link, string target)
	{
		if (!_try_symlink(link, target))
		{
			_create_junction(link, target);
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.U1)]
	private static extern bool CreateSymbolicLinkW(string lpSymlinkFileName, string lpTargetFileName, uint dwFlags);

	private static bool _try_symlink(string link, string target)
	{
		try
		{
			CreateDirSymlink(link, target);
			return true;
		}
		catch (Exception)
		{
		}
		if (!Utils.IS_WINDOWS)
		{
			return false;
		}
		try
		{
			return CreateSymbolicLinkW(PPath.Abs(link), target, 3u);
		}
		catch (Exception)
		{
			return false;
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr ov);

	[DllImport("kernel32.dll")]
	private static extern bool CloseHandle(IntPtr h);

	private static bool _create_junction(string link, string target)
	{
		if (!Utils.IS_WINDOWS)
		{
			return false;
		}
		try
		{
			string fullPath = Path.GetFullPath(PPath.Abs(target));
			byte[] bytes = Encoding.Unicode.GetBytes("\\??\\" + fullPath);
			byte[] bytes2 = Encoding.Unicode.GetBytes(fullPath);
			int num = 8 + bytes.Length + 2 + bytes2.Length + 2;
			int num2 = 8 + num;
			byte[] buf = new byte[num2];
			U(0, 2684354563u);
			U16(4, num);
			U16(6, 0);
			U16(8, 0);
			U16(10, bytes.Length);
			U16(12, bytes.Length + 2);
			U16(14, bytes2.Length);
			int num3 = 16;
			bytes.CopyTo(buf, num3);
			num3 += bytes.Length + 2;
			bytes2.CopyTo(buf, num3);
			Utils.EnsureDir(link);
			IntPtr intPtr = CreateFileW(PPath.Abs(link), 1073741824u, 0u, IntPtr.Zero, 3u, 35651584u, IntPtr.Zero);
			if (intPtr == IntPtr.Zero || intPtr == new IntPtr(-1))
			{
				return false;
			}
			try
			{
				int returned;
				return DeviceIoControl(intPtr, 589988u, buf, num2, IntPtr.Zero, 0, out returned, IntPtr.Zero);
			}
			finally
			{
				CloseHandle(intPtr);
			}
			void U(int off, uint v)
			{
				BitConverter.GetBytes(v).CopyTo(buf, off);
			}
			void U16(int off, int v)
			{
				BitConverter.GetBytes((ushort)v).CopyTo(buf, off);
			}
		}
		catch (Exception)
		{
			return false;
		}
	}

	// Copy only the launcher-defined link shapes. Independent private folders,
	// including nonempty folders in a normally shared slot, remain independent.
	internal static bool TryCopySharedLink(string source, string destination, string instanceDir, string name)
	{
		if (!(SHARED_LINKS.Contains(name) || name == "saves" || name == "screenshots")) return false;
		string shared = PPath.Abs(PPath.Join(instanceDir, name));
		if (!PointsToSharedDirectory(source, shared)) return false;
		_junction(destination, shared);
		if (!PointsToSharedDirectory(destination, shared))
			throw new IOException("无法保留共享目录链接: " + destination);
		return true;
	}

	private static bool PointsToSharedDirectory(string path, string shared)
	{
		if (!SingleRoot.IsLink(path)) return false;
		var target = Directory.ResolveLinkTarget(PPath.Abs(path), returnFinalTarget: false);
		return target != null && string.Equals(Path.TrimEndingDirectorySeparator(target.FullName),
			Path.TrimEndingDirectorySeparator(shared), SaveSafety.PathComparison);
	}

	// 部分隔离切换只拆本启动器指向实例共享目录的链接；保留用户自己的目录或其他链接。
	private static void EnsurePrivateDir(string gameDir, string instanceDir, string name)
	{
		string path = PPath.Join(gameDir, name);
		if (PointsToSharedDirectory(path, PPath.Abs(PPath.Join(instanceDir, name))) && !SingleRoot.DropLink(path))
			throw new IOException("无法取消目录共享: " + path);
		Utils.EnsureDir(path);
	}

	public static string ApplyIsolation(Instance instance, object version_id, PyDict settings = null)
	{
		if (instance.IsExternal) return ExternalInstances.GameDirectory(instance, version_id);
		settings = (Py.Truthy(settings) ? settings : Load(instance, version_id));
		string text = GameDir(instance, version_id, settings);
		Utils.EnsureDir(text);
		object a = Py.Or(settings["isolation"], "none");
		if (Py.Eq(a, "saves"))
		{
			string[] sHARED_LINKS = SHARED_LINKS;
			foreach (string text2 in sHARED_LINKS)
			{
				_junction(PPath.Join(text, text2), PPath.Join(instance.path, text2));
			}
			EnsurePrivateDir(text, instance.path, "saves");
		}
		else if (Py.Eq(a, "mods"))
		{
			foreach (string item in SAVES_LINKS.Concat<string>(new string[3] { "resourcepacks", "shaderpacks", "screenshots" }))
			{
				_junction(PPath.Join(text, item), PPath.Join(instance.path, item));
			}
			string[] sHARED_LINKS = new string[2] { "mods", "config" };
			foreach (string text3 in sHARED_LINKS)
			{
				EnsurePrivateDir(text, instance.path, text3);
			}
		}
		else if (Py.Eq(a, "all"))
		{
			foreach (string item2 in SHARED_LINKS.Concat<string>(SAVES_LINKS).Concat(new string[1] { "screenshots" }).Distinct())
			{
				if (SingleRoot.IsLink(PPath.Join(text, item2))) EnsurePrivateDir(text, instance.path, item2);
			}
			string[] sHARED_LINKS = new string[5] { "mods", "config", "saves", "resourcepacks", "shaderpacks" };
			foreach (string text4 in sHARED_LINKS)
			{
				Utils.EnsureDir(PPath.Join(text, text4));
			}
		}
		return text;
	}
}
