using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

// build13 启动页「自由摆放 + 右下角改大小」:每项可带显式格子坐标(X / Y / W / H)。
// 钉住:①旧存档(没有坐标)排版不变,第一次拖动 / 改大小时整体定格;②拖到哪停在哪(允许留空),
// 压到的往下推、永不叠放;③任意 W×H 映射到 s / m / l 内容版式;④JSON / 布局码往返新字段,旧码照样导入;
// ⑤窄窗口只夹显示,不改存档坐标。
public class Build13LaunchFreeGridTests
{
	private const int Fit = 6;

	private static string Cells(ZonePack p, IEnumerable<ZoneItem> items)
	{
		return string.Join(" ", items.Where((ZoneItem i) => p.Out.ContainsKey(i.Id)).Select((ZoneItem i) => i.Id + "@" + p.Out[i.Id].X + "," + p.Out[i.Id].Y + "," + p.Out[i.Id].W + "x" + p.Out[i.Id].H));
	}

	private static void AssertNoOverlap(ZonePack p)
	{
		List<ZoneRect> rs = p.Out.Values.ToList();
		for (int i = 0; i < rs.Count; i++)
		{
			for (int j = i + 1; j < rs.Count; j++)
			{
				ZoneRect a = rs[i];
				ZoneRect b = rs[j];
				Assert.False(a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H, "overlap");
			}
		}
	}

	[Fact]
	public void BakeKeepsTheLegacyLayoutAndWritesCoords()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		string before = Cells(LaunchZone.PackFit(d, 14, Fit), d);
		Assert.False(LaunchZoneEditing.IsBaked(d));
		List<ZoneItem> baked = LaunchZoneEditing.Bake(d, 14, Fit);
		Assert.True(baked.All((ZoneItem i) => i.HasPos));
		Assert.Equal(before, Cells(LaunchZone.PackFit(baked, 14, Fit), baked));
		// 原列表不被改(撤销栈靠整份替换)
		Assert.False(LaunchZoneEditing.IsBaked(d));
	}

	[Fact]
	public void DropStaysWhereItIsAndLeavesGaps()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		// 把快捷入口(c,2×1)拖到第 5 行右边:其它项原地不动,c 停在 (12,5),中间留空
		List<ZoneItem> moved = LaunchZoneEditing.Place(d, "c", 12, 5, 2, 1, 14, Fit)!;
		ZonePack p = LaunchZone.PackFit(moved, 14, Fit);
		Assert.Equal("hero@0,0,10x6 a@10,0,4x2 b@10,2,2x1 c@12,5,2x1", Cells(p, moved));
		AssertNoOverlap(p);
	}

	[Fact]
	public void DropOnTopOfAnotherPushesItDown()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		// b(2×1)放到 a(4×2)左上角:a 被推到 b 下面,永不叠放
		List<ZoneItem> moved = LaunchZoneEditing.Place(d, "b", 10, 0, 2, 1, 14, Fit)!;
		ZonePack p = LaunchZone.PackFit(moved, 14, Fit);
		Assert.Equal(10, p.Out["b"].X);
		Assert.Equal(0, p.Out["b"].Y);
		Assert.Equal(1, p.Out["a"].Y);
		AssertNoOverlap(p);
	}

	[Fact]
	public void ResizeIsClampedAndMapsToContentVariants()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		List<ZoneItem> big = LaunchZoneEditing.Place(d, "b", 10, 2, 99, 3, 14, Fit)!;
		ZoneItem b = big.First((ZoneItem i) => i.Id == "b");
		Assert.Equal(14, b.W); // 最宽 = 整页列数,越过右边就整体往左挪
		Assert.Equal(0, b.X);
		Assert.Equal(3, b.H);
		Assert.Equal(LaunchZone.Large, b.Size);
		AssertNoOverlap(LaunchZone.PackFit(big, 14, Fit));
		List<ZoneItem> tiny = LaunchZoneEditing.Place(d, "b", 10, 2, 0, 0, 14, Fit)!;
		ZoneItem t = tiny.First((ZoneItem i) => i.Id == "b");
		Assert.Equal(1, t.W);
		Assert.Equal(1, t.H);
		Assert.Equal(LaunchZone.Small, LaunchZone.EffFromDims(1, 1));
		Assert.Equal(LaunchZone.Medium, LaunchZone.EffFromDims(3, 2));
		Assert.Equal(LaunchZone.Large, LaunchZone.EffFromDims(5, 4));
		// 主区域最小 3×2
		List<ZoneItem> h = LaunchZoneEditing.Place(d, "hero", 0, 0, 1, 1, 14, Fit)!;
		ZoneItem hero = h.First((ZoneItem i) => i.Id == "hero");
		Assert.Equal(LaunchZone.HeroMinW, hero.W);
		Assert.Equal(LaunchZone.HeroMinH, hero.H);
	}

	[Fact]
	public void JsonAndCodeRoundTripCoordsAndOldCodesStillImport()
	{
		List<ZoneItem> d = LaunchZoneEditing.Place(LaunchZone.Defaults(), "c", 3, 7, 3, 2, 14, Fit)!;
		string json = LaunchZoneEditing.ToJson(d);
		List<ZoneItem> back = LaunchZoneEditing.FromCodeOrJson(LaunchZoneEditing.ToCode(d))!;
		Assert.Equal(json, LaunchZoneEditing.ToJson(back));
		ZoneItem c = back.First((ZoneItem i) => i.Id == "c");
		Assert.Equal(3, c.X);
		Assert.Equal(7, c.Y);
		Assert.Equal(3, c.W);
		Assert.Equal(2, c.H);
		// 旧码(没有坐标)照样导入,排版和以前一样
		List<ZoneItem> old = LaunchZoneEditing.FromCodeOrJson(LaunchZoneEditing.ToCode(LaunchZone.Defaults()))!;
		Assert.False(LaunchZoneEditing.IsBaked(old));
		// 坏坐标(缺一个)当没有
		List<ZoneItem> bad = LaunchZoneEditing.FromJson("{\"kind\":\"tipcl-launch-zone\",\"version\":1,\"items\":[{\"id\":\"a\",\"type\":\"clock\",\"size\":\"s\",\"x\":1,\"y\":2,\"w\":2}]}")!;
		Assert.False(bad.First((ZoneItem i) => i.Id == "a").HasPos);
	}

	[Fact]
	public void NarrowWindowClampsDisplayOnlyAndNeverOverlaps()
	{
		List<ZoneItem> d = LaunchZoneEditing.Bake(LaunchZone.Defaults(), 14, Fit);
		string saved = LaunchZoneEditing.ToJson(d);
		ZonePack narrow = LaunchZone.PackFit(d, 4, Fit);
		Assert.Empty(narrow.Over);
		Assert.All(narrow.Out.Values, (ZoneRect r) => Assert.True(r.X + r.W <= 4));
		AssertNoOverlap(narrow);
		Assert.Equal(saved, LaunchZoneEditing.ToJson(d));
	}

	[Fact]
	public void CycleSizeStepsThroughPresetsInPlace()
	{
		List<ZoneItem> d = LaunchZone.Defaults();
		List<ZoneItem> next = LaunchZoneEditing.CycleSize(d, "b", 14, Fit, null, out string? msg)!;
		Assert.Null(msg);
		ZoneItem b = next.First((ZoneItem i) => i.Id == "b");
		Assert.Equal(10, b.X);
		Assert.Equal(2, b.Y);
		Assert.Equal(2, b.W);
		Assert.Equal(2, b.H); // server:s → m
		AssertNoOverlap(LaunchZone.PackFit(next, 14, Fit));
	}
}
