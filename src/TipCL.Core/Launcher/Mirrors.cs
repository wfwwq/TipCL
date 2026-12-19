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
			List<string> list = ParsePrefixes(obj);
			if (list != null)
			{
				return list;
			}
		}
		catch (Exception)
		{
		}
		return new List<string>(GITHUB_PROXY_PREFIXES);
	}

	/// <summary>
	/// 把配置值归一成前缀列表：<c>string</c> 是**一个**前缀（以前被当成 char 序列逐字符拆开，
	/// 拼出来的候选地址全是坏的）；数组逐项 trim、补末尾 '/'、去重；空串/空数组表示
	/// 「不要第三方镜像」（直连 GitHub）；<c>null</c> 表示未配置，返回 null 让调用方回落内置默认值。
	/// </summary>
	internal static List<string> ParsePrefixes(object obj)
	{
		if (obj == null)
		{
			return null;
		}
		List<string> list = new List<string>();
		if (obj is string text)
		{
			AddPrefix(list, text);
			return list;
		}
		if (obj is IEnumerable enumerable)
		{
			foreach (object item in enumerable)
			{
				AddPrefix(list, Py.Str(item));
			}
			return list;
		}
		// 其它标量类型不是合法的前缀配置，按「未配置」回落默认值，避免拼出 "0/" 这种坏前缀
		return null;
	}

	private static void AddPrefix(List<string> list, string value)
	{
		string text = (value ?? "").Trim();
		if (text.Length == 0)
		{
			return;
		}
		// 前缀必须能直接接在完整 URL 前面；漏写末尾斜杠会拼出 https://mirror.examplehttps://… 这种死地址
		if (!text.EndsWith("/", StringComparison.Ordinal))
		{
			text += "/";
		}
		if (!list.Contains(text))
		{
			list.Add(text);
		}
	}

	public static List<string> GithubCandidates(string url)
	{
#if NETFRAMEWORK
		// WPF keeps its established mirror-first order when proxies are enabled.
		List<string> list = new List<string>();
		HashSet<string> hashSet = new HashSet<string>();
#else
		// 官方地址永远排第一：默认直连 GitHub，第三方 ghproxy 只在直连失败后作为可选回退。
		// 旧顺序把 5 个镜像排在最前面，镜像挂掉时每个都要等满读超时才轮到官方地址。
		List<string> list = new List<string> { url };
		HashSet<string> hashSet = new HashSet<string> { url };
#endif
		foreach (string prefix in Prefixes())
		{
			string candidate = prefix + url;
			if (hashSet.Add(candidate))
			{
				list.Add(candidate);
			}
		}
#if NETFRAMEWORK
		if (hashSet.Add(url)) list.Add(url);
#endif
		return list;
	}

	public static List<string> ExpandDownloadUrls(object url)
	{
		return Source.ExpandDownloadUrls(url);
	}
}
