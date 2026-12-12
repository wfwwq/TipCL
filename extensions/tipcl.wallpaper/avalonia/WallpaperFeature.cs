using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.Services;
using U = TipCL.App.Ui.Ui;

namespace TipCL.Extensions;

/// <summary>Two images over the normal screenshot layer. Only active while the launch page is visible.</summary>
internal sealed class WallpaperFeature : IDynamicWallpaper
{
    private static string L(string zh, string en) => DynamicWallpaper.English ? en : zh;

    public void ValidateRefresh()
    {
        string id = DynamicWallpaper.Selected;
        if (id.Length == 0) return;
        var scene = DynamicWallpaper.Find(id, prepareBuiltin: false) ?? throw new InvalidDataException();
        // Validate exactly the displayed pair, not an unbounded list of custom frames.
        int pinned = scene.IndexOfSlot(DynamicWallpaper.Slot);
        var state = pinned < 0 ? scene.StateAt(DateTime.Now) : new DynamicWallpaperState(pinned, pinned, 0);
        void Check(int index)
        {
            using var file = File.OpenRead(scene.Slots[index].Path);
            using var check = Bitmap.DecodeToWidth(file, 1600);
        }
        Check(state.Current);
        if (state.Blend > 0) Check(state.Next);
    }

    public Control Background()
    {
        var current = new Image { Stretch = Stretch.UniformToFill };
        var next = new Image { Stretch = Stretch.UniformToFill };
        var layer = new Grid { IsHitTestVisible = false, Children = { current, next } };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        DynamicWallpaperPack? scene = null;
        int generation = 0;
        static void Show(Image target, string? path)
        {
            if ((string?)target.Tag == path) return;
            var old = target.Source as Bitmap;
            Bitmap? replacement = null;
            if (path != null)
            {
                using var file = File.OpenRead(path);
                replacement = Bitmap.DecodeToWidth(file, 1600);
            }
            target.Source = replacement;
            target.Tag = path;
            old?.Dispose();
        }

        void Clear()
        {
            timer.Stop();
            scene = null;
            Show(current, null);
            Show(next, null);
        }

        void Tick()
        {
            if (scene == null) return;
            try
            {
                int index = scene.IndexOfSlot(DynamicWallpaper.Slot);
                var state = index < 0 ? scene.StateAt(DateTime.Now) : new DynamicWallpaperState(index, index, 0);
                Show(current, scene.Slots[state.Current].Path);
                Show(next, state.Blend > 0 ? scene.Slots[state.Next].Path : null);
                next.Opacity = state.Blend;
            }
            catch (Exception) { Clear(); } // Bad custom image: reveal the normal launch background.
        }

        async void Reload()
        {
            int token = ++generation;
            try
            {
                string id = DynamicWallpaper.Selected;
                var loaded = await Task.Run(() => DynamicWallpaper.Find(id));
                if (token != generation) return;
                if (loaded == null) { Clear(); return; }
                scene = loaded;
                timer.Start();
                Tick();
            }
            catch (Exception) { if (token == generation) Clear(); }
        }

        timer.Tick += (_, _) => Tick();
        layer.AttachedToVisualTree += (_, _) => { DynamicWallpaper.Changed += Reload; Reload(); };
        layer.DetachedFromVisualTree += (_, _) => { ++generation; DynamicWallpaper.Changed -= Reload; Clear(); };
        return layer;
    }

    public Control Settings()
    {
        var scenes = new WrapPanel();
        var options = U.V(6);
        var status = U.Small("");
        var panel = U.V(8, U.Txt(L("动态壁纸", "Dynamic wallpaper"), 14, bold: true),
            U.Small(L("随本机时间切换启动页背景。", "Launch background follows local time.")), scenes, options, status);

        async Task Run(Func<Task> change)
        {
            try
            {
                status.Text = "";
                await change();
                await Render();
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }

        static void Add(WrapPanel row, Button button)
        {
            button.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(button);
        }

        async Task Render()
        {
            var packs = await Task.Run(DynamicWallpaper.ListPacks);
            string id = DynamicWallpaper.Selected;
            scenes.Children.Clear();
            options.Children.Clear();
            foreach (var item in packs)
            {
                var button = U.Btn(item.DisplayName(DynamicWallpaper.English), id == item.Id ? BtnKind.Primary : BtnKind.Chip);
                button.Click += (_, _) => _ = Run(() => { DynamicWallpaper.Select(item.Id); return Task.CompletedTask; });
                Add(scenes, button);
            }
            Add(scenes, U.Btn(L("导入文件夹…", "Import folder…"), BtnKind.Chip, (_, _) => _ = Run(async () =>
            {
                var folder = await Dlg.PickFolder(L("选择动态壁纸文件夹", "Choose a scene folder"));
                if (string.IsNullOrWhiteSpace(folder)) return;
                string error = "";
                var imported = await Task.Run(() => DynamicWallpaper.ImportFolder(folder, out error));
                if (imported == null) throw new InvalidDataException(error);
                DynamicWallpaper.Select(imported);
            })));
            if (id.Length > 0)
                Add(scenes, U.Btn(L("关闭", "Off"), BtnKind.Ghost, (_, _) => _ = Run(() =>
                    { DynamicWallpaper.Select(""); return Task.CompletedTask; })));
            var scene = packs.FirstOrDefault(p => p.Id == id);
            if (scene == null) return;
            var times = new Dictionary<string, TextBox>();
            var controls = new WrapPanel();
            foreach (var slot in scene.Slots)
            {
                var start = U.Input("HH:mm", DynamicWallpaperPack.FormatClock(slot.Start), 90);
                times[slot.Time] = start;
                var pin = U.Btn(DynamicWallpaper.SlotLabel(slot.Time),
                    DynamicWallpaper.Slot == slot.Time ? BtnKind.Primary : BtnKind.Chip,
                    (_, _) => _ = Run(() => { DynamicWallpaper.Select(id, slot.Time); return Task.CompletedTask; }));
                var column = U.V(4, pin, start);
                column.Margin = new Thickness(0, 0, 6, 6);
                controls.Children.Add(column);
            }
            options.Children.Add(controls);
            var transition = U.Input("0–240", scene.TransitionMinutes.ToString(), 80);
            options.Children.Add(U.H(8, U.Small(L("渐变时长（分钟）", "Transition (min)")), transition));
            options.Children.Add(U.H(8,
                U.Btn(L("跟随时间", "Follow clock"), BtnKind.Chip, (_, _) => _ = Run(() =>
                    { DynamicWallpaper.Select(id); return Task.CompletedTask; })),
                U.Btn(L("保存时段", "Save times"), BtnKind.Chip, (_, _) => _ = Run(async () =>
                {
                    var starts = times.ToDictionary(p => p.Key, p => DynamicWallpaperPack.ParseClock(p.Value.Text));
                    if (!int.TryParse(transition.Text, out int duration) || duration < 0 || duration > 240 ||
                        starts.Values.Any(v => v < 0) || starts.Values.Distinct().Count() != starts.Count)
                        throw new FormatException(L("时段不能重复，请用 HH:mm；渐变为 0–240 分钟。",
                            "Use distinct HH:mm times and a transition of 0–240 minutes."));
                    await DynamicWallpaper.SaveTimesAsync(id, starts, duration);
                }))));
        }
        panel.Loaded += (_, _) => _ = Run(() => Task.CompletedTask);
        return panel;
    }
}
