using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace TipCL.Core.Launcher;

public static class ContentExport
{
	public const string EXPORT_DIR_NAME = "exports";

	public static readonly PyDict CONTENT_DIRS = PyDict.Of("mod", "mods", "shader", "shaderpacks", "resourcepack", "resourcepacks", "datapack", "datapacks", "world", "saves");

	public static readonly string[] ARCHIVED_KINDS = new string[1] { "world" };

	private static readonly string[] _DOUBLE_SUFFIXES = new string[3] { ".jar.disabled", ".zip.disabled", ".tar.gz" };

	public static string DefaultExportDir()
	{
		string text = Py.SS(Config.CONFIG.Get("export_dir"));
		if (text.Length > 0)
		{
			PPath pPath = new PPath(text);
			if (pPath.IsDir())
			{
				return pPath.ToString();
			}
		}
		string text2 = PPath.Join(Utils.ROOT, "exports");
		try
		{
			Directory.CreateDirectory(PPath.Abs(text2));
			return text2;
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			return DesktopDir();
		}
	}

	public static string RememberExportDir(object path)
	{
		PPath pPath = new PPath(Py.AsStr(path, "__fspath__"));
		if (!pPath.IsDir())
		{
			return DefaultExportDir();
		}
		Config.CONFIG.Set("export_dir", pPath.ToString());
		Config.CONFIG.Save();
		return pPath.ToString();
	}

	internal static string DesktopDir()
	{
		if (Utils.IS_WINDOWS)
		{
			string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
			if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
			{
				return PPath.Norm(folderPath);
			}
		}
		string text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		if (string.IsNullOrEmpty(text))
		{
			text = Environment.GetEnvironmentVariable("HOME") ?? "";
		}
		string[] array = new string[2] { "Desktop", "桌面" };
		foreach (string text2 in array)
		{
			string text3 = PPath.Join(text, text2);
			if (Directory.Exists(text3))
			{
				return text3;
			}
		}
		return PPath.Norm(text);
	}

	public static string ContentDir(Instance instance, object kind, object version = null)
	{
		if (kind is PyDict || kind is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(kind) + "'");
		}
		string text = ((kind is string key) ? (CONTENT_DIRS[key] as string) : null);
		if (string.IsNullOrEmpty(text))
		{
			throw new ExportError(Py.Fmt("不支持导出的类型: {0!r}", kind));
		}
		if (Py.Truthy(version))
		{
			return PPath.Join(VersionSettings.GameDir(instance, version), text);
		}
		return PPath.Join(instance.GameDataPath, text);
	}

	public static string SourcePath(Instance instance, object kind, object name, object version = null)
	{
		PPath pPath = new PPath(ContentDir(instance, kind, version)).Resolve();
		PPath pPath2 = (pPath / Py.AsStr(name, "__fspath__")).Resolve();
		if (!pPath2.Parent.Equals(pPath))
		{
			throw new ExportError(Py.Fmt("非法的文件名: {0!r}", name));
		}
		if (!pPath2.Exists())
		{
			throw new ExportError(Py.Fmt("文件不存在: {0}", name));
		}
		return pPath2.ToString();
	}

	private static (string stem, string suffix) _split_name(string filename)
	{
		string text = Py.Lower(filename);
		string[] dOUBLE_SUFFIXES = _DOUBLE_SUFFIXES;
		foreach (string text2 in dOUBLE_SUFFIXES)
		{
			if (text.EndsWith(text2))
			{
				return (stem: filename.Substring(0, filename.Length - text2.Length), suffix: filename.Substring(filename.Length - text2.Length));
			}
		}
		PPath pPath = new PPath(filename);
		return (stem: pPath.Stem, suffix: pPath.Suffix);
	}

	private static string _free_path(string folder, string filename)
	{
		string text = PPath.Join(folder, filename);
		if (!LocalFs.Exists(text))
		{
			return text;
		}
		(string stem, string suffix) tuple = _split_name(filename);
		string item = tuple.stem;
		string item2 = tuple.suffix;
		int num = 2;
		string text2;
		while (true)
		{
			text2 = PPath.Join(folder, item + " (" + num + ")" + item2);
			if (!LocalFs.Exists(text2))
			{
				break;
			}
			num++;
		}
		return text2;
	}

	// Choose the numbered name at publication: an overlapping export never overwrites another one.
	private static string PublishUnique(string folder, string name, Action<string> write)
	{
		string temp = Utils.MkStemp(".tipcl-content-", ".part", folder);
		try
		{
			write(temp);
			// Serialize only name selection and rename, not the expensive copy or ZIP creation.
			using var gate = new System.Threading.Mutex(false, "TipCL.ContentExport.Publish.v1");
			try { gate.WaitOne(); } catch (System.Threading.AbandonedMutexException) { }
			try
			{
				string dest = _free_path(folder, name);
				File.Move(temp, PPath.Abs(dest));
				return dest;
			}
			finally { gate.ReleaseMutex(); }
		}
		finally
		{
			try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}

	private static void MakeZipArchive(string output, string root_dir)
	{
		using (FileStream stream = new FileStream(output, FileMode.Truncate, FileAccess.ReadWrite))
		{
			ZipArchive zf = new ZipArchive(stream, ZipArchiveMode.Create);
			try
			{
				Walk(root_dir, "");
			}
			finally
			{
				if (zf != null)
				{
					((IDisposable)zf).Dispose();
				}
			}
			void Walk(string dir, string rel)
			{
				List<string> list = Directory.GetDirectories(PPath.Abs(dir)).Select(Path.GetFileName).OrderBy<string, string>((string x) => x, StringComparer.Ordinal)
					.ToList();
				foreach (string item in list)
				{
					zf.CreateEntry(rel + item + "/").LastWriteTime = ClampZipTime(Directory.GetLastWriteTime(PPath.Abs(PPath.Join(dir, item))));
				}
				string[] files = Directory.GetFiles(PPath.Abs(dir));
				foreach (string path in files)
				{
					ZipArchiveEntry zipArchiveEntry = zf.CreateEntry(rel + Path.GetFileName(path), CompressionLevel.Optimal);
					zipArchiveEntry.LastWriteTime = ClampZipTime(File.GetLastWriteTime(path));
					using Stream destination = zipArchiveEntry.Open();
					using FileStream fileStream = File.OpenRead(path);
					fileStream.CopyTo(destination);
				}
				foreach (string item2 in list)
				{
					if (!SingleRoot.IsSymlink(PPath.Join(dir, item2)))
					{
						Walk(PPath.Join(dir, item2), rel + item2 + "/");
					}
				}
			}
		}
	}

	internal static DateTime ClampZipTime(DateTime t) =>
		t.Year < 1980 ? new DateTime(1980, 1, 1) : t.Year > 2107 ? new DateTime(2107, 12, 31) : t;

	public static string ExportOne(Instance instance, object kind, object name, object dest_dir = null, object version = null)
	{
		string text = SourcePath(instance, kind, name, version);
		string text2 = (Py.Truthy(dest_dir) ? new PPath(Py.Str(dest_dir)).ToString() : DefaultExportDir());
		if (Py.Eq(kind, "world"))
		{
			Utils.EnsureDir(text2);
			return Saves.ExportSave(instance, name, text2, version);
		}
		bool directory = LocalFs.IsDir(text);
		if (directory)
		{
			string source = PPath.Abs(text).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			string destination = PPath.Abs(text2).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			if (destination.StartsWith(source, Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
				throw new ExportError("不能把导出文件写入正在导出的文件夹内");
		}
		Utils.EnsureDir(text2);
		string filename = new PPath(text).Name;
		return directory
			? PublishUnique(PPath.Abs(text2), filename + ".zip", temp => MakeZipArchive(temp, text))
			: PublishUnique(text2, filename, temp => LocalFs.Copy2(text, temp));
	}

	public static PyDict ExportMany(Instance instance, object kind, object names, object dest_dir = null, object version = null)
	{
		string text = (Py.Truthy(dest_dir) ? new PPath(Py.Str(dest_dir)).ToString() : DefaultExportDir());
		Utils.EnsureDir(text);
		List<object> list = new List<object>();
		List<object> list2 = new List<object>();
		// 单个字符串是一个名字，不是字符序列:ExportMany(names: "a.jar") 只导出 a.jar
		// (照搬 Python 会把字符串逐字符迭代，导出一堆 a、.、j、a、r)。
		IEnumerable<object> enumerable = !Py.Truthy(names)
			? new List<object>()
			: names is string single
				? new List<object> { single }
				: names is List<object> list3
					? list3
					: (names as PyDict ?? throw new TypeError("'" + Py.TypeName(names) + "' object is not iterable")).Keys.Cast<object>();
		foreach (object item in enumerable)
		{
			try
			{
				list.Add(ExportOne(instance, kind, item, text, version));
			}
			catch (Exception e)
			{
				list2.Add(PyDict.Of("name", Py.Str(item), "error", Py.ExcStr(e)));
			}
		}
		return PyDict.Of("dir", text, "exported", list, "failed", list2);
	}
}
