using System;
using System.IO;
#if NETFRAMEWORK
using System.Windows.Media.Imaging;
#else
using Avalonia.Media.Imaging;
#endif

namespace TipCL.Extensions;

/// <summary>Import once from the native picker. The renderer never reopens the source path.</summary>
internal static class LocalImage
{
    internal const int MaxBytes = 12 * 1024 * 1024;
    private const int MaxSide = 1600;

    internal static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException();
    }

    internal static byte[] ReadBounded(string path, int max)
    {
        RejectLink(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!input.CanSeek) throw new InvalidDataException();
        long size = input.Length;
        if (size <= 0 || size > max) throw new InvalidDataException();
        using var reader = new BinaryReader(input);
        var bytes = reader.ReadBytes((int)size);
        if (bytes.Length != size) throw new InvalidDataException();
        return bytes;
    }

    internal static byte[] Import(string source)
    {
        // Reject relative paths, URIs, UNC shares, ADS and device prefixes before touching them.
        if (string.IsNullOrWhiteSpace(source) || !Path.IsPathRooted(source) ||
            source.StartsWith("//", StringComparison.Ordinal) || source.StartsWith("\\", StringComparison.Ordinal))
            throw new InvalidDataException();
        if (Path.DirectorySeparatorChar == '\\')
        {
            if (source.Length < 4 || source[1] != ':' || (source[2] != '\\' && source[2] != '/') ||
                source.IndexOf(':', 2) >= 0 || new DriveInfo(source.Substring(0, 1)).DriveType == DriveType.Network)
                throw new InvalidDataException();
        }
        string path = Path.GetFullPath(source);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension != ".png" && extension != ".jpg" && extension != ".jpeg") throw new InvalidDataException();
        byte[] bytes = ReadBounded(path, MaxBytes);
        var (width, height) = Dimensions(bytes, extension == ".png");
        using var input = new MemoryStream(bytes, writable: false);
        using var output = new MemoryStream();
#if NETFRAMEWORK
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bitmap.StreamSource = input;
        if (Math.Max(width, height) > MaxSide)
        {
            if (width >= height) bitmap.DecodePixelWidth = MaxSide;
            else bitmap.DecodePixelHeight = MaxSide;
        }
        bitmap.EndInit();
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(output);
#else
        using var bitmap = Math.Max(width, height) <= MaxSide ? new Bitmap(input) :
            width >= height ? Bitmap.DecodeToWidth(input, MaxSide) : Bitmap.DecodeToHeight(input, MaxSide);
        bitmap.Save(output);
#endif
        byte[] normalized = output.ToArray();
        Dimensions(normalized, png: true);
        return normalized;
    }

    // Bound decompressed dimensions before invoking either platform's decoder.
    internal static (int Width, int Height) Dimensions(byte[] data, bool png)
    {
        if (data.Length < 24 || data.Length > MaxBytes) throw new InvalidDataException();
        int Word(int at) => data[at] << 8 | data[at + 1];
        int DWord(int at) => Word(at) << 16 | Word(at + 2);
        int width = 0, height = 0;
        if (png)
        {
            if (DWord(0) != unchecked((int)0x89504e47) || DWord(4) != 0x0d0a1a0a ||
                DWord(8) != 13 || DWord(12) != 0x49484452) throw new InvalidDataException();
            width = DWord(16);
            height = DWord(20);
        }
        else if (Word(0) == 0xffd8)
        {
            for (int p = 2; p + 8 < data.Length;)
            {
                if (data[p] != 0xff) throw new InvalidDataException();
                if (data[p + 1] == 0xff) { p++; continue; }
                int marker = data[p + 1], size = Word(p + 2);
                if (marker == 0xda || size < 2 || p + 2 + size > data.Length) break;
                if (marker is 0xc0 or 0xc1 or 0xc2)
                {
                    if (size < 8) break;
                    height = Word(p + 5);
                    width = Word(p + 7);
                    break;
                }
                p += size + 2;
            }
        }
        if (width < 1 || height < 1 || width > 8192 || height > 8192 || (long)width * height > 16_777_216)
            throw new InvalidDataException();
        return (width, height);
    }
}
