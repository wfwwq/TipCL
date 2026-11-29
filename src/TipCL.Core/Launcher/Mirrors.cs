// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Mirrors.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections;
using System.Collections.Generic;

namespace TipCL.Core.Launcher;

public static class Mirrors
{
	public static readonly string[] GITHUB_PROXY_PREFIXES = new string[5] { "https://gitproxy.mrhjx.cn/", "https://ghproxy.vip/", "https://gh-proxy.com/", "https://v6.gh-proxy.org/", "https://cdn.gh-proxy.com/" };

	internal static List<string> Prefixes()
	{
		try
		{
			object obj = Config.CONFIG.Get("github_proxy_prefixes");
			if (Py.Truthy(obj))
			{
				List<string> list = new List<string>();
				if (obj is string text)
				{
					// 字符串形态(手改 config.json / 旧版本写进去的)按「逗号、分号、空白分隔的多条前缀」解析。
					// 以前这里逐字符遍历,把 "https://ghproxy.vip/" 拆成 21 条单字符前缀:
					// 候选 URL 变成 "hhttps://github.com/..." 这种,镜像等于全部失效。
					foreach (string part in text.Replace(',', ' ').Replace(';', ' ')
						.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
					{
						string prefix = Py.Strip(part);
						if (prefix.Length > 0 && !list.Contains(prefix))
						{
							list.Add(prefix);
						}
					}
					if (list.Count == 0)
					{
						return new List<string>(GITHUB_PROXY_PREFIXES);
					}
					return list;
				}
				if (!(obj is IEnumerable enumerable))
				{
					return new List<string>(GITHUB_PROXY_PREFIXES);
				}
				foreach (object item in enumerable)
				{
					string prefix = Py.Strip(Py.Str(item));
					if (prefix.Length > 0 && !list.Contains(prefix))
					{
						list.Add(prefix);
					}
				}
				return (list.Count > 0) ? list : new List<string>(GITHUB_PROXY_PREFIXES);
			}
		}
		catch (Exception)
		{
		}
		return new List<string>(GITHUB_PROXY_PREFIXES);
	}

	public static List<string> GithubCandidates(string url)
	{
		List<string> list = new List<string>();
		HashSet<string> hashSet = new HashSet<string>();
		foreach (string item2 in Prefixes())
		{
			string item = item2 + url;
			if (hashSet.Add(item))
			{
				list.Add(item);
			}
		}
		if (!hashSet.Contains(url))
		{
			list.Add(url);
		}
		return list;
	}

	public static List<string> ExpandDownloadUrls(object url)
	{
		return Source.ExpandDownloadUrls(url);
	}
}
