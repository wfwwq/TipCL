// 来源: Windows 版参考仓库 src/TipCL/Core\Plugins\PluginStateStore.cs（M2-B0 续搬）
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Plugins;

/// <summary>plugins.json 里一个扩展的记录（DESIGN §1）。</summary>
public sealed class PluginRecord
{
	public string Id;

	public bool Enabled = true;

	public string Version = "";
	public string PinnedVersion = "";

    // Old records keep their existing grants. New code is inert until explicitly approved.
    public bool Managed;
    public bool RequiresConsent;
    public string ManifestHash = "";
    public string ContentHash = "";
    internal string SavePresentationReceipt = "";
	public string HostMode = "shared";

	/// <summary>market | local | dev</summary>
	public string Source = "local";

	public string DevPath = "";

	public List<string> GrantedPermissions = new List<string>();

	public string InstalledAt = "";

	public string Market = "";

	/// <summary>扩展配置值（非密钥部分；secret 配置项存凭据里）。</summary>
	public PyDict Config = new PyDict();

	/// <summary>ctx.settings 的值（宿主持久化，PLUGIN-UI-EXT）。和 manifest config 分开存：schema 是运行时注册的，不在 manifest 里。</summary>
	public PyDict Settings = new PyDict();

	public PyDict ToDict()
	{
		PyDict d = PyDict.Of("enabled", Enabled, "version", Version, "source", Source, "grantedPermissions", GrantedPermissions.Cast<object>().ToList(), "installedAt", InstalledAt);
		if (!string.IsNullOrEmpty(DevPath))
		{
			d["devPath"] = DevPath;
		}
		if (!string.IsNullOrEmpty(Market))
		{
			d["market"] = Market;
		}
		if (Config != null && Config.Count > 0)
		{
			d["config"] = Config;
		}
		if (Settings != null && Settings.Count > 0)
		{
			d["settings"] = Settings;
		}
		d["managed"] = Managed;
        d["requiresConsent"] = RequiresConsent;
        d["manifestHash"] = ManifestHash;
        d["contentHash"] = ContentHash;
        if (SavePresentationReceipt.Length > 0) d["savePresentationReceipt"] = SavePresentationReceipt;
        d["pinnedVersion"] = PinnedVersion;
		d["hostMode"] = HostMode;
		return d;
	}

	public static PluginRecord FromDict(string id, PyDict d)
	{
		d = d ?? new PyDict();
		return new PluginRecord
		{
			Id = id,
			Enabled = !d.ContainsKey("enabled") || Py.Truthy(d.Get("enabled")),
			Version = Py.S(d.Get("version")),
			PinnedVersion = Py.S(d.Get("pinnedVersion")),
            Managed = Py.Truthy(d.Get("managed")),
            RequiresConsent = Py.Truthy(d.Get("requiresConsent")),
            ManifestHash = Py.S(d.Get("manifestHash")),
            ContentHash = Py.S(d.Get("contentHash")),
            SavePresentationReceipt = d.Get("savePresentationReceipt") as string ?? "",
			HostMode = Py.S(d.Get("hostMode")) == "isolated" ? "isolated" : "shared",
			Source = Py.Or(d.Get("source"), "local") as string ?? "local",
			DevPath = Py.S(d.Get("devPath")),
			GrantedPermissions = Py.ListOr(d.Get("grantedPermissions")).Select(Py.S).Where((string s) => s.Length > 0).Distinct().ToList(),
			InstalledAt = Py.S(d.Get("installedAt")),
			Market = Py.S(d.Get("market")),
			Config = (d.Get("config") as PyDict)?.Copy() ?? new PyDict(),
			Settings = (d.Get("settings") as PyDict)?.Copy() ?? new PyDict()
		};
	}
}

/// <summary>额外 OpenAI 兼容模型供应商（DESIGN §6）。apiKey 不在这里，在宿主密钥文件里，引用名 provider:&lt;id&gt;。</summary>
public sealed class ProviderRecord
{
	public string Id;

	public string Name;

	public string BaseUrl;

	public string ApiKeyRef;

	public PyDict ToDict()
	{
		return PyDict.Of("id", Id, "name", Name, "baseUrl", BaseUrl, "apiKeyRef", ApiKeyRef);
	}

	public static ProviderRecord FromDict(PyDict d)
	{
		return new ProviderRecord
		{
			Id = Py.S(d.Get("id")),
			Name = Py.S(d.Get("name")),
			BaseUrl = Py.S(d.Get("baseUrl")),
			ApiKeyRef = Py.S(d.Get("apiKeyRef"))
		};
	}
}

/// <summary>
/// plugins.json 的读写。线程安全；每次修改都整体原子写回（先写临时文件再替换）。
/// </summary>
public sealed class PluginStateStore
{
	private readonly string _path;

	private readonly object _lock = new object();

	private readonly Dictionary<string, PluginRecord> _plugins = new Dictionary<string, PluginRecord>(StringComparer.Ordinal);

	private readonly List<ProviderRecord> _providers = new List<ProviderRecord>();

	public PluginStateStore(string path) : this(path, backupCorrupt: true) { }

	private PluginStateStore(string path, bool backupCorrupt)
	{
		_path = path;
		Load(backupCorrupt);
	}

	// CLI inspection must never create or replace the desktop recovery copy.
	internal static PluginRecord Inspect(string path, string id) =>
		new PluginStateStore(path, backupCorrupt: false).Get(id);

	public void Load() => Load(backupCorrupt: true);

	private void Load(bool backupCorrupt)
	{
		lock (_lock)
		{
			_plugins.Clear();
			_providers.Clear();
			if (!File.Exists(_path))
			{
				return;
			}
			object obj;
			try
			{
				obj = PyJson.Loads(File.ReadAllText(_path, Encoding.UTF8).TrimStart('\ufeff'));
			}
			catch (Exception)
			{
				if (!backupCorrupt) return;
				// 坏文件：备份一下再当空的
				try
				{
					File.Copy(_path, _path + ".corrupt", overwrite: true);
				}
				catch (Exception)
				{
				}
				return;
			}
			if (!(obj is PyDict root))
			{
				return;
			}
			if (root.Get("plugins") is PyDict ps)
			{
				foreach (KeyValuePair<string, object> kv in ps)
				{
					if (PluginManifest.IsValidId(kv.Key) && kv.Value is PyDict pd)
					{
						_plugins[kv.Key] = PluginRecord.FromDict(kv.Key, pd);
					}
				}
			}
			foreach (PyDict p in Py.ListOr(root.Get("providers")).OfType<PyDict>())
			{
				ProviderRecord pr = ProviderRecord.FromDict(p);
				if (pr.Id.Length > 0)
				{
					_providers.Add(pr);
				}
			}
		}
	}

	private void SaveLocked()
	{
		PyDict plugins = new PyDict();
		foreach (PluginRecord r in _plugins.Values.OrderBy((PluginRecord x) => x.Id, StringComparer.Ordinal))
		{
			plugins[r.Id] = r.ToDict();
		}
		PyDict root = PyDict.Of("version", 1L, "plugins", plugins, "providers", _providers.Select((ProviderRecord p) => (object)p.ToDict()).ToList());
		Directory.CreateDirectory(Path.GetDirectoryName(_path));
		string tmp = _path + ".tmp";
		try
		{
			File.WriteAllText(tmp, PyJson.Dumps(root, 2, ensureAscii: false), new UTF8Encoding(false));
			if (File.Exists(_path))
			{
				File.Replace(tmp, _path, null);
			}
			else
			{
				File.Move(tmp, _path);
			}
		}
		catch
		{
			// A failed atomic write must not leave the would-be grants in a readable temp file.
			try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
			throw;
		}
	}

	public List<PluginRecord> All()
	{
		lock (_lock)
		{
			return _plugins.Values.ToList();
		}
	}

	public PluginRecord Get(string id)
	{
		lock (_lock)
		{
			return (id != null && _plugins.TryGetValue(id, out PluginRecord r)) ? r : null;
		}
	}

	/// <summary>在锁里改一条记录（不存在则新建），然后写盘。</summary>
	public PluginRecord Update(string id, Action<PluginRecord> change)
	{
		lock (_lock)
		{
			bool created = !_plugins.TryGetValue(id, out PluginRecord r);
			if (created)
			{
				r = new PluginRecord { Id = id };
			}
			PyDict before = r.ToDict();
			_plugins[id] = r;
			change?.Invoke(r);
			try
			{
				SaveLocked();
			}
			catch
			{
				// A failed write must leave the live store exactly as the file left it.
				if (created) _plugins.Remove(id);
				else _plugins[id] = PluginRecord.FromDict(id, before);
				throw;
			}
			return r;
		}
	}

    internal void CommitSavePresentationApproval(PluginRecord reviewed)
    {
        lock (_lock)
        {
            if (reviewed == null || !SavePresentationApproval.Matches(reviewed) ||
                !_plugins.TryGetValue(reviewed.Id, out var previous) || !previous.Managed ||
                previous.Source != reviewed.Source || previous.Version != reviewed.Version ||
                previous.ManifestHash != reviewed.ManifestHash || previous.ContentHash != reviewed.ContentHash)
                throw new InvalidOperationException("The reviewed view changed before approval could be saved.");

            var next = PluginRecord.FromDict(reviewed.Id, previous.ToDict());
            next.GrantedPermissions = reviewed.GrantedPermissions.Distinct().ToList();
            next.RequiresConsent = false;
            next.SavePresentationReceipt = reviewed.SavePresentationReceipt;
            _plugins[reviewed.Id] = next;
            try { SaveLocked(); }
            catch { _plugins[reviewed.Id] = previous; throw; }
        }
    }

    internal void CommitViewConfig(PluginRecord expected, PyDict next)
    {
        lock (_lock)
        {
            if (!_plugins.TryGetValue(expected.Id, out var current) || !current.Enabled || current.RequiresConsent ||
                !current.Managed || current.Version != expected.Version || current.Source != expected.Source ||
                current.ManifestHash != expected.ManifestHash || current.ContentHash != expected.ContentHash ||
                !current.GrantedPermissions.SequenceEqual(expected.GrantedPermissions) || !current.Config.SequenceEqual(expected.Config))
                throw new InvalidOperationException("The reviewed view changed before its settings could be saved.");

            // Preserve the live store as well as the original file if the atomic write fails.
            var previous = current.Config;
            current.Config = next;
            try { SaveLocked(); }
            catch { current.Config = previous; throw; }
        }
    }

	public void Replace(string id, PyDict record)
    {
        lock (_lock)
        {
            _plugins[id] = PluginRecord.FromDict(id, record);
            SaveLocked();
        }
    }

    public bool Remove(string id)
	{
		lock (_lock)
		{
			bool removed = _plugins.Remove(id);
			if (removed)
			{
				SaveLocked();
			}
			return removed;
		}
	}

	public List<ProviderRecord> Providers()
	{
		lock (_lock)
		{
			return _providers.ToList();
		}
	}

	public void UpsertProvider(ProviderRecord p)
	{
		lock (_lock)
		{
			_providers.RemoveAll((ProviderRecord x) => x.Id == p.Id);
			_providers.Add(p);
			SaveLocked();
		}
	}

	public bool RemoveProvider(string id)
	{
		lock (_lock)
		{
			bool removed = _providers.RemoveAll((ProviderRecord x) => x.Id == id) > 0;
			if (removed)
			{
				SaveLocked();
			}
			return removed;
		}
	}
}
