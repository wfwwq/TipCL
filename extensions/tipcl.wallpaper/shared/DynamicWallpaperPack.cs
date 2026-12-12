using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TipCL.Core.Launcher;

// 需求 3/4(2026-12-04):随本机时间变化的动态壁纸。纯逻辑,不依赖 WPF / Avalonia,两套 UI 共用同一份。
// 壁纸包 = 一个文件夹:pack.json + 每个时段一张图。格式(tipcl-dynamic-wallpaper v1):
//   { "format":"tipcl-dynamic-wallpaper", "version":1, "id":"sakura", "name":"樱花溪桥", "name_en":"Sakura Bridge",
//     "transition_minutes":45,
//     "slots":[ {"time":"morning","start":"05:00","image":"sakura-morning.jpg"}, ... ] }
// · start = 该时段从几点开始(本机时间,HH:mm);到下一时段开始前 transition_minutes 分钟内,下一张图逐渐盖上来(渐变)。
// · time 是时段名:morning / noon / dusk / night 有内置中文名,其它任意名字也行(原样显示)。
public sealed class DynamicWallpaperSlot
{
	public string Time = "";

	/// <summary>一天中的第几分钟(0~1439)。</summary>
	public int Start;

	public string Image = "";

	/// <summary>图片绝对路径(加载时按包目录拼好)。</summary>
	public string Path = "";
}

public readonly struct DynamicWallpaperState
{
	public readonly int Current;

	public readonly int Next;

	/// <summary>下一张盖上来的程度 0~1(0 = 只看当前这张)。</summary>
	public readonly double Blend;

	public DynamicWallpaperState(int current, int next, double blend)
	{
		Current = current;
		Next = next;
		Blend = blend;
	}
}

public sealed class DynamicWallpaperPack
{
	public const string Format = "tipcl-dynamic-wallpaper";

	public const string ManifestName = "pack.json";

	/// <summary>手动锁定值:跟随本机时间。</summary>
	public const string AutoSlot = "auto";

	public string Id = "";

	public string Name = "";

	public string NameEn = "";

	public int TransitionMinutes = 45;

	public string Dir = "";

	public List<DynamicWallpaperSlot> Slots = new List<DynamicWallpaperSlot>();

	public string DisplayName(bool english)
	{
		if (english && NameEn.Length > 0)
		{
			return NameEn;
		}
		return (Name.Length > 0) ? Name : Id;
	}

	// ————— 时段名 —————

	public static string SlotLabel(string time, bool english)
	{
		switch ((time ?? "").ToLowerInvariant())
		{
		case "morning":
			return english ? "Morning" : "清晨";
		case "noon":
			return english ? "Day" : "白天";
		case "dusk":
			return english ? "Dusk" : "黄昏";
		case "night":
			return english ? "Night" : "夜晚";
		default:
			return time ?? "";
		}
	}

	/// <summary>"05:00" / "5:30" / "19" → 分钟;非法返回 -1。</summary>
	public static int ParseClock(string? s)
	{
		s = (s ?? "").Trim();
		if (s.Length == 0)
		{
			return -1;
		}
		string[] p = s.Split(':');
		if (p.Length > 2 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
		{
			return -1;
		}
		int m = 0;
		if (p.Length == 2 && !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out m))
		{
			return -1;
		}
		if (h < 0 || h > 23 || m < 0 || m > 59)
		{
			return -1;
		}
		return h * 60 + m;
	}

	public static string FormatClock(int minutes)
	{
		minutes = ((minutes % 1440) + 1440) % 1440;
		return (minutes / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
	}

	// ————— 按时间算当前时段 —————

	/// <summary>
	/// 按一天中的分钟数算当前时段、下一时段与渐变程度。Slots 必须已按 Start 升序(Load 时排好)。
	/// 时段首尾相接成环:早于第一个时段 = 仍在最后一个时段(跨午夜)。
	/// </summary>
	public static DynamicWallpaperState Compute(IReadOnlyList<DynamicWallpaperSlot> slots, int minuteOfDay, int transitionMinutes)
	{
		int n = slots.Count;
		if (n == 0)
		{
			return new DynamicWallpaperState(-1, -1, 0.0);
		}
		if (n == 1)
		{
			return new DynamicWallpaperState(0, 0, 0.0);
		}
		minuteOfDay = ((minuteOfDay % 1440) + 1440) % 1440;
		int cur = n - 1;
		for (int i = 0; i < n; i++)
		{
			if (slots[i].Start <= minuteOfDay)
			{
				cur = i;
			}
		}
		int next = (cur + 1) % n;
		int untilNext = ((slots[next].Start - minuteOfDay) % 1440 + 1440) % 1440;
		// 当前时段的长度:渐变时长不超过它的一半,避免短时段整段都在过渡
		int span = ((slots[next].Start - slots[cur].Start) % 1440 + 1440) % 1440;
		if (span == 0)
		{
			span = 1440;
		}
		int t = Math.Max(0, Math.Min(transitionMinutes, span / 2));
		double blend = (t > 0 && untilNext > 0 && untilNext <= t) ? (1.0 - (double)untilNext / t) : 0.0;
		return new DynamicWallpaperState(cur, next, blend);
	}

	public DynamicWallpaperState StateAt(DateTime local)
	{
		return Compute(Slots, local.Hour * 60 + local.Minute, TransitionMinutes);
	}

	/// <summary>手动锁定某时段:返回其下标(不渐变);"auto" / 找不到返回 -1。</summary>
	public int IndexOfSlot(string? time)
	{
		if (string.IsNullOrWhiteSpace(time) || string.Equals(time, AutoSlot, StringComparison.OrdinalIgnoreCase))
		{
			return -1;
		}
		return Slots.FindIndex((DynamicWallpaperSlot s) => string.Equals(s.Time, time, StringComparison.OrdinalIgnoreCase));
	}

	// ————— 读 / 写 pack.json —————

	// Both a folder import and a directly placed scene must stay within that scene.
	internal static bool IsSceneFile(string root, string relative, bool image = true)
	{
		if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(":")) return false;
		if (image && Path.GetExtension(relative).ToLowerInvariant() is not
			(".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")) return false;
		if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return false;
		string path = root;
		foreach (string part in relative.Split('/', '\\'))
		{
			if (part.Length == 0 || part == "." || part == "..") return false;
			path = Path.Combine(path, part);
			if ((!Directory.Exists(path) && !File.Exists(path)) ||
				(File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return false;
		}
		return File.Exists(path) && new FileInfo(path).Length <= (image ? 32 * 1024 * 1024 : 256 * 1024);
	}

	/// <summary>读一个壁纸包文件夹;格式不对 / 少于 1 张可用图返回 null,error 给出原因。</summary>
	public static DynamicWallpaperPack? Load(string dir, out string error)
	{
		error = "";
		string manifest = System.IO.Path.Combine(dir, ManifestName);
		if (!File.Exists(manifest))
		{
			error = "缺少 pack.json";
			return null;
		}
		try
		{
			if (!IsSceneFile(dir, ManifestName, image: false))
			{
				error = "pack.json";
				return null;
			}
			DynamicWallpaperPack? p = Parse(File.ReadAllText(manifest, Encoding.UTF8), out error);
			if (p == null)
			{
				return null;
			}
			p.Dir = dir;
			if (p.Id.Length == 0)
			{
				p.Id = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/'));
			}
			foreach (DynamicWallpaperSlot s in p.Slots)
			{
				s.Image = s.Image.Replace('\\', Path.DirectorySeparatorChar);
				if (IsSceneFile(dir, s.Image))
					s.Path = Path.GetFullPath(Path.Combine(dir, s.Image));
			}
			p.Slots.RemoveAll((DynamicWallpaperSlot s) => !File.Exists(s.Path));
			if (p.Slots.Count == 0)
			{
				error = "pack.json 里列出的图片都不存在";
				return null;
			}
			return p;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return null;
		}
	}

	/// <summary>只解析清单文本(不碰文件系统);图片路径未拼接。</summary>
	public static DynamicWallpaperPack? Parse(string json, out string error)
	{
		error = "";
		try
		{
			using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
			JsonElement r = doc.RootElement;
			if (r.ValueKind != JsonValueKind.Object)
			{
				error = "pack.json 不是对象";
				return null;
			}
			if (r.TryGetProperty("format", out JsonElement f) && f.ValueKind == JsonValueKind.String && f.GetString() != Format)
			{
				error = "不是 TipCL 动态壁纸包(format 应为 " + Format + ")";
				return null;
			}
			DynamicWallpaperPack p = new DynamicWallpaperPack
			{
				Id = Str(r, "id"),
				Name = Str(r, "name"),
				NameEn = Str(r, "name_en")
			};
			if (r.TryGetProperty("transition_minutes", out JsonElement tm) && tm.ValueKind == JsonValueKind.Number && tm.TryGetInt32(out int tmi))
			{
				p.TransitionMinutes = Math.Max(0, Math.Min(240, tmi));
			}
			if (!r.TryGetProperty("slots", out JsonElement slots) || slots.ValueKind != JsonValueKind.Array)
			{
				error = "pack.json 缺少 slots 数组";
				return null;
			}
			foreach (JsonElement s in slots.EnumerateArray())
			{
				if (s.ValueKind != JsonValueKind.Object)
				{
					continue;
				}
				string img = Str(s, "image");
				int start = ParseClock(Str(s, "start"));
				if (img.Length == 0 || start < 0 || img.IndexOfAny(new char[2] { ':', '\0' }) >= 0 || img.Contains("..") || Path.IsPathRooted(img) || img.StartsWith("\\", StringComparison.Ordinal))
				{
					continue; // 跳过坏条目;不允许绝对路径 / 跳出包目录
				}
				p.Slots.Add(new DynamicWallpaperSlot { Time = Str(s, "time"), Start = start, Image = img });
			}
			p.Slots = p.Slots.GroupBy((DynamicWallpaperSlot s) => s.Start).Select((IGrouping<int, DynamicWallpaperSlot> g) => g.First()).OrderBy((DynamicWallpaperSlot s) => s.Start).ToList();
			foreach (DynamicWallpaperSlot s in p.Slots.Where((DynamicWallpaperSlot s) => s.Time.Length == 0))
			{
				s.Time = FormatClock(s.Start);
			}
			if (p.Slots.Count == 0)
			{
				error = "slots 里没有可用条目(每条要有 image 与 start)";
				return null;
			}
			return p;
		}
		catch (JsonException ex)
		{
			error = "pack.json 格式错误：" + ex.Message;
			return null;
		}
	}

	private static string Str(JsonElement o, string key)
	{
		return (o.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String) ? (v.GetString() ?? "").Trim() : "";
	}

	public string ToJson()
	{
		using MemoryStream ms = new MemoryStream();
		using (Utf8JsonWriter w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
		{
			w.WriteStartObject();
			w.WriteString("format", Format);
			w.WriteNumber("version", 1);
			w.WriteString("id", Id);
			w.WriteString("name", Name);
			if (NameEn.Length > 0)
			{
				w.WriteString("name_en", NameEn);
			}
			w.WriteNumber("transition_minutes", TransitionMinutes);
			w.WriteStartArray("slots");
			foreach (DynamicWallpaperSlot s in Slots)
			{
				w.WriteStartObject();
				w.WriteString("time", s.Time);
				w.WriteString("start", FormatClock(s.Start));
				w.WriteString("image", s.Image);
				w.WriteEndObject();
			}
			w.WriteEndArray();
			w.WriteEndObject();
		}
		return Encoding.UTF8.GetString(ms.ToArray());
	}

	// ————— 用户自制:从普通文件夹推断 —————

	private static readonly (string Time, int Start, string[] Keys)[] Guess = new (string, int, string[])[4]
	{
		("morning", 5 * 60, new string[6] { "morning", "dawn", "sunrise", "清晨", "早晨", "晨" }),
		("noon", 10 * 60, new string[6] { "noon", "day", "midday", "白天", "中午", "午" }),
		("dusk", 17 * 60, new string[6] { "dusk", "sunset", "evening", "黄昏", "傍晚", "暮" }),
		("night", 19 * 60 + 30, new string[3] { "night", "夜晚", "夜" })
	};

	/// <summary>从文件名猜时段(morning / noon / dusk / night,中英关键词都认);猜不出返回 null。</summary>
	public static string? GuessSlot(string fileName)
	{
		string n = System.IO.Path.GetFileNameWithoutExtension(fileName ?? "").ToLowerInvariant();
		// 先匹配长关键词("midday" 不该被 "day" 之前的别的词抢走;"dusk-night" 这类取最后出现的那个)
		string? best = null;
		int bestAt = -1;
		foreach ((string Time, int Start, string[] Keys) g in Guess)
		{
			foreach (string k in g.Keys)
			{
				int at = n.LastIndexOf(k, StringComparison.Ordinal);
				if (at > bestAt)
				{
					bestAt = at;
					best = g.Time;
				}
			}
		}
		return best;
	}

	public static int DefaultStart(string time)
	{
		foreach ((string Time, int Start, string[] Keys) g in Guess)
		{
			if (g.Time == time)
			{
				return g.Start;
			}
		}
		return -1;
	}

	/// <summary>
	/// 把一组图片按文件名推断成壁纸包(不写盘)。至少要认出 2 个不同时段;同一时段多张取第一张。
	/// </summary>
	public static DynamicWallpaperPack? InferFromFiles(IEnumerable<string> files, string id, string name, out string error)
	{
		error = "";
		Dictionary<string, string> pick = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (string f in files.OrderBy((string x) => x, StringComparer.OrdinalIgnoreCase))
		{
			string? t = GuessSlot(f);
			if (t != null && !pick.ContainsKey(t))
			{
				pick[t] = System.IO.Path.GetFileName(f);
			}
		}
		if (pick.Count < 2)
		{
			error = "至少需要两张能从文件名认出时段的图片(文件名里带 晨/午/暮/夜 或 morning/noon/dusk/night)";
			return null;
		}
		DynamicWallpaperPack p = new DynamicWallpaperPack { Id = id, Name = name };
		foreach (KeyValuePair<string, string> kv in pick)
		{
			p.Slots.Add(new DynamicWallpaperSlot { Time = kv.Key, Start = DefaultStart(kv.Key), Image = kv.Value });
		}
		p.Slots = p.Slots.OrderBy((DynamicWallpaperSlot s) => s.Start).ToList();
		return p;
	}

	/// <summary>文件夹名 → 安全的包 id(只留字母数字、-、_ 与中文)。</summary>
	public static string SafeId(string raw)
	{
		StringBuilder sb = new StringBuilder();
		foreach (char c in (raw ?? "").Trim())
		{
			if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
			{
				sb.Append(c);
			}
			else if (char.IsWhiteSpace(c))
			{
				sb.Append('-');
			}
		}
		string s = sb.ToString().Trim('-');
		return (s.Length == 0) ? "custom" : ((s.Length > 48) ? s.Substring(0, 48) : s);
	}
}
