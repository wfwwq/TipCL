using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Extensions;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class TimedWallpaperTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-timed-wallpaper-").FullName;
    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Theory]
    [InlineData("07:00", "19:00", 6, 59, false)]
    [InlineData("07:00", "19:00", 7, 0, true)]
    [InlineData("07:00", "19:00", 18, 59, true)]
    [InlineData("07:00", "19:00", 19, 0, false)]
    [InlineData("07:00", "19:00", 0, 0, false)]
    [InlineData("21:14", "04:36", 0, 0, true)]
    [InlineData("21:14", "04:36", 4, 36, false)]
    [InlineData("00:00", "23:59", 0, 0, true)]
    public void LocalSlots(string day, string night, int h, int m, bool expected)
    {
        var plan = new TimedSchedule(true, day, night);
        Assert.Equal(expected, plan.IsDay(new DateTime(2026, 12, 12, h, m, 0, DateTimeKind.Local)));
        Assert.Equal(day, TimedSchedule.Clock(plan.Day));
        Assert.Equal(night, TimedSchedule.Clock(plan.Night));
    }

    [Theory]
    [InlineData("19:00", "19:00")]
    [InlineData("1:00", "19:00")]
    [InlineData("24:00", "00:00")]
    [InlineData("23:60", "07:00")]
    [InlineData("07:00", "")]
    public void InvalidClocksCannotOverwriteSavedTimes(string day, string night)
    {
        var files = new TimedFiles(_home);
        Assert.False(files.Read().Enabled);
        Assert.Empty(Directory.GetFileSystemEntries(_home));
        files.Save(new TimedSchedule(true, "06:14", "22:00"));
        Assert.Throws<FormatException>(() => files.Save(new TimedSchedule(true, day, night)));
        Assert.Equal(374, files.Read().Day);
    }

    [Fact]
    public void OwnershipAndVisibilityFollowVerifiedPacks() => TestApp.Run(() =>
    {
        var timed = typeof(TimedWallpaperFeature).Assembly;
        var legacy = typeof(DynamicWallpaperPack).Assembly;
        Assert.NotEqual(timed, legacy);
        Assert.Null(typeof(TimedWallpaper).Assembly.GetType("TipCL.Extensions.TimedWallpaperFeature"));
        var pack = Assert.Single(ExtensionPack.Catalog(), x => x.Id == ExtensionPacks.TimedWallpaper);
        Assert.True(pack.Compatible);
        Assert.Equal("TipCL.TimedWallpaper", pack.AssemblyName);
        Assert.Contains("ui.appearance", pack.Capabilities);
        Assert.Contains("TipCL.Extensions.TimedWallpaperFeature", pack.EntryPoints);
        using var none = ExtensionScope.Use();
        var host = (Border)TimedWallpaper.Settings();
        var window = new Window { Width = 640, Height = 420, Content = host };
        try
        {
            window.Show();
            Assert.Null(host.Child);
            using (ExtensionScope.Use(legacy))
            {
                Assert.NotNull(WallpaperExtension.Open());
                Assert.Null(TimedWallpaper.Open());
            }
            using (ExtensionScope.Use(timed))
            {
                Assert.Null(WallpaperExtension.Open());
                TimedWallpaper.Refresh();
                Assert.NotNull(host.Child);
                var old = host.Child;
                TimedWallpaper.Refresh();
                Assert.NotSame(old, host.Child);
                Assert.Equal(2, host.GetVisualDescendants().OfType<TextBox>().Count());
            }
            using (ExtensionScope.Use(legacy, timed))
            {
                Assert.NotNull(TimedWallpaper.Open());
                Assert.NotNull(WallpaperExtension.Open());
            }
            TimedWallpaper.Refresh();
            Assert.Null(host.Child);
            Assert.False(host.IsVisible);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void RealSettingsApplyPauseAndStopOnlyOneClock() => TestApp.Run(() =>
    {
        var files = new TimedFiles(_home);
        DateTime now = new(2026, 12, 12, 18, 59, 59);
        bool permitted = true;
        var feature = new TimedWallpaperFeature(files, () => now, () => permitted);
        var settings = new TimedWallpaperFeature(files, () => now, () => permitted);
        bool visible = false;
        var layer = (Grid)feature.Background(value => visible = value);
        var controls = settings.Settings();
        var pane = new Grid { Children = { layer, controls } };
        var win = new Window { Width = 640, Height = 430, Content = pane };
        try
        {
            win.Show();
            HeadlessPump.WaitFor(win, () => controls.GetVisualDescendants().OfType<TextBox>().Count() == 2);
            var times = controls.GetVisualDescendants().OfType<TextBox>().ToArray();
            var actions = controls.GetVisualDescendants().OfType<Button>().TakeLast(2).ToArray();
            void Click(int n) => actions[n].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(feature.Running);
            Assert.Empty(layer.Children);
            times[0].Text = times[1].Text;
            Click(0);
            Assert.False(files.Read().Enabled);
            times[0].Text = "07:00";
            Click(0);
            Assert.True(visible && files.Read().Enabled && feature.Running);
            Assert.True(feature.ShowingDay);
            var content = Assert.Single(layer.Children);
            feature.Tick(null, EventArgs.Empty);
            Assert.Same(content, Assert.Single(layer.Children));
            now = now.AddSeconds(1);
            feature.Tick(null, EventArgs.Empty);
            Assert.False(feature.ShowingDay);
            Assert.NotSame(content, Assert.Single(layer.Children));
            now = now.AddHours(13); // Wake after midnight.
            feature.Tick(null, EventArgs.Empty);
            Assert.True(feature.ShowingDay);
            now = now.AddHours(-4);
            feature.Tick(null, EventArgs.Empty);
            Assert.False(feature.ShowingDay);
            times[0].Text = "not a time";
            Click(1);
            Assert.False(feature.Running || visible || files.Read().Enabled);
            Assert.Empty(layer.Children);
            times[0].Text = "08:00";
            Click(0);
            Assert.True(feature.Running);
            pane.Children.Remove(layer);
            Assert.False(feature.Running || visible);
            pane.Children.Add(layer);
            Assert.True(feature.Running);
            permitted = false;
            feature.Tick(null, EventArgs.Empty);
            Assert.False(feature.Running || visible);
            Assert.Empty(layer.Children);
            Assert.True(files.Read().Enabled); // Disabling the pack never deletes the user's preference.
        }
        finally { win.Close(); }
        Assert.False(feature.Running);
    });

    [Fact]
    public void PrivateCopiesAreBoundedAndBrokenReloadKeepsTheCurrentLayer() => TestApp.Run(() =>
    {
        var files = new TimedFiles(_home);
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        string source = Path.Combine(_home, "original.png");
        File.WriteAllBytes(source, png);
        var copy = LocalImage.Import(source);
        files.SetPicture(true, copy);
        Assert.Equal(copy, files.ReadPicture(true));
        Assert.Null(files.ReadPicture(false));
        File.WriteAllText(source, "<svg/>");
        Assert.Throws<InvalidDataException>(() => LocalImage.Import(source));
        Assert.Equal(copy, files.ReadPicture(true)); // The source isn't reopened on a clock tick.
        var huge = png.ToArray();
        huge[16] = 1;
        Assert.Throws<InvalidDataException>(() => LocalImage.Dimensions(huge, true));
        Assert.Throws<InvalidDataException>(() => LocalImage.Import("https://example.test/image.png"));
        Assert.Throws<InvalidDataException>(() => LocalImage.Import("../image.png"));
        Assert.Throws<InvalidDataException>(() => LocalImage.Import(@"\\server\share\image.png"));
        Assert.Throws<InvalidDataException>(() => LocalImage.ReadBounded(source, 4));
        files.Save(new TimedSchedule(true, "08:00", "18:00"));
        var feature = new TimedWallpaperFeature(files, () => new DateTime(2026, 12, 12, 9, 0, 0), () => true);
        var layer = (Grid)feature.Background(_ => { });
        var win = new Window { Width = 480, Height = 270, Content = layer };
        try
        {
            win.Show();
            feature.ValidateRefresh();
            Assert.Single(layer.Children.OfType<Image>());
            File.WriteAllText(Path.Combine(_home, "wallpapers", "timed", "day.png"), "broken");
            Assert.Throws<InvalidDataException>(feature.ValidateRefresh);
            Assert.True(feature.Running);
            Assert.Single(layer.Children.OfType<Image>());
            win.Content = null;
            win.Content = layer;
            Assert.True(feature.Running);
            Assert.IsType<Viewbox>(Assert.Single(layer.Children));
            files.SetPicture(true, null);
            Assert.Equal("<svg/>", File.ReadAllText(source));
        }
        finally { win.Close(); }
    });

    [Fact]
    public void ExistingSceneImportKeepsSameNamePicturesDistinctAndRefusesNonPictures()
    {
        string originalRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(_home);
            string scene = Directory.CreateDirectory(Path.Combine(_home, "scene")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(scene, "day")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(scene, "night")).FullName;
            File.WriteAllText(Path.Combine(first, "same.jpg"), "first");
            File.WriteAllText(Path.Combine(second, "same.jpg"), "second");
            File.WriteAllText(Path.Combine(scene, "not-an-image.txt"), "not a picture");
            File.WriteAllText(Path.Combine(scene, "pack.json"), """
                {"slots":[{"time":"day","start":"07:00","image":"day/same.jpg"},
                          {"time":"night","start":"19:00","image":"night/same.jpg"},
                          {"time":"bad","start":"13:00","image":"not-an-image.txt"}]}
                """);
            string? id = global::TipCL.Services.DynamicWallpaper.ImportFolder(scene, out var error);
            Assert.True(!string.IsNullOrEmpty(id), error);
            var imported = global::TipCL.Services.DynamicWallpaper.Find(id)!;
            Assert.Equal(new[] { "first", "second" }, imported.Slots.Select(x => File.ReadAllText(x.Path)));
            Assert.False(File.Exists(Path.Combine(imported.Dir, "not-an-image.txt")));
            var files = new TimedFiles(_home);
            files.Save(new TimedSchedule(true, "06:00", "20:00"));
            Assert.Equal(new[] { "first", "second" }, imported.Slots.Select(x => File.ReadAllText(x.Path)));
        }
        finally { Utils.SetRoot(originalRoot); }
    }

    [Fact]
    public void ExistingSceneRejectsLinkedPictureOrDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        string scene = Directory.CreateDirectory(Path.Combine(_home, "scene")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(_home, "elsewhere")).FullName;
        var source = Path.Combine(outside, "day.png");
        File.WriteAllText(source, "outside");
        Directory.CreateSymbolicLink(Path.Combine(scene, "linked"), outside);
        File.CreateSymbolicLink(Path.Combine(scene, "night.png"), source);
        File.WriteAllText(Path.Combine(scene, "pack.json"), """
            {"slots":[{"start":"07:00","image":"linked/day.png"},{"start":"19:00","image":"night.png"}]}
            """);
        Assert.Null(DynamicWallpaperPack.Load(scene, out _));
    }

    [Fact]
    public void RealLocalJpegIsConvertedToPrivatePngWithoutKeepingAnExternalPath() => TestApp.Run(() =>
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "TipCL.Linux.sln"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        string jpg = Path.Combine(root, "extensions", "tipcl.wallpaper", "assets", "dynamic", "cabin-noon.jpg");
        var copy = LocalImage.Import(jpg);
        var (width, height) = LocalImage.Dimensions(copy, png: true);
        Assert.InRange(Math.Max(width, height), 1, 1600);
        var files = new TimedFiles(_home);
        files.SetPicture(false, copy);
        files.Save(new TimedSchedule(true, "06:00", "20:00"));
        Assert.DoesNotContain(jpg, File.ReadAllText(Path.Combine(_home, "wallpapers", "timed", "schedule.json")));
        Assert.Equal(copy, files.ReadPicture(false));
    });

    [Fact]
    public void SymlinkedStorageCannotOverwriteFilesOutsideTheProfile()
    {
        if (OperatingSystem.IsWindows()) return; // Developer Mode is not always available on Windows CI.
        string other = Directory.CreateDirectory(Path.Combine(_home, "other")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_home, "wallpapers"), other);
        Assert.Throws<InvalidDataException>(() => new TimedFiles(_home).Save(TimedSchedule.Default));
        Assert.Empty(Directory.GetFileSystemEntries(other));
    }
}
