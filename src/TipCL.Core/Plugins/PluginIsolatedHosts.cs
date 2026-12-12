using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>独立 Node 宿主池。权限仍由原宿主 API 检查；此处只隔离进程故障。</summary>
internal sealed class PluginIsolatedHosts : IDisposable
{
    private sealed class Slot
    {
        public string Id;
        public PyDict Params;
        public NodeHostProcess Host;
        public Timer Heartbeat;
        public readonly RestartPolicy Restarts = new RestartPolicy();
        public int Checking;
        public volatile bool Stopped;
        public string Error = "";
    }
    private readonly ConcurrentDictionary<string, Slot> _slots = new ConcurrentDictionary<string, Slot>();
    private readonly PluginDirs _dirs;
    private readonly Func<NodeHostProcess, string, PyDict, object> _request;
    private readonly Func<PyDict> _hello;
    public Action<string, string> Log = (id, text) => { };
    public Action<string> Loaded = _ => { };
    public Action<string, string, bool> Failed = (id, text, blocked) => { };
    public Func<PluginDirs, NodeRuntime.NodeInfo> Provision;
    public Func<string, string, string, NodeHostProcess> HostFactory;
    public Action<string> ValidateStart;
    private volatile bool _disposed;

    public PluginIsolatedHosts(PluginDirs dirs, Func<NodeHostProcess, string, PyDict, object> request, Func<PyDict> hello)
    {
        _dirs = dirs; _request = request; _hello = hello;
        Provision = d => NodeRuntime.Ensure(d);
    }
    public NodeHostProcess For(string id) => _slots.TryGetValue(id, out var s) && !s.Stopped ? s.Host : null;
    public bool Contains(string id) => _slots.ContainsKey(id);
    public PyDict Start(string id, PyDict parameters)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PluginIsolatedHosts));
        if (_slots.TryGetValue(id, out var existing) && existing.Host?.Running == true)
            return PyDict.Of("ok", true, "state", "running");
        Stop(id);
        var slot = new Slot { Id = id, Params = parameters };
        if (!_slots.TryAdd(id, slot)) throw new ValueError(I18nCore.Tr("扩展正在启动：") + id);
        try { Launch(slot); return PyDict.Of("ok", true, "state", "running"); }
        catch (Exception ex)
        {
            Stop(id);
            Failed(id, ex.Message, false);
            return PyDict.Of("ok", false, "error", ex.Message);
        }
    }
    private void Launch(Slot s)
    {
        if (s.Stopped || _disposed) return;
        ValidateStart(s.Id);
        var node = Provision(_dirs);
        var manifest = s.Params.Get("manifest") as PyDict;
        string range = Py.S((manifest?.Get("engines") as PyDict)?.Get("node"));
        if (!NodeRuntime.Satisfies(node?.Version, range))
            node = NodeRuntime.Ensure(_dirs, range);
        var host = HostFactory(node.Path, NodeRuntime.ExtractHost(_dirs), Guid.NewGuid().ToString("N"));
        s.Host = host;
        if (s.Stopped || _disposed) { host.Dispose(); return; }
        var ready = new System.Threading.Tasks.TaskCompletionSource<bool>(
            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        var env = new Dictionary<string, string>
        {
            ["TIPCL_HOST_TOKEN"] = host.Token, ["TIPCL_HOME"] = _dirs.Home,
            ["TIPCL_VERSION"] = Py.S(_hello().Get("tipclVersion")),
            ["TIPCL_PLUGIN_DATA_ROOT"] = _dirs.DataRoot, ["DSH_HOME"] = _dirs.DataRoot,
            ["TIPCL_LANG"] = Py.S(_hello().Get("lang")),
            ["PATH"] = Path.GetDirectoryName(node.Path) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
        };
        host.OnStderr = (id, text) => Log(s.Id, text);
        host.OnExit = _ => ready.TrySetResult(false);
        // 启动期间退出由等待/加载路径处理，加载完成后才启用自动恢复。
        host.Start(env, (method, prm) =>
        {
            if (method == "host.hello")
            {
                host.WebPort = (int)Py.IntOr(prm.Get("webPort"), 0);
                host.HostVersion = Py.S(prm.Get("hostVersion"));
                if (!ready.TrySetResult(true)) throw new RuntimeError("Unexpected duplicate host handshake.");
                return _hello();
            }
            string sender = Py.S(prm.Get("plugin"));
            if (s.Stopped || _disposed || s.Host != host || (sender.Length > 0 && sender != s.Id)) throw new PluginRpcException("permission_denied", I18nCore.Tr("宿主扩展身份不匹配"));
            return _request(host, method, prm);
        }, (method, prm) =>
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string sender = Py.S(prm.Get("plugin"));
                    if (!s.Stopped && !_disposed && s.Host == host && (sender.Length == 0 || sender == s.Id)) _request(host, method, prm);
                }
                catch (Exception ex) { Log(s.Id, ex.Message); }
            });
        });
        if (!ready.Task.Wait(TimeSpan.FromSeconds(30)) || !ready.Task.Result || !host.Running || s.Stopped || _disposed)
        {
            host.Dispose();
            throw new RuntimeError(I18nCore.Tr("独立扩展宿主未响应"));
        }
        var parameters = s.Params.Copy();
        using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(host.Token)))
            parameters["pageToken"] = Utils.Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(s.Id))).Substring(0, 32);
        var response = host.Peer.Request("plugin.load", parameters, TimeSpan.FromSeconds(120)) as PyDict;
        if (response != null && response.ContainsKey("ok") && !Py.Truthy(response.Get("ok")))
            throw new RuntimeError(Py.S(response.Get("error")));
        if (s.Stopped || _disposed) { host.Dispose(); return; }
        s.Error = "";
        Loaded(s.Id);
        host.OnExit = code => Exited(s, host, code);
        s.Heartbeat?.Dispose();
        s.Heartbeat = new Timer(_ => Check(s, host), null, 10000, 10000);
        if (!host.Running) Exited(s, host, -1);
    }
    private void Check(Slot s, NodeHostProcess host)
    {
        if (s.Stopped || s.Host != host || Interlocked.Exchange(ref s.Checking, 1) != 0) return;
        try { host.Peer.Request("host.ping", new PyDict(), TimeSpan.FromSeconds(5)); }
        catch
        {
            s.Error = I18nCore.Tr("独立扩展宿主无响应");
            host.Kill();
        }
        finally { Interlocked.Exchange(ref s.Checking, 0); }
    }
    private void Exited(Slot s, NodeHostProcess host, int code)
    {
        if (s.Stopped || _disposed || Interlocked.CompareExchange(ref s.Host, null, host) != host) return;
        s.Heartbeat?.Dispose();
        host?.Dispose();
        string reason = s.Error.Length > 0 ? s.Error : I18nCore.Tr("独立扩展宿主退出，代码 ") + code;
        bool retry = s.Restarts.RecordCrash();
        Failed(s.Id, reason + (retry ? I18nCore.Tr("，正在重试") : I18nCore.Tr("，已自动停用")), !retry);
        if (!retry) { Stop(s.Id); return; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(1000);
            if (s.Stopped || _disposed) return;
            try { Launch(s); }
            catch (Exception ex)
            {
                var failedHost = s.Host;
                if (failedHost != null) { failedHost.OnExit = null; failedHost.Dispose(); }
                s.Error = ex.Message;
                Exited(s, failedHost, -1);
            }
        });
    }
    public void Stop(string id)
    {
        if (!_slots.TryRemove(id, out var s)) return;
        s.Stopped = true;
        s.Heartbeat?.Dispose();
        var host = s.Host;
        if (host != null)
        {
            host.OnExit = null;
            host.Shutdown(TimeSpan.FromSeconds(3));
            host.Dispose();
        }
    }
    public void StopAll() { foreach (string id in _slots.Keys) Stop(id); }
    public void Dispose()
    {
        _disposed = true;
        foreach (string id in _slots.Keys) Stop(id);
    }
}
