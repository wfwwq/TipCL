using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Read-only host path used by both command displays and script exporters.
/// Never run workflow stages, refresh an account, install anything or start a skin service.</summary>
internal static class LaunchCommandPreview
{
    // AccountManager.Load opens credentials for every account. A preview only needs
    // identity metadata; in particular it must never invoke the system keyring.
    internal static PyDict Identity(string requested, bool allowFirst = false)
    {
        if (Utils.ReadJson(Auth.ACCOUNTS_FILE) is not PyDict data || data.Get("accounts") is not List<object> entries)
            return null;
        var candidates = entries.OfType<PyDict>();
        var name = requested.Length > 0 ? requested : Py.S(data.Get("active"));
        var entry = candidates.FirstOrDefault(a => Py.Eq(a.Get("name"), name));
        if (entry == null && allowFirst && requested.Length == 0) entry = candidates.FirstOrDefault();
        if (entry == null || !Py.Truthy(entry.Get("name"))) return null;
        return PyDict.Of("name", entry.Get("name"), "uuid", entry.Get("uuid"), "type", entry.Get("type"),
            "skin_file", entry.Get("skin_file"), "skin_model", entry.Get("skin_model"));
    }

    internal static McLauncher.LaunchCommand Build(Instance instance, string version,
        object account, object username, object java, object memory, object width, object height,
        IEnumerable<object> extraArgs = null)
    {
        if (string.IsNullOrEmpty(version)) throw new LaunchError(I18nCore.Tr("请先选择版本"));
        using var presentation = BusinessServices.Hold(BusinessServices.Launch);
        using var lease = BusinessServices.Hold(LaunchWorkflow.Capability);
        var workflow = LaunchWorkflow.Require();
        var settings = VersionSettings.Load(instance, version);
        var options = LaunchPreparation.Workspace(workflow, instance, version, settings, extraArgs, memory, prepareFiles: false);
        var resolution = LaunchFlow.ResolveResolution(options, width, height);

        string name = Py.S(Py.Or(settings.Get("login_account"), account, ""));
        if (name.Length == 0 || name == "离线模式" || name == I18nCore.Tr("离线模式"))
            name = Py.Strip(Py.S(username));
        var selected = Identity(name, allowFirst: true);
        if (selected == null) throw new LaunchError(I18nCore.Tr("请先选择已登录的账号。"));
        if (selected.Get("type") is not "offline")
            throw new LaunchError(I18nCore.Tr("在线账号的启动命令包含登录令牌，无法安全预览或导出。请通过启动器直接启动。"));
        var props = AccountManager.OfflineProps(selected);
        props["authlib_api"] = Py.Strip(Py.S(options.Get("auth_server")));
        props["nide8_id"] = options.Get("nide8_id");
        if ((Py.Truthy(props.Get("authlib_api")) && !new PPath(Authlib.InjectorPath()).IsFile()) ||
            (Py.Truthy(props.Get("nide8_id")) && !new PPath(Nide8.JarPath()).IsFile()))
            throw new LaunchError(I18nCore.Tr("缺少登录组件。请先通过启动器正常启动一次，再生成启动命令。"));

        var command = McLauncher.ComposeLaunchCommand(instance, version, props,
            LaunchPreparation.PreferredRuntime(instance, settings, java), options["memory_mb"], resolution[0],
            resolution[1], (List<object>)options["extra_game_args"], options["jvm_args"],
            (string)options["game_dir"], props.Get("authlib_api"), preview: true);
        workflow.CheckActive();
        return command;
    }
}
