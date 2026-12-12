#nullable enable
using System;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Opt in only for a reversible service view. Keep the listener, live pairing and
// operation guards separate from the lifetime of a cached or detached UI control.
internal sealed class ServiceLifetime
{
    internal static readonly ServiceLifetime Mcp = new ServiceLifetime();
    internal static readonly ServiceLifetime Phone = new ServiceLifetime();
    private int _active;
    internal Func<bool> Connected = () => false;

    private sealed class Lease : IDisposable
    {
        private ServiceLifetime? _owner;
        public Lease(ServiceLifetime owner)
        {
            _owner = owner;
            Interlocked.Increment(ref owner._active);
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner != null) Interlocked.Decrement(ref owner._active);
        }
    }

    internal IDisposable Enter() => new Lease(this);
    private bool Busy => Volatile.Read(ref _active) > 0 || Connected();

    internal static string Blocker(string id)
    {
        if (id == ExtensionPacks.Mcp && Mcp.Busy)
            return I18nCore.Tr("请先停止 MCP 服务并等待本次请求结束，再重载此扩展。");
        if (id == ExtensionPacks.PhoneSync && Phone.Busy)
            return I18nCore.Tr("请先断开手机连接并结束传输，再重载此扩展。");
        return "";
    }
}
