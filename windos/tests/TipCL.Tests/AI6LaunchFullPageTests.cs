using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

// AI6/L2 启动页整页可自定义:主区域(hero)也是网格里的一项。
// 钉住三件事:①主区域可移动 / 改尺寸 / 收起;②组件区不再有「放满 4 行就失败」的硬容量;
// ③旧存档(UiPrefs.LaunchZone 无 hero 项 / 走 FromLegacy / 走 Defaults)读进来照样渲染成 R35 的版式。
public class AI6LaunchFullPageTests
{
	private static ZoneItem I(string id, string type, string size)
	{
		return new ZoneItem { Id = id, Type = type, Size = size };
	}

	private static string Cells(ZonePack p, IEnumerable<ZoneItem> items)
	{
		return string.Join(" ", items.Where((ZoneItem i) => p.Out.ContainsKey(i.Id)).Select((ZoneItem i) => i.Id + "@" + p.Out[i.Id].X + "," + p.Out[i.Id].Y + "," + p.Out[i.Id].W + "x" + p.Out[i.Id].H));
	}

	// ————— ① 主区域是网格里的一项 —————

	[Fact]
	public void HeroIsTheFirstItemAndCanBeMovedResizedAndHidden()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		Assert.Equal(LaunchZone.HeroType, d[0].Type);
		Assert.False(d[0].Hidden);
		// 14 列 = 1280 宽页面;主区域占左边 10 列 × 4 行,默认三个组件正好排在右边 4 列
		Assert.Equal("hero@0,0,10x4 a@10,0,4x2 b@10,2,2x1 c@12,2,2x1", Cells(LaunchZone.PackFree(d, 14), d));

		// 可移动:拖到第一位后面 = 主区域让位给别的组件
		List<ZoneItem> moved = new List<ZoneItem> { I("z", "clock", "s"), d[0] };
		Assert.Equal("z@0,0,2x1 hero@2,0,10x4", Cells(LaunchZone.PackFree(moved, 14), moved));

		// 可改尺寸:l(宽,10 列)↔ m(半,7 列)
		Assert.Equal(2, LaunchZone.SizesOf(d[0], null).Length);
		Assert.Equal(10, LaunchZone.ItemCols(d[0], LaunchZone.Large, 14));
		Assert.Equal(7, LaunchZone.ItemCols(d[0], LaunchZone.Medium, 14));
		Assert.Equal("m", LaunchZone.NextSize(d, d[0].Id, 14, LaunchZone.MaxFitRows, null, out string? _));

		// 可隐藏:收起来后不占格子(其它组件顶上,主区域那 10 列让给它们)
		List<ZoneItem> hidden = d.Select((ZoneItem i) => (i.Type == LaunchZone.HeroType) ? Hide(i) : i).ToList();
		Assert.Equal("a@0,0,4x2 b@4,0,2x1 c@6,0,2x1", Cells(LaunchZone.PackFree(hidden, 14), hidden));
	}

	private static ZoneItem Hide(ZoneItem it)
	{
		ZoneItem c = it.Clone();
		c.Hidden = true;
		return c;
	}

	[Fact]
	public void HiddenFlagSurvivesSaveAndIsNotWrittenWhenFalse()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		// 可选字段:没隐藏时不写 "hidden"(旧版读它 = 不存在 = 显示)
		Assert.DoesNotContain("hidden", LaunchZone.ToJson(d));
		List<ZoneItem> hidden = d.Select((ZoneItem i) => (i.Type == LaunchZone.HeroType) ? Hide(i) : i).ToList();
		string json = LaunchZone.ToJson(hidden);
		Assert.Contains("\"hidden\":true", json);
		List<ZoneItem>? back = LaunchZone.FromJson(json);
		Assert.NotNull(back);
		// 存档里已经有 hero 项(即便是收起来的),读回来不许自作聪明地再加一个
		Assert.Equal(1, back!.Count((ZoneItem i) => i.Type == LaunchZone.HeroType));
		Assert.True(back.First((ZoneItem i) => i.Type == LaunchZone.HeroType).Hidden);
		Assert.Equal(json, LaunchZone.ToJson(back));
		// 布局码照旧可用
		Assert.Equal(json, LaunchZone.ToJson(LaunchZone.FromCodeOrJson(LaunchZone.ToCode(hidden))!));
	}

	// ————— ② 容量不再有硬上限 —————

	[Fact]
	public void ManyComponentsGrowRowsInsteadOfFailing()
	{
		List<ZoneItem> many = new List<ZoneItem> { LaunchZone.Defaults()[0] };
		for (int k = 0; k < 40; k++)
		{
			many.Add(I("x" + k, "note", LaunchZone.Small));
		}
		ZonePack p = LaunchZone.PackFree(many, 14);
		Assert.Empty(p.Over);
		Assert.Equal(41, p.Out.Count);
		Assert.True(LaunchZone.RowsUsed(p) > LaunchZone.MaxRows, "行数应该按需增:used=" + LaunchZone.RowsUsed(p));
		// 旧语义仍在(显式给 rows 上限时才会收起):4 行放不下这么多
		Assert.NotEmpty(LaunchZone.Pack(many, 14, LaunchZone.MaxRows).Over);
	}

	[Fact]
	public void AddingOneMoreNeverNeedsARemoval()
	{
		// 以前:4 行 × 4 列放满之后「添加」直接拒绝;现在每加一个都只是多一行
		List<ZoneItem> d = new List<ZoneItem>(LaunchZone.Defaults());
		for (int k = 0; k < 12; k++)
		{
			List<ZoneItem> trial = new List<ZoneItem>(d) { I("n" + k, "clock", LaunchZone.Small) };
			Assert.Empty(LaunchZone.PackFree(trial, 14).Over);
			Assert.True(LaunchZone.PackFree(trial, 14).Out.ContainsKey("n" + k));
			d = trial;
		}
	}

	// ————— ③ 旧存档读进来照样是 R35 的版式 —————

	// (a) UiPrefs.LaunchZone 为空、LayoutStoreV2 里有 launch 区块文档 → FromLegacy 读时推导
	[Fact]
	public void LegacyBlocksRenderLikeR35()
	{
		KeyValuePair<string, bool>[] legacy = new KeyValuePair<string, bool>[6]
		{
			new KeyValuePair<string, bool>("news", false),
			new KeyValuePair<string, bool>("tasks", false),
			new KeyValuePair<string, bool>("playtime", false),
			new KeyValuePair<string, bool>("notes", false),
			new KeyValuePair<string, bool>("log", false),
			new KeyValuePair<string, bool>("custom:w-1", false)
		};
		List<ZoneItem> z = LaunchZone.FromLegacy(legacy, (string id) => (id == "custom:w-1") ? "playtime" : null);
		ZonePack p = LaunchZone.PackFree(z, 14);
		// 主区域在左(10 列 × 4 行),游戏时长 4×2 在右上,后续 2×1 依次填右边那 4 列 —— 和 R35 的组件区一致
		Assert.Equal("hero@0,0,10x4 m1@10,0,4x2 m0@10,2,2x1 m2@12,2,2x1 m3@10,3,2x1 m4@12,3,2x1", Cells(p, z));
		Assert.Empty(p.Over);
	}

	// (b) UiPrefs.LaunchZone 为空、也没有任何 launch 文档 → Defaults
	[Fact]
	public void NoSavedZoneFallsBackToDefaults()
	{
		List<ZoneItem> z = LaunchZone.FromLegacy(null, null);
		Assert.Equal("hero:l play:l server:s short:s", string.Join(" ", z.Select((ZoneItem i) => i.Type + ":" + i.Size)));
		Assert.Empty(LaunchZone.PackFree(z, 14).Over);
		// 设置 → 布局 的「已自定义」判定:默认存档写出去再读回来,必须仍然等于默认
		string json = LaunchZone.ToJson(LaunchZone.Defaults());
		Assert.Equal(json, LaunchZone.ToJson(LaunchZone.FromJson(json)!));
		Assert.Equal(json, LaunchZone.ToJson(z));
	}

	// (c) UiPrefs.LaunchZone 是有内容的老 JSON(8 种老类型 + ref),没有 hero 项
	[Fact]
	public void OldSavedJsonWithoutHeroGetsOneAndStaysStable()
	{
		const string old = "{\"kind\":\"tipcl-launch-zone\",\"version\":1,\"items\":["
			+ "{\"id\":\"a\",\"type\":\"play\",\"size\":\"l\"},"
			+ "{\"id\":\"b\",\"type\":\"server\",\"size\":\"s\"},"
			+ "{\"id\":\"c\",\"type\":\"note\",\"size\":\"m\",\"text\":\"x\"},"
			+ "{\"id\":\"d\",\"type\":\"ref\",\"ref\":\"custom:w-1\",\"size\":\"s\"}]}";
		List<ZoneItem>? z = LaunchZone.FromJson(old);
		Assert.NotNull(z);
		Assert.Equal("hero:l play:l server:s note:m ref:s", string.Join(" ", z!.Select((ZoneItem i) => i.Type + ":" + i.Size)));
		Assert.Equal("custom:w-1", z[4].Ref);
		ZonePack p = LaunchZone.PackFree(z, 14);
		Assert.Empty(p.Over);
		Assert.Equal(0, p.Out["hero"].X);
		Assert.Equal(10, p.Out["a"].X);
		// 写出去会补上 hero 项(旧 JSON 的字节会变,但这只发生在编辑器「完成」时,见 LoadZoneItems),
		// 读-写-读必须稳定:不会每次读都多塞一个 hero
		string again = LaunchZone.ToJson(z);
		List<ZoneItem>? twice = LaunchZone.FromJson(again);
		Assert.Equal(again, LaunchZone.ToJson(twice!));
		Assert.Equal(1, twice!.Count((ZoneItem i) => i.Type == LaunchZone.HeroType));
	}

	[Fact]
	public void BrokenItemsStillDoNotRuinTheZone()
	{
		// FromJson 的既有容错:坏数据只丢那一条;补 hero 之后仍然可用
		List<ZoneItem>? z = LaunchZone.FromJson("{\"kind\":\"tipcl-launch-zone\",\"items\":[{\"type\":\"canvas\"},{\"id\":\"r\",\"type\":\"ref\"},{\"id\":\"n\",\"type\":\"note\",\"size\":\"q\"}]}");
		Assert.NotNull(z);
		Assert.Equal("hero:l note:s", string.Join(" ", z!.Select((ZoneItem i) => i.Type + ":" + i.Size)));
		Assert.Null(LaunchZone.FromJson("{\"kind\":\"tipcl-page-layout\",\"items\":[]}"));
		Assert.Null(LaunchZone.FromCodeOrJson("TCLZ1:@@@"));
	}

	// ————— 网格几何:整页可用宽度 —————

	[Fact]
	public void GridSpansTheWholePage()
	{
		// 1280 宽:可用 1200,列宽 74 + 间距 12 ⇒ 14 列
		Assert.Equal(14, LaunchZone.ColsFor(1280.0));
		Assert.Equal(14 * LaunchZone.Col + 13 * LaunchZone.Gap, LaunchZone.SpanW(14));
		// 右边组件区(4 列)在 1280 宽下离页面右边缘:R35 = 24,现在 = 24 + 余数(8)
		double rightGap = 1280.0 - LaunchZone.MarginLeft - LaunchZone.SpanW(14);
		Assert.InRange(rightGap, 16.0, 40.0);
		// 行数不再夹 4:高 1000 的窗口能看见 8 行
		Assert.Equal(8, LaunchZone.RowsFor(1000.0));
		Assert.Equal(LaunchZone.MaxFitRows, LaunchZone.RowsFor(100000.0));
	}

	[Fact]
	public void HeroSizeDependsOnGridWidth()
	{
		// 列数很少时「宽」直接铺满一整行(不能比「半宽」还窄)
		Assert.Equal(3, LaunchZone.ItemCols(I("h", LaunchZone.HeroType, LaunchZone.Large), LaunchZone.Large, 3));
		Assert.Equal(2, LaunchZone.ItemCols(I("h", LaunchZone.HeroType, LaunchZone.Medium), LaunchZone.Medium, 3));
		// 小到两种尺寸看起来一样时,点尺寸标签给「只有一种尺寸」的提示
		Assert.Null(LaunchZone.NextSize(new List<ZoneItem> { I("h", LaunchZone.HeroType, LaunchZone.Large) }, "h", 8, LaunchZone.MaxFitRows, null, out string? msg));
		Assert.Equal("one", msg);
	}
}
