using System;
using System.IO;
using System.Text;
#if NETFRAMEWORK
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
#else
using SkiaSharp;
#endif

namespace TipCL.Extensions;

/// <summary>Only a user-selected, bounded still raster reaches a decoder. No SVG, shell
/// thumbnails, image URI resolution, original filenames, EXIF data or profiles are stored.</summary>
internal static class InstanceIconImage
{
    internal const int MaxBytes = 5 * 1024 * 1024;
    private const int Side = InstanceIconStore.Side;

    internal static byte[] Import(string source)
    {
        string ext = Path.GetExtension(source).ToLowerInvariant();
        if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") throw new InvalidDataException();
        byte[] bytes = InstanceIconStore.ReadBounded(source, MaxBytes);
        return Decode(ext == ".png" ? StillPng(bytes) : StillJpeg(bytes));
    }

    private static void CheckDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || width * height > 4194304)
            throw new InvalidDataException();
    }

    private static int U16(byte[] a, int i) => (a[i] << 8) | a[i + 1];
    private static int U32(byte[] a, int i) => (U16(a, i) << 16) | U16(a, i + 2);

    private static byte[] StillPng(byte[] a)
    {
        if (a.Length < 45 || U32(a, 0) != unchecked((int)0x89504e47) || U32(a, 4) != 0x0d0a1a0a)
            throw new InvalidDataException();
        using var keep = new MemoryStream();
        keep.Write(a, 0, 8);
        bool data = false;
        for (int i = 8; i <= a.Length - 12;)
        {
            int n = U32(a, i);
            if (n < 0 || n > a.Length - i - 12) throw new InvalidDataException();
            string type = Encoding.ASCII.GetString(a, i + 4, 4);
            if (i == 8)
            {
                if (type != "IHDR" || n != 13) throw new InvalidDataException();
                CheckDimensions(U32(a, i + 8), U32(a, i + 12));
            }
            else if (type == "IHDR" || type == "acTL" || type == "fcTL" || type == "fdAT")
                throw new InvalidDataException();
            if (type == "IDAT") data = true;
            if (type is "IHDR" or "PLTE" or "tRNS" or "IDAT" or "IEND")
                keep.Write(a, i, n + 12);
            else if ((a[i + 4] & 32) == 0)
                throw new InvalidDataException();
            i += n + 12;
            if (type == "IEND")
            {
                if (n != 0 || !data || i != a.Length) throw new InvalidDataException();
                return keep.ToArray();
            }
        }
        throw new InvalidDataException();
    }

    private static byte[] StillJpeg(byte[] a)
    {
        if (a.Length < 12 || U16(a, 0) != 0xffd8 || U16(a, a.Length - 2) != 0xffd9)
            throw new InvalidDataException();
        using var keep = new MemoryStream();
        keep.Write(a, 0, 2);
        bool frame = false;
        for (int i = 2; i < a.Length - 3;)
        {
            if (a[i++] != 0xff) throw new InvalidDataException();
            while (i < a.Length - 3 && a[i] == 0xff) i++;
            int code = a[i++];
            int n = U16(a, i);
            if (n < 2 || n > a.Length - i) throw new InvalidDataException();
            if (code == 0xda)
            {
                if (!frame) throw new InvalidDataException();
                keep.Write(a, i - 2, a.Length - i + 2);
                return keep.ToArray();
            }
            if (code == 0xc0 || code == 0xc2)
            {
                if (frame || n < 8) throw new InvalidDataException();
                CheckDimensions(U16(a, i + 5), U16(a, i + 3));
                frame = true;
            }
            else if (code >= 0xc0 && code <= 0xcf && code != 0xc4)
                throw new InvalidDataException();
            // Strip APPn (including EXIF and ICC) and COM segments.
            if ((code < 0xe0 || code > 0xef) && code != 0xfe)
                keep.Write(a, i - 2, n + 2);
            i += n;
        }
        throw new InvalidDataException();
    }

    private static byte[] Decode(byte[] bytes)
    {
#if NETFRAMEWORK
        using var stream = new MemoryStream(bytes, false);
        using var image = Image.FromStream(stream, false, true);
        CheckDimensions(image.Width, image.Height);
        int edge = Math.Min(image.Width, image.Height);
        using var scaled = new Bitmap(Side, Side, PixelFormat.Format32bppPArgb);
        var target = new Rectangle(0, 0, Side, Side);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(image, target, (image.Width - edge) / 2, (image.Height - edge) / 2, edge, edge,
                GraphicsUnit.Pixel);
        }
        var data = scaled.LockBits(target, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var pixels = new byte[InstanceIconStore.PixelBytes];
            for (int y = 0; y < Side; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * Side * 4, Side * 4);
            return pixels;
        }
        finally { scaled.UnlockBits(data); }
#else
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException();
        int width = codec.Info.Width, height = codec.Info.Height, edge = Math.Min(width, height);
        CheckDimensions(width, height);
        using var image = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException();
        using var scaled = new SKBitmap(Side, Side, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(scaled))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, BlendMode = SKBlendMode.Src })
            canvas.DrawBitmap(image, SKRect.Create((width - edge) / 2f, (height - edge) / 2f, edge, edge),
                SKRect.Create(Side, Side), paint);
        return scaled.Bytes;
#endif
    }
}
