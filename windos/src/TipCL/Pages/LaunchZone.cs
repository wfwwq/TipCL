using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TipCL.Pages;

// 启动页 v3 组件区(效果图 _r35/ref/launch-v3.html,用户定稿,取代 pages3.html 的启动页部分)。
// 规则(R36/AI6 起:整页可自定义):
//   · 整页是一个网格:列宽 74、行高 96、间距 12,列数按页面可用宽度算(宽了就多列,不缩格子);
//   · 主区域(实例名 / 启动 / 联机)也是网格里的一项(HeroType),可拖动 / 改尺寸 / 隐藏,
//     默认宽度 = 总列数 - 4(右边留给组件,和 R35 的「左主区 + 右组件区」同一个观感);
//   · 组件尺寸 2×1 / 2×2 / 4×2 三档;4×2 在窄窗口(< 4 列)按 2×2 摆;
//   · 行数不设硬上限:按需增行,装不下就滚动;只有真的放不进(超过 MaxFitRows)才收起并提示;
//   · build13 起:每项可带显式格子坐标(X / Y / W / H,单位 = 格),拖到哪就停在哪(允许留空),
//     右下角拖动改大小(按格对齐,1×1 到整页宽);落点 / 新尺寸压到别的组件时把被压的往下推,永不叠放;
//   · 没有坐标的项(旧存档 / 新加的)仍按顺序找首个能放下的位置(先行后列),第一次拖动 / 改大小时整体定格成坐标。
// 这里只放纯逻辑(不引用 WPF),测试直接调;界面在 LaunchPage.Zone.cs。

/// <summary>组件区里的一个组件。Type:hero(主区域)/ play / server / short / note / clock / shots / tasks / log / ref。</summary>
public sealed class ZoneItem
{
	public string Id { get; set; } = "";

	public string Type { get; set; } = "";

	/// <summary>s = 2×1,m = 2×2,l = 4×2(主区域的 l / m 按网格宽度算,见 LaunchZone.ItemCols)。</summary>
	public string Size { get; set; } = LaunchZone.Small;

	/// <summary>Type == ref 时指向用户自建组件 / 插件区块(custom:&lt;id&gt; / plugin:&lt;p&gt;:&lt;b&gt;)。</summary>
	public string? Ref { get; set; }

	/// <summary>便签自带的文字;null = 用 UiPrefs.Notes(旧版启动页那张便签)。</summary>
	public string? Text { get; set; }

	/// <summary>收起来了(不占格子、不渲染)。目前只有「主区域」用:隐藏后还能从组件库加回来。缺省 false。</summary>
	public bool Hidden { get; set; }

	/// <summary>显式位置 / 尺寸(单位 = 格;build13 起可选)。四个都有才算数,见 HasPos;没有就按旧的顺序排版。</summary>
	public int? X { get; set; }

	public int? Y { get; set; }

	public int? W { get; set; }

	public int? H { get; set; }

	/// <summary>
	/// 写下这组坐标时网格一共几列(全屏自适配):列数变了时,贴右边的组件跟着贴右,
	/// 「宽 · 默认」的主区域跟着变宽,不再全挤在一边。旧存档没有这个字段 = 不做换算。
	/// </summary>
	public int? Cols { get; set; }

	/// <summary>带了完整的显式格子坐标(拖到哪停在哪)。</summary>
	public bool HasPos => X.HasValue && Y.HasValue && W.HasValue && H.HasValue;

	public ZoneItem Clone()
	{
		return new ZoneItem { Id = Id, Type = Type, Size = Size, Ref = Ref, Text = Text, Hidden = Hidden, X = X, Y = Y, W = W, H = H, Cols = Cols };
	}
}

public struct ZoneRect
{
	public int X;

	public int Y;

	public int W;

	public int H;

	/// <summary>实际版式(窄窗口下 l 按 m 摆)。</summary>
	public string Eff;
}

public sealed class ZonePack
{
	public Dictionary<string, ZoneRect> Out { get; } = new Dictionary<string, ZoneRect>(StringComparer.Ordinal);

	/// <summary>放不下、收起来的组件 id(按顺序)。</summary>
	public List<string> Over { get; } = new List<string>();
}

public sealed class ZoneType
{
	public string Key = "";

	public string Name = "";

	public string Desc = "";

	public string[] Sizes = new string[0];

	public bool Multi;
}

public sealed class WeekPlay
{
	/// <summary>周一 … 周日,单位小时;今天之后为 null。</summary>
	public double?[] Hours = new double?[7];

	public double ThisWeek;

	public double LastWeek;

	public string? Top;

	/// <summary>今天是第几天(0 = 周一)。</summary>
	public int Today;
}

public static class LaunchZone
{
	public const double Col = 74.0;

	public const double Row = 96.0;

	public const double Gap = 12.0;

	public const int WideCols = 4;

	public const int NarrowCols = 2;

	/// <summary>R35 的「最多 4 行」——只留给旧测试 / 旧引用,排版不再按它截断。</summary>
	public const int MaxRows = 4;

	/// <summary>行数上限只做内存兜底(64 行 ≈ 6900px),不是功能上的容量上限。</summary>
	public const int MaxFitRows = 64;

	/// <summary>页面可用区四边留白(整页网格从这四条线里开始算)。</summary>
	public const double MarginLeft = 56.0;

	public const double MarginRight = 24.0;

	public const double MarginTop = 18.0;

	public const double MarginBottom = 24.0;

	/// <summary>页面宽度小于这个值用 2 列(效果图 setWidth:w &lt; 900 ? 2 : 4)。</summary>
	public const double NarrowBelow = 900.0;

	/// <summary>主区域:默认宽度 = 总列数减掉这么多列(右边这几列留给组件,R35 的右侧组件区)。</summary>
	public const int HeroReserveCols = 4;

/// <summary>
	/// 主区域「4 行」那一档的行数(内容约 174px,4 行 = 420px)。另一档是「铺满」= 看得见的行数。
	/// 默认用「铺满」:高度跟着页面走,主区域内容仍旧停在 R35 那个垂直位置附近。
	/// </summary>
	public const int HeroRows = 4;

	// 主区域自己的四档预设(宽度 × 高度):铺满 = 高度跟可见行数走,4 行 = 固定 4 行。
	// 点尺寸标签按这个顺序循环:HeroWideFill → HeroWideShort → HeroHalfFill → HeroHalfShort。
	public const string HeroWideFill = "hf";

	public const string HeroWideShort = "h4";

	public const string HeroHalfFill = "mf";

	public const string HeroHalfShort = "m4";

	public const string Small = "s";

	public const string Medium = "m";

	public const string Large = "l";

	/// <summary>主区域(实例名 / 启动 / 联机)。R36/AI6 起它也是网格里的一项。</summary>
	public const string HeroType = "hero";

	public const string Kind = "tipcl-launch-zone";

	public const string CodePrefix = "TCLZ1:";

	public const string TypeRef = "ref";

	// 组件库顺序 = 效果图 TYPES 顺序,后面接现有内容映射来的两类(下载任务 / 游戏日志)。
	// 主区域排第一:它也是网格里的一项(隐藏后也能从组件库加回来)。
	public static readonly IReadOnlyList<ZoneType> Types = new ZoneType[9]
	{
		new ZoneType { Key = HeroType, Name = "主区域", Desc = "实例名、启动按钮和联机入口", Sizes = new string[4] { HeroWideFill, HeroWideShort, HeroHalfFill, HeroHalfShort } },
		new ZoneType { Key = "play", Name = "游戏时长", Desc = "本周每天玩了多久", Sizes = new string[3] { Medium, Large, Small } },
		new ZoneType { Key = "server", Name = "服务器状态", Desc = "在线人数、延迟、一键加入", Sizes = new string[2] { Small, Medium } },
		new ZoneType { Key = "short", Name = "快捷入口", Desc = "模组、截图、日志、存档文件夹", Sizes = new string[3] { Small, Medium, Large } },
		new ZoneType { Key = "note", Name = "便签", Desc = "记一句话，可以加多张", Sizes = new string[2] { Small, Medium }, Multi = true },
		new ZoneType { Key = "clock", Name = "时钟", Desc = "当前时间和日期", Sizes = new string[2] { Small, Medium } },
		new ZoneType { Key = "shots", Name = "最近截图", Desc = ".minecraft/screenshots 最新几张", Sizes = new string[2] { Medium, Large } },
		new ZoneType { Key = "tasks", Name = "下载任务", Desc = "正在下载和最近完成的任务", Sizes = new string[2] { Small, Medium } },
		new ZoneType { Key = "log", Name = "游戏日志", Desc = "最近一次启动的输出", Sizes = new string[3] { Small, Medium, Large } }
	};

	public static int W(string? size)
	{
		return (size == Large) ? 4 : 2;
	}

	public static int H(string? size)
	{
		return (size == Medium || size == Large) ? 2 : 1;
	}

	public static string Normalize(string? size)
	{
		return (size == Medium || size == Large) ? size! : Small;
	}

	public static string DimLabel(string? size)
	{
		return W(size) + "×" + H(size);
	}

	public static double Px(int x)
	{
		return x * (Col + Gap);
	}

	public static double Py(int y)
	{
		return y * (Row + Gap);
	}

	public static double SpanW(int n)
	{
		return n * Col + (n - 1) * Gap;
	}

	public static double SpanH(int n)
	{
		return n * Row + (n - 1) * Gap;
	}

	/// <summary>
	/// 整页可用宽度能放几列:列宽固定不缩字,宽了就多列(不缩格子),
	/// 左边 56 / 右边 24 是页面留白(和 R35 的英雄区左边距、组件区右边距一致)。
	/// </summary>
	public static int ColsFor(double pageWidth)
	{
		if (double.IsNaN(pageWidth) || pageWidth <= 0.0)
		{
			return WideCols;
		}
		int cols = (int)Math.Floor((pageWidth - MarginLeft - MarginRight + Gap) / (Col + Gap));
		return Math.Max(1, Math.Min(32, cols));
	}

	// ————— 全屏自适配(需求 1.6:全屏时自定义组件看着奇怪) —————
	// 原规则「宽了就多列,不缩格子」在 2560 宽全屏下有 30 多列,4×2 的组件只占右上角一小块,
	// 主区域和组件之间大片空白。现在:窗口比基准大时先整体等比放大网格(格子、间距、卡片内容一起,
	// 在 LaunchPage 里对网格宿主做 LayoutTransform),最多 MaxScale 倍;放大后还有余量才加列。
	// 默认窗口(≤ 基准)Scale = 1,与原来逐像素一致;ColsFor / RowsFor 本身不变(测试按 Scale = 1 写)。

	/// <summary>可用宽度达到这个值(像素,不含左右留白)才开始放大。</summary>
	public const double ScaleBaseWidth = 1320.0;

	/// <summary>可用高度达到这个值(像素,不含上下留白)才开始放大。</summary>
	public const double ScaleBaseHeight = 760.0;

	public const double MaxScale = 1.5;

	/// <summary>按页面尺寸算网格放大倍数:宽高都比基准大才放大,取两者较小的比例,夹在 1 ~ MaxScale。</summary>
	public static double ScaleFor(double pageWidth, double pageHeight)
	{
		if (double.IsNaN(pageWidth) || double.IsNaN(pageHeight) || pageWidth <= 0.0 || pageHeight <= 0.0)
		{
			return 1.0;
		}
		double sw = (pageWidth - MarginLeft - MarginRight) / ScaleBaseWidth;
		double sh = (pageHeight - MarginTop - MarginBottom) / ScaleBaseHeight;
		double s = Math.Min(sw, sh);
		if (s <= 1.0)
		{
			return 1.0;
		}
		// 取到 0.05 一档,窗口拖动时不会每个像素都重排
		return Math.Min(MaxScale, Math.Floor(s * 20.0) / 20.0);
	}

	/// <summary>放大 <paramref name="scale"/> 倍后能放几列(等价于在 1/scale 宽的页面上按原规则算)。</summary>
	public static int ColsFor(double pageWidth, double scale)
	{
		if (scale <= 1.0) return ColsFor(pageWidth);
		return ColsFor(MarginLeft + MarginRight + (pageWidth - MarginLeft - MarginRight) / scale);
	}

	/// <summary>放大 <paramref name="scale"/> 倍后能看到几行。</summary>
	public static int RowsFor(double pageHeight, double scale)
	{
		if (scale <= 1.0) return RowsFor(pageHeight);
		return RowsFor(MarginTop + MarginBottom + (pageHeight - MarginTop - MarginBottom) / scale);
	}

	/// <summary>页面高度能看到几行(超过就滚动;不再夹到 4 行)。</summary>
	public static int RowsFor(double pageHeight)
	{
		if (double.IsNaN(pageHeight) || pageHeight <= 0.0)
		{
			return MaxRows;
		}
		int rows = (int)Math.Floor((pageHeight - MarginTop - MarginBottom + Gap) / (Row + Gap));
		return Math.Max(1, Math.Min(MaxFitRows, rows));
	}

	/// <summary>窄窗口(列数 &lt; 4)下 4×2 换成 2×2 的版式。</summary>
	public static string Eff(string? size, int cols)
	{
		string s = Normalize(size);
		return (cols < WideCols && s == Large) ? Medium : s;
	}

	/// <summary>主区域尺寸归一化:只认四档,别的(含 R35 之前写下的 s / m / l)一律当「宽 · 铺满」。</summary>
	public static string HeroSize(string? size)
	{
		switch (size)
		{
		case HeroWideShort:
		case HeroHalfFill:
		case HeroHalfShort:
			return size!;
		case Medium:
			return HeroHalfFill;
		default:
			return HeroWideFill;
		}
	}

	private static bool HeroHalf(string tok)
	{
		return (tok == HeroHalfFill || tok == HeroHalfShort);
	}

	/// <summary>「4 行」档 = false,「铺满」档 = true。</summary>
	public static bool HeroFills(string? size)
	{
		string tok = HeroSize(size);
		return (tok == HeroWideFill || tok == HeroHalfFill);
	}

	/// <summary>尺寸字段的归一化(主区域四档,其余组件 s / m / l)。</summary>
	public static string NormSize(string? type, string? size)
	{
		return (type == HeroType) ? HeroSize(size) : Normalize(size);
	}

	/// <summary>主区域某一档占几列:宽的 = 总列数 - HeroReserveCols(右边留给组件),半的 = 一半。</summary>
	public static int HeroCols(string? size, int cols)
	{
		int w = (HeroHalf(HeroSize(size)) ? (cols / 2) : ((cols > HeroReserveCols + 2) ? (cols - HeroReserveCols) : cols));
		return Math.Max(2, Math.Min(cols, w));
	}

	/// <summary>主区域某一档占几行:「铺满」= fillRows(看得见的行数),「4 行」= HeroRows。</summary>
	public static int HeroRowSpan(string? size, int fillRows)
	{
		return (HeroFills(size) ? Math.Max(1, fillRows) : HeroRows);
	}

	/// <summary>这一项在当前列数下的实际版式(主区域四档本身就是版式,不降档)。</summary>
	public static string EffOf(ZoneItem it, int cols)
	{
		return (it.Type == HeroType) ? HeroSize(it.Size) : Eff(it.Size, cols);
	}

	/// <summary>这一项占几列:普通组件按尺寸档;主区域见 HeroCols。</summary>
	public static int ItemCols(ZoneItem it, string eff, int cols)
	{
		return (it.Type == HeroType) ? HeroCols(eff, cols) : Math.Min(W(eff), cols);
	}

	/// <summary>这一项占几行:普通组件按尺寸档;主区域见 HeroRowSpan(fillRows = 可见行数)。</summary>
	public static int ItemRows(ZoneItem it, string eff, int fillRows)
	{
		return (it.Type == HeroType) ? HeroRowSpan(eff, fillRows) : H(eff);
	}

	public static ZoneType? TypeOf(string? key)
	{
		foreach (ZoneType t in Types)
		{
			if (t.Key == key)
			{
				return t;
			}
		}
		return null;
	}

	/// <summary>自建组件 / 插件区块能用的尺寸(按它原来的类型)。</summary>
	public static string[] RefSizes(string? widgetType)
	{
		switch (widgetType)
		{
		case "playtime":
			return new string[3] { Medium, Large, Small };
		case "note":
		case "clock":
		case "shortcut":
			return new string[2] { Small, Medium };
		case "divider":
		case "button":
			return new string[1] { Small };
		default:
			return new string[3] { Small, Medium, Large };
		}
	}

	public static string[] SizesOf(ZoneItem it, Func<string, string?>? refType = null)
	{
		if (it.Type == TypeRef)
		{
			return RefSizes((refType != null && it.Ref != null) ? refType(it.Ref) : null);
		}
		return TypeOf(it.Type)?.Sizes ?? new string[1] { Small };
	}

	/// <summary>按顺序给每个组件找首个能放下的位置(先行后列);放不下的进 Over。保证不叠放。收起来的项不占格子。</summary>
	/// <summary>按顺序给每个组件找首个能放下的位置(先行后列);放不下的进 Over。保证不叠放。收起来的项不占格子。</summary>
	public static ZonePack Pack(IReadOnlyList<ZoneItem> list, int cols, int rows)
	{
		return Pack(list, cols, rows, rows);
	}

	/// <summary>
	/// rows = 行数上限(超过就进 Over);fillRows = 主区域「铺满」那一档用的可见行数
	/// (界面传页面能看见的行数,组件区不受它限制:要更多行就加高 + 滚动)。
	/// </summary>
	public static ZonePack Pack(IReadOnlyList<ZoneItem> list, int cols, int rows, int fillRows)
	{
		ZonePack pack = new ZonePack();
		bool[] used = new bool[Math.Max(1, cols * rows)];
		// 1) 带显式坐标的项先按坐标落位(先行后列);窄窗口下宽度夹到列数、超出右边就往左挪(只影响显示,存档坐标不动);
		//    显示时撞上了(只在列数变少时会发生)就在本列往下推,永不叠放
		List<KeyValuePair<int, ZoneItem>> fixedItems = new List<KeyValuePair<int, ZoneItem>>();
		for (int i = 0; i < list.Count; i++)
		{
			if (!list[i].Hidden && list[i].HasPos)
			{
				fixedItems.Add(new KeyValuePair<int, ZoneItem>(i, list[i]));
			}
		}
		foreach (KeyValuePair<int, ZoneItem> kv in fixedItems.OrderBy((KeyValuePair<int, ZoneItem> k) => k.Value.Y!.Value).ThenBy((KeyValuePair<int, ZoneItem> k) => k.Value.X!.Value).ThenBy((KeyValuePair<int, ZoneItem> k) => k.Key))
		{
			ZoneItem it = kv.Value;
			ZoneRect want = DisplayRect(it, cols, rows);
			bool ok = false;
			for (int y = want.Y; y <= rows - want.H && !ok; y++)
			{
				if (Fits(used, cols, want.X, y, want.W, want.H))
				{
					Mark(used, cols, want.X, y, want.W, want.H);
					want.Y = y;
					pack.Out[it.Id] = want;
					ok = true;
				}
			}
			if (!ok)
			{
				pack.Over.Add(it.Id);
			}
		}
		// 2) 没有坐标的项:按顺序找首个能放下的位置(先行后列)
		foreach (ZoneItem it in list)
		{
			if (it.Hidden || it.HasPos)
			{
				continue;
			}
			string eff = EffOf(it, cols);
			int w = ItemCols(it, eff, cols);
			int h = Math.Min(ItemRows(it, eff, fillRows), Math.Max(1, rows));
			bool ok = false;
			for (int y = 0; y <= rows - h && !ok; y++)
			{
				for (int x = 0; x <= cols - w && !ok; x++)
				{
					if (Fits(used, cols, x, y, w, h))
					{
						Mark(used, cols, x, y, w, h);
						pack.Out[it.Id] = new ZoneRect { X = x, Y = y, W = w, H = h, Eff = eff };
						ok = true;
					}
				}
			}
			if (!ok)
			{
				pack.Over.Add(it.Id);
			}
		}
		return pack;
	}

	/// <summary>
	/// 按需增行:行数不设上限(超过 MaxFitRows 才收起);fillRows = 可见行数,主区域「铺满」用它。
	/// 界面排版 / 拖动 / 改尺寸都走这里,所以「行不够」永远不会把组件收起来。
	/// </summary>
	public static ZonePack PackFit(IReadOnlyList<ZoneItem> list, int cols, int fillRows)
	{
		return Pack(list, cols, MaxFitRows, fillRows);
	}

	/// <summary>这批组件实际排到第几行(空 = 0)。</summary>
	public static int RowsUsed(ZonePack pack)
	{
		int rows = 0;
		foreach (ZoneRect r in pack.Out.Values)
		{
			rows = Math.Max(rows, r.Y + r.H);
		}
		return rows;
	}

	private static bool Fits(bool[] used, int cols, int x, int y, int w, int h)
	{
		for (int j = y; j < y + h; j++)
		{
			for (int i = x; i < x + w; i++)
			{
				if (used[j * cols + i])
				{
					return false;
				}
			}
		}
		return true;
	}

	private static void Mark(bool[] used, int cols, int x, int y, int w, int h)
	{
		for (int j = y; j < y + h; j++)
		{
			for (int i = x; i < x + w; i++)
			{
				used[j * cols + i] = true;
			}
		}
	}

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

	// ————— build13:显式格子坐标(拖到哪停在哪 + 右下角改大小) —————

	/// <summary>主区域最小 3×2(再小装不下实例名和「启动游戏」);其余组件最小 1×1。</summary>
	public const int HeroMinW = 3;

	public const int HeroMinH = 2;

	public static int MinW(ZoneItem it)
	{
		return (it.Type == HeroType) ? HeroMinW : 1;
	}

	public static int MinH(ZoneItem it)
	{
		return (it.Type == HeroType) ? HeroMinH : 1;
	}

	/// <summary>任意 W×H 映射到最接近的内容版式:高 ≥ 2 且宽 ≥ 4 = l,高 ≥ 2 = m,其余 = s。</summary>
	public static string EffFromDims(int w, int h)
	{
		if (h >= 2)
		{
			return (w >= WideCols) ? Large : Medium;
		}
		return Small;
	}

	/// <summary>带坐标的项在 cols 列 / rows 行下的显示矩形(宽夹到列数、右边越界往左挪;存档坐标不动)。</summary>
	public static ZoneRect DisplayRect(ZoneItem it, int cols, int rows)
	{
		int c = Math.Max(1, cols);
		int sx = it.X ?? 0;
		int sw = it.W ?? 1;
		// 全屏自适配:按写下坐标时的总列数换算。贴右边的项保持贴右;
		// 从最左边起、右边正好留出 HeroReserveCols 列的主区域(默认那档)跟着变宽。
		if (it.Cols.HasValue && it.Cols.Value != c && it.X.HasValue && it.W.HasValue)
		{
			int baked = it.Cols.Value;
			if (it.Type == HeroType && sx == 0 && sw == baked - HeroReserveCols && c - HeroReserveCols >= 1)
			{
				sw = c - HeroReserveCols;
			}
			else if (sx + sw == baked)
			{
				sx = c - sw;
			}
		}
		int w = Math.Max(1, Math.Min(sw, c));
		int h = Math.Max(1, Math.Min(it.H ?? 1, Math.Max(1, rows)));
		int x = Math.Max(0, Math.Min(sx, c - w));
		int y = Math.Max(0, it.Y ?? 0);
		string eff = (it.Type == HeroType) ? HeroSize(it.Size) : EffFromDims(w, h);
		return new ZoneRect { X = x, Y = y, W = w, H = h, Eff = eff };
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

	/// <summary>效果图默认:主区域(宽)+ 本周游戏时长 4×2 + 服务器 2×1 + 快捷入口 2×1。</summary>
	public static List<ZoneItem> Defaults()
	{
		return new List<ZoneItem>
		{
			new ZoneItem { Id = HeroType, Type = HeroType, Size = HeroWideFill },
			new ZoneItem { Id = "a", Type = "play", Size = Large },
			new ZoneItem { Id = "b", Type = "server", Size = Small },
			new ZoneItem { Id = "c", Type = "short", Size = Small }
		};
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

	// ————— 「本周游戏时长」:按会话起点归到本地日期,周一为一周第一天 —————

	public static WeekPlay Week(IEnumerable<KeyValuePair<string, KeyValuePair<long, long>>> sessions, DateTime nowLocal)
	{
		WeekPlay wp = new WeekPlay();
		int today = ((int)nowLocal.DayOfWeek + 6) % 7;
		wp.Today = today;
		DateTime monday = nowLocal.Date.AddDays(-today);
		DateTime lastMonday = monday.AddDays(-7);
		double[] hours = new double[7];
		Dictionary<string, double> byInst = new Dictionary<string, double>(StringComparer.Ordinal);
		foreach (KeyValuePair<string, KeyValuePair<long, long>> s in sessions)
		{
			long start = s.Value.Key;
			long dur = s.Value.Value;
			if (dur <= 0)
			{
				continue;
			}
			DateTime at = DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime;
			double h = dur / 3600.0;
			if (at >= monday && at < monday.AddDays(7))
			{
				hours[(at.Date - monday).Days] += h;
				wp.ThisWeek += h;
				byInst.TryGetValue(s.Key ?? "", out var cur);
				byInst[s.Key ?? ""] = cur + h;
			}
			else if (at >= lastMonday && at < monday)
			{
				wp.LastWeek += h;
			}
		}
		for (int i = 0; i < 7; i++)
		{
			wp.Hours[i] = (i <= today) ? hours[i] : null;
		}
		if (byInst.Count > 0)
		{
			KeyValuePair<string, double> top = byInst.OrderByDescending((KeyValuePair<string, double> kv) => kv.Value).First();
			if (top.Value > 0.0 && top.Key.Length > 0)
			{
				wp.Top = top.Key;
			}
		}
		return wp;
	}

	/// <summary>大数字 + 单位:不到 1 小时按分钟,否则一位小数的小时。</summary>
	public static KeyValuePair<string, string> HoursText(double hours)
	{
		if (hours < 1.0)
		{
			return new KeyValuePair<string, string>(((int)Math.Round(hours * 60.0)).ToString(), "分钟");
		}
		return new KeyValuePair<string, string>(hours.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), "小时");
	}

	/// <summary>「比上周多 1.4 小时」/「比上周少 …」/「和上周一样」。</summary>
	public static string DiffText(WeekPlay wp, bool withUnit)
	{
		double d = wp.ThisWeek - wp.LastWeek;
		if (Math.Abs(d) < 1.0 / 60.0)
		{
			return "和上周一样";
		}
		KeyValuePair<string, string> t = HoursText(Math.Abs(d));
		string unit = (withUnit || t.Value != "小时") ? (" " + t.Value) : "";
		return ((d > 0.0) ? "比上周多 " : "比上周少 ") + t.Key + unit;
	}
}
