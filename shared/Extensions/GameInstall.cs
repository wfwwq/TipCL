using System;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static class GameInstall
{
    // Keep the public helper for callers that split the two well-known OptiFine families.
    // Installation itself matches the original token against the catalog tuple, never a guessed split.
    public static string[] ParseOptifineToken(object raw)
    {
        string text = Py.S(raw).Trim().Replace(' ', '_').Replace('-', '_');
        int split = text.StartsWith("HD_U_", StringComparison.Ordinal) ? 4 : text.IndexOf('_');
        return split < 0 ? new[] { text, "" } : new[] { text.Substring(0, split), text.Substring(split + 1) };
    }

    private static string Lock(params object[] values)
    {
        string selected = null;
        foreach (object raw in values)
        {
            if (raw is null or "") continue;
            if (raw is not string value || string.IsNullOrWhiteSpace(value))
                throw new InstallError("加载器版本必须是有效的版本号。");
            if (selected != null && selected != value) throw new InstallError("加载器版本参数冲突。");
            selected = value;
        }
        return selected;
    }

    public static Instance InstallTarget(object requested)
    {
        if (requested is not (null or string)) throw new InstanceError("实例名无效。");
        string name = requested as string ?? "";
        var target = new Instance(name);
        if (name.Length > 0 && (target.name != name || (!target.is_root && !Instances.ListInstances().Contains(name))))
            throw new InstanceError("安装目标已移除或名称无效。");
        return target;
    }

    public static Instance RecheckTarget(Instance target, string installedVersion = null)
    {
        var current = InstallTarget(target.name);
        if (current.path != target.path) throw new InstanceError("安装目标已变化，请重新确认。");
        if (installedVersion != null && !current.IsVersionComplete(installedVersion))
            throw new InstanceError("刚安装的版本已移除或不完整，已停止追加模组。");
        return current;
    }

    public static string InstallGame(Installer installer, object version, object loader = null,
        object loader_version = null, object extra0 = null)
    {
        var extra = Py.DictCtor(Py.Or(extra0, new PyDict()));
        var mc = (version as string)?.Trim();
        if (!LoaderMeta.IsVersionToken(mc)) throw new InstallError("无效的 Minecraft 版本。");
        string family = (Lock(loader, extra.Get("loader")) ?? "").Trim().ToLowerInvariant();
        if (family is "none" or "无") family = "";
        if (family.Length > 0 && !LoaderMeta.IsFamily(family)) throw new InstallError("未知加载器。");

        bool opti = family == "optifine" || Py.Truthy(extra.Get("optifine"));
        bool lite = family == "liteloader" || Py.Truthy(extra.Get("liteloader"));
        if ((opti && family is not ("" or "forge" or "optifine")) || (lite && (opti || family is not ("" or "liteloader"))))
            throw new InstallError("所选加载器不能同时安装，请重新选择。");

        string requested = Lock(loader_version, extra.Get("loader_version"), extra.Get(family + "_version"));
        if (family == "" && requested != null) throw new InstallError("请指定锁定版本对应的加载器。");
        foreach (string other in new[] { "fabric", "quilt", "forge", "neoforge", "optifine", "liteloader" })
            if (other != family && !(other == "optifine" && opti) && !(other == "liteloader" && lite)
                && extra.Get(other + "_version") is not (null or ""))
                throw new InstallError("提供的版本与所选加载器不一致。");
        if (!opti && (extra.Get("optifine_type") is not (null or "") || extra.Get("optifine_patch") is not (null or "")))
            throw new InstallError("未选择 OptiFine。");

        installer.skip_assets = Py.Truthy(extra.Get("skip_assets"));
        if (family.Length == 0 && !opti && !lite)
        {
            installer.InstallVersion(mc);
            return mc;
        }

        // Resolve the complete request before installing its first component. In particular, an
        // unavailable Forge add-on must not install a different version or quietly install vanilla.
        var host = CompositionHost.Current;
        using var lease = host.Acquire(LoaderChoicePlan.Capability);
        var plan = LoaderChoicePlan.Current(host);
        LoaderMeta.Selection? addon = opti ? LoaderMeta.Choose(installer.dm, mc, "optifine",
            family == "optifine" ? requested : Lock(extra.Get("optifine_version")),
            Lock(extra.Get("optifine_type")), Lock(extra.Get("optifine_patch")), plan) : null;
        if (lite)
            return installer.InstallLoader(LoaderMeta.Choose(installer.dm, mc, "liteloader",
                family == "liteloader" ? requested : Lock(extra.Get("liteloader_version")), plan: plan));
        if (family is "" or "optifine") return installer.InstallLoader(addon.Value);

        var primary = LoaderMeta.Choose(installer.dm, mc, family, requested, plan: plan);
        string id = installer.InstallLoader(primary);
        if (addon.HasValue)
            Optifine.InstallAsMod(installer, addon.Value, VersionSettings.ModsDir(installer.instance, id));
        return id;
    }
}
