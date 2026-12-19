using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Plugins;

public sealed partial class PluginHost
{
    // Rendering a menu must not run Node, download anything or hash a directory.
    // The command below re-checks all receipts under the transaction lock.
    public bool CanReload(string id)
    {
        var record = _store.Get(id);
        return record?.Managed == true && record.Enabled && !record.RequiresConsent &&
            record.Source != "dev" && record.ContentHash.Length == 64 && _runtime.IsValueCreated && !Runtime.Providers.Busy(id) &&
            (Runtime.CanReplaceHost(id, record) || Runtime.HasRunningView(id));
    }

    private readonly object _reloadGate = new object();
    public PyDict Reload(string id) => Reload(id, null, null);

    internal PyDict SaveRunningViewConfig(string id, PluginManifest form, PyDict changes) =>
        Reload(id, PluginLifecycle.ManifestHash(form), changes);

    private PyDict Reload(string id, string formHash, PyDict changes)
    {
        if (!Monitor.TryEnter(_reloadGate)) throw new ValueError(I18nCore.Tr("扩展正在切换状态，请稍后重试。"));
        try
        {
            lock (PluginLifecycle.Gate)
            lock (_loadLock)
            {
                var manager = Management();
                using var lease = manager.Acquire();
                _store.Load();
                PluginLifecycle.ValidateId(id);
                if (!CanReload(id)) throw new ValueError(I18nCore.Tr("当前扩展无法重载。请确认启用状态或重启启动器。"));
                manager.GuardRemoval(id);
                if (Runtime.HasRunningView(id)) return Runtime.ReloadView(id, formHash, changes);
                if (changes != null) throw new ValueError("The view is no longer running.");
                return Runtime.ReloadReviewed(id);
            }
        }
        finally { Monitor.Exit(_reloadGate); }
    }
}

public sealed partial class PluginRuntime
{
    internal bool HasRunningView(string id) => Providers.Bound(id) && !IsLoaded(id);

    internal PyDict ReloadView(string id, string formHash, PyDict changes)
    {
        lock (_transition)
        {
            if (!HasRunningView(id)) throw new ValueError("View not active.");
            var m = ReadManifest(id);
            if (!m.IsDeclarative) throw new ValueError("Invalid view.");
            ValidateStart(m);
            var record = _store.Get(id);
            if (changes == null) Providers.Bind(m, record);
            else
            {
                if (formHash != PluginLifecycle.ManifestHash(m)) throw new ValueError("The reviewed view changed.");
                var expected = PluginRecord.FromDict(id, record.ToDict());
                var proposed = PluginRecord.FromDict(id, expected.ToDict());
                foreach (var edit in changes)
                {
                    if (!(edit.Value is bool) || !(m.Config.Get(edit.Key) is PyDict field) ||
                        field.Get("type") is not "boolean" || m.IsSecretConfig(edit.Key))
                        throw new ValueError("The view setting is not a declared boolean.");
                    proposed.Config[edit.Key] = edit.Value;
                }
                Providers.Bind(m, proposed, () => _store.CommitViewConfig(expected, proposed.Config));
            }
            return PyDict.Of("ok", true, "state", "running");
        }
    }

    private readonly object _transition = new object();
    private readonly Dictionary<string, int> _inUse = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _receipts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _switching = new(StringComparer.Ordinal);
    internal Func<string, PyDict> ReviewedReload;

    private static string Receipt(PluginRecord r)
        => r == null ? "" : string.Join("\n", r.Id, r.ContentHash, r.ManifestHash, r.Version,
            r.Source, r.HostMode, string.Join(",", r.GrantedPermissions.OrderBy(v => v, StringComparer.Ordinal)));

    private void RememberReceipt(string id)
    {
        var record = _store.Get(id);
        lock (_lock) _receipts[id] = Receipt(record);
    }

    internal bool CanReplaceHost(string id, PluginRecord record)
    {
        if (record == null || _disposed || _api.Tasks.ActiveIds(id).Count != 0 || _api.Llm.Busy(id)) return false;
        if (record.GrantedPermissions.Any(p => p == PluginPermissions.Worlds || p == PluginPermissions.Launcher)
            && LaunchedGames.Alive().Count > 0) return false;
        lock (_lock)
        {
            if (!_loaded.Contains(id) || _switching.Contains(id) || _inUse.ContainsKey(id) ||
                !_receipts.TryGetValue(id, out var current) || current != Receipt(record)) return false;
            if (CurrentHost(id) == null || _isolated.Contains(id) != (record.HostMode == "isolated")) return false;
            // Never kill another extension to get rid of process timers / module singletons.
            return _isolated.Contains(id) || !_loaded.Any(other => other != id && !_isolated.Contains(other));
        }
    }

    private sealed class Use : IDisposable
    {
        private readonly PluginRuntime _runtime;
        private readonly string _id;
        public Use(PluginRuntime runtime, string id, NodeHostProcess sender = null, bool countsAsWork = true)
        {
            _runtime = runtime; _id = countsAsWork ? id : null;
            lock (runtime._lock)
            {
                if (runtime._switching.Contains(id) || sender != null && sender != runtime._host &&
                    !ReferenceEquals(sender, runtime._isolated.For(id)))
                    throw new PluginRpcException("host_unavailable", "Extension host changed.");
                // Late diagnostics still need origin verification but cannot change extension
                // state. They are not foreground work and must not race the next reload.
                if (!countsAsWork) return;
                runtime._inUse.TryGetValue(id, out int current);
                runtime._inUse[id] = current + 1;
            }
        }

        public void Dispose()
        {
            if (_id == null) return;
            lock (_runtime._lock)
                if (--_runtime._inUse[_id] == 0) _runtime._inUse.Remove(_id);
        }
    }

    // A managed reload is a process replacement, never hot evaluation of a modified
    // directory. Stop invalidates callbacks and subscriptions before the new apply.
    internal PyDict ReloadReviewed(string id)
    {
        lock (_transition)
        {
            var record = _store.Get(id);
            var m = RequireManifest(id);
            if (record?.Managed != true || record.Source == "dev" || record.ContentHash.Length != 64 ||
                !m.IsNode || !m.EngineOk(_tipclVersion, out _))
                throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
            ValidateStart(m);
            var available = Locate(_dirs);
            if (!NodeRuntime.Satisfies(available?.Version, m.EngineNode))
                NodeRuntime.Ensure(_dirs, m.EngineNode); // local lookup only, never installs
            NodeHostProcess old;
            bool isolated;
            lock (_lock)
            {
                if (!CanReplaceHost(id, record))
                    throw new ValueError(I18nCore.Tr("扩展正在使用中，请稍后重试。"));
                _switching.Add(id);
                old = CurrentHost(id);
                isolated = _isolated.Contains(id);
            }
            try
            {
                Stop(id);
                if (!isolated)
                {
                    lock (_lock)
                    {
                        if (_host != old) throw new ValueError(I18nCore.Tr("扩展宿主已变化，请重试。"));
                        _host = null;
                        _hostState = "stopped";
                    }
                    old.OnExit = null;
                    old.Shutdown(TimeSpan.FromSeconds(4));
                }
                if (!old.ConfirmedStopped) throw new ValueError(I18nCore.Tr("扩展尚未停止，需重启启动器。"));
            }
            finally { lock (_lock) _switching.Remove(id); }

            // At most one recovery attempt using exactly the same approved installation.
            // A changed hash/permission, cancellation or malformed source cannot be recovered
            // by launching a different, previously installed version.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                _store.Load();
                if (Receipt(_store.Get(id)) != Receipt(record)) break;
                ValidateStart(RequireManifest(id));
                var result = Start(id);
                if (Py.Truthy(result.Get("ok")))
                {
                    if (attempt != 0) throw new ValueError(I18nCore.Tr("重载失败，已恢复原状态。"));
                    return result;
                }
                // A failed apply() can leave live JavaScript timers. Never retry in the
                // failed process, even if plugin.load returned an error rather than crashing.
                lock (_lock) _switching.Add(id);
                try
                {
                    Stop(id);
                    if (!isolated)
                    {
                        NodeHostProcess failed;
                        lock (_lock)
                        {
                            failed = _host;
                            _host = null;
                            _hostState = "stopped";
                        }
                        if (failed != null)
                        {
                            failed.OnExit = null;
                            failed.Shutdown(TimeSpan.FromSeconds(4));
                            if (!failed.ConfirmedStopped) break;
                        }
                    }
                }
                finally { lock (_lock) _switching.Remove(id); }
            }
            _store.Update(id, r => r.Enabled = false);
            return Fail(id, I18nCore.Tr("重载失败，扩展已停止。请检查后重新启用。"));
        }
    }
}
