using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Library;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
using TipCL.Extensions;
using TipCL.Tests.Core;
using Xunit;
using static TipCL.Tests.Core.InstanceIconTests;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class InstanceIconUiTests
{
    // The headless session reuses its thread but replaces the dispatcher.
    // Pin the asynchronous image reads to the same dispatcher we pump here.
    private static void InSession(Action test) => TestApp.Run(() =>
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        try { test(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    });

    private static void Pump(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(8))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Assert.True(ready());
    }

    private static void Finish(Task task)
    {
        Pump(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private sealed class PausedDispatcher : SynchronizationContext
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<Action> Pending = new();
        public override void Post(SendOrPostCallback d, object? state) => Pending.Enqueue(() => d(state));
    }

    [Fact]
    public void ClosingAWindowCannotStarveIconReadsOrEditsInAnotherWindow() => InSession(() =>
    {
        using var f = new ImportFixture();
        using var on = ExtensionPacks.UseForTests(typeof(InstanceIconsFeature).Assembly);
        var row = Add(f, "live-row");
        var edited = Add(f, "edit-row");
        string image = Raster(f);
        Store(row).Write(InstanceIconImage.Import(image));
        IInstanceIcons feature = new InstanceIconsFeature();
        var stale = new[] { new Border(), new Border() };
        var blocked = new PausedDispatcher();
        var previous = SynchronizationContext.Current;
        var mounts = new List<IDisposable>();
        Task pending;
        try
        {
            // Two pending renders account for the complete worker budget. The previous
            // dispatcher will not process another continuation until we explicitly drain it.
            SynchronizationContext.SetSynchronizationContext(blocked);
            foreach (var target in stale)
                mounts.Add(feature.Bind(target, row.name, row.path));
            pending = InstanceIconsFeature.ChangeAsync(edited.name, edited.path, image, InstanceIcons.Generation, () => { });
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        try
        {
            Assert.True(SpinWait.SpinUntil(() => blocked.Pending.Count +
                stale.Count(b => b.Child is Rectangle) + (pending.IsCompleted ? 1 : 0) >= 3, TimeSpan.FromSeconds(5)));
            foreach (var mount in mounts) mount.Dispose();
            mounts.Clear();

            var current = new Border();
            using var attached = feature.Bind(current, row.name, row.path);
            Pump(() => current.Child is Rectangle);
            Finish(InstanceIconsFeature.ChangeAsync(edited.name, edited.path, null, InstanceIcons.Generation, () => { }));
            Assert.Null(Store(edited).Read());
        }
        finally
        {
            foreach (var mount in mounts) mount.Dispose();
            while (blocked.Pending.TryDequeue(out var resume)) resume();
        }
        Finish(pending);
        Assert.All(stale, border => Assert.Null(border.Child));
    });

    [Fact]
    public void LiveRefreshLeavesTheActualLibraryAndSearchMounted() => InSession(() =>
    {
        using var f = new ImportFixture();
        var row = Add(f, "icon-first");
        var other = Add(f, "icon-other");
        Store(row).Write(InstanceIconImage.Import(Raster(f)));
        using var disabled = ExtensionPacks.UseForTests();
        var page = new LibraryPage();
        var window = new Window { Width = 1320, Height = 850, Content = page };
        try
        {
            window.Show();
            Finish(page.RefreshAsync());
            window.UpdateLayout();
            Border FindIcon(Instance instance)
            {
                var folder = page.GetVisualDescendants().OfType<Border>()
                    .First(x => Equals(ToolTip.GetTip(x), instance.path));
                return folder.GetVisualDescendants().OfType<Border>().First(x => x.Width == 32 && x.Height == 32);
            }
            var first = FindIcon(row);
            var second = FindIcon(other);
            var folderGlyph = first.Child;
            var otherGlyph = second.Child;
            var search = page.GetVisualDescendants().OfType<TextBox>().First();
            search.Text = "uncommitted filter";
            long stale = InstanceIcons.Generation;
            using (ExtensionPacks.UseForTests(typeof(InstanceIconsFeature).Assembly))
            {
                InstanceIcons.Refresh();
                Pump(() => first.Child is Rectangle);
                var visible = first.Child;
                Assert.Same(otherGlyph, second.Child);
                Finish(InstanceIconsFeature.ChangeAsync(row.name, row.path, null, stale,
                    () => throw new InvalidOperationException("stale picker changed state")));
                Assert.NotNull(Store(row).Read());
                InstanceIcons.Refresh();
                Pump(() => first.Child is Rectangle && first.Child != visible);
                Assert.Same(first, FindIcon(row));
                Assert.Same(second, FindIcon(other));
            }
            InstanceIcons.Refresh();
            Assert.Same(folderGlyph, first.Child);
            Assert.Same(otherGlyph, second.Child);
            Assert.NotNull(Store(row).Read());
            Assert.Equal("uncommitted filter", search.Text);
            Assert.Same(search, page.GetVisualDescendants().OfType<TextBox>().First());
            using (ExtensionPacks.UseForTests(typeof(InstanceIconsFeature).Assembly))
            {
                InstanceIcons.Refresh();
                Pump(() => first.Child is Rectangle);
            }
        }
        finally
        {
            window.Close();
            InstanceIcons.Refresh();
        }
    });

    [Fact]
    public void MenuResetIsScopedAndDisabledExtensionCannotWrite() => InSession(() =>
    {
        using var f = new ImportFixture();
        var a = Add(f, "first");
        var b = Add(f, "second");
        string selected = Raster(f);
        using var off = ExtensionPacks.UseForTests();
        var noMenu = new ContextMenu();
        InstanceIcons.AppendMenu(noMenu, a.name, a.path, _ => throw new InvalidOperationException());
        Assert.Empty(noMenu.Items);
        Finish(InstanceIconsFeature.ChangeAsync(a.name, a.path, selected, InstanceIcons.Generation, () => Assert.Fail()));
        Assert.Null(Store(a).Read());

        using var on = ExtensionPacks.UseForTests(typeof(InstanceIconsFeature).Assembly);
        var glyph = new TextBlock();
        var first = new Border { Child = glyph };
        var second = new Border { Child = new TextBlock() };
        var window = new Window { Content = new StackPanel { Children = { first, second } } };
        InstanceIcons.Bind(first, a.name, a.path);
        InstanceIcons.Bind(second, b.name, b.path);
        try
        {
            window.Show();
            Finish(InstanceIconsFeature.ChangeAsync(a.name, a.path, selected, InstanceIcons.Generation, InstanceIcons.Refresh));
            Finish(InstanceIconsFeature.ChangeAsync(b.name, b.path, selected, InstanceIcons.Generation, InstanceIcons.Refresh));
            Pump(() => first.Child is Rectangle && second.Child is Rectangle);
            var untouched = second.Child;
            var menu = new ContextMenu();
            Task? clicked = null;
            InstanceIcons.AppendMenu(menu, a.name, a.path, run => clicked = run());
            var actions = menu.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(2, actions.Length);
            Assert.Equal(I18nCore.Tr("更换实例图标…"), actions[0].Header);
            Assert.Equal(I18nCore.Tr("恢复默认图标"), actions[1].Header);
            actions[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.NotNull(clicked);
            Finish(clicked);
            Assert.Null(Store(a).Read());
            Assert.NotNull(Store(b).Read());
            Assert.Same(glyph, first.Child);
            Assert.Same(untouched, second.Child);
            InstanceIcons.Refresh();
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<TextBlock>(second.Child);
        }
        finally { window.Close(); }
    });
}
