// i18n:ignore-file（回给扩展的 launcher 错误文案）
// 扩展宿主 API 的启动器后端（Core 的 IPluginLauncherBackend 在 App 侧的实现）：
// 白名单方法 → Linux 的 IApi（Common/Api.cs 的 snake_case 门面）。
//
// 为什么不在 Core 里直接调 IApi：Core 不引用 App（也引用不到 —— IApi 在 App 工程里）。
// 白名单本身在 Core（PluginHostApi.LauncherMethods），这里只负责「名字 → 调用」的翻译，
// 两边对不上的方法在 Supports() 里就返回 false，Core 会回 unsupported_method，不会假装成功。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;

namespace TipCL.App.Common.Plugins;

/// <summary>launcher.call 的进程内实现：同步阻塞拿到 IApi 的结果（扩展请求本来就在线程池线程上）。</summary>
public sealed class PluginLauncherBackend : IPluginLauncherBackend
{
    private readonly IApi _api;

    public PluginLauncherBackend(IApi api) => _api = api ?? throw new ArgumentNullException(nameof(api));

    public bool Supports(string method) => PluginLauncherCatalog.Supports(method);

    public object? Call(string method, PyDict args)
    {
        try
        {
            PluginLauncherCatalog.Validate(method, args);
            switch (method)
            {
                case "extension_capabilities":
                    return ExtensionPacks.Capabilities();
                case "list_instances":
                    return Rows("get_instances", null);
                case "get_instance":
                    return One(args);
                case "create_instance":
                    return Call<PyDict>("create_instance", new { name = Require(args, "name") });
                case "delete_instance":
                    return Call<PyDict>("delete_instance", new { instance = Require(args, "name") });
                case "launch_game":
                    return Call<PyDict>("launch_game", new
                    {
                        instance = Py.S(args.Get("instance")),
                        version = Py.S(args.Get("version")),
                    });
                case "list_versions":
                    return Rows("get_installed_versions", new { instance = Py.S(args.Get("instance")) });
                case "scan_official_versions":
                    return Rows("scan_official_versions", null);
                case "list_loader_versions":
                    return Rows("list_loader_versions", new
                    {
                        mc_version = Py.S(Py.Or(args.Get("mc_version"), args.Get("mc"))),
                        loader = Py.S(args.Get("loader")),
                    });
                case "mods_list":
                    return Rows("get_installed_mod_entries", new
                    {
                        instance = Py.S(args.Get("instance")),
                        version = Py.S(args.Get("version")),
                    });
                case "cancel_task":
                    return PyDict.Of("ok", _api.CancelTask(Require(args, "task_id")));
                case "get_setting":
                    return PluginLauncherCatalog.PublicResult(method, Call<object>("get_setting",
                        new { key = Require(args, "key"), dflt = args.Get("default") }));
                case "install_game":
                    var row = _api.StartTaskAsync("TipCL · install_game", async (progress, token) =>
                    {
                        await _api.CallAsync<object>("install_game", args, token);
                    }).GetAwaiter().GetResult();
                    return row.Id;
                default:
                    return PluginLauncherCatalog.PublicResult(method, Call<object>(method, args));
            }
        }
        catch (PluginRpcException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 后端自己的异常（实例不存在 / 预检失败 / 网络错误）：如实回给扩展，不冒充成功。
            throw new PluginRpcException("launcher_error", ex.Message);
        }
    }

    /// <summary>get_instance：Linux 没有单实例 API，从 get_instances 的结果里按名字挑一条。</summary>
    private object? One(PyDict args)
    {
        string name = Require(args, "name");
        List<object> rows = Rows("get_instances", null);
        foreach (object row in rows)
        {
            if (row is PyDict d && Py.S(d.Get("name")) == name)
            {
                return d;
            }
        }
        throw new PluginRpcException("invalid_args", "没有这个实例：" + name);
    }

    private List<object> Rows(string method, object? args)
    {
        return _api.CallAsync<List<object>>(method, args, CancellationToken.None).GetAwaiter().GetResult() ?? new List<object>();
    }

    private T? Call<T>(string method, object? args)
    {
        return _api.CallAsync<T>(method, args, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static string Require(PyDict args, string key)
    {
        string value = Py.Strip(Py.S(args.Get(key)));
        if (value.Length == 0)
        {
            throw new PluginRpcException("invalid_args", "缺少 " + key);
        }
        return value;
    }
}
