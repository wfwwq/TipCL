using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static TipCL.Pages.LaunchZone;

namespace TipCL.Pages;

/// <summary>Pure editing, undo data, and legacy import. Rendering and factory
/// geometry are host-owned and never read or rewrite user layout documents.</summary>
public static class LaunchZoneEditing
{
/// <summary>
	/// 拖动中:把被拖组件插到每个可能的位置,取它落点中心离指针下组件中心最近的那种顺序(放不下的组件每个罚 1000)。
	/// 其它组件保持相对顺序 = 「松手就按顺序重排」。返回 null = 找不到能放下被拖组件的位置。
	/// fillRows = 主区域「铺满」那一档的可见行数(0 = 用 rows)。
	/// </summary>
	public static List<ZoneItem>? BestOrder(IReadOnlyList<ZoneItem> items, string dragId, double cx, double cy, int cols, int rows, out ZoneRect rect)
	{
		return BestOrder(items, dragId, cx, cy, cols, rows, 0, out rect);
	}

	public static List<ZoneItem>? BestOrder(IReadOnlyList<ZoneItem> items, string dragId, double cx, double cy, int cols, int rows, int fillRows, out ZoneRect rect)
	{
		rect = default(ZoneRect);
		ZoneItem? me = items.FirstOrDefault((ZoneItem i) => i.Id == dragId);
		if (me == null)
		{
			return null;
		}
		int fill = (fillRows > 0) ? fillRows : rows;
		List<ZoneItem> others = items.Where((ZoneItem i) => i.Id != dragId).ToList();
		List<ZoneItem>? best = null;
		double bd = double.MaxValue;
		for (int k = 0; k <= others.Count; k++)
		{
			List<ZoneItem> c = new List<ZoneItem>(others.Count + 1);
			c.AddRange(others.Take(k));
			c.Add(me);
			c.AddRange(others.Skip(k));
			ZonePack p = Pack(c, cols, rows, fill);
			if (!p.Out.TryGetValue(me.Id, out var r))
			{
				continue;
			}
			double dx = Px(r.X) + SpanW(r.W) / 2.0 - cx;
			double dy = Py(r.Y) + SpanH(r.H) / 2.0 - cy;
			double d = Math.Sqrt(dx * dx + dy * dy) + p.Over.Count * 1000.0;
			if (d < bd)
			{
				bd = d;
				best = c;
				rect = r;
			}
		}
		return best;
	}

	/// <summary>有任何一项带坐标 = 这份布局已经「定格」(之后新加的项也会马上定格)。</summary>
	public static bool IsBaked(IReadOnlyList<ZoneItem> items)
	{
		return items.Any((ZoneItem i) => i.HasPos);
	}

	/// <summary>
	/// 定格:按当前排版(cols 列,fillRows = 主区域「铺满」的行数)给每个看得见、还没有坐标的项写上坐标。
	/// 已有坐标的项原样保留(窄窗口下不把它们改写成挤过的样子)。返回新列表(逐项克隆)。
	/// </summary>
	public static List<ZoneItem> Bake(IReadOnlyList<ZoneItem> items, int cols, int fillRows)
	{
		ZonePack p = PackFit(items, cols, fillRows);
		List<ZoneItem> list = CloneAll(items);
		foreach (ZoneItem it in list)
		{
			if (it.Hidden || it.HasPos || !p.Out.TryGetValue(it.Id, out var r))
			{
				continue;
			}
			SetRect(it, r.X, r.Y, r.W, r.H, cols);
		}
		return list;
	}

	private static void SetRect(ZoneItem it, int x, int y, int w, int h, int cols)
	{
		it.Cols = Math.Max(1, cols);
		it.X = x;
		it.Y = y;
		it.W = w;
		it.H = h;
		if (it.Type != HeroType)
		{
			it.Size = EffFromDims(w, h); // 尺寸档跟着 W×H 走(旧版读它照样有个像样的版式)
		}
	}

	private static bool Overlap(ZoneRect a, int x, int y, int w, int h)
	{
		return a.X < x + w && x < a.X + a.W && a.Y < y + h && y < a.Y + a.H;
	}

	/// <summary>
	/// 把 id 放到 (x, y)、尺寸 w×h(单位 = 格;按 cols 夹:宽 MinW..cols,x 不越右边),其它项保持原位(允许留空);
	/// 被新位置压到的项按「先行后列」往下推到不重叠为止(连锁推)。未定格的布局先定格。返回新列表;找不到 id 返回 null。
	/// </summary>
	public static List<ZoneItem>? Place(IReadOnlyList<ZoneItem> items, string id, int x, int y, int w, int h, int cols, int fillRows)
	{
		List<ZoneItem> list = Bake(items, cols, fillRows);
		ZoneItem? me = list.FirstOrDefault((ZoneItem i) => i.Id == id);
		if (me == null)
		{
			return null;
		}
		int c = Math.Max(1, cols);
		ZonePack shown = PackFit(list, c, fillRows);
		int nw = Math.Max(Math.Min(MinW(me), c), Math.Min(w, c));
		int nh = Math.Max(MinH(me), Math.Min(h, MaxFitRows));
		int nx = Math.Max(0, Math.Min(x, c - nw));
		int ny = Math.Max(0, Math.Min(y, MaxFitRows - nh));
		SetRect(me, nx, ny, nw, nh, cols);
		List<ZoneRect> placed = new List<ZoneRect> { new ZoneRect { X = nx, Y = ny, W = nw, H = nh } };
		List<ZoneItem> others = list.Where((ZoneItem i) => i.Id != id && !i.Hidden && shown.Out.ContainsKey(i.Id)).OrderBy((ZoneItem i) => shown.Out[i.Id].Y).ThenBy((ZoneItem i) => shown.Out[i.Id].X).ToList();
		foreach (ZoneItem o in others)
		{
			ZoneRect r = shown.Out[o.Id];
			int oy = r.Y;
			for (int guard = 0; guard < MaxFitRows * 4; guard++)
			{
				int bottom = -1;
				foreach (ZoneRect q in placed)
				{
					if (Overlap(q, r.X, oy, r.W, r.H))
					{
						bottom = Math.Max(bottom, q.Y + q.H);
					}
				}
				if (bottom < 0)
				{
					break;
				}
				oy = bottom;
			}
			if (oy != r.Y)
			{
				SetRect(o, r.X, oy, r.W, r.H, cols); // 只改被推开的项;没被碰到的项存档坐标原样不动
			}
			placed.Add(new ZoneRect { X = r.X, Y = oy, W = r.W, H = r.H });
		}
		return list;
	}

	/// <summary>某个尺寸档在 cols 列下的格子尺寸(主区域四档见 HeroCols / HeroRowSpan)。</summary>
	public static void PresetDims(ZoneItem it, string size, int cols, int fillRows, out int w, out int h)
	{
		if (it.Type == HeroType)
		{
			w = HeroCols(size, cols);
			h = HeroRowSpan(size, fillRows);
		}
		else
		{
			w = Math.Min(W(size), Math.Max(1, cols));
			h = H(size);
		}
	}

	/// <summary>
	/// 点尺寸标签(定格后的版本):在允许的预设里找下一个和当前 W×H 不同的,原地改尺寸(压到的往下推)。
	/// 返回 null 时 message = "one"(只有一种尺寸)。
	/// </summary>
	public static List<ZoneItem>? CycleSize(IReadOnlyList<ZoneItem> items, string id, int cols, int fillRows, Func<string, string?>? refType, out string? message)
	{
		message = null;
		List<ZoneItem> list = Bake(items, cols, fillRows);
		ZoneItem? me = list.FirstOrDefault((ZoneItem i) => i.Id == id);
		if (me == null || !me.HasPos)
		{
			return null;
		}
		ZoneRect cur = DisplayRect(me, cols, MaxFitRows);
		string[] sizes = SizesOf(me, refType);
		int idx = -1;
		if (me.Type == HeroType)
		{
			idx = Array.IndexOf(sizes, HeroSize(me.Size));
		}
		else
		{
			for (int k = 0; k < sizes.Length; k++)
			{
				PresetDims(me, sizes[k], cols, fillRows, out var pw, out var ph);
				if (pw == cur.W && ph == cur.H)
				{
					idx = k;
					break;
				}
			}
		}
		for (int k = 1; k <= sizes.Length; k++)
		{
			string cand = sizes[((idx < 0) ? (k - 1) : (idx + k)) % sizes.Length];
			PresetDims(me, cand, cols, fillRows, out var w, out var h);
			if (w == cur.W && h == cur.H)
			{
				continue;
			}
			List<ZoneItem>? res = Place(list, id, cur.X, cur.Y, w, h, cols, fillRows);
			if (res != null && me.Type == HeroType)
			{
				ZoneItem? hero = res.FirstOrDefault((ZoneItem i) => i.Id == id);
				if (hero != null)
				{
					hero.Size = cand;
				}
			}
			return res;
		}
		message = "one";
		return null;
	}

	public static bool SameOrder(IReadOnlyList<ZoneItem> a, IReadOnlyList<ZoneItem> b)
	{
		return a.Count == b.Count && a.Select((ZoneItem i) => i.Id).SequenceEqual(b.Select((ZoneItem i) => i.Id));
	}

	/// <summary>
	/// 点尺寸标签:在本组件允许的尺寸里按顺序找下一个「实际版式不同」的尺寸(主区域是「宽 / 半 × 铺满 / 4 行」四档)。
	/// 返回 null 时 message = "one"(当前列数下只有一种版式)或 "nofit:2×2"(这里放不下),界面据此出提示。
	/// fillRows = 主区域「铺满」那一档的可见行数(0 = 用 rows)。
	/// </summary>
	public static string? NextSize(IReadOnlyList<ZoneItem> items, string id, int cols, int rows, Func<string, string?>? refType, out string? message)
	{
		return NextSize(items, id, cols, rows, 0, refType, out message);
	}

	public static string? NextSize(IReadOnlyList<ZoneItem> items, string id, int cols, int rows, int fillRows, Func<string, string?>? refType, out string? message)
	{
		message = null;
		ZoneItem? it = items.FirstOrDefault((ZoneItem i) => i.Id == id);
		if (it == null)
		{
			return null;
		}
		int fill = (fillRows > 0) ? fillRows : rows;
		string[] sizes = SizesOf(it, refType);
		string cur = EffOf(it, cols);
		string mine = NormSize(it.Type, it.Size);
		int idx = Array.IndexOf(sizes, mine);
		string next = mine;
		for (int k = 1; k <= sizes.Length; k++)
		{
			string cand = sizes[((idx < 0 ? 0 : idx) + k) % sizes.Length];
			ZoneItem c = WithSize(it, cand);
			ZoneItem b = WithSize(it, cur);
			string ceff = EffOf(c, cols);
			string beff = EffOf(b, cols);
			if (ItemCols(c, ceff, cols) != ItemCols(b, beff, cols) || ItemRows(c, ceff, fill) != ItemRows(b, beff, fill))
			{
				next = cand;
				break;
			}
		}
		if (next == mine)
		{
			message = "one";
			return null;
		}
		List<ZoneItem> trial = items.Select((ZoneItem i) => (i.Id == id) ? WithSize(i, next) : i).ToList();
		if (Pack(trial, cols, rows, fill).Over.Count > Pack(items, cols, rows, fill).Over.Count)
		{
			ZoneItem t = WithSize(it, next);
			string teff = EffOf(t, cols);
			message = "nofit:" + ItemCols(t, teff, cols) + "×" + ItemRows(t, teff, fill);
			return null;
		}
		return next;
	}

	private static ZoneItem WithSize(ZoneItem it, string size)
	{
		ZoneItem c = it.Clone();
		c.Size = size;
		return c;
	}

	/// <summary>新加组件的默认尺寸 = 允许尺寸里面积最小的那档。</summary>
	public static string SmallestSize(string[] sizes)
	{
		return sizes.OrderBy((string s) => W(s) * H(s)).FirstOrDefault() ?? Small;
	}

	/// <summary>
	/// 读时推导(存档原样不动,编辑器「完成」一次才写新格式):旧版启动页区块 → 组件区。
	/// 新闻是固定新闻条,不进组件区;隐藏的块不迁;旧版没有显示任何组件(默认只有新闻)→ 效果图默认。
	/// 尺寸:游戏时长 4×2(效果图),其余 2×1,保证常见的「任务 + 时长 + 便签 + 日志 + 1 个自建」放得下。
	/// 主区域(英雄区)永远是第一项:老区块文档里没有它(它当年不进布局系统)。
	/// </summary>
	public static List<ZoneItem> FromLegacy(IEnumerable<KeyValuePair<string, bool>>? blocks, Func<string, string?>? refType)
	{
		List<ZoneItem> list = new List<ZoneItem> { new ZoneItem { Id = HeroType, Type = HeroType, Size = HeroWideFill } };
		if (blocks != null)
		{
			int n = 0;
			foreach (KeyValuePair<string, bool> b in blocks)
			{
				string id = b.Key ?? "";
				if (b.Value || id.Length == 0 || id == "news")
				{
					continue;
				}
				ZoneItem? it = null;
				switch (id)
				{
				case "tasks":
					it = new ZoneItem { Type = "tasks", Size = Small };
					break;
				case "playtime":
					it = new ZoneItem { Type = "play", Size = Large };
					break;
				case "notes":
					it = new ZoneItem { Type = "note", Size = Small };
					break;
				case "log":
					it = new ZoneItem { Type = "log", Size = Small };
					break;
				default:
					if (id.StartsWith("custom:", StringComparison.Ordinal) || id.StartsWith("plugin:", StringComparison.Ordinal))
					{
						string[] sizes = RefSizes(refType?.Invoke(id));
						it = new ZoneItem { Type = TypeRef, Ref = id, Size = sizes.Contains(Small) ? Small : sizes[0] };
					}
					break;
				}
				if (it != null)
				{
					it.Id = "m" + n++;
					list.Add(it);
				}
			}
			// 游戏时长(4×2)排在主区域后面第一个 = 效果图的常态版式(右侧顶部是带每日柱状图的「本周游戏时长」);其余保持旧顺序
			ZoneItem? play = list.FirstOrDefault((ZoneItem i) => i.Type == "play");
			if (play != null && list.IndexOf(play) > 1)
			{
				list.Remove(play);
				list.Insert(1, play);
			}
		}
		// 只剩主区域(旧存档里一个组件都没显示)→ 效果图默认
		return (list.Count <= 1) ? Defaults() : list;
	}

	public static string NewId(IReadOnlyList<ZoneItem> items)
	{
		for (int n = 1; ; n++)
		{
			string id = "n" + n;
			if (!items.Any((ZoneItem i) => i.Id == id))
			{
				return id;
			}
		}
	}

	public static List<ZoneItem> CloneAll(IEnumerable<ZoneItem> items)
	{
		return items.Select((ZoneItem i) => i.Clone()).ToList();
	}

	// ————— 存档(UiPrefs.LaunchZone)/ 导入导出 / 布局码 —————

	public static string ToJson(IReadOnlyList<ZoneItem> items)
	{
		using MemoryStream ms = new MemoryStream();
		using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
		{
			w.WriteStartObject();
			w.WriteString("kind", Kind);
			w.WriteNumber("version", 1);
			w.WriteStartArray("items");
			foreach (ZoneItem it in items)
			{
				w.WriteStartObject();
				w.WriteString("id", it.Id);
				w.WriteString("type", it.Type);
				w.WriteString("size", (it.HasPos && it.Type != HeroType) ? EffFromDims(it.W!.Value, it.H!.Value) : NormSize(it.Type, it.Size));
				if (it.Ref != null)
				{
					w.WriteString("ref", it.Ref);
				}
				if (it.Text != null)
				{
					w.WriteString("text", it.Text);
				}
				if (it.Hidden)
				{
					w.WriteBoolean("hidden", true); // 可选字段:收起来的项(旧版读它 = 不存在 = 显示)
				}
				if (it.HasPos)
				{
					// 可选字段(build13):显式格子坐标;旧版不认识就忽略,照旧按顺序排
					w.WriteNumber("x", it.X!.Value);
					w.WriteNumber("y", it.Y!.Value);
					w.WriteNumber("w", it.W!.Value);
					w.WriteNumber("h", it.H!.Value);
					if (it.Cols.HasValue)
					{
						w.WriteNumber("cols", it.Cols.Value); // 可选字段:写坐标时的总列数(全屏自适配)
					}
				}
				w.WriteEndObject();
			}
			w.WriteEndArray();
			w.WriteEndObject();
		}
		return Encoding.UTF8.GetString(ms.ToArray());
	}

	/// <summary>解析失败 / 不是组件区文档返回 null(调用方退回读时推导)。</summary>
	public static List<ZoneItem>? FromJson(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return null;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("kind", out var kind) || kind.GetString() != Kind)
			{
				return null;
			}
			if (!root.TryGetProperty("items", out var arr) || arr.ValueKind != JsonValueKind.Array)
			{
				return null;
			}
			List<ZoneItem> list = new List<ZoneItem>();
			foreach (JsonElement e in arr.EnumerateArray())
			{
				if (e.ValueKind != JsonValueKind.Object)
				{
					continue;
				}
				string type = Str(e, "type") ?? "";
				string? r = Str(e, "ref");
				if ((type != TypeRef && TypeOf(type) == null) || (type == TypeRef && string.IsNullOrEmpty(r)))
				{
					continue; // 不认识的类型丢掉,不让一条坏数据毁掉整个组件区
				}
				string id = Str(e, "id") ?? "";
				if (id.Length == 0 || list.Any((ZoneItem i) => i.Id == id))
				{
					id = NewId(list);
				}
				ZoneItem item = new ZoneItem
				{
					Id = id,
					Type = type,
					Size = NormSize(type, Str(e, "size")),
					Ref = r,
					Text = Str(e, "text"),
					Hidden = (e.TryGetProperty("hidden", out var hid) && hid.ValueKind == JsonValueKind.True)
				};
				int? px = Int(e, "x");
				int? py = Int(e, "y");
				int? pw = Int(e, "w");
				int? ph = Int(e, "h");
				// 四个都在且合理才算显式坐标;缺一个 / 越界就当没有(按顺序排),不让坏数据把组件扔出页面
				if (px.HasValue && py.HasValue && pw.HasValue && ph.HasValue && px.Value >= 0 && py.Value >= 0 && pw.Value >= 1 && ph.Value >= 1 && px.Value < 64 && py.Value < MaxFitRows && pw.Value <= 64 && ph.Value <= MaxFitRows)
				{
					item.X = px;
					item.Y = py;
					item.W = pw;
					item.H = ph;
					int? pc = Int(e, "cols");
					if (pc.HasValue && pc.Value >= 1 && pc.Value <= 64)
					{
						item.Cols = pc;
					}
					if (type != HeroType)
					{
						item.Size = EffFromDims(pw.Value, ph.Value);
					}
				}
				list.Add(item);
			}
			// 旧存档(R35 及更早)里没有主区域 —— 它当年不进布局系统。补到队首,让老存档读进来照样有主区域;
			// 新存档里主区域永远在(收起来时带 hidden),所以这里不会把它「加回来」。
			if (!list.Any((ZoneItem i) => i.Type == HeroType))
			{
				string hid = list.Any((ZoneItem i) => i.Id == HeroType) ? NewId(list) : HeroType;
				list.Insert(0, new ZoneItem { Id = hid, Type = HeroType, Size = HeroWideFill });
			}
			return list;
		}
		catch
		{
			return null;
		}
	}

	private static int? Int(JsonElement e, string name)
	{
		return (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) ? n : null;
	}

	private static string? Str(JsonElement e, string name)
	{
		return (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String) ? v.GetString() : null;
	}

	public static string ToCode(IReadOnlyList<ZoneItem> items)
	{
		return CodePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(ToJson(items)));
	}

	/// <summary>布局码或整段 JSON 都认。</summary>
	public static List<ZoneItem>? FromCodeOrJson(string? text)
	{
		string t = (text ?? "").Trim();
		if (t.StartsWith(CodePrefix, StringComparison.Ordinal))
		{
			try
			{
				t = Encoding.UTF8.GetString(Convert.FromBase64String(t.Substring(CodePrefix.Length).Trim()));
			}
			catch
			{
				return null;
			}
		}
		return FromJson(t);
	}

}
