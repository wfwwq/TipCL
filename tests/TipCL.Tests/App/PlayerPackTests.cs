using System.IO;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Version;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class PlayerPackTests
{
    private static BlockHost Page() => new("launch", new[]
    {
        new BlockSpec { Id = "hero", Content = new TextBlock { Text = "Launch" } },
        new BlockSpec { Id = "more", Content = new TextBlock { Text = "More" } }
    });

    [Fact]
    public void DisablingLayoutRestoresFactoryBlocksAndReenableReadsUnmodifiedProfile()
    {
        using var dir = new LayoutStoreDir("toggle");
        TestApp.RunWithLayout(() =>
        {
            var enabled = Page();
            Assert.True(enabled.OffersLayoutMenu);
            enabled.Editor.SetBlockHidden("more", true);
            Assert.Contains("more", enabled.Editor.State.Hidden);
            var v1 = File.ReadAllBytes(LayoutStoreV2.V1FilePath);
            var v2 = File.ReadAllBytes(LayoutStoreV2.FilePath);
            using (ExtensionScope.Use())
            {
                Assert.Null(LayoutExtension.Open());
                Assert.Equal("布局扩展未启用", LayoutTools.Get());
                Assert.Equal("布局扩展未启用", LayoutTools.Apply(null));
                Assert.Equal("布局扩展未启用", LayoutTools.Plan(null).Error);
                Assert.Equal("布局扩展未启用", LayoutTools.Run(LayoutTools.ApplyName, null));
                Assert.Null(TimelineUi.Open());
                Assert.Null(WallpaperExtension.Open());
                var disabled = Page();
                Assert.False(disabled.OffersLayoutMenu);
                disabled.Editor.EnterEdit();
                Assert.False(disabled.Editor.IsEditing);
                disabled.Editor.SetBlockHidden("more", true);
                Assert.DoesNotContain("more", disabled.Editor.State.Hidden);
                Assert.False(LayoutStoreV2.Save(LayoutV2.CreateDefault()));
                Assert.Empty(LayoutStoreV2.LoadMigrating().Layout.Pages);
                Assert.Equal(v1, File.ReadAllBytes(LayoutStoreV2.V1FilePath));
                Assert.Equal(v2, File.ReadAllBytes(LayoutStoreV2.FilePath));
            }
            LayoutStoreV2.ResetCache();
            Assert.Contains("more", Page().Editor.State.Hidden);
        });
    }

    [Fact]
    public void IndependentPacksAreNotPartOfTheHostOrEachOther() => TestApp.Run(() =>
    {
        var host = typeof(BlockHost).Assembly;
        Assert.Null(host.GetType("TipCL.App.Pages.Layout.LayoutEditor"));
        Assert.Null(host.GetType("TipCL.App.Pages.Layout.WidgetRegistry"));
        Assert.Null(host.GetType("TipCL.App.Pages.Layout.DangerousWidgets"));
        Assert.Null(host.GetType("TipCL.App.Pages.Version.TimeMachine.TimeMachineDialog"));
        Assert.Null(typeof(SaveManager).Assembly.GetType("TipCL.Core.Launcher.Rollback.RollbackService"));
        using (ExtensionScope.Use(typeof(RollbackService).Assembly))
        {
            Assert.NotNull(TimelineUi.Open());
            Assert.Null(WallpaperExtension.Open());
            Assert.Null(LayoutExtension.Open());
        }
        using (ExtensionScope.Use(typeof(DynamicWallpaperPack).Assembly))
        {
            Assert.NotNull(WallpaperExtension.Open()?.Background());
            Assert.Null(TimelineUi.Open());
            Assert.Null(LayoutExtension.Open());
        }
        using (ExtensionScope.Use())
            Assert.Null(ExtensionPacks.AssetPath(ExtensionPacks.Wallpaper, "dynamic/cabin-night.jpg"));
    });

    [Fact]
    public void DynamicWallpaper_UsesLocalClockAndRejectsReferencesOutsideTheScene()
    {
        const string json = """
            {"slots":[{"time":"morning","start":"06:00","image":"day.jpg"},
                      {"time":"night","start":"18:00","image":"night.jpg"},
                      {"start":"12:00","image":"../private.jpg"}],"transition_minutes":30}
            """;
        var pack = DynamicWallpaperPack.Parse(json, out var error);
        Assert.True(pack != null, error);
        Assert.Equal(2, pack!.Slots.Count);
        var state = DynamicWallpaperPack.Compute(pack.Slots, 5 * 60 + 45, pack.TransitionMinutes);
        Assert.Equal(1, state.Current);
        Assert.Equal(0, state.Next);
        Assert.Equal(0.5, state.Blend, 5);
    }
}
