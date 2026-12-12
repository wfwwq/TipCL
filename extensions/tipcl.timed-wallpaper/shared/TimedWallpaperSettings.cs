using System;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TipCL.Services;
using U = TipCL.Services.Ui;
using Automation = System.Windows.Automation.AutomationProperties;
using Element = System.Windows.FrameworkElement;
using Picture = System.Windows.Media.Imaging.BitmapImage;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TipCL.App.Common;
using TipCL.App.Ui;
using TipCL.App.Pages.Layout;
using U = TipCL.App.Ui.Ui;
using Automation = Avalonia.Automation.AutomationProperties;
using Element = Avalonia.Controls.Control;
using Picture = Avalonia.Media.Imaging.Bitmap;
#endif

namespace TipCL.Extensions;

internal sealed partial class TimedWallpaperFeature
{
    private static string L(string zh, string en) =>
        I18nCore.CurrentLang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? en : I18nCore.Tr(zh);

    private int _editGeneration;

    public Element Settings()
    {
        var status = U.Small("").Wrap();
        var day = U.Input("HH:mm", "07:00", 84);
        var night = U.Input("HH:mm", "19:00", 84);
        var apply = U.Btn("", BtnKind.Primary);
        var pause = U.Btn(L("暂停", "Pause"), BtnKind.Chip);
        TimedSchedule saved;
        bool invalid = false;
        try { saved = _files.Read(); }
        catch (Exception) { saved = TimedSchedule.Default; invalid = true; }
        day.Text = TimedSchedule.Clock(saved.Day);
        night.Text = TimedSchedule.Clock(saved.Night);

        void ShowState()
        {
            apply.Content = saved.Enabled ? L("保存时段", "Save times") : L("应用并启用", "Apply and turn on");
            Automation.SetName(apply, (string)apply.Content);
            pause.IsEnabled = saved.Enabled;
            status.Text = invalid ? L("设置异常，已暂停。请重新保存。", "Invalid schedule. Paused until you save again.") :
                saved.Enabled ? L("已按本机时间切换。", "Following the local clock.") :
                L("已暂停，正在使用原壁纸。", "Paused. Your previous wallpaper is visible.");
        }

        void Save(bool enabled)
        {
            try
            {
                // Pause is always available, even with an incomplete edit in a time field.
                var next = enabled ? new TimedSchedule(true, day.Text, night.Text) :
                    new TimedSchedule(false, TimedSchedule.Clock(saved.Day), TimedSchedule.Clock(saved.Night));
                _files.Save(next);
                saved = next;
                invalid = false;
                ShowState();
                Changed?.Invoke();
            }
            catch (FormatException) { status.Text = L("请填写两个不同的时间（HH:mm）。", "Enter two different times (HH:mm)."); }
            catch (Exception) { status.Text = L("无法保存，请检查数据目录。", "Could not save. Check your data directory."); }
        }

        apply.Click += (_, _) => Save(true);
        pause.Click += (_, _) => Save(false);
        ShowState();

        Element Row(bool isDay, TextBox time)
        {
            var label = U.Txt(isDay ? L("白天", "Day") : L("夜间", "Night"));
            Automation.SetName(time, label.Text + " HH:mm");
            var preview = new Border { Width = 68, Height = 38, ClipToBounds = true };
            var choose = U.Btn("", BtnKind.Chip);
            var reset = U.Btn(L("恢复默认", "Reset"), BtnKind.Ghost);
            Picture? current = null;
            void Render()
            {
                TimedScene.Release(current);
                current = null;
                bool custom = false;
                try
                {
                    if (_files.ReadPicture(isDay) is { } bytes)
                    {
                        custom = true;
                        current = TimedScene.Decode(bytes);
                    }
                }
                catch (Exception)
                {
                    custom = true;
                    status.Text = L("图片不可用，已改用默认背景。", "Picture unavailable. Using the built-in background.");
                }
                preview.Child = current == null ? TimedScene.Landscape(isDay) :
                    new Image { Source = current, Stretch = Stretch.UniformToFill };
                choose.Content = custom ? L("更换图片…", "Change image…") : L("选择图片…", "Choose image…");
                Automation.SetName(choose, label.Text + " · " + choose.Content);
                Automation.SetName(reset, label.Text + " · " + L("恢复默认", "Reset"));
                reset.IsEnabled = custom;
            }

            void Set(byte[]? picture)
            {
                try
                {
                    _files.SetPicture(isDay, picture);
                    ShowState();
                    Render();
                    Changed?.Invoke();
                }
                catch (Exception) { status.Text = L("无法保存，请检查数据目录。", "Could not save. Check your data directory."); }
            }

            choose.Click += async (_, _) =>
            {
                int generation = _editGeneration;
                bool hadCustom = reset.IsEnabled;
                choose.IsEnabled = reset.IsEnabled = false;
                try
                {
#if NETFRAMEWORK
                    string? source = Dlg.PickFile("PNG / JPEG|*.png;*.jpg;*.jpeg");
#else
                    string? source = await Dlg.PickFile(L("选择图片…", "Choose image…"), "*.png", "*.jpg", "*.jpeg");
#endif
                    if (string.IsNullOrEmpty(source) || generation != _editGeneration) return;
                    var bytes = await Task.Run(() => LocalImage.Import(source));
                    if (generation == _editGeneration && _granted()) Set(bytes);
                }
                catch (Exception)
                {
                    status.Text = L("请选择本地 PNG 或 JPEG（最大 12 MiB、约 1600 万像素）。",
                        "Choose a local PNG or JPEG (up to 12 MiB and 16 megapixels).");
                }
                finally
                {
                    if (generation == _editGeneration)
                    {
                        choose.IsEnabled = true;
                        reset.IsEnabled = current != null || hadCustom;
                    }
                }
            };
            reset.Click += (_, _) => Set(null);
            preview.Loaded += (_, _) => Render();
            preview.Unloaded += (_, _) =>
            {
                _editGeneration++;
                preview.Child = null;
                TimedScene.Release(current);
                current = null;
            };
            var row = new WrapPanel();
            foreach (var item in new Element[] { preview, label, time, choose, reset })
            {
                item.Margin = new Thickness(0, 0, 8, 4);
                row.Children.Add(item);
            }
            return row;
        }

        return U.V(6, U.Txt(L("分时壁纸", "Timed wallpaper"), 14, bold: true),
            U.Small(L("启用后仅覆盖启动页。暂停后恢复原壁纸，不更改原设置。",
                "Overrides the launch page only. Pause to reveal your previous wallpaper without changing its settings.")).Wrap(),
            Row(true, day), Row(false, night), U.H(8, apply, pause), status);
    }
}
