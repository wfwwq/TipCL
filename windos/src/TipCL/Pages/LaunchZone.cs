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
		=> Pack(list, cols, rows, fillRows, ordered: false);

	/// <summary>基础排列：不让后面的小卡片回填到前面大卡片之前的空位，拖拽布局仍按原算法。</summary>
	public static ZonePack PackHome(IReadOnlyList<ZoneItem> list, int cols, int fillRows)
		=> Pack(list, cols, MaxFitRows, fillRows, ordered: true);

	private static ZonePack Pack(IReadOnlyList<ZoneItem> list, int cols, int rows, int fillRows, bool ordered)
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
		int firstRow = 0;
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
			for (int y = firstRow; y <= rows - h && !ok; y++)
			{
				for (int x = 0; x <= cols - w && !ok; x++)
				{
					if (Fits(used, cols, x, y, w, h))
					{
						Mark(used, cols, x, y, w, h);
						if (ordered) firstRow = y;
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

	public static List<ZoneItem> HomeCards(IEnumerable<string>? saved) => HomeCards(saved, false);

	public static List<ZoneItem> HomeCards(IEnumerable<string>? saved, bool compact)
	{
		var defaults = Defaults();
		var cards = new HomeCardOptions(defaults.Skip(1).Select(i => (i.Type, i.Type, true)), saved, compact);
		var items = new List<ZoneItem> { defaults[0] };
		foreach (var card in cards.Cards)
		{
			var item = defaults.Single(i => i.Type == card.Id);
			item.Hidden = !card.Visible;
			items.Add(item);
		}
		return items;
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
