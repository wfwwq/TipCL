using System;
using System.IO;

namespace TipCL.Services;

internal static class WallpaperLibrary
{
	internal static string Import(string dir, string src)
	{
		Directory.CreateDirectory(dir);
		string full = Path.GetFullPath(src);
		if (string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\', '/'), Path.GetFullPath(dir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
		{
			return full;
		}
		string name = Path.GetFileNameWithoutExtension(full);
		string ext = Path.GetExtension(full);
		string dst = Path.Combine(dir, name + ext);
		int n = 2;
		while (File.Exists(dst))
		{
			try
			{
				if (new FileInfo(dst).Length == new FileInfo(full).Length && SameContents(full, dst))
				{
					return dst;
				}
			}
			catch
			{
			}
			dst = Path.Combine(dir, name + " (" + n + ")" + ext);
			n++;
		}
		File.Copy(full, dst);
		return dst;
	}

	private static bool SameContents(string first, string second)
	{
		using var a = File.OpenRead(first);
		using var b = File.OpenRead(second);
		byte[] left = new byte[64 * 1024], right = new byte[left.Length];
		int length;
		while ((length = a.Read(left, 0, left.Length)) != 0)
		{
			for (int offset = 0; offset < length;)
			{
				int read = b.Read(right, offset, length - offset);
				if (read == 0) return false;
				offset += read;
			}
			if (!left.AsSpan(0, length).SequenceEqual(right.AsSpan(0, length))) return false;
		}
		return b.ReadByte() == -1;
	}
}
