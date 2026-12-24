using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static class VersionOps
{
	private static readonly Regex _ILLEGAL = new Regex("[\\\\/:*?\"<>|\\x00-\\x1f]");

	public static string SanitizeId(object raw)
	{
		string input = _ILLEGAL.Replace(Py.SS(raw), "-");
		input = Py.Strip(Regex.Replace(input, "\\s+", " "), " .");
		if (input.Length == 0)
		{
			throw new VersionOpError("版本名不能为空");
		}
		if (input.Length > 64)
		{
			input = Py.RStrip(input.Substring(0, 64), " .");
		}
		return input;
	}

	public static string UniqueId(Instance instance, object raw)
	{
		string text = SanitizeId(raw);
		string text2 = instance.VersionsDir();
		string text3 = text;
		int num = 2;
		while (LocalFs.Exists(PPath.Join(text2, text3)))
		{
			string text4 = "-" + num;
			string text5 = Py.RStrip(text.Substring(0, Math.Min(text.Length, Math.Max(1, 64 - text4.Length))), " .");
			if (text5.Length == 0)
			{
				text5 = text;
			}
			text3 = text5 + text4;
			num++;
		}
		return text3;
	}

	private static string _vdir(Instance instance, object version_id)
	{
		string text;
		try
		{
			text = Utils.SafeChildPath(instance.VersionsDir(), Utils.SafeVersionId(version_id));
		}
		catch (PathEscapeError pathEscapeError)
		{
			throw new VersionOpError(pathEscapeError.Message);
		}
		if (!LocalFs.IsDir(text))
		{
			throw new VersionOpError(Py.Fmt("版本不存在: {0}", version_id));
		}
		return text;
	}

	private static string _checked_id(object raw)
	{
		try
		{
			return Utils.SafeVersionId(raw);
		}
		catch (PathEscapeError pathEscapeError)
		{
			throw new VersionOpError(pathEscapeError.Message);
		}
	}

	public static string RenameVersion(Instance instance, object old_id0, object new_id0) =>
		CopyOrRename(instance, old_id0, new_id0, rename: true);

	public static string CopyVersion(Instance instance, object old_id, object new_id0) =>
		CopyOrRename(instance, old_id, new_id0, rename: false);

	private static string CopyOrRename(Instance instance, object oldId, object requestedId, bool rename)
	{
		string newId = SanitizeId(requestedId);
		string oldName = _checked_id(oldId);
		if (rename && newId == oldName) return oldName;
		string src = _vdir(instance, oldName);
		string dest = PPath.Join(instance.VersionsDir(), newId);
		if (LocalFs.Exists(dest))
			throw new VersionOpError(Py.Fmt("已存在版本 {0}", newId));
		if (rename) EnsureNoDependents(instance, oldName);

		string staging = PPath.Join(instance.VersionsDir(), ".tipcl-copy-" + Guid.NewGuid().ToString("N"));
		try
		{
            Directory.CreateDirectory(staging);
            foreach (string entry in LocalFs.Children(src))
            {
                string name = new PPath(entry).Name;
                string target = PPath.Join(staging, name);
                if (VersionSettings.TryCopySharedLink(entry, target, instance.path, name)) continue;
                if (LocalFs.IsDir(entry)) LocalFs.CopyTree(entry, target);
                else LocalFs.Copy2(entry, target);
            }
			_rewrite_ids(staging, oldName, newId, clearHidden: !rename);
			if (rename)
				PublishRenamedCopy(src, staging, dest);
			else
				Directory.Move(PPath.Abs(staging), PPath.Abs(dest));
			return newId;
		}
		finally
		{
			Utils.RemoveTree(staging);
		}
	}

	// A rename removes the old directory, which may still own a loader profile's
	// parent manifest or client jar. Copy remains safe because it keeps that directory.
	private static void EnsureNoDependents(Instance instance, string oldName)
	{
		var comparison = Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		foreach (string id in instance.InstalledIds())
		{
			if (string.Equals(id, oldName, comparison)) continue;
			if (!(instance.VersionJson(id) is PyDict manifest)) continue;
			if (string.Equals(manifest.Get("inheritsFrom") as string, oldName, comparison) ||
				string.Equals(manifest.Get("jar") as string, oldName, comparison))
				throw new VersionOpError(Py.Fmt("无法重命名 {0}：版本 {1} 依赖它。", oldName, id));
		}
	}

	private static void PublishRenamedCopy(string src, string staged, string dest)
	{
		string original = PPath.Abs(src);
		string retired = Path.Combine(Path.GetDirectoryName(original), ".tipcl-rename-" + Guid.NewGuid().ToString("N"));
		Directory.Move(original, retired);
		try
		{
			Directory.Move(PPath.Abs(staged), PPath.Abs(dest));
		}
		catch
		{
			Directory.Move(retired, original);
			throw;
		}
		// The old visible name is gone. Cleanup must never delete a partially
		// copied source or remove the newly published version.
		Utils.RemoveTree(retired);
	}

	private static void _rewrite_ids(string dest, string old_id, string new_id, bool clearHidden)
	{
		foreach (string item in LocalFs.Children(dest))
		{
			PPath pPath = new PPath(item);
			if (LocalFs.IsFile(item) && pPath.Stem == old_id)
			{
				File.Move(PPath.Abs(item), PPath.Abs(PPath.Join(dest, new_id + pPath.Suffix)));
			}
		}
		string text = PPath.Join(dest, new_id + ".json");
		if (!LocalFs.IsFile(text))
		{
			string text2 = PPath.Join(dest, old_id + ".json");
			if (LocalFs.IsFile(text2))
			{
				File.Move(PPath.Abs(text2), PPath.Abs(text));
			}
		}
		if (Utils.ReadJson(text) is PyDict pyDict)
		{
			pyDict["id"] = new_id;
			Utils.WriteJson(text, pyDict);
		}
		string text3 = PPath.Join(dest, "tipcl.json");
		if (clearHidden && LocalFs.IsFile(text3))
		{
			object obj = Utils.ReadJson(text3, new PyDict());
			object obj2 = (Py.Truthy(obj) ? obj : new PyDict());
			((obj2 as PyDict) ?? throw new AttributeError("'" + Py.TypeName(obj2) + "' object has no attribute 'pop'")).Pop("hidden");
			Utils.WriteJson(text3, obj2);
		}
	}

	public static PyDict SetHidden(Instance instance, object version_id, object hidden)
	{
		_vdir(instance, version_id);
		return VersionSettings.Save(instance, version_id, PyDict.Of("hidden", Py.Truthy(hidden)));
	}

	public static bool IsHidden(Instance instance, object version_id)
	{
		return Py.Truthy(VersionSettings.Load(instance, version_id)["hidden"]);
	}

	public static PyDict FolderMap(Instance instance, object version_id0 = null)
	{
		object obj = version_id0;
		if (Py.Truthy(obj))
		{
			obj = _checked_id(obj);
		}
		bool flag = Py.Truthy(obj);
		PyDict settings = (flag ? VersionSettings.Load(instance, obj) : null);
		string text = (flag ? VersionSettings.GameDir(instance, obj, settings) : instance.path);
		string text2 = (flag ? PPath.Join(instance.VersionsDir(), obj) : instance.VersionsDir());
		return PyDict.Of("root", instance.path, "game", text, "mods", flag ? VersionSettings.ModsDir(instance, obj, settings) : PPath.Join(instance.path, "mods"), "saves", PPath.Join(text, "saves"), "screenshots", PPath.Join(text, "screenshots"), "resourcepacks", PPath.Join(text, "resourcepacks"), "shaderpacks", PPath.Join(text, "shaderpacks"), "datapacks", PPath.Join(text, "datapacks"), "logs", PPath.Join(text, "logs"), "crash-reports", PPath.Join(text, "crash-reports"), "version", text2);
	}

	public static string OpenFolder(Instance instance, object version_id = null, object which = null)
	{
		PyDict pyDict = FolderMap(instance, version_id);
		if (which is PyDict || which is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(which) + "'");
		}
		string text = (string)Py.Or((which is string key) ? pyDict[key] : null, pyDict["root"]);
		PPath pPath = new PPath(instance.path).Resolve();
		PPath pPath2 = new PPath(text).Resolve();
		if (!pPath2.Equals(pPath) && !pPath2.IsRelativeTo(pPath.ToString()))
		{
			throw new VersionOpError(Py.Fmt("非法路径: {0}", text));
		}
		Utils.EnsureDir(text);
		if (!Crash.OpenPath(text))
		{
			throw new VersionOpError(Py.Fmt("无法打开: {0}", text));
		}
		return text;
	}

	public static string ExportLaunchBat(string dest, IEnumerable<object> cmd, object cwd)
	{
		Utils.EnsureDir(new PPath(dest).Parent.ToString());
		List<string> list = new List<string>
		{
			"@echo off",
			"setlocal DisableDelayedExpansion",
			"chcp 65001 >nul",
			"cd /d \"" + EscapeBatchLiteral(Py.Str(cwd)) + "\" || exit /b 1"
		};
		List<string> list2 = new List<string>();
		foreach (object item in cmd)
		{
			string text = EscapeBatchLiteral(Py.Str(item));
			if (text.Length == 0 || text.IndexOfAny(" \t&|<>^()\"".ToCharArray()) >= 0)
			{
				// Windows argument parsing treats backslashes before the closing quote specially.
				int trailingSlashes = text.Length - text.TrimEnd('\\').Length;
				list2.Add("\"" + text.Replace("\"", "\\\"") + new string('\\', trailingSlashes) + "\"");
			}
			else
			{
				list2.Add(text);
			}
		}
		list.Add(string.Join(" ", list2));
		list.Add("pause");
		string text2 = string.Join("\r\n", list) + "\r\n";
		File.WriteAllBytes(PPath.Abs(dest), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text2));
		return new PPath(dest).ToString();
	}

	private static string EscapeBatchLiteral(string text)
	{
		if (text.IndexOfAny(new[] { '\r', '\n' }) >= 0)
			throw new VersionOpError("启动脚本参数不能包含换行符。");
		// Percent expansion happens even inside quotes in cmd.exe batch files.
		return text.Replace("%", "%%");
	}
}
