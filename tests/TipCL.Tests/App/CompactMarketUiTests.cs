using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Ai;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CompactMarketUiTests
{
    private static IEnumerable<T> Find<T>(Control root) where T : Control =>
        root.GetVisualDescendants().OfType<T>();

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyVisible);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
    }

    private static void WithoutPack(Window window, Action check)
    {
        using (ExtensionScope.Use())
        {
            SimpleLayoutHost.Refresh(window);
            Tick();
            check();
        }
        SimpleLayoutHost.Refresh(window);
        Tick();
    }

    private static void Run(Action<Window> test) => TestApp.Run(() =>
    {
        using var pack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        using var stub = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        var home = Directory.CreateTempSubdirectory();
        var original = Utils.ROOT;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        var window = new Window { Width = 720, Height = 480 };
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            SimpleLayoutHost.Connect(window);
            test(window);
        }
        finally
        {
            window.Close();
            Tick();
            SynchronizationContext.SetSynchronizationContext(previous);
            Utils.SetRoot(original);
            Config.Reset();
            home.Delete(true);
        }
    });

    [Fact]
    public void ResultsDetailsAndRepairKeepTheOriginalCommandsAndTrustState() => Run(window =>
    {
        var index = Path.Combine(Utils.ROOT, "index.json");
        File.WriteAllText(index, """{"schema":1,"plugins":[{"id":"test.sample","name":"Sample","summary":"Summary","version":"1.0.0","runtime":"node","download":{"url":"https://example.invalid/test.zip","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}}]}""");
        Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { index });
        var dirs = new PluginDirs(Utils.ROOT);
        var store = new ExtensionPackStore(dirs, ExtensionPacks.Store.Catalog);
        var page = new PluginsPage(dirs, new PluginStateStore(dirs.StateFile), store);
        Button? Card() => Find<Button>(page).SingleOrDefault(b => b.Tag as string == "test.sample");
        window.Content = page;
        window.Show();
        var elapsed = Stopwatch.StartNew();
        while (Card() == null && elapsed.Elapsed < TimeSpan.FromSeconds(5)) { Tick(); Thread.Sleep(10); }
        Tick();
        Assert.NotNull(Card());
        var search = Assert.Single(Find<TextBox>(page));
        search.Text = "Sample";
        Tick();
        var card = Card()!;
        var install = Assert.Single(((Grid)card.Parent!).Children.OfType<Button>(), b => b != card);
        Assert.True(install.IsEffectivelyVisible);
        Assert.Empty(Find<Button>(card));
        Assert.Equal(2, Assert.IsType<Grid>(card.Content).ColumnDefinitions.Count);
        WithoutPack(window, () =>
        {
            Assert.Equal(0, Assert.IsType<Grid>(Card()!.Content).ColumnDefinitions.Count);
            Assert.Equal("Sample", search.Text);
        });
        Click(Card()!);
        var summary = Assert.Single(Find<TextBlock>(page), t => t.Text == "Summary");
        var detail = Assert.IsType<StackPanel>(summary.Parent);
        Assert.IsType<WrapPanel>(detail.Children[0]);
        WithoutPack(window, () => Assert.Same(summary, detail.Children[0]));
        Click(Find<Button>(page).Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("返回")));
        Assert.Equal("Sample", search.Text);

        Directory.CreateDirectory(store.DirectoryPath);
        var archive = Path.Combine(store.DirectoryPath, ExtensionPacks.Mcp + ".tipclx");
        File.WriteAllBytes(archive, new byte[] { 0 });
        page.ShowTab("installed");
        Tick();
        var row = Assert.Single(Find<Button>(page), b => AutomationProperties.GetName(b)?.StartsWith(I18nCore.Tr("修复") + " · ") == true);
        var commands = Assert.IsType<WrapPanel>(row.Parent);
        Assert.IsType<WrapPanel>(commands.Children[0]);
        WithoutPack(window, () => Assert.Same(row, commands.Children[0]));
        Click(row);
        var more = Assert.Single(Find<Button>(page), b => b.Name == "SimplePackMore");
        var remove = Assert.Single(Find<Button>(page), b => AutomationProperties.GetName(b) == I18nCore.Tr("卸载"));
        Assert.False(remove.IsEffectivelyVisible);
        Click(more);
        Assert.True(remove.IsEffectivelyVisible);
        Assert.DoesNotContain(Find<Button>(page), b => AutomationProperties.GetName(b) == I18nCore.Tr("启用"));
        Assert.Equal(new byte[] { 0 }, File.ReadAllBytes(archive));
    });

    [Fact]
    public void MirrorControlsAreReversibleAndLeaveTheWarningAndConsentVisible() => Run(window =>
    {
        var settings = PluginSettingsCard.Build();
        window.Content = new ScrollViewer { Content = settings };
        window.Show();
        Tick();
        var fold = Assert.Single(Find<Expander>(settings), e => e.Name == "SimpleMarketMirrors");
        Assert.False(fold.IsExpanded);
        Assert.Contains(Find<TextBlock>(settings), t => t.IsEffectivelyVisible && t.Text == I18nCore.Tr("允许安装未审核扩展"));
        fold.IsExpanded = true;
        Tick();
        var add = Assert.Single(Find<Button>(fold), b => AutomationProperties.GetName(b) == I18nCore.Tr("添加自定义镜像"));
        WithoutPack(window, () =>
        {
            Assert.Empty(Find<Expander>(settings));
            Assert.Contains(add, Find<Button>(settings));
        });
        Assert.Single(Find<Expander>(settings));
        Assert.False(Config.CONFIG.Get(PluginMarket.SettingAllowUnverified) is true);
    });

    [Fact]
    public void CrashConversationLeavesRoomForTheActualReviewDock() => Run(window =>
    {
        // Mount only the contributed body. Loading AiFixView itself starts a
        // real analysis, which must never be triggered by a presentation test.
        var repair = new AiFixView(InProcessApi.Instance, new PyDict());
        var body = Assert.IsType<StackPanel>(repair.Child);
        repair.Child = null;
        var chat = Assert.IsType<ScrollViewer>(body.Children[1]);
        var footer = Assert.IsType<StackPanel>(body.Children[2]);
        var dock = Assert.IsType<StackPanel>(footer.Children[0]);
        window.Content = body;
        window.Show();
        Tick();
        var starting = chat.Height;
        dock.Children.Add(new TextBlock { Text = "Review", Height = 100 });
        dock.IsVisible = true;
        Tick();
        Assert.True(chat.Height < starting);
        Assert.True(dock.IsEffectivelyVisible);
        Assert.InRange(footer.Bounds.Bottom, 0, window.Height);
        WithoutPack(window, () =>
        {
            Assert.Equal(520, body.Height);
            Assert.Equal(380, chat.Height);
        });
        Assert.True(dock.IsEffectivelyVisible);
        Assert.True(chat.Height < starting);
    });

    [Fact]
    public void AssistantMovesAttachmentsWithoutReplacingTheDraftOrHidingPermissions() => Run(window =>
    {
        var page = new AiPage();
        window.Content = page;
        window.Show();
        Tick();
        var draft = Assert.Single(Find<ChatInput>(page));
        var grid = Assert.IsType<Grid>(draft.Box.Parent);
        Assert.InRange(draft.TranslatePoint(default, window)!.Value.Y + draft.Bounds.Height, window.Height - 20, window.Height);
        draft.Text = "local draft";
        var more = Assert.Single(Find<Button>(page), b => b.Name == "SimpleAiMore");
        var primary = Assert.IsType<StackPanel>(more.Parent);
        var header = Assert.IsType<Grid>(primary.Parent);
        var tools = Assert.Single(header.Children.OfType<WrapPanel>(), p => p.Name != "SimpleAssistantStatus");
        Assert.Equal(4, grid.ColumnDefinitions.Count);
        Assert.Equal(1, Grid.GetColumn(draft.Box));
        Assert.Contains(primary.Children.OfType<Button>(), b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == I18nCore.Tr("权限"));
        Assert.False(tools.IsEffectivelyVisible);
        Click(more);
        Assert.All(tools.Children, c => Assert.True(c.IsEffectivelyVisible));
        window.Width = 460;
        Tick();
        foreach (var action in Find<Button>(header).Where(b => b.IsEffectivelyVisible))
            Assert.InRange(action.TranslatePoint(default, window)!.Value.X + action.Bounds.Width, 0, window.Width);
        WithoutPack(window, () =>
        {
            Assert.DoesNotContain(Find<Button>(page), b => b.Name == "SimpleAiMore");
            Assert.Equal(0, Grid.GetColumn(draft.Box));
            Assert.Equal(3, grid.ColumnDefinitions.Count);
        });
        Assert.Same(draft, Assert.Single(Find<ChatInput>(page)));
        Assert.Equal("local draft", draft.Text);
        Assert.Equal(4, grid.ColumnDefinitions.Count);
        Assert.InRange(draft.TranslatePoint(default, window)!.Value.Y + draft.Bounds.Height, window.Height - 20, window.Height);
        Assert.True(draft.Send.IsEffectivelyVisible);
        Assert.False(draft.Stop.IsVisible);
    });
}
