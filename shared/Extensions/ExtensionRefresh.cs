using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Deliberately a *host* UI adapter, not an extension API. Native DLLs cannot be unloaded
// from the default context: only reversible, pinned contributions are rebound in place.
// A missing adapter, different thread or active stateful operation defers to restart.
public sealed partial class ExtensionPackStore
{
    private sealed class Binding : IDisposable
    {
        internal readonly Action Apply;
        internal readonly bool Live;
        internal readonly Action? Validate;
        internal readonly int Owner = Thread.CurrentThread.ManagedThreadId;
        private readonly ExtensionPackStore _store;
        internal readonly string Id;
        internal bool Disposed;

        internal Binding(ExtensionPackStore store, string id, Action apply, bool live, Action? validate)
        {
            _store = store; Id = id; Apply = apply; Live = live; Validate = validate;
        }

        public void Dispose()
        {
            lock (_store._gate)
            {
                Disposed = true;
                _store._bindings.Remove(this);
            }
        }
    }

    private readonly List<Binding> _bindings = new List<Binding>();
    private readonly HashSet<string> _applying = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _unsafe = new HashSet<string>(StringComparer.Ordinal);
    public event Action<string>? Disabled;

    internal IDisposable RegisterRefresh(string id, Action apply, bool liveActivation = true, Action? validate = null)
    {
        if (apply == null) throw new ArgumentNullException(nameof(apply));
        lock (_gate)
        {
            Find(id);
            var binding = new Binding(this, id, apply, liveActivation, validate);
            _bindings.Add(binding);
            return binding;
        }
    }

    private bool Eligible(string id, bool activation)
    {
        if (_applying.Contains(id) || _unsafe.Contains(id)) return false;
        switch (id)
        {
            case ExtensionPacks.Mcp:
            case ExtensionPacks.PhoneSync:
            case ExtensionPacks.TimedWallpaper:
            case ExtensionPacks.SimpleLayout:
            case ExtensionPacks.InstanceIcons:
#if !NETFRAMEWORK
            case ExtensionPacks.Wallpaper:
#endif
                break;
            default:
                return false;
        }
        bool any = false;
        foreach (var b in _bindings)
        {
            if (b.Id != id) continue;
            if (b.Owner != Thread.CurrentThread.ManagedThreadId || (activation && !b.Live)) return false;
            any = true;
        }
        return any;
    }

    public bool CanApplyLive(string id)
    {
        lock (_gate) return Eligible(id, true);
    }

    public bool CanRefresh(string id)
    {
        lock (_gate)
        {
            if (!Eligible(id, false) || Active(id) == null || BusyReason(id).Length > 0) return false;
            var status = Status(id);
            return status.Enabled && status.Problem.Length == 0;
        }
    }

    // Cheap read for adapters that must stop a timer on another process's disable.
    // This is NOT an activation check. Activation always verifies the entire archive.
    public bool EnabledForNextStart(string id)
    {
        lock (_gate)
        {
            var pack = Find(id);
            try { return File.Exists(Archive(pack)) && WantsEnabled(pack); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    public void Refresh(string id)
    {
        lock (_gate)
        {
            var pack = Find(id);
            if (!Eligible(id, false) || Active(id) == null || !WantsEnabled(pack))
                throw new InvalidOperationException(I18nCore.Tr("当前扩展无法重载。请确认启用状态或重启启动器。"));
            string busy = BusyReason(id);
            if (busy.Length > 0) throw new InvalidOperationException(busy);
            // Never trust a prior UI inspection, a changed file or a second DLL path.
            var current = VerifiedPack.Read(Archive(pack), Catalog, id);
            Rebind(id, current);
        }
    }

    public string BusyReason(string id)
    {
        lock (_gate) return Active(id) == null ? "" : ServiceLifetime.Blocker(id);
    }

    private void RequireIdle(string id)
    {
        string busy = BusyReason(id);
        if (busy.Length > 0) throw new InvalidOperationException(busy);
        if (_applying.Contains(id))
            throw new InvalidOperationException(I18nCore.Tr("扩展正在切换状态，请稍后重试。"));
    }

    private void Rebind(string id, VerifiedPack? next)
    {
        RequireIdle(id);
        var previous = Active(id);
        var bindings = _bindings.Where(b => b.Id == id).ToArray();
        void SetCurrent(VerifiedPack? pack)
        {
            if (pack == null) _active.Remove(id);
            else _active[id] = pack;
        }
        _applying.Add(id);
        // Validation must be side-effect free and runs before detaching any live resource.
        try
        {
            if (next != null)
                foreach (var binding in bindings)
                    if (!binding.Disposed) binding.Validate?.Invoke();
        }
        catch
        {
            _applying.Remove(id);
            throw;
        }
        try
        {
            _failures.Remove(id);
            SetCurrent(next);
            foreach (var binding in bindings)
            {
                if (!binding.Disposed) binding.Apply();
                if (_failures.TryGetValue(id, out string problem))
                    throw new InvalidOperationException(problem);
            }
        }
        catch (Exception ex)
        {
            // Reverse the session transition. Each adapter owns dismounting its previous
            // resources first. Never claim success if a callback or rollback failed.
            SetCurrent(previous);
            _failures.Remove(id);
            foreach (var binding in _bindings.Where(b => b.Id == id).ToArray())
            {
                try { if (!binding.Disposed) binding.Apply(); }
                catch { _unsafe.Add(id); }
            }
            if (_failures.ContainsKey(id)) _unsafe.Add(id);
            string message = _unsafe.Contains(id)
                ? I18nCore.Tr("扩展界面未能完全恢复，请重启启动器。")
                : I18nCore.Tr("重载失败，已恢复原状态。");
            if (_unsafe.Contains(id)) _failures[id] = message;
            throw new InvalidOperationException(message, ex);
        }
        finally { _applying.Remove(id); }
    }

    private void NotifyDisabled(string id)
    {
        var subscribers = Disabled;
        if (subscribers == null) return;
        foreach (Action<string> action in subscribers.GetInvocationList())
        {
            try { action(id); }
            catch
            {
                _unsafe.Add(id);
                _failures[id] = I18nCore.Tr("扩展界面未能完全恢复，请重启启动器。");
            }
        }
    }
}
