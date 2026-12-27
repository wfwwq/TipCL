using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>扩展安装计划、依赖求解、历史快照和恢复事务。</summary>
public sealed class PluginLifecycle
{
    internal sealed class Item
    {
        public PluginManifest Manifest;
        public string Package;
        public string Source = "market";
        public string Market = "";
        public bool Verified;
        public string Before;
        public string Hash;
    }

    public sealed class Plan : IDisposable
    {
        internal readonly string Directory;
        internal readonly List<Item> Items = new();
        internal readonly PluginLifecycle Owner;
        internal readonly Dictionary<string, string> Dependencies = new();
        private int _closed;
        internal Plan(PluginLifecycle owner, string path) { Owner = owner; Directory = path; }
        internal bool Take(PluginLifecycle manager) => ReferenceEquals(Owner, manager) &&
            Interlocked.Exchange(ref _closed, 1) == 0;
        public string Describe() => string.Join("\n\n", Items.Select(i =>
            $"{i.Manifest.Name} ({i.Manifest.Id})  {i.Manifest.Version} · {i.Source}"
            + (i.Verified ? "" : I18nCore.Tr(" [未审核]"))
            + "\n" + I18nCore.Tr("权限：") + string.Join(", ", i.Manifest.Permissions)
            + (i.Manifest.NpmInstall ? "\nnpm · registry.npmjs.org · SHA-512 · " + I18nCore.Tr("仅锁定依赖，不运行安装脚本") : "")
            + "\nSHA-256: " + i.Hash));
        public void Dispose()
        {
            Interlocked.Exchange(ref _closed, 1);
            try { if (System.IO.Directory.Exists(Directory)) Utils.RemoveTree(Directory); } catch { }
        }
    }

    internal static void ValidateId(string id)
    {
        if (!PluginManifest.IsValidId(id) || id.EndsWith('.') || id.Any(char.IsControl)
            || ExtensionPack.Catalog().Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)))
            throw new ValueError("Invalid or reserved extension id: " + id);
    }

    internal static void RequireCompatibleSource(PluginDirs dirs, PluginStateStore store, string id, bool link)
    {
        string source = store.Get(id)?.Source;
        if (link ? source is "local" or "market" || Directory.Exists(dirs.PluginDir(id)) : source == "dev")
            throw new ValueError(I18nCore.Tr("请先解除已有的开发链接或卸载同名扩展：") + id);
    }

    internal static void RequireApproval(PluginRecord r, PluginManifest m)
    {
        r.Enabled = false;
        r.Managed = r.RequiresConsent = true;
        if (m.HasProviders) r.HostMode = m.IsNode ? "isolated" : "shared";
        r.ManifestHash = ManifestHash(m);
        r.ContentHash = "";
        r.GrantedPermissions.Clear();
    }

    internal static string ManifestHash(PluginManifest manifest) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PyJson.Dumps(manifest.Raw))));

    private static void NoLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ValueError("Extension transactions do not follow filesystem links.");
    }

    private static string PackageHash(Item item, CancellationToken token)
    {
        string path = item.Source == "dev" ? Path.Combine(item.Package, PluginManifest.FileName) : item.Package;
        NoLink(path);
        if (File.Exists(path))
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        return ContentHash(path, token);
    }

    // Installed program files (including locked dependencies), not user data or secrets.
    internal static string ContentHash(string path, CancellationToken token = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        static IEnumerable<string> Files(string dir, int depth)
        {
            if (depth > 100) throw new ValueError("Recursive extension directory.");
            NoLink(dir);
            foreach (string file in Directory.EnumerateFiles(dir)) yield return file;
            foreach (string child in Directory.EnumerateDirectories(dir))
                foreach (string file in Files(child, depth + 1)) yield return file;
        }
        foreach (string file in Files(path, 0).OrderBy(v => v, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            NoLink(file);
            using var input = File.OpenRead(file);
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(path, file) + "\0"));
            hash.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Check before saving a new enabled state, then again at the actual process boundary.
    internal static void VerifyReviewedFiles(PluginDirs dirs, PluginRecord record, PluginManifest m)
    {
        RejectForeign(record);
        if (m.HasProviders && (record?.Managed != true || record.Source == "dev" || record.ContentHash.Length != 64 ||
            (m.IsNode && record.HostMode != "isolated")))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        if (record?.Managed != true) return;
        if (m.IsDeclarative) ProviderManifest.CheckPackage(dirs.PluginDir(m.Id));
        if (record.RequiresConsent || m.Version != record.Version ||
            ManifestHash(m) != record.ManifestHash || !new HashSet<string>(m.Permissions).SetEquals(record.GrantedPermissions)
            || (record.ContentHash.Length != 0 && record.ContentHash != ContentHash(dirs.PluginDir(m.Id))))
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
    }

    internal static void RejectForeign(PluginRecord record)
    {
        if (record?.Source == "wpf-view")
            throw new ValueError(I18nCore.Tr("请使用安装此扩展的 WPF 版管理它。"));
    }

    public void ProvisionNode(string id)
    {
        Cancellation.ThrowIfCancellationRequested();
        ValidateId(id);
        var record = _store.Get(id) ?? throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
        if (record.Source == "dev") AdvancedExtensions.RequireDevTools();
        var m = PluginManifest.LoadDir(InstalledDir(record));
        if (m.Id != id || !m.IsNode) throw new ValueError("Not a Node extension.");
        NodeRuntime.Download(_dirs, new DownloadManager(token: Cancellation), Log,
            major: NodeRuntime.PreferredMajor(m.EngineNode), requiredRange: m.EngineNode);
    }

    private readonly PluginDirs _dirs;
    private readonly PluginStateStore _store;
    public Func<List<PyDict>> Entries;
    public Action<string> Stop = _ => { };
    internal Action<Item> Install;
    public Action<string> Log = _ => { };
    public CancellationToken Cancellation;
    internal static readonly object Gate = new object();

    internal PluginLifecycle(PluginDirs dirs, PluginStateStore store) { _dirs = dirs; _store = store; }

    private string Fingerprint(string id) => _store.Get(id) == null ? "" : PyJson.Dumps(_store.Get(id).ToDict());
    private string InstalledDir(PluginRecord r) => r.Source == "dev" && !string.IsNullOrEmpty(r.DevPath)
        ? r.DevPath : _dirs.PluginDir(r.Id);

    // A malformed, unrelated folder must not prevent disabling, repairing or removing
    // another extension. It cannot satisfy dependencies and cannot contribute services.
    private PluginManifest InstalledManifest(PluginRecord r)
    {
        try
        {
            var dir = InstalledDir(r);
            if (!Directory.Exists(dir)) return null;
            NoLink(dir);
            var manifest = PluginManifest.LoadDir(dir);
            return manifest.Id == r.Id ? manifest : null;
        }
        catch (Exception ex) when (ex is ValueError or IOException or UnauthorizedAccessException) { return null; }
    }

    public List<string> Dependents(string id, bool enabledOnly = true)
    {
        var result = new HashSet<string>(StringComparer.Ordinal) { id };
        bool changed;
        do
        {
            changed = false;
            foreach (var r in _store.All())
            {
                if (!Directory.Exists(InstalledDir(r))) continue;
                if (result.Contains(r.Id) || (enabledOnly && !r.Enabled)) continue;
                var m = InstalledManifest(r);
                if (m != null && m.Dependencies.Keys.Any(result.Contains)) changed |= result.Add(r.Id);
            }
        } while (changed);
        result.Remove(id);
        return result.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    public List<string> DisableDependents(string id) => DisableDependents(id, null);

    public List<string> DisableDependents(string id, IReadOnlyCollection<string> confirmed)
    {
        lock (Gate)
        using (Acquire())
        {
            _store.Load();
            var affected = Dependents(id);
            if (confirmed != null && !new HashSet<string>(confirmed, StringComparer.Ordinal).SetEquals(affected))
                throw new ValueError(I18nCore.Tr("依赖列表已变化，请重新确认。"));
            _store.DisableTogether(affected);
            foreach (string dependent in affected) Stop(dependent);
            return affected;
        }
    }

    public void GuardRemoval(string id)
    {
        RejectForeign(_store.Get(id));
        var users = Dependents(id);
        if (users.Count > 0) throw new ValueError(I18nCore.Tr("请先停用依赖此扩展的扩展：") + string.Join(", ", users));
    }

    public void SetPinned(string id, bool pinned)
    {
        lock (Gate)
        using (Acquire())
        {
            _store.Load();
            RejectForeign(_store.Get(id));
            if (_store.Get(id)?.Source == "dev") AdvancedExtensions.RequireDevTools();
            if (_store.Get(id) == null) throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
            _store.Update(id, r => r.PinnedVersion = pinned ? r.Version : "");
        }
    }

    public void SetHostMode(string id, string mode)
    {
        if (mode != "shared" && mode != "isolated") throw new ValueError(I18nCore.Tr("未知运行模式"));
        lock (Gate)
        using (Acquire())
        {
            _store.Load();
            var record = _store.Get(id) ?? throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
            RejectForeign(record);
            if (record.Source == "dev") AdvancedExtensions.RequireDevTools();
            var manifest = PluginManifest.LoadDir(InstalledDir(record));
            if (manifest.HasProviders && mode == "shared" && manifest.IsNode)
                throw new ValueError(I18nCore.Tr("提供替换功能的 Node 扩展必须使用独立进程。"));
            if (mode == "isolated" && (!manifest.IsNode || manifest.Dependencies.Count > 0 ||
                manifest.OptionalDependencies.Count > 0 || Dependents(id, false).Count > 0 ||
                _store.All().Where(r => r.Id != id && Directory.Exists(InstalledDir(r)))
                    .Any(r => InstalledManifest(r)?.OptionalDependencies.ContainsKey(id) == true)))
                throw new ValueError(I18nCore.Tr("存在跨扩展依赖或原生 .NET 接口，请保留共享模式"));
            _store.Update(id, r => r.HostMode = mode);
        }
    }

    public Plan PrepareLocal(string package, bool dev = false)
    {
        if (dev) AdvancedExtensions.RequireDevTools();
        Cancellation.ThrowIfCancellationRequested();
        var plan = NewPlan();
        try
        {
            string prepared = package;
            if (!dev)
            {
                prepared = Path.Combine(plan.Directory, "local");
                if (File.Exists(package))
                {
                    prepared += ".zip";
                    if (new FileInfo(package).Length > 128L << 20) throw new ValueError("Extension archive too large.");
                    File.Copy(package, prepared);
                }
                else CopyTree(package, prepared, false);
            }
            var m = File.Exists(prepared) ? PluginMarket.ReadZipManifest(prepared).manifest : PluginManifest.LoadDir(prepared);
            var root = new Item { Manifest = m, Package = prepared, Source = dev ? "dev" : "local", Before = Fingerprint(m.Id) };
            Resolve(plan, root);
            return plan;
        }
        catch { plan.Dispose(); throw; }
    }

    public Plan PrepareMarket(PyDict entry) => PrepareMarket(entry, updateOnly: false);

    public Plan PrepareMarket(PyDict entry, bool updateOnly)
    {
        string id = Py.S(entry.Get("id"));
        var current = _store.Get(id);
        if (updateOnly && current == null) throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
        if (current?.Source is "dev" or "wpf-view")
            throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        if (current != null)
        {
            int comparison = SemVer.Compare(Py.S(entry.Get("version")), current.Version);
            if (comparison < 0 || (updateOnly && comparison == 0))
                throw new ValueError(I18nCore.Tr("已是最新版本"));
        }
        string before = current == null ? "" : PyJson.Dumps(current.ToDict());
        if (!PluginMarket.SupportsCatalogRelease(entry))
            throw new ValueError(I18nCore.Tr("不兼容") + ": " + Py.S(entry.Get("id")));
        var plan = NewPlan();
        try
        {
            var root = Download(plan, entry);
            if (root.Before != before) throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            Resolve(plan, root);
            return plan;
        }
        catch { plan.Dispose(); throw; }
    }

    private Plan NewPlan()
    {
        Directory.CreateDirectory(_dirs.StagingRoot);
        NoLink(_dirs.PluginsRoot);
        NoLink(_dirs.StagingRoot);
        string dir = Path.Combine(_dirs.StagingRoot, "plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new Plan(this, dir);
    }

    public static IEnumerable<PyDict> Versions(PyDict entry)
    {
        yield return entry;
        foreach (var v in Py.ListOr(entry.Get("versions")).OfType<PyDict>())
        {
            var row = entry.Copy();
            foreach (var kv in v) row[kv.Key] = kv.Value;
            row["id"] = entry.Get("id");
            row["market"] = entry.Get("market");
            row["verified"] = entry.Get("verified");
            yield return row;
        }
    }

    private Item Download(Plan plan, PyDict e)
    {
        Cancellation.ThrowIfCancellationRequested();
        string id = Py.S(e.Get("id")), version = Py.S(e.Get("version"));
        if (!PluginManifest.IsValidId(id) || !SemVer.IsValid(version)) throw new ValueError(I18nCore.Tr("市场扩展 id/version 无效"));
        ValidateId(id);
        bool verified = Py.Truthy(e.Get("verified"));
        if (!verified && !PluginMarket.AllowUnverified()) throw new ValueError(I18nCore.Tr("依赖包含未审核扩展：") + id);
        var dl = e.Get("download") as PyDict ?? throw new ValueError(I18nCore.Tr("扩展缺少下载信息：") + id);
        string sha = Py.S(dl.Get("sha256"));
        if (sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c))) throw new ValueError(I18nCore.Tr("扩展缺少有效 SHA-256：") + id);
        string zip = Path.Combine(plan.Directory, Guid.NewGuid().ToString("N") + ".zip");
        Exception failure = null;
        foreach (string url in PluginMarket.DownloadCandidates(e, dl))
        {
            try
            {
                Cancellation.ThrowIfCancellationRequested();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    uri.UserInfo.Length != 0 || uri.IsLoopback || !uri.IsDefaultPort || uri.HostNameType != UriHostNameType.Dns)
                    throw new ValueError("An HTTPS catalog URL is required.");
                Log(I18nCore.Tr("下载 ") + id + " " + version);
                var download = new DownloadManager(token: Cancellation, on_progress: (message, done, total) => Log(message));
                download.Download(url, zip, null, null, force: true, null, null, sha, null, expand: false);
                Cancellation.ThrowIfCancellationRequested();
                if (new FileInfo(zip).Length > 128L << 20 || !PluginMarket.Sha256Matches(zip, sha)) throw new ValueError(I18nCore.Tr("扩展 SHA-256 校验失败：") + id);
                var m = PluginMarket.ReadZipManifest(zip).manifest;
                if (m.Id != id || m.Version != version) throw new ValueError(I18nCore.Tr("扩展包与索引不一致：") + id);
                return new Item { Manifest = m, Package = zip, Market = Py.S(e.Get("market")), Verified = verified, Before = Fingerprint(id) };
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is TaskCancelled)) { failure = ex; }
        }
        throw failure ?? new ValueError(I18nCore.Tr("没有可用的扩展下载地址：") + id);
    }

    private void Resolve(Plan plan, Item root)
    {
        var installed = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var r in _store.All())
        {
            var manifest = InstalledManifest(r);
            if (manifest == null) continue;
            installed[r.Id] = new Item { Manifest = manifest, Package = InstalledDir(r), Source = r.Source, Before = Fingerprint(r.Id) };
        }
        var selected = new Dictionary<string, Item>(StringComparer.Ordinal) { [root.Manifest.Id] = root };
        List<PyDict> catalog = null;
        var cache = new Dictionary<string, Item>(StringComparer.Ordinal);
        int attempts = 0;
        string error = "";
        bool Solve(Dictionary<string, Item> chosen)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (++attempts > 2048 || chosen.Count > 64) throw new ValueError(I18nCore.Tr("扩展依赖组合过多，无法找到一致版本"));
            var constraints = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var pair in installed)
            {
                if (chosen.ContainsKey(pair.Key)) continue;
                foreach (var dep in pair.Value.Manifest.Dependencies)
                {
                    // 保护已有扩展，但不顺便安装与本次无关的缺失依赖。
                    if (!chosen.ContainsKey(dep.Key)) continue;
                    if (!constraints.ContainsKey(dep.Key)) constraints[dep.Key] = new List<string>();
                    constraints[dep.Key].Add(dep.Value);
                }
            }
            foreach (var item in chosen.Values)
                foreach (var dep in item.Manifest.Dependencies)
                {
                    if (!constraints.ContainsKey(dep.Key)) constraints[dep.Key] = new List<string>();
                    constraints[dep.Key].Add(dep.Value);
                }
            foreach (var pair in chosen)
            {
                var m = pair.Value.Manifest;
                if (!m.EngineOk(AppInfo.APP_VERSION, out string engineError)) { error = engineError; return false; }
                ValidateId(m.Id);
                RejectForeign(_store.Get(m.Id));
                if (m.IsDeclarative) ProviderManifest.CheckPackage(pair.Value.Package);
                if (m.HasProviders && pair.Value.Source == "dev") throw new ValueError("Install a reviewed provider package.");
                if ((_store.Get(m.Id)?.HostMode == "isolated" && (m.Dependencies.Count > 0 || m.OptionalDependencies.Count > 0))
                    || m.Dependencies.Keys.Concat(m.OptionalDependencies.Keys).Any(k => _store.Get(k)?.HostMode == "isolated"))
                { error = I18nCore.Tr("依赖扩展使用独立进程，请先切回共享模式：") + m.Id; return false; }
                string pin = _store.Get(m.Id)?.PinnedVersion ?? "";
                if ((!string.IsNullOrEmpty(pin) && m.Version != pin) ||
                    (constraints.TryGetValue(m.Id, out var ranges) && ranges.Any(r => !SemVer.Satisfies(m.Version, r))))
                { error = I18nCore.Tr("版本冲突或已固定：") + m.Id; return false; }
            }
            string missing = constraints.Keys.FirstOrDefault(k => !chosen.ContainsKey(k));
            if (missing == null) { selected = chosen; return true; }
            var needs = constraints[missing];
            var candidates = new List<Item>();
            if (installed.TryGetValue(missing, out var current) && needs.All(r => SemVer.Satisfies(current.Manifest.Version, r)))
                candidates.Add(current);
            foreach (var candidate in candidates)
            {
                var next = new Dictionary<string, Item>(chosen, StringComparer.Ordinal) { [missing] = candidate };
                if (Solve(next)) return true;
            }
            catalog = catalog ?? Entries?.Invoke() ?? new List<PyDict>();
            var rows = catalog.Where(e => Py.S(e.Get("id")) == missing).SelectMany(Versions)
                .Where(e => needs.All(r => SemVer.Satisfies(Py.S(e.Get("version")), r)))
                .OrderByDescending(e => Py.S(e.Get("version")), Comparer<string>.Create(SemVer.Compare));
            foreach (var row in rows)
            {
                string key = missing + "@" + Py.S(row.Get("version"));
                if (!cache.TryGetValue(key, out var candidate)) cache[key] = candidate = Download(plan, row);
                var next = new Dictionary<string, Item>(chosen, StringComparer.Ordinal) { [missing] = candidate };
                if (Solve(next)) return true;
            }
            error = I18nCore.Tr("依赖无可用兼容版本：") + missing + " (" + string.Join(" & ", needs) + ")";
            return false;
        }
        if (!Solve(selected)) throw new ValueError(error);
        var visiting = new HashSet<string>();
        var visited = new HashSet<string>();
        void Visit(string id)
        {
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new ValueError(I18nCore.Tr("扩展存在循环依赖：") + id);
            var item = selected[id];
            plan.Dependencies[id] = item.Before;
            foreach (string dep in item.Manifest.Dependencies.Keys) Visit(dep);
            visiting.Remove(id);
            visited.Add(id);
            if (ReferenceEquals(item, root) || !installed.TryGetValue(id, out var old) || !ReferenceEquals(item, old))
            {
                if (!string.IsNullOrEmpty(Py.S(item.Manifest.Raw.Get("migrate"))))
                    throw new ValueError(I18nCore.Tr("扩展需要运行迁移脚本，已阻止自动执行：") + id);
                RequireCompatibleSource(_dirs, _store, id, item.Source == "dev");
                item.Hash = PackageHash(item, Cancellation);
                plan.Items.Add(item);
            }
        }
        Visit(root.Manifest.Id);
    }

    public void Execute(Plan plan)
    {
        lock (Gate)
        {
            using (Acquire())
            {
                if (plan == null || !plan.Take(this) || Install == null)
                    throw new ValueError("Invalid or expired installation plan.");
                Cancellation.ThrowIfCancellationRequested();
                _store.Load();
                foreach (var pair in plan.Dependencies)
                    if (Fingerprint(pair.Key) != pair.Value)
                        throw new ValueError(I18nCore.Tr("扩展状态已变化，请重新生成安装计划：") + pair.Key);
                foreach (var i in plan.Items)
                {
                    GuardRemoval(i.Manifest.Id);
                    if (PackageHash(i, Cancellation) != i.Hash) throw new ValueError("Extension package changed after review.");
                }
                var snapshots = new List<string>();
                var touched = new List<string>();
                try
                {
                    foreach (var i in plan.Items)
                    {
                        Cancellation.ThrowIfCancellationRequested();
                        Log(I18nCore.Tr("保存扩展旧版本：") + i.Manifest.Id);
                        Stop(i.Manifest.Id);
                        touched.Add(i.Manifest.Id);
                        snapshots.Add(Snapshot(i.Manifest.Id));
                    }
                    foreach (var i in plan.Items)
                    {
                        Cancellation.ThrowIfCancellationRequested();
                        Log(I18nCore.Tr("安装扩展：") + i.Manifest.Id + " " + i.Manifest.Version);
                        Install(i);
                        Cancellation.ThrowIfCancellationRequested();
                    }
                    foreach (string id in touched) Prune(id);
                    Log(I18nCore.Tr("扩展已安装，待确认权限后启用"));
                }
                catch (Exception failure)
                {
                    var errors = new List<string>();
                    foreach (string id in touched.AsEnumerable().Reverse()) try { Stop(id); } catch (Exception e) { errors.Add(e.Message); }
                    foreach (string snapshot in snapshots.AsEnumerable().Reverse()) try { Restore(snapshot, false); } catch (Exception e) { errors.Add(e.Message); }
                    if (errors.Count > 0) throw new RuntimeError(failure.Message + "\n" + I18nCore.Tr("恢复未完成，已保留历史快照：") + string.Join("; ", errors));
                    throw;
                }
            }
        }
    }

    internal IDisposable Acquire()
    {
        Directory.CreateDirectory(_dirs.PluginsRoot);
        try { return new FileStream(Path.Combine(_dirs.PluginsRoot, ".management.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new ValueError(I18nCore.Tr("另一个扩展安装或恢复任务正在运行")); }
    }

    private string HistoryRoot(string id) => Path.Combine(_dirs.PluginsRoot, ".history", Path.GetFileName(_dirs.PluginDir(id)));
    public List<PyDict> History(string id)
    {
        string root = HistoryRoot(id);
        if (!Directory.Exists(root)) return new List<PyDict>();
        NoLink(Path.GetDirectoryName(root));
        NoLink(root);
        var rows = new List<PyDict>();
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            string key = Path.GetFileName(dir);
            if (!IsSnapshotKey(key)) continue;
            try
            {
                NoLink(dir);
                string file = Path.Combine(dir, "snapshot.json");
                NoLink(file);
                if (new FileInfo(file).Length > 4 * 1024 * 1024) continue;
                if (PyJson.Loads(File.ReadAllText(file)) is PyDict row && Py.S(row.Get("id")) == id)
                    rows.Add(PyDict.Of("key", key, "version", row.Get("version"), "time", row.Get("time")));
            }
            catch (Exception) { /* Ignore but never delete a damaged or incomplete snapshot. */ }
        }
        // Older folders can use the OS calendar; the stored UTC round-trip time is chronological.
        return rows.OrderByDescending(row => Py.S(row.Get("time")), StringComparer.Ordinal)
            .ThenByDescending(row => Py.S(row.Get("key")), StringComparer.Ordinal).ToList();
    }

    private string Snapshot(string id)
    {
        string root = HistoryRoot(id);
        Directory.CreateDirectory(root);
        NoLink(Path.GetDirectoryName(root));
        NoLink(root);
        var now = DateTime.UtcNow;
        string key = now.ToString("yyyyMMddTHHmmssfffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string staging = Path.Combine(root, ".tmp-" + key);
        Directory.CreateDirectory(staging);
        var record = _store.Get(id);
        try
        {
            if (Directory.Exists(_dirs.PluginDir(id))) CopyTree(_dirs.PluginDir(id), Path.Combine(staging, "code"), false);
            if (Directory.Exists(_dirs.DataDir(id))) CopyTree(_dirs.DataDir(id), Path.Combine(staging, "data"), true);
            var metadata = PyDict.Of("id", id, "version", record?.Version ?? "", "record", record?.ToDict(),
                "time", now.ToString("O", CultureInfo.InvariantCulture), "hasData", Directory.Exists(_dirs.DataDir(id)));
            File.WriteAllText(Path.Combine(staging, "snapshot.json"), PyJson.Dumps(metadata));
            string final = Path.Combine(root, key);
            Directory.Move(staging, final);
            return final;
        }
        catch { try { Utils.RemoveTree(staging); } catch { } throw; }
    }

    private static bool IsSnapshotKey(string key) =>
        key != null && Regex.IsMatch(key, @"\A[0-9]{8}T[0-9]{13}-[a-f0-9]{8}\z");

    public void Rollback(string id, string key, bool restoreData)
    {
        Cancellation.ThrowIfCancellationRequested();
        ValidateId(id);
        if (!IsSnapshotKey(key)) throw new ValueError(I18nCore.Tr("历史版本标识无效"));
        lock (Gate)
        using (Acquire())
        {
            _store.Load();
            GuardRemoval(id);
            var record = _store.Get(id) ?? throw new ValueError(I18nCore.Tr("扩展不存在：") + id);
            if (record.Source == "dev" || !string.IsNullOrEmpty(record.PinnedVersion))
                throw new ValueError(I18nCore.Tr("开发链接或固定版本不能回退"));
            string selected = Path.Combine(HistoryRoot(id), key);
            if (!File.Exists(Path.Combine(selected, "snapshot.json"))) throw new ValueError(I18nCore.Tr("历史版本不存在"));
            NoLink(Path.GetDirectoryName(HistoryRoot(id)));
            NoLink(HistoryRoot(id));
            NoLink(selected);
            NoLink(Path.Combine(selected, "snapshot.json"));
            if (!Directory.Exists(Path.Combine(selected, "code"))) throw new ValueError("No prior code for this extension.");
            NoLink(Path.Combine(selected, "code"));
            {
                var previous = PluginManifest.LoadDir(Path.Combine(selected, "code"));
                if (previous.Id != id) throw new ValueError("Inconsistent snapshot id.");
                if (!previous.EngineOk(AppInfo.APP_VERSION, out string engine)) throw new ValueError(engine);
                foreach (var dependency in previous.Dependencies)
                    if (!SemVer.Satisfies(_store.Get(dependency.Key)?.Version ?? "", dependency.Value))
                        throw new ValueError(I18nCore.Tr("历史版本依赖不满足：") + dependency.Key);
            }
            if (restoreData)
            {
                // Refuse an incomplete or ambiguous backup before stopping the extension.
                var meta = (PyDict)PyJson.Loads(File.ReadAllText(Path.Combine(selected, "snapshot.json")));
                CheckedSnapshotData(selected, meta);
            }
            Stop(id);
            string undo = Snapshot(id);
            try
            {
                Cancellation.ThrowIfCancellationRequested();
                Restore(selected, restoreData, reviewedRollback: true);
                Prune(id);
            }
            catch
            {
                Stop(id);
                Restore(undo, true);
                throw;
            }
        }
    }

    private static string CheckedSnapshotData(string snapshot, PyDict metadata)
    {
        string path = Path.Combine(snapshot, "data");
        bool saved = Directory.Exists(path);
        if (metadata.Get("hasData") is bool expected ? expected != saved : !saved)
            throw new InvalidDataException("Extension data snapshot is incomplete.");
        return path;
    }

    private void Restore(string snapshot, bool data, bool reviewedRollback = false)
    {
        var meta = (PyDict)PyJson.Loads(File.ReadAllText(Path.Combine(snapshot, "snapshot.json")));
        string id = Py.S(meta.Get("id"));
        ValidateId(id);
        if (Path.GetDirectoryName(snapshot) != HistoryRoot(id))
            throw new ValueError("Inconsistent snapshot owner.");
        var old = meta.Get("record") as PyDict;
        if (reviewedRollback)
        {
            if (old == null || Py.S(old.Get("source")) == "dev") throw new ValueError("No restorable package.");
            _store.Update(id, r => { r.Enabled = false; r.RequiresConsent = true; });
        }
        SwapCopy(Path.Combine(snapshot, "code"), _dirs.PluginDir(id), false);
        if (data) SwapCopy(CheckedSnapshotData(snapshot, meta), _dirs.DataDir(id), true);
        if (meta.Get("record") is PyDict record)
        {
            if (!data && _store.Get(id) is PluginRecord current)
            {
                record = record.Copy();
                record["config"] = current.Config;
                record["settings"] = current.Settings;
            }
            if (reviewedRollback)
            {
                var restored = PluginRecord.FromDict(id, record);
                var manifest = PluginManifest.LoadDir(_dirs.PluginDir(id));
                if (manifest.Id != id || manifest.Version != restored.Version) throw new ValueError("Invalid snapshot metadata.");
                var content = ContentHash(_dirs.PluginDir(id));
                if (restored.ContentHash.Length > 0 && restored.ContentHash != content)
                    throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
                RequireApproval(restored, manifest);
                restored.ContentHash = content;
                restored.PinnedVersion = "";
                if (!manifest.HasProviders) restored.HostMode = _store.Get(id)?.HostMode ?? "shared";
                record = restored.ToDict();
            }
            _store.Replace(id, record);
        }
        else _store.Remove(id);
    }

    private static void SwapCopy(string source, string target, bool preserveSecrets)
    {
        string temp = target + ".restore-" + Guid.NewGuid().ToString("N");
        string backup = target + ".undo-" + Guid.NewGuid().ToString("N");
        if (Directory.Exists(source)) CopyTree(source, temp, preserveSecrets);
        if (Directory.Exists(target)) NoLink(target);
        if (preserveSecrets && File.Exists(Path.Combine(target, SecretStore.FileName)))
        {
            Directory.CreateDirectory(temp);
            NoLink(Path.Combine(target, SecretStore.FileName));
            File.Copy(Path.Combine(target, SecretStore.FileName), Path.Combine(temp, SecretStore.FileName));
        }
        bool had = Directory.Exists(target);
        if (had) Directory.Move(target, backup);
        try { if (Directory.Exists(temp)) Directory.Move(temp, target); }
        catch { if (had) Directory.Move(backup, target); throw; }
        if (had) Utils.RemoveTree(backup);
    }

    public void DeleteHistory(string id)
    {
        lock (Gate)
        {
            string path = HistoryRoot(id);
            if (Directory.Exists(path)) { NoLink(Path.GetDirectoryName(path)); NoLink(path); Utils.RemoveTree(path); }
        }
    }

    private void Prune(string id)
    {
        foreach (var row in History(id).Skip(3))
            try { Utils.RemoveTree(Path.Combine(HistoryRoot(id), Py.S(row.Get("key")))); } catch { }
    }

    internal static void CopyTree(string source, string target, bool data, int depth = 0)
    {
        NoLink(source);
        if (depth > 100 || (depth == 0 && Path.GetFullPath(target).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new ValueError("Recursive extension path.");
        Directory.CreateDirectory(target);
        NoLink(target);
        foreach (string file in Directory.GetFiles(source))
        {
            if (data && depth == 0 && Path.GetFileName(file).Equals(SecretStore.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            NoLink(file);
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }
        foreach (string dir in Directory.GetDirectories(source))
        {
            if (Path.GetFileName(dir) == ".git" && !data) continue;
            CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)), data, depth + 1);
        }
    }
}
