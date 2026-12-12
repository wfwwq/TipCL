using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Both hosts read the same saved mirror list. It is never an authority for package hashes.
public sealed partial class PluginMarket
{
	public const string SettingIndexes = "plugin_market_indexes";

	public const string SettingAllowUnverified = "plugin_allow_unverified";

	public const string SettingMirrors = "plugin_mirrors";

	/// <summary>Community release hashes come from this index, never a proxy.</summary>
	public const string OfficialIndexUrl = "https://raw.githubusercontent.com/wfwwq/TipCL-market/main/index.json";

	/// <summary>索引在 raw 域名下的相对路径。</summary>
	public const string IndexRepoPath = "/wfwwq/TipCL-market/main/index.json";

	/// <summary>用户自定义镜像的 id 前缀。</summary>
	public const string CustomMirrorPrefix = "custom-";

	public sealed class GhMirror
	{
		public string Id = "";

		public string Label = "";

		/// <summary>raw 前缀（含被代理域名，如 https://gitproxy.mrhjx.cn/https://raw.githubusercontent.com）。</summary>
		public string RawPrefix = "https://raw.githubusercontent.com";

		/// <summary>github 下载前缀（含被代理域名，如 https://github.com）。</summary>
		public string DownloadPrefix = "https://github.com";

		public string CnbProject => Id == PackCnb && RawPrefix.StartsWith(CnbRoot, StringComparison.Ordinal) &&
			IsCnbProject(RawPrefix.Substring(CnbRoot.Length)) ? RawPrefix.Substring(CnbRoot.Length) : "";

		public bool Enabled = true;

		public int Priority = 999;

		public GhMirror Clone()
		{
			return new GhMirror
			{
				Id = Id,
				Label = Label,
				RawPrefix = RawPrefix,
				DownloadPrefix = DownloadPrefix,
				Enabled = Enabled,
				Priority = Priority
			};
		}
	}

	public const string PackGitHub = "tipcl-market";
	public const string PackCnb = "tipcl-cnb";
	public const string CnbRoot = "https://cnb.cool/";
	private const string MarketRoot = "https://raw.githubusercontent.com/wfwwq/TipCL-market/main";

	// GitHub always goes first. Other rows require explicit consent; the two pack rows
	// are independent of the older community ZIP download prefixes.
	public static List<GhMirror> DefaultMirrors()
	{
		string[][] defs =
		{
			new[] { "github", "GitHub", "https://raw.githubusercontent.com", "https://github.com" },
			new[] { PackGitHub, "TipCL-market · GitHub", MarketRoot, MarketRoot },
			new[] { PackCnb, "TipCL-market · CNB", CnbRoot, CnbRoot },
			new[] { "gitproxy-mrhjx", "gitproxy.mrhjx.cn 镜像", "https://gitproxy.mrhjx.cn/https://raw.githubusercontent.com", "https://gitproxy.mrhjx.cn/https://github.com" },
			new[] { "ghproxy-vip", "ghproxy.vip 镜像", "https://ghproxy.vip/https://raw.githubusercontent.com", "https://ghproxy.vip/https://github.com" },
			new[] { "gh-proxy", "gh-proxy.com 镜像", "https://gh-proxy.com/https://raw.githubusercontent.com", "https://gh-proxy.com/https://github.com" },
			new[] { "v6-gh-proxy", "v6.gh-proxy.org 镜像", "https://v6.gh-proxy.org/https://raw.githubusercontent.com", "https://v6.gh-proxy.org/https://github.com" },
			new[] { "cdn-gh-proxy", "cdn.gh-proxy.com 镜像", "https://cdn.gh-proxy.com/https://raw.githubusercontent.com", "https://cdn.gh-proxy.com/https://github.com" }
		};
		return defs.Select((d, i) => new GhMirror
		{
			Id = d[0], Label = d[1], RawPrefix = d[2], DownloadPrefix = d[3],
			Enabled = i == 0, Priority = i + 1
		}).ToList();
	}

	public static readonly string[] DefaultIndexUrls = { OfficialIndexUrl };
	public static readonly string[] GhDownloadMirrors = DefaultMirrors().Where(m => IsZipProxy(m))
		.Select(m => m.DownloadPrefix + "/").ToArray();

	public static List<GhMirror> StoredMirrors(object? configured)
	{
		if (!(configured is IEnumerable<object> items)) return DefaultMirrors();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var result = new List<GhMirror>();
		foreach (PyDict item in items.OfType<PyDict>())
		{
			string id = Py.S(item.Get("id")).Trim();
			string raw = Py.S(item.Get("raw_prefix"));
			string download = Py.S(item.Get("download_prefix"));
			if (id.Length == 0 || !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
				!download.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !seen.Add(id)) continue;
			result.Add(new GhMirror
			{
				Id = id, Label = Py.S(Py.Or(item.Get("name"), id)), RawPrefix = raw, DownloadPrefix = download,
				Enabled = item.Get("enabled") is true,
				Priority = (int)Py.IntOr(item.Get("priority"), 999L)
			});
		}
		return result.OrderBy(m => m.Priority).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
	}

	public static List<GhMirror> SettingsMirrors(object? configured)
	{
		var stored = StoredMirrors(configured);
		var defaults = DefaultMirrors();
		if (stored.Count == 0) return defaults;
		// Insert the two initially-off pack options into existing settings without
		// changing the relative priority or enabled state of community ZIP mirrors.
		stored.RemoveAll(m => m.Id == "github");
		stored.Insert(0, defaults[0]);
		foreach (var pack in defaults.Skip(1).Take(2))
			if (!stored.Any(m => m.Id == pack.Id)) stored.Add(pack);
		for (int i = 0; i < stored.Count; i++) stored[i].Priority = i + 1;
		return stored;
	}

	public static List<GhMirror> EnabledMirrors(object? configured) =>
		StoredMirrors(configured).Where(m => m.Enabled).ToList();

	public static List<GhMirror> EnabledMirrors() => EnabledMirrors(Config.CONFIG.Get(SettingMirrors));

	// A historic Windows settings save could copy the full list of proxy URLs into
	// the index setting. Do not treat those proxies as new independent authorities.
	public static List<string> IndexUrls()
	{
		var custom = Py.ListOr(Config.CONFIG.Get(SettingIndexes)).Select(Py.S).Select(s => s.Trim())
			.Where(s => (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
				s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || File.Exists(s)) &&
				(s == OfficialIndexUrl || !s.EndsWith("/" + OfficialIndexUrl, StringComparison.OrdinalIgnoreCase)))
			.Distinct().ToList();
		return custom.Count > 0 ? custom : new List<string> { OfficialIndexUrl };
	}

	private static bool IsZipProxy(GhMirror mirror) =>
		mirror.Id != "github" && mirror.Id != PackGitHub && mirror.Id != PackCnb;

	// Only an official-index ZIP with a separately obtained digest may use the
	// user's community ZIP proxies. Arbitrary GitHub links and custom feeds stay direct.
	internal static List<string> DownloadCandidates(PyDict entry, PyDict download)
	{
		string url = Py.S(download.Get("url"));
		string sha = Py.S(download.Get("sha256"));
		if (Py.S(entry.Get("market")) != OfficialIndexUrl || sha.Length != 64 || !sha.All(Uri.IsHexDigit))
			return new List<string> { url };
		return DownloadCandidates(url, EnabledMirrors());
	}

	public static List<string> DownloadCandidates(string url) => new List<string> { url };

	public static List<string> DownloadCandidates(string url, IEnumerable<GhMirror> mirrors)
	{
		var result = new List<string> { url };
		if (!Regex.IsMatch(url, @"\Ahttps://github\.com/wfwwq/TipCL-market/releases/download/[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*\.zip\z"))
			return result;
		string path = url.Substring("https://github.com".Length);
		foreach (var m in mirrors.Where(m => m.Enabled && IsZipProxy(m)))
		{
			if (IsZipPrefix(m.DownloadPrefix)) result.Add(m.DownloadPrefix.TrimEnd('/') + path);
		}
		return result.Distinct().ToList();
	}

	public static bool IsZipPrefix(string value) =>
		Uri.TryCreate(value, UriKind.Absolute, out var prefix) &&
		prefix.Scheme == Uri.UriSchemeHttps && prefix.IsDefaultPort && prefix.UserInfo.Length == 0 &&
		!prefix.IsLoopback && prefix.HostNameType == UriHostNameType.Dns && prefix.IdnHost.Contains(".") &&
		prefix.Query.Length == 0 && prefix.Fragment.Length == 0 &&
		!prefix.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
		!prefix.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

	public static bool IsCnbProject(string project) =>
		Regex.IsMatch(project, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}/[A-Za-z0-9][A-Za-z0-9_.-]{0,95}\z");

	// Never accept a URL, bearer token, arbitrary catalog path or signed redirect here.
	// A CNB repository must already contain the published TipCL-market layout.
	internal static IEnumerable<Uri> PackMirrors(string tag, ExtensionPack pack, IEnumerable<GhMirror> mirrors)
	{
		string path = "/official/" + tag + "/" +
			(tag == "v1.4.0" && pack.Version == "1.0.0" ? "legacy/" : "") + pack.FileName;
		foreach (var mirror in mirrors.Where(m => m.Enabled))
		{
			if (mirror.Id == PackGitHub)
				yield return new Uri(MarketRoot + path);
			string project = mirror.CnbProject;
			if (project.Length > 0) yield return new Uri(CnbRoot + project + "/-/git/raw/main" + path);
		}
	}
}
