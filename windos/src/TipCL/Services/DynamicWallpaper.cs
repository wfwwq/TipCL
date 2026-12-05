using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using TipCL.Core.Launcher;

namespace TipCL.Services;

// 需求 3/4(2026-12-04):动态壁纸的包管理与设置读写(渲染在 Wallpaper.cs)。
//   · 内置 4 套(湖畔小屋 / 雪峰湖湾 / 林间木屋 / 樱花溪桥,各 晨 / 午 / 暮 / 夜 4 张),
//     第一次用到时从程序资源释放到 <根目录>\wallpapers\dynamic\<id>\(pack.json + 图片),之后和用户包走同一条路;
//   · 用户自制:<根目录>\wallpapers\dynamic\ 下任意含 pack.json 的子文件夹;也可「导入文件夹」按文件名自动生成 pack.json;
//   · 设置键:ui_background_dynamic = 包 id(空 = 不用动态壁纸);ui_background_dynamic_slot = "auto"(跟随本机时间)或锁定的时段名。
public static class DynamicWallpaper
{
	public const string KeyPack = "ui_background_dynamic";

	public const string KeySlot = "ui_background_dynamic_slot";

	public static readonly string[] BuiltinIds = new string[4] { "lakehouse", "lakebay", "cabin", "sakura" };

	private static readonly string[] BuiltinTimes = new string[4] { "morning", "noon", "dusk", "night" };

	private const string ResBase = "pack://application:,,,/TipCL;component/Resources/wallpapers/dynamic/";

	public static bool English => I18n.L("清晨") != "清晨";

	public static string RootDir()
	{
		string root;
		try
		{
			root = BridgeHost.FindRoot();
		}
		catch
		{
			root = AppContext.BaseDirectory;
		}
		return Path.Combine(root, "wallpapers", "dynamic");
	}

	public static bool IsBuiltin(string id)
	{
		return BuiltinIds.Contains(id, StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>把内置包释放到数据目录(已释放且图片齐全就跳过)。返回包目录;失败返回 null。</summary>
	public static string? EnsureBuiltin(string id)
	{
		if (!IsBuiltin(id))
		{
			return null;
		}
		string dir = Path.Combine(RootDir(), id);
		try
		{
			Directory.CreateDirectory(dir);
			foreach (string t in BuiltinTimes)
			{
				string file = id + "-" + t + ".jpg";
				string dst = Path.Combine(dir, file);
				if (!File.Exists(dst))
				{
					CopyResource(ResBase + file, dst);
				}
			}
			string manifest = Path.Combine(dir, DynamicWallpaperPack.ManifestName);
			if (!File.Exists(manifest))
			{
				CopyResource(ResBase + id + ".json", manifest);
			}
			return dir;
		}
		catch
		{
			return null;
		}
	}

	private static void CopyResource(string packUri, string dst)
	{
		string tmp = dst + ".part";
		using (Stream src = Application.GetResourceStream(new Uri(packUri)).Stream)
		using (Stream fs = File.Create(tmp))
		{
			src.CopyTo(fs);
		}
		if (File.Exists(dst))
		{
			File.Delete(dst);
		}
		File.Move(tmp, dst);
	}

	/// <summary>按 id 找包(内置包会先释放)。</summary>
	public static DynamicWallpaperPack? Find(string? id)
	{
		id = (id ?? "").Trim();
		if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
		{
			return null;
		}
		string dir = (IsBuiltin(id) ? EnsureBuiltin(id) : null) ?? Path.Combine(RootDir(), id);
		return Directory.Exists(dir) ? DynamicWallpaperPack.Load(dir, out _) : null;
	}

	/// <summary>列出全部可用包:内置在前(固定顺序),用户包按名称。</summary>
	public static List<DynamicWallpaperPack> ListPacks()
	{
		List<DynamicWallpaperPack> list = new List<DynamicWallpaperPack>();
		foreach (string id in BuiltinIds)
		{
			DynamicWallpaperPack? p = Find(id);
			if (p != null)
			{
				list.Add(p);
			}
		}
		try
		{
			string root = RootDir();
			if (Directory.Exists(root))
			{
				foreach (string dir in Directory.EnumerateDirectories(root))
				{
					string id = Path.GetFileName(dir);
					if (IsBuiltin(id))
					{
						continue;
					}
					DynamicWallpaperPack? p = DynamicWallpaperPack.Load(dir, out _);
					if (p != null)
					{
						p.Id = id; // 以文件夹名为准,设置里存的也是它
						list.Add(p);
					}
				}
			}
		}
		catch
		{
		}
		return list.Take(BuiltinIds.Length).Concat(list.Skip(BuiltinIds.Length).OrderBy((DynamicWallpaperPack p) => p.DisplayName(English), StringComparer.CurrentCultureIgnoreCase)).ToList();
	}

	/// <summary>
	/// 导入用户自制动态壁纸:文件夹里有 pack.json 就照它;没有就按文件名(晨/午/暮/夜、morning/noon/dusk/night)推断并生成。
	/// 图片复制进 &lt;根目录&gt;\wallpapers\dynamic\&lt;id&gt;\。返回包 id;失败返回 null 与原因。
	/// </summary>
	public static string? ImportFolder(string folder, out string error)
	{
		error = "";
		try
		{
			if (!Directory.Exists(folder))
			{
				error = I18n.L("文件夹不存在");
				return null;
			}
			string baseName = Path.GetFileName(folder.TrimEnd('\\', '/'));
			DynamicWallpaperPack? pack;
			if (File.Exists(Path.Combine(folder, DynamicWallpaperPack.ManifestName)))
			{
				pack = DynamicWallpaperPack.Load(folder, out error);
			}
			else
			{
				List<string> imgs = Directory.EnumerateFiles(folder).Where((string f) => FileKinds.IsWallpaper(f) && !FileKinds.IsVideo(f)).ToList();
				pack = DynamicWallpaperPack.InferFromFiles(imgs, DynamicWallpaperPack.SafeId(baseName), baseName, out error);
				if (pack != null)
				{
					foreach (DynamicWallpaperSlot s in pack.Slots)
					{
						s.Path = Path.Combine(folder, s.Image);
					}
				}
			}
			if (pack == null)
			{
				return null;
			}
			string id = DynamicWallpaperPack.SafeId((pack.Id.Length > 0) ? pack.Id : baseName);
			if (IsBuiltin(id))
			{
				id += "-custom";
			}
			string dst = Path.Combine(RootDir(), id);
			int n = 2;
			while (Directory.Exists(dst) && !string.Equals(Path.GetFullPath(dst), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
			{
				dst = Path.Combine(RootDir(), id + "-" + n);
				n++;
			}
			id = Path.GetFileName(dst);
			Directory.CreateDirectory(dst);
			foreach (DynamicWallpaperSlot s in pack.Slots)
			{
				string to = Path.Combine(dst, Path.GetFileName(s.Image));
				if (!string.Equals(Path.GetFullPath(s.Path), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
				{
					File.Copy(s.Path, to, overwrite: true);
				}
				s.Image = Path.GetFileName(s.Image);
			}
			pack.Id = id;
			if (pack.Name.Length == 0)
			{
				pack.Name = baseName;
			}
			File.WriteAllText(Path.Combine(dst, DynamicWallpaperPack.ManifestName), pack.ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			return id;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return null;
		}
	}

	/// <summary>删除用户包(内置包不能删)。</summary>
	public static bool DeleteUserPack(string id)
	{
		if (IsBuiltin(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
		{
			return false;
		}
		string dir = Path.Combine(RootDir(), id);
		if (!Directory.Exists(dir))
		{
			return false;
		}
		Directory.Delete(dir, recursive: true);
		return true;
	}

	/// <summary>此刻应显示的那张(给缩略图用)。</summary>
	public static string ThumbPath(DynamicWallpaperPack p)
	{
		DynamicWallpaperState st = p.StateAt(DateTime.Now);
		return (st.Current >= 0) ? p.Slots[st.Current].Path : "";
	}

	public static string SlotLabel(string time)
	{
		return DynamicWallpaperPack.SlotLabel(time, English);
	}

	// ————— 设置读写 —————

	public static async Task<(string Pack, string Slot)> ReadAsync()
	{
		if (!AppServices.Ready)
		{
			return ("", DynamicWallpaperPack.AutoSlot);
		}
		string pack = ((await AppServices.Client.TryCallAsync("get_setting", new { key = KeyPack, @default = "" }, "")) ?? "").Trim();
		string slot = ((await AppServices.Client.TryCallAsync("get_setting", new { key = KeySlot, @default = DynamicWallpaperPack.AutoSlot }, DynamicWallpaperPack.AutoSlot)) ?? DynamicWallpaperPack.AutoSlot).Trim();
		return (pack, (slot.Length == 0) ? DynamicWallpaperPack.AutoSlot : slot);
	}

	private static async Task SaveAsync(Dictionary<string, object> data)
	{
		await AppServices.Client.CallAsync<object>("save_settings", new { data });
		await Wallpaper.ReloadAsync();
	}

	/// <summary>启用某套动态壁纸(跟随时间;顺带关掉文件夹轮播)。</summary>
	public static Task EnableAsync(string id)
	{
		return SaveAsync(new Dictionary<string, object>
		{
			[KeyPack] = id,
			[KeySlot] = DynamicWallpaperPack.AutoSlot,
			["ui_background_folder"] = ""
		});
	}

	public static Task DisableAsync()
	{
		return SaveAsync(new Dictionary<string, object> { [KeyPack] = "" });
	}

	/// <summary>手动切到下一时段(锁定,不再跟随时间,直到点「跟随时间」)。</summary>
	public static Task NextSlotAsync()
	{
		DynamicWallpaperPack? p = Wallpaper.DynamicPack;
		if (p == null || p.Slots.Count == 0)
		{
			return Task.CompletedTask;
		}
		int cur = Math.Max(0, Wallpaper.DynamicIndex);
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = p.Slots[(cur + 1) % p.Slots.Count].Time });
	}

	public static Task LockSlotAsync(string time)
	{
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = time });
	}

	// ————— 需求 4：按时间切换的壁纸可以改切换时间 —————
	// 内置包释放到磁盘后只在文件缺失时才重新释放（EnsureBuiltin），所以直接改 <包目录>/pack.json 是安全的，不会被覆盖。

	/// <summary>
	/// 改某个包每个时段的开始时间（key = 时段名 time，value = 一天中的第几分钟）和渐变时长，写回 pack.json 并刷新壁纸。
	/// 按原始清单改（不经 Load，避免把图片暂缺的时段从清单里丢掉）。
	/// </summary>
	public static async Task SaveTimesAsync(string id, IDictionary<string, int> starts, int transitionMinutes)
	{
		DynamicWallpaperPack? found = Find(id);
		if (found == null)
		{
			throw new InvalidOperationException(I18n.L("找不到动态壁纸包"));
		}
		string manifest = Path.Combine(found.Dir, DynamicWallpaperPack.ManifestName);
		DynamicWallpaperPack? p = DynamicWallpaperPack.Parse(File.ReadAllText(manifest, Encoding.UTF8), out string err);
		if (p == null)
		{
			throw new InvalidOperationException(err);
		}
		foreach (DynamicWallpaperSlot s in p.Slots)
		{
			if (starts.TryGetValue(s.Time, out int start) && start >= 0 && start < 1440)
			{
				s.Start = start;
			}
		}
		if (p.Slots.Select((DynamicWallpaperSlot s) => s.Start).Distinct().Count() != p.Slots.Count)
		{
			throw new InvalidOperationException(I18n.L("两个时段不能设成同一时间"));
		}
		// Compute 要求按 Start 升序
		p.Slots = p.Slots.OrderBy((DynamicWallpaperSlot s) => s.Start).ToList();
		p.TransitionMinutes = Math.Max(0, Math.Min(240, transitionMinutes));
		if (p.Id.Length == 0)
		{
			p.Id = found.Id;
		}
		string tmp = manifest + ".part";
		File.WriteAllText(tmp, p.ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		File.Copy(tmp, manifest, overwrite: true);
		File.Delete(tmp);
		await Wallpaper.ReloadAsync();
	}

	/// <summary>某个包的默认时段时间：内置包读程序里自带的清单；用户包按时段名的通用默认值（认不出的保持现状）。</summary>
	public static Dictionary<string, int> DefaultTimes(DynamicWallpaperPack pack, out int transitionMinutes)
	{
		Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal);
		transitionMinutes = 45;
		if (IsBuiltin(pack.Id))
		{
			try
			{
				using Stream src = Application.GetResourceStream(new Uri(ResBase + pack.Id + ".json")).Stream;
				using StreamReader reader = new StreamReader(src, Encoding.UTF8);
				DynamicWallpaperPack? orig = DynamicWallpaperPack.Parse(reader.ReadToEnd(), out _);
				if (orig != null)
				{
					transitionMinutes = orig.TransitionMinutes;
					foreach (DynamicWallpaperSlot s in orig.Slots)
					{
						map[s.Time] = s.Start;
					}
					return map;
				}
			}
			catch (Exception)
			{
			}
		}
		foreach (DynamicWallpaperSlot s in pack.Slots)
		{
			int d = DynamicWallpaperPack.DefaultStart(s.Time);
			map[s.Time] = (d >= 0) ? d : s.Start;
		}
		return map;
	}

	public static Task FollowTimeAsync()
	{
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = DynamicWallpaperPack.AutoSlot });
	}
}
