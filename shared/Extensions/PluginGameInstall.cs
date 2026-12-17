using System;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// An extension must show the exact target and loader build that will run.
// Never confirm "current instance" or "latest" then resolve it on a worker.
internal sealed class PluginGameInstall
{
    internal readonly PyDict Args;
    private readonly string instance, path, version;
    private readonly CompositionHost? host;
    private readonly long epoch;

    internal PluginGameInstall(PluginManifest caller, PyDict input)
    {
        static PluginRpcException Invalid() =>
            new PluginRpcException("invalid_args", "安装游戏需要明确的实例、游戏版本和加载器构件。");
        if (input.Any(kv => kv.Key is not ("version" or "instance" or "loader" or "loader_version" or "extra")) ||
            input.Get("extra") is not (null or PyDict { Count: 0 }) ||
            input.Get("version") is not string mc || !LoaderMeta.IsVersionToken(mc) ||
            input.Get("instance") is not string name || name.Length is 0 or > 200 || name != name.Trim() ||
            name.EndsWith(".", StringComparison.Ordinal) || name.Contains("..") ||
            name.Any(c => c is '/' or '\\' or ':' || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) ||
            input.Get("loader") is not (null or string) || input.Get("loader_version") is not (null or string))
            throw Invalid();

        string family = (input.Get("loader") as string ?? "").ToLowerInvariant();
        if (family is "none" or "无") family = "";
        string build = input.Get("loader_version") as string ?? "";
        if (family == "" ? build != "" : !LoaderMeta.IsFamily(family) || !LoaderMeta.IsVersionToken(build) ||
            (family == "forge" && !build.StartsWith(mc + "-", StringComparison.Ordinal)))
            throw Invalid();
        instance = name;
        version = caller.Version;
        path = Target();
        if (family != "")
        {
            host = CompositionHost.Current;
            epoch = host.LoaderEpoch;
            if (host.Pending.Contains(LoaderChoicePlan.Capability))
                throw PluginRpcException.Denied(caller.Id, "loader_provider");
        }
        Args = PyDict.Of("version", mc, "instance", instance, "loader", family, "loader_version", build);
    }

    private string Target()
    {
        if (!Instances.ListInstances().Contains(instance))
            throw new PluginRpcException("invalid_args", "目标实例不存在。");
        var target = new Instance(instance);
        if (target.name != instance || !Directory.Exists(target.path))
            throw new PluginRpcException("invalid_args", "目标实例已失效。");
        return target.path;
    }

    internal void Check(PluginManifest current)
    {
        if (version != current.Version || (host != null && (CompositionHost.Current != host || host.LoaderEpoch != epoch))
            || path != Target())
            throw PluginRpcException.Denied(current.Id, "stale_install");
    }
}
