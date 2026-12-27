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

	private readonly PluginManager _mgr;

	/// <summary>拉取索引（可在测试里替换）。</summary>
	public Func<string, object> FetchJson = (string url) => Net.GetJson(url, 6.0, 30.0);

	public PluginMarket(PluginManager mgr)
	{
		_mgr = mgr;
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
				if (!HasCatalogDownload(dl))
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

	public PyDict Find(string id, bool refresh = false)
	{
		return Entries(refresh).FirstOrDefault((PyDict e) => Py.S(e.Get("id")) == id) ?? ((!refresh) ? Entries(refresh: true).FirstOrDefault((PyDict e) => Py.S(e.Get("id")) == id) : null);
	}

	// A queued .NET replacement is not running yet. Keep both versions so the
	// market need not advertise/download the same accepted package every time.
	private string QueuedVersion(PluginInstance instance)
	{
		if (instance?.IsDotnet != true) return "";
		string dir = Path.Combine(_mgr.Dirs.PluginsRoot, ".pending", instance.Id);
		if (!File.Exists(Path.Combine(dir, PluginManifest.FileName))) return "";
		try
		{
			var next = PluginManifest.LoadDir(dir);
            if (next.Id != instance.Id) return "";
            if (next.IsDotnet && _mgr.State.Get(instance.Id)?.Enabled == true)
                DotNetPluginLoader.RequireAssemblyFile(dir, next);
            return next.Version;
		}
		catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PyException)
		{
			// A missing or damaged queue cannot satisfy an update.
			return "";
		}
	}

	private static bool HasUpgrade(PluginInstance p, PluginRecord rec, string version, string queued) =>
		p?.Manifest != null && rec?.ManagedElsewhere != true && rec?.Source != "dev" &&
		SemVer.Compare(version, p.Manifest.Version) > 0 && (queued.Length == 0 || SemVer.Compare(version, queued) > 0);

	/// <summary>plugins_market()：合并后的列表，每项加 installed / installedVersion / updatable / compatible。</summary>
	public PyDict Rows(bool refresh)
	{
		var index = ReadIndex(refresh);
		List<PyDict> entries = index.Entries;
		List<object> rows = new List<object>();
		foreach (PyDict e in entries)
		{
			PyDict row = e.Copy();
			string id = Py.S(e.Get("id"));
			PluginInstance p = _mgr.Get(id);
			PluginRecord rec = _mgr.State.Get(id);
			string installedVersion = p?.Manifest?.Version ?? rec?.Version ?? "";
			row["installed"] = p != null;
			row["installedVersion"] = installedVersion;
			bool compatible = SupportsCatalogRelease(e);
			string queued = QueuedVersion(p);
			row["pendingVersion"] = queued;
			row["updatable"] = compatible && HasUpgrade(p, rec, Py.S(e.Get("version")), queued);
			row["compatible"] = compatible;
			row["permissionRows"] = PluginManager.PermissionRows(Py.ListOr(e.Get("permissions")).Select(Py.S).Concat((Py.S(e.Get("runtime")) is "dotnet" or "declarative") ? new string[0] : new[] { PluginPermissions.System }).Distinct());
			rows.Add(row);
		}
		return PyDict.Of("plugins", rows, "errors", index.Errors.ToList(), "indexes", index.Sources.Cast<object>().ToList(), "allowUnverified", AllowUnverified());
	}

	/// <summary>检查更新：给有新版本的扩展标上 UpdateAvailable。</summary>
	public void CheckUpdates(bool refresh)
	{
		if (IndexUrls().Count == 0)
		{
			return;
		}
		List<PyDict> entries = Entries(refresh);
		bool changed = false;
		foreach (PluginInstance p in _mgr.Snapshot())
		{
			PluginRecord rec = _mgr.State.Get(p.Id);
			if (rec == null || p.Manifest == null)
			{
				continue;
			}
			PyDict e = entries.FirstOrDefault((PyDict x) => Py.S(x.Get("id")) == p.Id);
			string version = e == null ? "" : Py.S(e.Get("version"));
			string upd = e != null && SupportsCatalogRelease(e) && HasUpgrade(p, rec, version, QueuedVersion(p)) ? version : "";
			if (upd != (p.UpdateAvailable ?? ""))
			{
				p.UpdateAvailable = upd;
				changed = true;
			}
		}
		if (changed)
		{
			_mgr.EmitChanged();
		}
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

	// A marketplace request names an ID, not an explicit downgrade. In contrast,
	// a user-selected local package can intentionally restore an older version.
	private void RejectMarketDowngrade(string id, string candidate)
	{
		var instance = _mgr.Get(id);
		string current = instance?.Manifest?.Version ?? "";
		string queued = QueuedVersion(instance);
		string newest = queued.Length > 0 && SemVer.Compare(queued, current) > 0 ? queued : current;
		if (newest.Length > 0 && SemVer.Compare(candidate, newest) < 0)
			throw new ValueError(I18nCore.Tr("已是最新版本") + ": " + id + " " + newest);
		if (queued.Length > 0 && candidate == queued)
			throw new ValueError(I18nCore.Tr("需重启") + ": " + id + " " + queued);
	}

	/// <summary>从市场安装/更新（在后台任务里调用）。</summary>
	public string InstallFromMarket(TaskContext ctx, string id)
	{
		PluginRecord installed = _mgr.State.Get(id);
		if (installed?.ManagedElsewhere == true) throw new ValueError(PluginManager.HostBlock(installed));
		if (installed?.Source == "dev") throw new ValueError(I18nCore.Tr("请先解除已有的开发链接或卸载同名扩展：") + id);
		ctx?.Progress(0L, 5L, I18nCore.Tr("读取扩展市场"));
		PyDict e = Find(id, refresh: false) ?? throw new ValueError(I18nCore.Tr("扩展市场里没有这个扩展：") + id);
		RejectMarketDowngrade(id, Py.S(e.Get("version")));
		if (!SupportsCatalogRelease(e)) throw new ValueError(I18nCore.Tr("不兼容") + ": " + id);
		bool verified = Py.Truthy(e.Get("verified"));
		if (!verified && !AllowUnverified())
		{
			throw new ValueError(I18nCore.Tr("这是未审核的扩展。请先在设置里打开「允许安装未审核扩展」。"));
		}
		PyDict dl = (PyDict)e["download"];
		string sha = Py.S(dl.Get("sha256")).ToLowerInvariant();
		string zip = Path.Combine(_mgr.Dirs.StagingRoot, id + "-" + Py.S(e.Get("version")) + ".zip");
		Directory.CreateDirectory(_mgr.Dirs.StagingRoot);
		ctx?.Progress(1L, 5L, I18nCore.Tr("下载扩展"));
		List<string> candidates = DownloadCandidates(e, dl);
		try
		{
			Exception lastErr = null;
			bool downloaded = false;
			foreach (string candidate in candidates)
			{
				try
				{
					try
					{
						File.Delete(zip);
					}
					catch
					{
					}
					ctx?.Log("下载 " + candidate);
					if (_mgr.Backend != null && ctx != null)
					{
						DownloadManager dm = _mgr.Backend._dm(ctx);
						long? size = (dl.Get("size") != null) ? new long?(Py.IntOr(dl.Get("size"), 0L)) : null;
						if (size == 0)
						{
							size = null;
						}
						dm.Download(candidate, zip, null, size, force: true, null, null, sha, null, expand: false);
					}
					else
					{
						using NetResponse r = Net.Get(candidate, 8.0, 300.0);
						r.RaiseForStatus();
						File.WriteAllBytes(zip, r.Content());
					}
					downloaded = true;
					break;
				}
				catch (Exception ex) when (!(ex is TaskCancelled))
				{
					lastErr = ex;
					ctx?.Log(I18nCore.Tr("下载失败，尝试其它源：") + ex.Message);
				}
			}
			if (!downloaded)
			{
				throw lastErr ?? new ValueError(I18nCore.Tr("扩展包下载失败"));
			}
			if (!Sha256Matches(zip, sha))
			{
				throw new ValueError(I18nCore.Tr("扩展包校验失败（sha256 不符），已拒绝安装"));
			}
			return InstallPackage(ctx, zip, new InstallOptions
			{
				Source = "market",
				Market = Py.S(e.Get("market")),
				ExpectId = id,
				ExpectVersion = Py.S(e.Get("version")),
				Verified = verified
			});
		}
		finally
		{
			try
			{
				File.Delete(zip);
			}
			catch (Exception)
			{
			}
		}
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

	/// <summary>依赖检查：必需依赖必须已安装、版本满足。返回问题列表。</summary>
	public List<string> CheckDependencies(PluginManifest m)
	{
		List<string> errs = new List<string>();
		foreach (KeyValuePair<string, string> d in m.Dependencies)
		{
			PluginInstance p = _mgr.Get(d.Key);
			if (p?.Manifest == null)
			{
				errs.Add("需要先安装扩展 " + d.Key + "（" + d.Value + "）");
			}
			else if (!SemVer.Satisfies(p.Manifest.Version, d.Value))
			{
				errs.Add("扩展 " + d.Key + " 版本不符：需要 " + d.Value + "，已装 " + p.Manifest.Version);
			}
		}
		return errs;
	}

	/// <summary>
	/// 安装一个包（zip 文件或文件夹）。返回给任务显示的结果文字。失败抛错并回滚。
	/// </summary>
	public string InstallPackage(TaskContext ctx, string package, InstallOptions opt)
	{
		if (opt.Source == "dev") AdvancedExtensions.RequireDevTools();
		bool isZip = File.Exists(package);
		PluginManifest m = isZip ? ReadZipManifest(package).manifest : PluginManifest.LoadDir(package);
		string prefix = isZip ? ReadZipManifest(package).prefix : "";
		if (opt.ExpectId != null && m.Id != opt.ExpectId)
		{
			throw new ValueError("扩展包的 id（" + m.Id + "）和市场里的（" + opt.ExpectId + "）不一致");
		}
		if (opt.ExpectVersion != null && SemVer.Compare(m.Version, opt.ExpectVersion) != 0)
		{
			throw new ValueError("扩展包的版本（" + m.Version + "）和市场里的（" + opt.ExpectVersion + "）不一致");
		}
		if (!m.EngineOk(PluginManager.TipclVersion, out string engErr))
		{
			throw new ValueError(engErr);
		}
		List<string> depErrs = CheckDependencies(m);
		if (depErrs.Count > 0)
		{
			throw new ValueError(string.Join("；", depErrs));
		}
		PluginRecord old = _mgr.State.Get(m.Id);
		if (old?.ManagedElsewhere == true) throw new ValueError(PluginManager.HostBlock(old));
		if ((opt.Source == "dev" && (old?.Source is "local" or "market" || Directory.Exists(_mgr.Dirs.PluginDir(m.Id)))) ||
			(opt.Source != "dev" && old?.Source == "dev"))
			throw new ValueError(I18nCore.Tr("请先解除已有的开发链接或卸载同名扩展：") + m.Id);
		if (opt.Source == "market") RejectMarketDowngrade(m.Id, m.Version); // installed version can change while downloading
		PluginInstance oldInst = _mgr.Get(m.Id);
        if (m.IsDeclarative)
        {
            if (opt.Source == "dev") throw new ValueError("Install a reviewed provider package.");
            ProviderManifest.CheckPackage(package);
        }
        if ((old != null && (old.Source == "wpf-view") != m.IsDeclarative) ||
            (oldInst?.Manifest != null && oldInst.Manifest.IsDeclarative != m.IsDeclarative))
            throw new ValueError("Uninstall the previous extension before switching runtime.");
		bool isUpdate = oldInst?.Manifest != null;
		List<string> granted = old?.GrantedPermissions ?? new List<string>();
		List<string> newPerms = m.Permissions.Except(granted).ToList();
		if (!opt.SkipConfirm && (m.IsDeclarative || newPerms.Count > 0 || !isUpdate))
		{
			ctx?.Progress(2L, 5L, I18nCore.Tr("等待确认权限"));
			string action = isUpdate ? "update" : "install";
			PyDict extra = PyDict.Of("name", m.Name, "version", m.Version, "author", m.Author, "runtime", m.Runtime, "source", opt.Source);
			if (!_mgr.ConfirmPermissions(m.Id, m.Permissions, newPerms, opt.Verified, action, extra))
			{
				throw new TaskCancelled();
			}
		}
		if (opt.Source == "dev")
		{
			return LinkDev(package, m, granted);
		}
		ctx?.Progress(3L, 5L, I18nCore.Tr("解压扩展"));
		string staging = Path.Combine(_mgr.Dirs.StagingRoot, m.Id);
		if (Directory.Exists(staging))
		{
			Utils.RemoveTree(staging);
		}
		Directory.CreateDirectory(staging);
		try
		{
            if (m.IsDeclarative)
            {
                // Stage exactly the data that the user reviewed; never copy or
                // re-open another file from a mutable source after consent.
                File.WriteAllText(Path.Combine(staging, PluginManifest.FileName),
                    PyJson.Dumps(m.Raw, ensureAscii: false), new UTF8Encoding(false));
                ProviderManifest.CheckPackage(staging);
            }
			else if (isZip)
			{
				ExtractWithPrefix(package, prefix, staging);
			}
			else
			{
				CopyDir(package, staging);
			}
			// 再读一次解出来的清单，确保和校验的一致
			PluginManifest check = PluginManifest.LoadDir(staging);
			if (check.Id != m.Id || check.Version != m.Version || check.Runtime != m.Runtime ||
                (m.IsDeclarative && PyJson.Dumps(check.Raw) != PyJson.Dumps(m.Raw)))
			{
				throw new ValueError("解压后的清单不一致");
			}
            if (check.IsDotnet && old?.Enabled == true && _mgr.Get(m.Id)?.DotNetLoaded == true)
                DotNetPluginLoader.RequireAssemblyFile(staging, check);
			if (m.NpmInstall)
			{
				ctx?.Progress(4L, 5L, I18nCore.Tr("安装依赖（npm）"));
				NodeRuntime.NodeInfo node = NodeRuntime.Locate(_mgr.Dirs);
				if (node == null)
				{
					if (_mgr.Backend == null || ctx == null)
					{
						throw new RuntimeError("需要 Node " + NodeRuntime.MinMajor + "+ 才能安装依赖");
					}
					node = NodeRuntime.Download(_mgr.Dirs, _mgr.Backend._dm(ctx), delegate(string s)
					{
						ctx.Log(s);
					});
				}
				NodeRuntime.NpmInstall(node.Path, staging, string.IsNullOrEmpty(m.NpmRegistry) ? "https://registry.npmmirror.com" : m.NpmRegistry, delegate(string s)
				{
					ctx?.Log(s);
				}, ctx?.Token ?? default(System.Threading.CancellationToken));
			}
		}
		catch (Exception)
		{
			try
			{
				Utils.RemoveTree(staging);
			}
			catch (Exception)
			{
			}
			throw;
		}
		ctx?.Progress(5L, 5L, I18nCore.Tr("替换并加载"));
		return SwapAndLoad(m, staging, opt, granted, isUpdate);
	}

	private string LinkDev(string dir, PluginManifest m, List<string> granted)
	{
		string full = Path.GetFullPath(dir);
		PluginInstance existing = _mgr.Get(m.Id);
		bool enabled = _mgr.State.Get(m.Id)?.Enabled ?? true;
		_mgr.State.Update(m.Id, delegate(PluginRecord r)
		{
			r.Enabled = enabled;
			r.Version = m.Version;
			r.Source = "dev";
			r.DevPath = full;
			r.Market = "";
			r.InstalledAt = PluginManager.NowText();
			r.GrantedPermissions = m.Permissions.Union(granted).Distinct().ToList();
		});
		if (existing != null)
		{
			_mgr.Unload(m.Id);
			_mgr.RemoveInstance(m.Id);
		}
		_mgr.Discover();
		_mgr.LoadEnabled();
		return I18nCore.Tr("已链接开发目录：") + m.Name + " " + m.Version;
	}

	private string SwapAndLoad(PluginManifest m, string staging, InstallOptions opt, List<string> granted, bool isUpdate)
	{
		string target = _mgr.Dirs.PluginDir(m.Id);
		string backup = Path.Combine(_mgr.Dirs.BackupRoot, m.Id + "-" + Guid.NewGuid().ToString("N"));
		PluginRecord oldRec = _mgr.State.Get(m.Id);
		PyDict oldRecDict = oldRec?.ToDict();
		PluginInstance inst = _mgr.Get(m.Id);
		bool movedOld = false;
		// Immediate installs and deferred .NET upgrades must publish the same
		// pair atomically from the caller's perspective: files + state record.
		void Publish(string destination, Action record, bool reloadPrevious)
		{
			Directory.CreateDirectory(_mgr.Dirs.BackupRoot);
			bool movedNew = false;
			try
			{
				if (Directory.Exists(destination))
				{
					Directory.Move(destination, backup);
					movedOld = true;
				}
				Directory.Move(staging, destination);
				movedNew = true;
				record();
			}
			catch (Exception publicationError)
			{
				try
				{
					if (movedNew) Directory.Move(destination, staging);
					if (movedOld) Directory.Move(backup, destination);
				}
				catch (Exception recoveryError) when (recoveryError is IOException || recoveryError is UnauthorizedAccessException)
				{
					string location = movedOld ? backup : destination;
					throw new IOException(I18nCore.Tr("回档失败") + "\n" +
						(movedOld ? I18nCore.Tr("备份") : I18nCore.Tr("位置")) + ": " + location,
						new AggregateException(publicationError, recoveryError));
				}
				if (movedNew) Utils.RemoveTree(staging);
				if (reloadPrevious) _mgr.LoadEnabled();
				throw;
			}
		}
		if (inst != null && inst.IsDotnet && inst.DotNetLoaded)
		{
			string pending = Path.Combine(_mgr.Dirs.PluginsRoot, ".pending", m.Id);
			Directory.CreateDirectory(Path.GetDirectoryName(pending));
			Publish(pending, () => _mgr.State.Update(m.Id, r =>
			{
				r.GrantedPermissions = m.Permissions.Union(granted).Distinct().ToList();
				r.Market = opt.Market ?? "";
				r.Source = opt.Source;
			}), reloadPrevious: false);
			if (movedOld) Utils.RemoveTree(backup);
			if (!string.IsNullOrEmpty(inst.UpdateAvailable) && SemVer.Compare(inst.UpdateAvailable, m.Version) <= 0)
				inst.UpdateAvailable = "";
			_mgr.SetState(inst, "restart_required", "更新已下载，重启 TipCL 后生效");
			return I18nCore.Tr("已下载，重启 TipCL 后生效");
		}
		bool wasActive = inst != null && (inst.State == "running" || inst.State == "loading");
		if (inst != null && (m.IsDeclarative || (inst.IsNode && wasActive)))
			_mgr.Unload(m.Id);
		string viewReceipt = m.IsDeclarative
			? PluginManager.ViewDigest(File.ReadAllBytes(Path.Combine(staging, PluginManifest.FileName))) : "";
		Publish(target, () => _mgr.State.Update(m.Id, r =>
		{
			r.Enabled = !m.IsDeclarative && (!isUpdate || oldRec?.Enabled != false);
			r.Version = m.Version;
			r.Source = m.IsDeclarative ? "wpf-view" : opt.Source;
			if (m.IsDeclarative) r.ViewReceipt = viewReceipt;
			r.DevPath = "";
			r.Market = opt.Market ?? "";
			r.InstalledAt = PluginManager.NowText();
			r.GrantedPermissions = m.IsDeclarative ? new List<string>() : m.Permissions.Union(granted).Distinct().ToList();
		}), wasActive);
		_mgr.Discover();
        if (!m.IsDeclarative) _mgr.LoadEnabled();
		PluginInstance now = _mgr.Get(m.Id);
		if (now?.State == "error" && !movedOld && oldRec == null)
		{
			string error = now.Error;
			Uninstall(m.Id, deleteData: false);
			throw new RuntimeError(error);
		}
		if (now != null && now.State == "error" && movedOld)
		{
			// 新版本加载失败：回滚到旧版本
			string err = now.Error;
			_mgr.Unload(m.Id);
			bool stagedFailed = false, restoredFiles = false;
			try
			{
				Directory.Move(target, staging);
				stagedFailed = true;
				Directory.Move(backup, target);
				restoredFiles = true;
				if (oldRecDict == null) _mgr.State.Remove(m.Id);
				else
				{
					PluginRecord restored = PluginRecord.FromDict(m.Id, oldRecDict);
					_mgr.State.Update(m.Id, r =>
					{
						r.Version = restored.Version;
						r.Source = restored.Source;
						r.Market = restored.Market;
						r.InstalledAt = restored.InstalledAt;
						r.DevPath = restored.DevPath;
						r.GrantedPermissions = restored.GrantedPermissions;
						r.Enabled = restored.Enabled;
					});
				}
			}
			catch (Exception recoveryError)
			{
				// If the registry did not accept v1, keep its files in the backup
				// and leave v2 paired with the committed v2 record for retry.
				Exception failure = recoveryError;
				try
				{
					if (restoredFiles) Directory.Move(target, backup);
					if (stagedFailed) Directory.Move(staging, target);
				}
				catch (Exception undoError) { failure = new AggregateException(recoveryError, undoError); }
				_mgr.SetState(now, "error", err);
				throw new RuntimeError(err + "\n" + I18nCore.Tr("回档失败") + "\n" + I18nCore.Tr("备份") + ": " + backup, failure);
			}
			Utils.RemoveTree(staging);
			_mgr.Discover();
			_mgr.LoadEnabled();
			throw new RuntimeError("新版本加载失败，已回滚到旧版本：" + err);
		}
		if (Directory.Exists(backup))
		{
			try
			{
				Utils.RemoveTree(backup);
			}
			catch (Exception)
			{
			}
		}
		if (now != null)
		{
			now.UpdateAvailable = "";
		}
		_mgr.EmitChanged();
		return (isUpdate ? I18nCore.Tr("已更新：") : I18nCore.Tr("已安装：")) + m.Name + " " + m.Version;
	}

	/// <summary>启动时：把 .pending 里等待替换的 .NET 扩展换上去。</summary>
	public void ApplyPending()
	{
		string root = Path.Combine(_mgr.Dirs.PluginsRoot, ".pending");
		if (!Directory.Exists(root))
		{
			return;
		}
		foreach (string d in Directory.GetDirectories(root))
		{
			string id = Path.GetFileName(d);
			// A queued upgrade is a replacement, never a new installation.
			if (!PluginManifest.IsValidId(id) || _mgr.State.Get(id) == null)
			{
				continue;
			}
			try
			{
				PluginManifest m = PluginManifest.LoadDir(d);
                if (m.IsDotnet && _mgr.State.Get(id).Enabled)
                    DotNetPluginLoader.RequireAssemblyFile(d, m);
				string target = _mgr.Dirs.PluginDir(id);
				// Keep the previous files until both the directory move and the state
				// write have succeeded. A handled failure leaves the update queued.
				string backup = null;
				if (Directory.Exists(target))
				{
					Directory.CreateDirectory(_mgr.Dirs.BackupRoot);
					backup = Path.Combine(_mgr.Dirs.BackupRoot, id + "-" + Guid.NewGuid().ToString("N"));
					Directory.Move(target, backup);
				}
				bool moved = false;
				try
				{
					Directory.Move(d, target);
					moved = true;
					_mgr.State.Update(id, r =>
					{
						r.Version = m.Version;
						r.InstalledAt = PluginManager.NowText();
					});
				}
				catch
				{
					if (moved)
					{
						_mgr.State.Load();
						Directory.Move(target, d);
					}
					if (backup != null) Directory.Move(backup, target);
					throw;
				}
				if (backup != null) Utils.RemoveTree(backup);
			}
			catch (Exception ex)
			{
				_mgr.LogHost("替换待更新扩展 " + id + " 失败：" + ex.Message);
			}
		}
	}

	/// <summary>卸载：先停，再删目录（开发者链接只解除链接）；delete_data 时同时删数据和凭据。</summary>
	public PyDict Uninstall(string id, bool deleteData)
	{
		PluginInstance p = _mgr.Require(id);
		PluginRecord r = _mgr.State.Get(id);
		if (r?.ManagedElsewhere == true) throw new ValueError(PluginManager.HostBlock(r));
		bool restart = p.IsDotnet && p.DotNetLoaded;
		string pending = Path.Combine(_mgr.Dirs.PluginsRoot, ".pending", id);
		string dir = r?.Source == "dev" ? null : _mgr.Dirs.PluginDir(id);
		// Loaded .NET assemblies may be locked until restart. Do not unlink a
		// live registration or destroy its queued upgrade until removal commits.
		string marker = restart && Directory.Exists(dir) ? Path.Combine(dir, ".tipcl-uninstall") : null;
		bool addedMarker = marker != null && !File.Exists(marker);
		if (addedMarker) File.WriteAllText(marker, "1");
		try { PluginRemoval.Commit(_mgr.State, id, pending, marker == null ? dir : null); }
		catch
		{
			if (addedMarker) File.Delete(marker);
			throw;
		}
		_mgr.Unload(id);
		_mgr.ClearRegistrations(id, keepManifest: false);
		if (deleteData)
		{
			try
			{
				string data = _mgr.Dirs.DataDir(id);
				if (Directory.Exists(data))
				{
					Utils.RemoveTree(data);
				}
			}
			catch (Exception)
			{
			}
			p.Secrets?.DeleteAll();
		}
		_mgr.RemoveInstance(id);
		_mgr.EmitChanged();
		_mgr.EmitUiChanged();
		return PyDict.Of("ok", true, "restartRequired", restart);
	}

	/// <summary>启动时删掉标记了待删的目录。</summary>
	public void CleanupUninstalled()
	{
		if (!Directory.Exists(_mgr.Dirs.PluginsRoot))
		{
			return;
		}
		foreach (string d in Directory.GetDirectories(_mgr.Dirs.PluginsRoot))
		{
			if (File.Exists(Path.Combine(d, ".tipcl-uninstall")) && _mgr.State.Get(Path.GetFileName(d)) == null)
			{
				try
				{
					Utils.RemoveTree(d);
				}
				catch (Exception)
				{
				}
			}
		}
	}

	private static void ExtractWithPrefix(string zipPath, string prefix, string dest)
	{
		string root = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		using ZipArchive z = ZipFile.OpenRead(zipPath);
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
			string full = Path.GetFullPath(Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar)));
			if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar != root)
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
			using FileStream fs = new FileStream(full, FileMode.Create, FileAccess.Write);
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
