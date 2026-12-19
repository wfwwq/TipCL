// 来源: Windows 版参考仓库 src/TipCL/Core\Plugins\PluginMarket.cs（M2-B0 续搬）
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// 扩展市场客户端 + 安装器（DESIGN §9）。
/// 安装流程：下载 → 校验 sha256 → 读 zip 里的清单（id/version 必须和索引一致）→ engines / 依赖检查 → 权限确认 →
/// 解压到 plugins/.staging/&lt;id&gt; → 需要时 npm install → 原子替换 plugins/&lt;id&gt;（旧版本先挪到 .backup）→ 加载。任何一步失败都回滚。
/// </summary>
public sealed partial class PluginMarket
{

	// M2-B0：PluginManager（扩展宿主运行时）未随 M2 落地，已安装信息改为注入。
	/// <summary>按 id 查已安装扩展版本（没有则空串），由宿主侧注入。</summary>
	public Func<string, string> InstalledVersionOf = (string id) => "";

	private readonly object _cacheLock = new object();

	private List<PyDict> _cache;

	private List<object> _cacheErrors = new List<object>();

	private DateTime _cacheAt = DateTime.MinValue;

	/// <summary>拉取索引（可在测试里替换）。</summary>
	public Func<string, object> FetchJson = (string url) => Net.GetJson(url, 6.0, 30.0);

	/// <summary>构造。M2-B0 起不再依赖 PluginManager；保留无参构造。</summary>
	public PluginMarket()
	{
	}

	/// <summary>权限行（照 Windows 版 PluginManager.PermissionRows 的展示契约）。</summary>
	public static List<object> PermissionRows(IEnumerable<string> permissions)
	{
		return (permissions ?? Array.Empty<string>()).Select((string p) => (object)PyDict.Of("id", p, "label", I18nCore.Tr(PluginPermissions.Describe(p)), "danger", p == PluginPermissions.System)).ToList();
	}

	public static bool AllowUnverified()
	{
		try
		{
			return Py.Truthy(Config.CONFIG.Get(SettingAllowUnverified, false));
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// 按顺序合并多个索引：同一个 id 先到先得。每项补上 market（来源索引地址）和 marketName。
	/// 不合法的条目（没有 id、id 不合法、没有下载地址或 sha256）丢弃。纯函数。
	/// </summary>
	public static List<PyDict> MergeIndexes(IEnumerable<(string url, PyDict index)> indexes)
	{
		List<PyDict> r = new List<PyDict>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		foreach ((string url, PyDict index) in indexes)
		{
			if (index == null)
			{
				continue;
			}
			string marketName = Py.S(index.Get("name"));
			foreach (PyDict e in Py.ListOr(index.Get("plugins")).OfType<PyDict>())
			{
				string id = Py.S(e.Get("id"));
				if (!PluginManifest.IsValidId(id) || !SemVer.IsValid(Py.S(e.Get("version"))))
				{
					continue;
				}
				PyDict dl = e.Get("download") as PyDict;
				if (dl == null || Py.S(dl.Get("url")).Length == 0 || Py.S(dl.Get("sha256")).Length != 64)
				{
					continue;
				}
				if (!seen.Add(id))
				{
					continue;
				}
				PyDict c = e.Copy();
				c["market"] = url;
				c["marketName"] = marketName;
				c["verified"] = Py.Truthy(e.Get("verified"));
				r.Add(c);
			}
		}
		return r;
	}

	/// <summary>拉全部索引并合并（结果缓存 10 分钟）。</summary>
	public List<PyDict> Entries(bool refresh)
	{
		lock (_cacheLock)
		{
			if (!refresh && _cache != null && DateTime.UtcNow - _cacheAt < TimeSpan.FromMinutes(10.0))
			{
				return _cache;
			}
		}
		List<(string, PyDict)> got = new List<(string, PyDict)>();
		List<object> errors = new List<object>();
		foreach (string url in IndexUrls())
		{
			try
			{
				object j = File.Exists(url) ? PyJson.Loads(File.ReadAllText(url, Encoding.UTF8).TrimStart('\ufeff')) : FetchJson(url);
				if (!(j is PyDict d) || Py.IntOr(d.Get("schema"), 1L) != 1)
				{
					throw new ValueError("索引格式不对（schema 必须是 1）");
				}
				got.Add((url, d));
			}
			catch (Exception ex)
			{
				errors.Add(PyDict.Of("market", url, "error", (ex is PyException) ? Py.ExcStr(ex) : ex.Message));
			}
		}
		List<PyDict> merged = MergeIndexes(got);
		lock (_cacheLock)
		{
			_cache = merged;
			_cacheErrors = errors;
			_cacheAt = DateTime.UtcNow;
		}
		return merged;
	}

	public PyDict Find(string id, bool refresh = false)
	{
		return Entries(refresh).FirstOrDefault((PyDict e) => Py.S(e.Get("id")) == id) ?? ((!refresh) ? Entries(refresh: true).FirstOrDefault((PyDict e) => Py.S(e.Get("id")) == id) : null);
	}

	/// <summary>plugins_market()：合并后的列表，每项加 installed / installedVersion / updatable / compatible。</summary>
	public Func<string, string> InstalledPinOf = _ => "";

	public PyDict Rows(bool refresh)
	{
		List<PyDict> entries = Entries(refresh);
		List<object> rows = new List<object>();
		foreach (PyDict e in entries)
		{
			PyDict row = e.Copy();
			string id = Py.S(e.Get("id"));
			string installedVersion = InstalledVersionOf(id) ?? "";
			row["installed"] = installedVersion.Length > 0;
			row["installedVersion"] = installedVersion;
			string pinned = InstalledPinOf(id);
			row["pinnedVersion"] = pinned;
			string eng = (e.Get("engines") is PyDict en) ? Py.S(en.Get("tipcl")) : "";
			bool compatible = eng.Length == 0 || SemVer.Satisfies(AppInfo.APP_VERSION, eng);
			row["compatible"] = compatible;
			row["updatable"] = compatible && string.IsNullOrEmpty(pinned) && installedVersion.Length > 0 && SemVer.Compare(Py.S(e.Get("version")), installedVersion) > 0;
			row["permissionRows"] = PermissionRows(Py.ListOr(e.Get("permissions")).Select(Py.S).Concat((Py.S(e.Get("runtime")) is "dotnet" or "declarative") ? new string[0] : new[] { PluginPermissions.System }).Distinct());
			rows.Add(row);
		}
		List<object> errs;
		lock (_cacheLock)
		{
			errs = _cacheErrors.ToList();
		}
		return PyDict.Of("plugins", MarketBrowsePlan.Current(CompositionHost.Current).PresentIndex(rows), "errors", errs, "indexes", IndexUrls().Cast<object>().ToList(), "allowUnverified", AllowUnverified());
	}

	// ───────────────────────────── 安装 ─────────────────────────────

	/// <summary>sha256 校验（大小写不敏感）。</summary>
	public static bool Sha256Matches(string file, string expected)
	{
		if (string.IsNullOrEmpty(expected) || !File.Exists(file))
		{
			return false;
		}
		return string.Equals(Utils.Sha256File(file), expected.Trim(), StringComparison.OrdinalIgnoreCase);
	}

	public sealed class InstallOptions
	{
		/// <summary>market | local | dev</summary>
		public string Source = "local";

		public string Market = "";

		public string ExpectId;

		public string ExpectVersion;

		public bool Verified = true;

		/// <summary>跳过权限确认（测试 / 已确认过）。</summary>
		public bool SkipConfirm;
	}

	/// <summary>从 zip 里找清单：根目录，或者唯一一层子目录里。返回 (清单, 包内前缀)。</summary>
	public static (PluginManifest manifest, string prefix) ReadZipManifest(string zipPath)
	{
		using ZipArchive z = ZipFile.OpenRead(zipPath);
		ZipArchiveEntry hit = z.GetEntry(PluginManifest.FileName);
		string prefix = "";
		if (hit == null)
		{
			List<ZipArchiveEntry> cands = z.Entries.Where((ZipArchiveEntry x) => x.FullName.Replace('\\', '/').Count((char c) => c == '/') == 1 && x.FullName.Replace('\\', '/').EndsWith("/" + PluginManifest.FileName, StringComparison.Ordinal)).ToList();
			if (cands.Count != 1)
			{
				throw new ValueError(I18nCore.Tr("扩展包里没有 tipcl-plugin.json"));
			}
			hit = cands[0];
			prefix = hit.FullName.Replace('\\', '/').Substring(0, hit.FullName.Length - PluginManifest.FileName.Length);
		}
		if (hit.Length > 1024 * 1024) throw new ValueError("Extension manifest too large.");
        using StreamReader sr = new StreamReader(hit.Open(), Encoding.UTF8);
		return (PluginManifest.Parse(sr.ReadToEnd()), prefix);
	}

	/// <summary>依赖检查：必需依赖必须已安装、版本满足。返回问题列表。
	/// M2-B0：宿主运行时（PluginManager）未随 M2 落地，已安装版本经 InstalledVersionOf 注入。</summary>
	public List<string> CheckDependencies(PluginManifest m)
	{
		List<string> errs = new List<string>();
		foreach (KeyValuePair<string, string> d in m.Dependencies)
		{
			string installed = InstalledVersionOf(d.Key);
			if (installed.Length == 0)
			{
				errs.Add("需要先安装扩展 " + d.Key + "（" + d.Value + "）");
			}
			else if (!SemVer.Satisfies(installed, d.Value))
			{
				errs.Add("扩展 " + d.Key + " 版本不符：需要 " + d.Value + "，已装 " + installed);
			}
		}
		return errs;
	}

	/// <summary>按包内前缀解压到 dest(M4-H P6:安装链移到 PluginInstaller,这里由 private 改为 public 复用)。</summary>
	public static void ExtractWithPrefix(string zipPath, string prefix, string dest)
	{
		string root = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		using ZipArchive z = ZipFile.OpenRead(zipPath);
		if (z.Entries.Count > 20000) throw new ValueError("Too many files in extension.");
        long remaining = 512L << 20;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry e in z.Entries)
		{
			string name = e.FullName.Replace('\\', '/');
			if (!name.StartsWith(prefix, StringComparison.Ordinal))
			{
				continue;
			}
			string rel = name.Substring(prefix.Length);
			if (rel.Length == 0)
			{
				continue;
			}
			if (rel.Length > 1024 || (remaining -= e.Length) < 0 || rel.Contains(':') ||
                rel.Any(char.IsControl) || !names.Add(rel.TrimEnd('/')) ||
                rel.TrimEnd('/').Split('/').Any(k => k is "" or "." or ".." || k.EndsWith('.') || k.EndsWith(' ')))
                throw new ValueError(I18nCore.Tr("扩展包含非法路径：") + name);
            string full = Path.GetFullPath(Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar)));
			if (!full.StartsWith(root, StringComparison.Ordinal))
			{
				throw new ValueError("扩展包含非法路径：" + name);
			}
			if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000)
			{
				continue;
			}
			if (name.EndsWith("/", StringComparison.Ordinal))
			{
				Directory.CreateDirectory(full);
				continue;
			}
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			using Stream s = e.Open();
			using FileStream fs = new FileStream(full, FileMode.CreateNew, FileAccess.Write);
			s.CopyTo(fs);
		}
	}

	private static void CopyDir(string src, string dst)
	{
		Directory.CreateDirectory(dst);
		foreach (string f in Directory.GetFiles(src))
		{
			File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), overwrite: true);
		}
		foreach (string d in Directory.GetDirectories(src))
		{
			string name = Path.GetFileName(d);
			if (name == ".git")
			{
				continue;
			}
			CopyDir(d, Path.Combine(dst, name));
		}
	}
}
