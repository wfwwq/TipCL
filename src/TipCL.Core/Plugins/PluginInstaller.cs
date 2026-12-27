using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>扩展文件级安装器。所有方法都会在失败时清理暂存目录,尽量不留半装状态。</summary>
public sealed class PluginInstaller
{
	private readonly PluginDirs _dirs;
	private readonly PluginStateStore _store;
	private readonly Func<string, string> _installedVersionOf;

	public PluginInstaller(PluginDirs dirs, PluginStateStore store, Func<string, string> installedVersionOf = null)
	{
		_dirs = dirs ?? throw new ValueError("缺少扩展目录配置");
		_store = store ?? throw new ValueError("缺少扩展状态存储");
		_installedVersionOf = installedVersionOf ?? DefaultInstalledVersion;
	}

	private string DefaultInstalledVersion(string id)
	{
		return Py.S(_store.Get(id)?.Version);
	}

	public PluginDirs Dirs => _dirs;

	public PluginStateStore Store => _store;

    internal Action<string> OnDisabled { get; set; }

	/// <summary>市场安装 / 更新。entry 是 <see cref="PluginMarket.Rows"/> 里的一项(含 download.url/sha256)。</summary>
	public PluginManifest InstallFromMarket(PyDict entry, IList<string> granted = null, Action<string> log = null)
	{
		if (entry == null)
		{
			throw new ValueError(I18nCore.Tr("扩展市场里没有这个扩展"));
		}
		string id = Py.S(entry.Get("id"));
		string version = Py.S(entry.Get("version"));
		bool verified = Py.Truthy(entry.Get("verified"));
		if (!verified && !PluginMarket.AllowUnverified())
		{
			throw new ValueError(I18nCore.Tr("这是未审核的扩展。请先在「扩展 → 扩展设置」里打开「允许安装未审核扩展」。"));
		}
		if (entry.Get("download") is not PyDict dl)
		{
			throw new ValueError(I18nCore.Tr("市场索引里没有下载地址:") + id);
		}
		string url = Py.S(dl.Get("url"));
		string sha = Py.S(dl.Get("sha256"));
		if (url.Length == 0 || sha.Length != 64)
		{
			throw new ValueError(I18nCore.Tr("市场索引里的下载信息不完整:") + id);
		}

		Directory.CreateDirectory(_dirs.StagingRoot);
		string zip = Path.Combine(_dirs.StagingRoot, Guid.NewGuid().ToString("N") + ".zip");
		try
		{
			log?.Invoke(I18nCore.Tr("下载扩展包"));
			DownloadAny(PluginMarket.DownloadCandidates(entry, dl), zip, log);
			if (!PluginMarket.Sha256Matches(zip, sha))
			{
				throw new ValueError(I18nCore.Tr("扩展包校验失败（sha256 不符），已拒绝安装"));
			}
			return InstallPackage(zip, "market", Py.S(entry.Get("market")), id, version, granted, log);
		}
		finally
		{
			TryDeleteFile(zip);
		}
	}

	/// <summary>
	/// 安装一个扩展包(zip 文件或已解开的目录)。市场 / 本地安装共用。
	/// expectId / expectVersion 非空时必须与包内清单一致(市场条目的防串包检查)。
	/// </summary>
	public PluginManifest InstallPackage(string package, string source, string market, string expectId, string expectVersion,
		IList<string> granted = null, Action<string> log = null, System.Threading.CancellationToken cancellation = default,
        bool prepareDependencies = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source == "dev") AdvancedExtensions.RequireDevTools();
		bool isZip = File.Exists(package);
		bool isDir = !isZip && Directory.Exists(package);
		if (!isZip && !isDir)
		{
			throw new ValueError(I18nCore.Tr("找不到扩展包:") + package);
		}

		PluginManifest m = isZip && package.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
			? PluginMarket.ReadZipManifest(package).manifest
			: PluginManifest.LoadDir(package);
		CheckManifest(m, expectId, expectVersion);
        PluginLifecycle.RequireCompatibleSource(_dirs, _store, m.Id, false);
        if (m.IsDeclarative) ProviderManifest.CheckPackage(package);

		Directory.CreateDirectory(_dirs.StagingRoot);
		string staging = Path.Combine(_dirs.StagingRoot, m.Id + "-" + Guid.NewGuid().ToString("N"));
        string content;
		TryDeleteDir(staging);
		try
		{
			log?.Invoke(I18nCore.Tr("解压到暂存目录"));
			if (isZip)
			{
				string prefix = PluginMarket.ReadZipManifest(package).prefix;
				Directory.CreateDirectory(staging);
				PluginMarket.ExtractWithPrefix(package, prefix, staging);
			}
			else
			{
				PluginLifecycle.CopyTree(package, staging, false);
			}
			// 包内清单必须与索引一致(防串包 / 防挂羊头)
			PluginManifest inner = PluginManifest.LoadDir(staging);
			CheckManifest(inner, m.Id, m.Version);
            if (inner.IsDeclarative) ProviderManifest.CheckPackage(staging);
            if (PluginLifecycle.ManifestHash(inner) != PluginLifecycle.ManifestHash(m))
                throw new ValueError("Staged extension manifest differs from the approved package.");
            if (inner.IsNode && inner.NpmInstall)
            {
                if (!prepareDependencies) throw new ValueError("Review this dependency plan before installation.");
                NodeRuntime.InstallLockedDependencies(staging, inner.NpmRegistry, log, cancellation);
            }
            cancellation.ThrowIfCancellationRequested();
            content = PluginLifecycle.ContentHash(staging, cancellation);
            // Persist the disabled state before exposing new code to a second launcher.
            _store.Update(m.Id, r => PluginLifecycle.RequireApproval(r, inner));
            OnDisabled?.Invoke(m.Id);

			log?.Invoke(I18nCore.Tr("替换已安装版本"));
			Swap(staging, m.Id, () => _store.Update(m.Id, delegate (PluginRecord r)
			{
				r.Source = source;
				r.Market = market ?? "";
				r.DevPath = "";
				PluginLifecycle.RequireApproval(r, m);
				r.ContentHash = content;
				r.Version = m.Version;
				r.InstalledAt = NowText();
			}));
		}
		catch (Exception)
		{
			TryDeleteDir(staging);
			throw;
		}

		log?.Invoke(I18nCore.Tr("已安装 ") + m.Id + " " + m.Version);
		return m;
	}

	/// <summary>链接开发文件夹(不复制,记 devPath)。</summary>
	public PluginManifest LinkDev(string dir, IList<string> granted = null)
	{
		AdvancedExtensions.RequireDevTools();
		PluginManifest m = PluginManifest.LoadDir(dir);
		CheckManifest(m, null, null);
        PluginLifecycle.RequireCompatibleSource(_dirs, _store, m.Id, true);
        if (m.HasProviders) throw new ValueError("Install a reviewed provider package.");
		_store.Update(m.Id, delegate (PluginRecord r)
		{
			r.Source = "dev";
			r.DevPath = Path.GetFullPath(dir);
			r.Market = "";
			PluginLifecycle.RequireApproval(r, m);
			r.Version = m.Version;
			r.InstalledAt = NowText();
		});
        OnDisabled?.Invoke(m.Id);
		return m;
	}

	/// <summary>卸载(或取消开发链接)。deleteData 时连 plugin-data/&lt;id&gt; 一起删。</summary>
	public PluginRecord Uninstall(string id, bool deleteData) => Uninstall(id, deleteData, null);

	internal PluginRecord Uninstall(string id, bool deleteData, Action afterCommit)
	{
		PluginRecord r = _store.Get(id);
        PluginLifecycle.RejectForeign(r);
		if (r == null && !Directory.Exists(_dirs.PluginDir(id)))
		{
			throw new ValueError(I18nCore.Tr("扩展不存在:") + id);
		}
		// Persist the removal before stopping the runtime or erasing its data.
		PluginRemoval.Commit(_store, id, r?.Source == "dev" ? null : _dirs.PluginDir(id));
		afterCommit?.Invoke();
		// 开发链接只解除记录,开发文件夹本身不动(照参考版语义)
		if (r?.Source != "dev")
		{
			TryDeleteDir(Path.Combine(_dirs.BackupRoot, id));
		}
		if (deleteData)
		{
			TryDeleteDir(_dirs.DataDir(id));
			TryDeleteFile(_dirs.LogFile(id));
			TryDeleteFile(_dirs.SecretsFile(id));
		}
		try
		{
			TipCL.Core.Launcher.Ai.AiPresets.UnregisterPlugin(id);
		}
		catch (Exception)
		{
		}
		return r;
	}

	/// <summary>清单与 engines / 依赖检查(安装前)。</summary>
	public void CheckManifest(PluginManifest m, string expectId, string expectVersion)
	{
		if (m == null)
		{
			throw new ValueError(I18nCore.Tr("扩展包里没有清单"));
		}
		PluginLifecycle.ValidateId(m.Id);
        PluginLifecycle.RejectForeign(_store.Get(m.Id));
        var pinned = _store.Get(m.Id)?.PinnedVersion;
        if (!string.IsNullOrEmpty(pinned) && m.Version != pinned)
            throw new ValueError(I18nCore.Tr("版本冲突或已固定：") + m.Id);
        List<string> bad = PluginManifest.Validate(m.Raw);
		if (bad.Count > 0)
		{
			throw new ValueError(I18nCore.Tr("扩展清单不合法:") + string.Join("; ", bad));
		}
		if (!string.IsNullOrEmpty(expectId) && m.Id != expectId)
		{
			throw new ValueError(I18nCore.Tr("扩展包里的 id 与市场条目不一致:") + m.Id + " / " + expectId);
		}
		if (!string.IsNullOrEmpty(expectVersion) && m.Version != expectVersion)
		{
			throw new ValueError(I18nCore.Tr("扩展包里的版本与市场条目不一致:") + m.Version + " / " + expectVersion);
		}
		if (!m.EngineOk(AppInfo.APP_VERSION, out string engErr))
		{
			throw new ValueError(engErr ?? I18nCore.Tr("版本不满足扩展要求"));
		}
		foreach (KeyValuePair<string, string> d in m.Dependencies)
		{
			string installed = Py.S(_installedVersionOf(d.Key));
			if (installed.Length == 0)
			{
				throw new ValueError(I18nCore.Tr("需要先安装扩展 ") + d.Key + "(" + d.Value + ")");
			}
			if (!SemVer.Satisfies(installed, d.Value))
			{
				throw new ValueError(I18nCore.Tr("扩展 ") + d.Key + I18nCore.Tr(" 版本不符:需要 ") + d.Value + I18nCore.Tr(",已装 ") + installed);
			}
		}
	}

	/// <summary>暂存目录 → plugins/&lt;id&gt; 的原子替换(旧版本挪 .backup,失败回滚)。</summary>
	private void Swap(string staging, string id, Action persistReceipt)
	{
		string dest = _dirs.PluginDir(id);
		string backup = Path.Combine(_dirs.BackupRoot, id);
		Directory.CreateDirectory(_dirs.BackupRoot);
		TryDeleteDir(backup);
		bool had = Directory.Exists(dest);
		if (had)
		{
			Directory.Move(dest, backup);
		}
		bool published = false;
		try
		{
			Directory.Move(staging, dest);
			published = true;
			persistReceipt();
		}
		catch (Exception failure)
		{
			try
			{
				if (published) Directory.Move(dest, staging);
				if (had) Directory.Move(backup, dest);
			}
			catch (Exception recovery) when (recovery is IOException || recovery is UnauthorizedAccessException)
			{
				throw new IOException(I18nCore.Tr("回档失败") + ": " + (had ? backup : dest),
					new AggregateException(failure, recovery));
			}
			throw;
		}
		TryDeleteDir(backup);
	}

	/// <summary>按镜像优先级逐个候选下载;全失败时抛最后一个错。</summary>
	private void DownloadAny(List<string> candidates, string dest, Action<string> log)
	{
		Exception last = null;
		bool ok = false;
		foreach (string candidate in candidates)
		{
			try
			{
				TryDeleteFile(dest);
				log?.Invoke(I18nCore.Tr("下载 ") + candidate);
				using NetResponse r = Net.Get(candidate, 8.0, 300.0);
				r.RaiseForStatus();
				File.WriteAllBytes(dest, r.Content());
				ok = true;
				break;
			}
			catch (Exception ex) when (!(ex is TaskCancelled))
			{
				last = ex;
				log?.Invoke(I18nCore.Tr("下载失败，尝试其它源：") + ex.Message);
			}
		}
		if (!ok)
		{
			throw last ?? new ValueError(I18nCore.Tr("扩展包下载失败"));
		}
	}

	public static string NowText()
	{
		return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
	}

	private static void TryDeleteDir(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch (Exception)
		{
		}
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (Exception)
		{
		}
	}
}
