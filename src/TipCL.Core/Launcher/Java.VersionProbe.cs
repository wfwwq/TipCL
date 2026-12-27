using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static partial class Java
{
	internal const string VersionNumberPattern = @"([0-9]+(?:\.[0-9]+)*)(?:[-_][a-zA-Z0-9][^""\s]*|\+[0-9][^""\s]*)?";
	private static readonly Regex _VER_RE = new Regex("version \"" + VersionNumberPattern + "\"", RegexOptions.CultureInvariant);
	private static readonly object _MAJOR_LOCK = new object();
	private static readonly Dictionary<string, ((long, long, long, long) Stamp, long Major, long At)> _MAJOR_CACHE = new();

	// The executable may be a stable launcher stub. A normal JDK updates its
	// adjacent release metadata as well. The time bound covers opaque wrappers.
	private static (long, long, long, long)? MajorFileStamp(string path)
	{
		try
		{
			var exe = new FileInfo(Utils.AbsPath(path));
			if (!exe.Exists) return null;
			var bin = exe.Directory;
			FileInfo release = null;
			if (bin?.Parent != null && string.Equals(bin.Name, "bin", StringComparison.OrdinalIgnoreCase))
				release = new FileInfo(Path.Combine(bin.Parent.FullName, "release"));
			return (exe.Length, exe.LastWriteTimeUtc.Ticks,
				release?.Exists == true ? release.Length : -1L,
				release?.Exists == true ? release.LastWriteTimeUtc.Ticks : 0L);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
			ex is ArgumentException || ex is NotSupportedException) { return null; }
	}

	public static long? GetJavaMajor(object java_exe)
	{
		string key = Py.Str(java_exe);
		var stamp = MajorFileStamp(key);
		long now = Stopwatch.GetTimestamp();
		lock (_MAJOR_LOCK)
		{
			if (stamp.HasValue && _MAJOR_CACHE.TryGetValue(key, out var cached) &&
				cached.Stamp.Equals(stamp.Value) && now - cached.At < Stopwatch.Frequency * 300L)
				return cached.Major;
			_MAJOR_CACHE.Remove(key);
		}
		string input = JavaVersionOutput(java_exe);
		Match match = _VER_RE.Match(input);
		if (!match.Success)
		{
			return null;
		}
		string value2 = match.Groups[1].Value;
		long value3;
		try
		{
			string[] array = value2.Split('.');
			if (value2.StartsWith("1."))
			{
				if (array.Length < 2)
				{
					return null;
				}
				value3 = Py.Int(array[1]);
			}
			else
			{
				value3 = Py.Int(array[0]);
			}
		}
		catch (ValueError)
		{
			return null;
		}
		catch (TypeError)
		{
			return null;
		}
		lock (_MAJOR_LOCK)
		{
			if (stamp.HasValue) _MAJOR_CACHE[key] = (stamp.Value, value3, now);
		}
		return value3;
	}

}
