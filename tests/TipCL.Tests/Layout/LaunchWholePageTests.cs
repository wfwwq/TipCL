// AI6-L1:启动页「整页可自定义」的净增量用例(英雄区进布局系统)。
//   1 LaunchWholePageModelTests —— 纯模型:旧存档兼容(文档里没有 hero ⇒ 读入时插到首位,文档本身不动)、
//                                  默认布局形状(英雄区整行 + 新闻整行)、文档里已有 hero 时完全照文档;
//   2 LaunchWholePageHostTests  —— 无头真宿主:宿主盖住整页(AI 预检条跟着英雄区块走)、
//                                  英雄区可隐藏 / 可移动之后渲染稳定、放得下就填满 / 放不下照常滚动(不再有硬容量上限)。
// 夹具:LayoutStoreDir(LayoutMoreTests.cs)把布局存储指到临时目录,不碰真实数据根;
// 碰 LayoutStoreV2 静态状态的用例同属「TipCL 真机交互回归」集合(不并行)。
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Launch;
using TipCL.App.Pages.Layout;
using TipCL.Core;
using TipCL.Core.Launcher.Layout;
using TipCL.Tests.App;
using Xunit;

namespace TipCL.Tests.Layout;

// ————————————————————————— 1 纯模型:旧存档兼容 + 默认形状 —————————————————————————

public class LaunchWholePageModelTests
{
    private const string Hero = LayoutEngine.LaunchHeroBlockId;

    // 启动页交给宿主的内置块(与 LaunchPage.BuildHero 的清单同序同显隐)
    private static List<LayoutBlockRef> Refs() => new()
    {
        new LayoutBlockRef(Hero, true),
        new LayoutBlockRef("news", true),
        new LayoutBlockRef("tasks", false),
        new LayoutBlockRef("playtime", false),
        new LayoutBlockRef("notes", false),
        new LayoutBlockRef("log", false),
    };

    private static PageLayoutV2 Doc(string mode, params BlockLayout[] blocks)
    {
        var page = new PageLayoutV2 { Mode = mode };
        page.Blocks.AddRange(blocks);
        return page;
    }

    [Fact]
    public void OldStackDoc_WithoutHero_HeroGoesFirst_DocOrderAndHiddenKept_DocNotTouched()
    {
        // 改动前的存档:stack 纵向流、没有 hero 块(那时英雄区还不进布局系统)
        PageLayoutV2 doc = Doc(LayoutSchema.ModeStack,
            new BlockLayout { Id = "log", Hidden = false },
            new BlockLayout { Id = "news", Hidden = true },
            new BlockLayout { Id = "tasks", Hidden = true });

        LayoutPageState state = LayoutEngine.LoadState(LayoutEngine.LaunchHeroPageId, doc, Refs(), true);

        // 英雄区插到首位(否则"缺失块追加到末尾"会把它排到页面最下面),其余顺序一个字不动
        Assert.Equal(new[] { Hero, "log", "news", "tasks", "playtime", "notes" }, state.Order.ToArray());
        // 英雄区默认可见,整行;文档里自己的显隐照旧
        Assert.DoesNotContain(Hero, state.Hidden);
        Assert.Equal(LayoutSchema.ColsDefault, state.Spans[Hero]);
        Assert.Contains("news", state.Hidden);
        Assert.Contains("tasks", state.Hidden);
        Assert.Contains("playtime", state.Hidden);   // 文档里缺、白名单默认隐藏 ⇒ 隐藏
        Assert.Equal(new[] { Hero, "log" }, state.VisibleIds().ToArray());

        // 读时推导只在内存里:磁盘上那份文档一个字节都不该变(没有凭空多出 hero 块)
        Assert.Equal(3, doc.Blocks.Count);
        Assert.DoesNotContain(doc.Blocks, b => b.Id == Hero);
    }

    [Fact]
    public void OldGridDoc_WithoutHero_HeroTakesFirstRow_OthersShiftDown_NoOverlap()
    {
        // 改动前的存档(R35 起网格默认):新闻在第 0 行整行,下载任务 / 游戏时长各占半行
        PageLayoutV2 doc = Doc(LayoutSchema.ModeGrid,
            new BlockLayout { Id = "news", X = 0, Y = 0, W = 12, H = 1, Span = 12 },
            new BlockLayout { Id = "tasks", X = 0, Y = 1, W = 6, H = 1, Span = 6 },
            new BlockLayout { Id = "playtime", X = 6, Y = 1, W = 6, H = 1, Span = 6 });

        LayoutPageState state = LayoutEngine.LoadState(LayoutEngine.LaunchHeroPageId, doc, Refs(), true);
        Assert.Equal(Hero, state.Order[0]);

        List<LayoutCell> cells = LayoutGrid.Pack(state.Page);
        LayoutCell C(string id) => cells.Single(c => c.Id == id);
        // 英雄区整行坐进第 0 行,原来的块被顶下去(不丢、不重叠)
        Assert.Equal((0, 0, 12), (C(Hero).X, C(Hero).Y, C(Hero).W));
        Assert.Equal(1, C("news").Y);
        Assert.Equal(12, C("news").W);
        Assert.All(cells, c => Assert.True(c.Y >= 0));
        PageDefaultsV3ModelTests.AssertNoOverlap(cells);
    }

    [Fact]
    public void DocThatAlreadyHasHero_IsRespected_HiddenStaysHidden_AndOrderKept()
    {
        // 用户把英雄区藏起来 / 挪到中间之后的存档:读入必须照文档(不许"热心"地把它提回首位或改成可见)
        PageLayoutV2 doc = Doc(LayoutSchema.ModeGrid,
            new BlockLayout { Id = "news", X = 0, Y = 0, W = 12, H = 1, Span = 12 },
            new BlockLayout { Id = Hero, X = 0, Y = 1, W = 12, H = 1, Span = 12, Hidden = true },
            new BlockLayout { Id = "tasks", X = 0, Y = 2, W = 6, H = 1, Span = 6 });

        LayoutPageState state = LayoutEngine.LoadState(LayoutEngine.LaunchHeroPageId, doc, Refs(), true);

        Assert.Equal(new[] { "news", Hero, "tasks", "playtime", "notes", "log" }, state.Order.ToArray());
        Assert.Contains(Hero, state.Hidden);
        Assert.Equal(new[] { "news", "tasks" }, state.VisibleIds().ToArray());
    }

    [Fact]
    public void DefaultLayout_IsHeroRow0_NewsRow1_OthersHidden()
    {
        // 没存档时的默认:英雄区(改动前是"固定层")整行在最上面,新闻整行第二行 —— 其余 4 块仍默认隐藏。
        // 这是"默认观感等同现状"的数据面:英雄区仍在页面最上面那块大区域里,新闻仍在它下面。
        PageLayoutV2 p = PageDefaultLayouts.LaunchContent();
        Assert.Equal(LayoutSchema.ModeGrid, p.Mode);
        Assert.Equal(LayoutSchema.ColsDefault, p.Cols);
        Assert.Equal(new[] { Hero, "news" }, p.Blocks.Where(b => !b.Hidden).Select(b => b.Id).ToArray());
        Assert.Equal((0.0, 0.0, 12.0), (p.Blocks[0].X, p.Blocks[0].Y, p.Blocks[0].W));
        Assert.Equal((0.0, 1.0, 12.0), (p.Blocks[1].X, p.Blocks[1].Y, p.Blocks[1].W));
    }

    [Fact]
    public void OtherPages_AreNotAffectedByTheLaunchHeroInjection()
    {
        // 这条规则只认启动页:同样"白名单里有、文档里没有"的块在别的页仍然追加到末尾
        PageLayoutV2 doc = Doc(LayoutSchema.ModeStack, new BlockLayout { Id = "list" });
        var refs = new List<LayoutBlockRef> { new("header", true), new("list", true) };
        LayoutPageState state = LayoutEngine.LoadState("playtime", doc, refs, true);
        Assert.Equal(new[] { "list", "header" }, state.Order.ToArray());
    }
}

// ————————————————————————— 2 无头真宿主 —————————————————————————

[Collection("TipCL 真机交互回归")]
public class LaunchWholePageHostTests
{
    private const string Hero = LayoutEngine.LaunchHeroBlockId;

    // 无头会话里 RunJobs 不触发 Measure/Arrange:显式推几拍渲染计时器(软填充会在 Arrange 里补量一趟,
    // 所以多推两拍,让"填满"落到稳态)
    private static void Render()
    {
        for (int i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
        }
    }

    // 块卡片 = 带 Tag = 块 id 的 Border(LayoutCard 构造时写的)
    private static Control? CardOf(Control root, string id)
        => root.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Tag is string tag && tag == id);

    [Fact]
    public void LaunchPage_HostCoversWholePage_HeroIsTheFirstBlock()
    {
        using LayoutStoreDir dir = new("l1whole");
        TestApp.Run(() =>
        {
            var page = new LaunchPage();
            // 根只剩一层:背景图 + 遮罩 + 区块宿主(同一格叠放),不再有"英雄区一行 / 内容区一行"
            var root = Assert.IsAssignableFrom<Panel>(page.Content);
            Assert.Equal(3, root.Children.Count);
            BlockHost host = Assert.IsType<BlockHost>(root.Children[2]);
            Assert.Same(page.Blocks, host);
            Assert.Equal(0, Grid.GetRow(host));
            Assert.Equal(1, Grid.GetRowSpan(host));
            Assert.Equal(1, Grid.GetColumnSpan(host));

            // 整页 6 块:英雄区第 0 块,默认网格(文档里没有 launch 时用出厂布局)
            Assert.Equal(6, host.SpecCount);
            LayoutPageState state = host.Editor.State;
            Assert.Equal(Hero, state.Order[0]);
            Assert.Equal(LayoutSchema.ModeGrid, state.Page.Mode);
            Assert.Equal(new[] { Hero, "news" }, state.VisibleIds().ToArray());
            // 英雄区本体就是这一块的内容,并且挂着「吃掉剩余高度」的标记
            Assert.NotNull(page.Hero);
            Assert.True(LayoutFill.GetFillsBody(page.Hero));
            // AI 预检条挂进英雄区(跟着这块走,不单独漂在外面)
            AssertPreflightBarLivesInsideHero(page);
        });
    }

    // AI 预检条的宿主必须是英雄区(LaunchPage.AiPreflight 把它加进 _hero.Children)
    private static void AssertPreflightBarLivesInsideHero(LaunchPage page)
    {
        page.ShowPreflightBar(PyDictOf(), blocking: false);
        var hero = Assert.IsType<StackPanel>(page.Hero);
        Assert.Contains(hero.Children, c => ReferenceEquals(c, page.PreflightBar));
    }

    private static PyDict PyDictOf() => new() { ["error_count"] = 0L, ["warn_count"] = 1L };

    [Fact]
    public void Hero_ContentDoesNotTakeClicksInEditMode()
    {
        using LayoutStoreDir dir = new("l1hit");
        TestApp.Run(() =>
        {
            var page = new LaunchPage();
            var win = new Window { Content = page, Width = 900, Height = 550 };
            win.Show();
            try
            {
                BlockHost host = page.Blocks!;
                Render();
                Assert.True(host.EnterEdit());
                Render();
                // 编辑态:每一块的内容都不接点击(拖动时不会误点「启动游戏」等)——
                // 英雄区走的就是其它块同一条路(LayoutCard.SetEdit 把内容体设成不参与命中测试)
                ContentControl? body = ContentHost(page.Hero!);
                Assert.NotNull(body);
                Assert.False(body!.IsHitTestVisible);
                Assert.Equal(1.0, page.Hero!.Opacity);   // 不再有 45% 压暗

                host.Editor.ExitEdit();
                Render();
                Assert.True(body.IsHitTestVisible);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // 块内容体的宿主:从内容元素往上找第一个 ContentControl(= LayoutCard 的 _body)
    private static ContentControl? ContentHost(Control content)
    {
        for (Visual? cur = content.GetVisualParent(); cur != null; cur = cur.GetVisualParent())
        {
            if (cur is ContentControl cc)
            {
                return cc;
            }
        }
        return null;
    }

    [Fact]
    public void Hero_CanBeHiddenAndRestored_RendersStably()
    {
        using LayoutStoreDir dir = new("l1hide");
        TestApp.Run(() =>
        {
            var page = new LaunchPage();
            var win = new Window { Content = page, Width = 900, Height = 550 };
            win.Show();
            try
            {
                BlockHost host = page.Blocks!;
                Render();
                Assert.NotNull(CardOf(host.Root, Hero));

                // 隐藏英雄区(编辑态的"眼睛"走的就是这条路):块从画面上消失,其它块照常渲染
                host.Editor.SetBlockHidden(Hero, true);
                Render();
                Assert.Contains(Hero, host.Editor.State.Hidden);
                Assert.DoesNotContain(Hero, host.Editor.State.VisibleIds());
                Assert.Null(CardOf(host.Root, Hero));
                Assert.NotNull(CardOf(host.Root, "news"));

                // 找回:回到首位、照旧渲染
                host.Editor.SetBlockHidden(Hero, false);
                Render();
                Assert.DoesNotContain(Hero, host.Editor.State.Hidden);
                Assert.Equal(Hero, host.Editor.State.Order[0]);
                Assert.NotNull(CardOf(host.Root, Hero));
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void Hero_CanBeMovedToTheBottom_RendersStably_NoOverlap()
    {
        using LayoutStoreDir dir = new("l1move");
        TestApp.Run(() =>
        {
            var page = new LaunchPage();
            var win = new Window { Content = page, Width = 900, Height = 550 };
            win.Show();
            try
            {
                BlockHost host = page.Blocks!;
                Render();

                // 拖动 / 改坐标等价物:把英雄区挪到第 2 行,新闻挪到第 0 行(编辑态拖拽最终写的就是这些字段)
                host.Editor.MutatePage(p =>
                {
                    BlockLayout hero = p.Blocks.First(b => b.Id == Hero);
                    hero.X = 0; hero.Y = 2; hero.W = 12; hero.H = 1; hero.Span = 12;
                    BlockLayout news = p.Blocks.First(b => b.Id == "news");
                    news.X = 0; news.Y = 0; news.W = 12; news.H = 1; news.Span = 12;
                });
                Render();

                List<LayoutCell> cells = LayoutGrid.Pack(host.Editor.State.Page);
                Assert.Equal(2, cells.Single(c => c.Id == Hero).Y);
                Assert.Equal(0, cells.Single(c => c.Id == "news").Y);
                PageDefaultsV3ModelTests.AssertNoOverlap(cells);
                // 两块都还在画面上,英雄区块仍是整行
                Assert.NotNull(CardOf(host.Root, Hero));
                Assert.NotNull(CardOf(host.Root, "news"));
                Assert.Equal(12.0, host.Editor.State.Page.Blocks.First(b => b.Id == Hero).W);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void ContentArea_FillsWhenItFits_AndScrollsWhenItDoesNot()
    {
        using LayoutStoreDir dir = new("l1fill");
        TestApp.Run(() =>
        {
            var page = new LaunchPage();
            var win = new Window { Content = page, Width = 900, Height = 550 };
            win.Show();
            try
            {
                BlockHost host = page.Blocks!;
                Render();

                // 默认(英雄区 + 新闻):内容放得下 ⇒ 英雄区块把剩余高度吃掉,外层没有可滚动的余量
                Control heroCard = CardOf(host.Root, Hero)!;
                double filled = heroCard.Bounds.Height;
                Assert.True(filled > 120.0, "英雄区块应吃掉剩余高度(实测 " + filled + ")");
                Assert.False(host.ScrollBy(-1), "放得下的时候不该出现可滚动余量");

                // —— 默认观感等同改动前(改动前:英雄区在根 Grid 的 * 行里垂直居中,新闻在 Auto 行贴着页面底部)——
                // ① 英雄区内容仍在它那块区域里垂直居中(上下留白相等,容差 2px)
                Control hero = page.Hero!;
                Point? heroTop = hero.TranslatePoint(new Point(0.0, 0.0), heroCard);
                Assert.NotNull(heroTop);
                double above = heroTop!.Value.Y;
                double below = heroCard.Bounds.Height - above - hero.Bounds.Height;
                Assert.True(Math.Abs(above - below) <= 2.0, "英雄区应垂直居中(上 " + above + " / 下 " + below + ")");
                // ② 新闻块紧跟在英雄区下面(改动前它贴页面底部,现在由英雄区把它顶到同一位置)
                Control newsCard = CardOf(host.Root, "news")!;
                Point? newsTop = newsCard.TranslatePoint(new Point(0.0, 0.0), host.Root);
                Assert.NotNull(newsTop);
                Assert.True(newsTop!.Value.Y >= heroCard.Bounds.Bottom - 1.0, "新闻块不该压在英雄区上");

                // 把默认隐藏的四块全显示出来(日志卡本身 240 高)⇒ 其它块就占满了一屏,英雄区块只能收回内容高:
                // 此时页面必须照常能往下滚 —— 这就是"组件区不再有硬容量上限:放满了也能滚到",而不是被裁掉
                foreach (string id in new[] { "tasks", "playtime", "notes", "log" })
                {
                    host.Editor.SetBlockHidden(id, false);
                }
                Render();
                Assert.True(host.ScrollBy(-1), "内容放不下时必须还能往下滚(不许裁掉下面的块)");
                double natural = CardOf(host.Root, Hero)!.Bounds.Height;
                Assert.True(natural < filled, "放不下时英雄区块应收回内容高(" + natural + " < " + filled + ")");
                Assert.NotNull(CardOf(host.Root, "log"));
            }
            finally
            {
                win.Close();
            }
        });
    }
}