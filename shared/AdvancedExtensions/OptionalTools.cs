using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

/// <summary>One name policy for registration, tool metadata, execution and plugin shadowing.
/// Ordinary zip backups and launch/crash diagnostics deliberately have no pack requirement.</summary>
internal static class OptionalTools
{
    internal static string Owner(string name) => name switch
    {
        "layout_get" or "layout_apply" => ExtensionPacks.Layout,
        "list_world_sessions" or "list_operations" or "preview_rollback" or
        "rollback_operations" or "undo_rollback" => ExtensionPacks.TimeMachine,
        "create_datapack" or "create_resourcepack" or "write_kubejs_script" or "validate_content" or
        "create_test_instance" or "install_local_mod" or "revert_local_mod" or
        "run_test_launch" or "get_task_status" or "mod_workshop_info" or
        "mod_workshop_create" or "mod_workshop_build" or "mod_workshop_install" or
        "mod_workshop_clean" => ExtensionPacks.DevTools,
        "phone_sync" => ExtensionPacks.PhoneSync,
        _ => ""
    };

    internal static bool Available(string name)
    {
        string id = Owner(name);
        if (id.Length == 0) return true;
        if (id == ExtensionPacks.PhoneSync) return PhoneTools.Available;
#if NET8_0_OR_GREATER
        if (id == ExtensionPacks.DevTools) return DeveloperTools.Current != null;
#else
        if (id == ExtensionPacks.DevTools) return false; // No mod workshop on net48.
#endif
        return ExtensionPacks.IsEnabled(id);
    }
}
