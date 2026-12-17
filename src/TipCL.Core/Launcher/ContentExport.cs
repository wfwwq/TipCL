using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher;

public static partial class ContentExport
{
	public const string EXPORT_DIR_NAME = "exports";

	public static readonly PyDict CONTENT_DIRS = PyDict.Of("mod", "mods", "shader", "shaderpacks", "resourcepack", "resourcepacks", "datapack", "datapacks", "world", "saves");

	public static readonly string[] ARCHIVED_KINDS = new string[1] { "world" };

	internal static string PreferredExportDir(bool remember)
	{
		string text = remember ? Py.SS(Config.CONFIG.Get("export_dir")) : "";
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
}
