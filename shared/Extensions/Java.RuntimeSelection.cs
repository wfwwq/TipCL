using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher;

public static partial class Java
{
	// Printing a command may consult prior version checks or installer metadata but never
	// invoke a configured executable (not even with -version) or discover a new runtime.
	internal static string PreviewRuntime(PyDict resolved, object prefer)
	{
		var installed = ListInstalledJavas(probeMissing: false);
		var cached = CachedSystemJavas();
		string path;
		if (Py.Truthy(prefer))
		{
			var row = installed.Concat(cached).OfType<PyDict>().FirstOrDefault(
				j => Py.Eq(j.Get("name"), prefer) || Py.Eq(j.Get("exe"), prefer));
			path = Py.Str(row?.Get("exe") ?? prefer);
			long? major = row?.Get("major") as long?;
			lock (_MAJOR_LOCK) if (_MAJOR_CACHE.TryGetValue(path, out var known)) major = known;
			if (!major.HasValue || major.Value < RequiredJavaMajor(resolved)) path = null;
		}
		else path = MatchInstalled(resolved, installed, () => cached);
		if (string.IsNullOrEmpty(path) || !new PPath(path).IsFile())
			throw new LaunchError(I18nCore.Tr("没有已验证的本机 Java，无法生成启动命令。请先在「Java」页检测或安装合适的版本。"));
		return path;
	}

	private static string MatchInstalled(PyDict version_json, List<object> installed, Func<List<object>> system)
	{
		long required = RequiredJavaMajor(version_json);
		bool needX86 = _IsLegacy32bit(version_json);
		string text2 = Match(installed);
		if (text2 != null)
		{
			return text2;
		}
		return Match(system());
		string Match(List<object> javas)
		{
			List<PyDict> list = (from PyDict j in javas
				where Py.Eq(j.Get("major"), required)
				select j).ToList();
			if (needX86)
			{
				List<PyDict> list2 = list.Where((PyDict j) => Py.S(j.Get("dir")).Contains("x86") || Py.S(j.Get("exe")).Contains("x86")).ToList();
				if (list2.Count == 0)
				{
					return null;
				}
				list = list2;
			}
			if (list.Count > 0)
			{
				return Py.Str(list[0]["exe"]);
			}
			List<PyDict> list3 = (from PyDict j in javas
				where Py.Truthy(j.Get("major")) && Py.Cmp(j["major"], required) > 0
				select j).ToList();
			if (list3.Count > 0 && required >= 17)
			{
				PyDict pyDict = list3[0];
				foreach (PyDict item in list3)
				{
					if (Py.Cmp(item["major"], pyDict["major"]) < 0)
					{
						pyDict = item;
					}
				}
				return Py.Str(pyDict["exe"]);
			}
			return null;
		}
	}
}
