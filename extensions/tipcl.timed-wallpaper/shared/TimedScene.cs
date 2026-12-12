using System;
using System.IO;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;
using Element = System.Windows.FrameworkElement;
using Picture = System.Windows.Media.Imaging.BitmapImage;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ShapePath = Avalonia.Controls.Shapes.Path;
using Element = Avalonia.Controls.Control;
using Picture = Avalonia.Media.Imaging.Bitmap;
#endif

namespace TipCL.Extensions;

internal static class TimedScene
{
    // Original vector pair. Both scenes work without network, bundled artwork or another pack.
    internal static Element Landscape(bool day)
    {
        static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var sky = new LinearGradientBrush
        {
#if NETFRAMEWORK
            StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
#else
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
#endif
            GradientStops =
            {
                new GradientStop { Color = C(day ? 0x3989b5 : 0x101b42), Offset = 0 },
                new GradientStop { Color = C(day ? 0x99d7e0 : 0x405381), Offset = 0.46 },
                new GradientStop { Color = C(day ? 0xffdbab : 0xb192a7), Offset = 0.73 },
                new GradientStop { Color = C(day ? 0x4d8892 : 0x233255), Offset = 1 }
            }
        };
        var canvas = new Canvas { Background = sky, Width = 1200, Height = 700 };
        void Silhouette(string path, int color) => canvas.Children.Add(new ShapePath
        {
            Data = Geometry.Parse(path), Fill = new SolidColorBrush(C(color))
        });
        if (day)
            Silhouette("M895,168 A53,53 0 1 1 789,168 A53,53 0 1 1 895,168 Z", 0xffedbf);
        else
        {
            Silhouette("M854,116 A53,53 0 1 0 892,197 A53,53 0 0 1 854,116 Z", 0xffefcd);
            for (int i = 1; i <= 45; i++)
            {
                double x = i * 167 % 1200, y = i * 89 % 300;
                if (Math.Abs(x - 844) < 65 && Math.Abs(y - 165) < 65) continue;
                var star = new Ellipse { Width = i % 3 + 1, Height = i % 3 + 1, Fill = Brushes.White, Opacity = 0.65 };
                Canvas.SetLeft(star, x);
                Canvas.SetTop(star, y);
                canvas.Children.Add(star);
            }
        }
        Silhouette("M0,240 L190,360 303,278 553,439 762,326 919,411 1110,273 1200,222 V510 H0 Z",
            day ? 0x7aadb6 : 0x535886);
        Silhouette("M0,325 L242,438 342,396 552,497 787,426 941,468 1200,343 V540 H0 Z",
            day ? 0x467a82 : 0x343f6a);
        Silhouette("M0,441 L290,534 632,548 970,533 1200,455 V594 L1010,578 624,574 294,587 0,648 Z",
            day ? 0x2e626b : 0x1f3053);
        Silhouette("M0,550 L209,585 411,594 281,611 184,623 475,650 647,700 H0 Z M1200,520 L863,588 1094,601 957,637 788,700 H1200 Z",
            day ? 0x18434e : 0x131f38);
        return new Viewbox { Stretch = Stretch.UniformToFill, Child = canvas, IsHitTestVisible = false };
    }

    internal static Picture Decode(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
#if NETFRAMEWORK
        var bitmap = new Picture();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bitmap.StreamSource = input;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
#else
        return new Picture(input);
#endif
    }

    internal static void Release(Picture? image)
    {
#if !NETFRAMEWORK
        image?.Dispose();
#endif
    }
}
