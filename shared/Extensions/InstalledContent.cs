using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class Mods
{
    internal static string ManagedFolder(Instance instance, object version) =>
        Py.Truthy(version) ? VersionSettings.ModsDir(instance, version) : ContentDir(instance, "mods");

    internal static List<object> InstalledTargets(Instance instance, bool datapacks)
    {
        var rows = new List<object> { PyDict.Of("label", datapacks
            ? I18nCore.Tr("实例共享目录") : I18nCore.Tr("实例共享 mods 目录"), "value", "") };
        string label = datapacks ? I18nCore.Tr("独立数据包") : I18nCore.Tr("独立 mods");
        foreach (string id in instance.InstalledIds())
        {
            object isolation = VersionSettings.Load(instance, id).Get("isolation");
            // With saves-only isolation, mods are linked to shared storage, but data packs are not.
            if (isolation is "mods" or "all" || datapacks && isolation is "saves")
                rows.Add(PyDict.Of("label", id + " · " + label, "value", id));
        }
        return rows;
    }

    internal static List<object> InstalledEntries(Instance instance, object version, bool shared = false)
    {
        var plan = CatalogManagementPlan.Require();
        var rows = shared || Py.Truthy(version)
            ? ListModEntriesAt(ManagedFolder(instance, version)) : ListInstanceModEntries(instance);
        return plan.PresentMods(rows);
    }

    internal static List<object> EnabledNames(Instance instance, object version) =>
        InstalledEntries(instance, version, shared: true).Cast<PyDict>()
            .Where(mod => Py.Truthy(mod["enabled"])).Select(mod => mod["filename"]).ToList();

    internal static List<object> InstalledContent(Instance instance, string subdir, object version) =>
        CatalogManagementPlan.Require().Present(ListContentFiles(instance, subdir, version)
            .Select(path => (object)new PPath(path).Name).ToList());

    internal static string OpenFolder(Instance instance, object version)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogManagementPlan.Capability);
        CatalogManagementPlan.Require("open-mods");
        var path = ManagedFolder(instance, version);
        Directory.CreateDirectory(PPath.Abs(path));
        Crash.ShellOpen(path);
        return path;
    }

    // Both the current and renamed name belong in a checkpoint, even when the caller supplied ".jar.disabled".
    internal static List<string> AffectedModPaths(Instance instance, object version, object filename)
    {
        string name = Py.S(filename);
        const string suffix = ".disabled";
        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - suffix.Length);
        try
        {
            var dir = ManagedFolder(instance, version);
            string file = ManagedMod(dir, name);
            return new List<string> { file, file + suffix };
        }
        catch (Exception e) when (e is ModError or ValueError)
        {
            // Invalid tool arguments have no checkpoint targets; actual execution rejects them.
            return new List<string>();
        }
    }

    private static string ManagedMod(string directory, object filename)
    {
        string name = Py.S(filename);
        if (!name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
            !name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            throw new ModError(Py.Fmt("非法模组路径: {0}", filename));
        return _mod_file_at(directory, filename);
    }

    public static void DeleteMod(Instance instance, object filename, string mods_dir = null)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogManagementPlan.Capability);
        CatalogManagementPlan.Require("delete-mod");
        var path = ManagedMod(Py.Truthy(mods_dir) ? mods_dir : ManagedFolder(instance, null), filename);
        if (!LocalFs.IsFile(path)) throw new ModError(Py.Fmt("模组文件不存在: {0}", filename));
        File.Delete(PPath.Abs(path));
    }

    public static string SetModEnabled(Instance instance, object filename, bool enabled, string mods_dir = null)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogManagementPlan.Capability);
        CatalogManagementPlan.Require(enabled ? "enable" : "disable");
        string dir = Py.Truthy(mods_dir) ? mods_dir : ManagedFolder(instance, null);
        const string suffix = ".disabled";
        var file = new PPath(ManagedMod(dir, filename));
        if (enabled && !file.IsFile() && !file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            file = file.WithName(file.Name + suffix);
        if (!file.IsFile()) throw new ModError(Py.Fmt("模组文件不存在: {0}", filename));

        string name = file.Name;
        if (enabled != name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name;
        var target = file.WithName(enabled ? name.Substring(0, name.Length - suffix.Length) : name + suffix);
        if (target.Exists())
            throw new ModError(Py.Fmt(enabled ? "启用失败，已存在: {0}" : "禁用失败，已存在: {0}", target.Name));
        File.Move(file.Abs(), target.Abs());
        return target.Name;
    }

    public static void DeleteContentFile(Instance instance, string subdir, object filename, object version_id = null)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogManagementPlan.Capability);
        CatalogManagementPlan.Require("delete-content");
        if (subdir is not ("resourcepacks" or "shaderpacks" or "datapacks"))
            throw new ModError(Py.Fmt("非法路径: {0}", subdir));
        string name = Py.S(filename);
        var path = ListContentFiles(instance, subdir, version_id)
            .SingleOrDefault(p => new PPath(p).Name == name);
        ModError InvalidPath() => new ModError(Py.Fmt("非法路径: {0}", filename));
        if (path != null)
        {
            string file = PPath.Abs(path);
            // The catalog can enumerate link entries, including dangling ones.
            if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw InvalidPath();
            File.Delete(file);
            return;
        }

        // Repeated removal of a valid, missing archive is a no-op. Never treat
        // an unlisted existing entry or an unknown instance/version as missing.
        if (filename is not string || !LocalFs.IsDir(instance.path) ||
            (version_id != null && (version_id is not string version ||
                (version.Length != 0 && !instance.InstalledIds().Contains(version)))))
            throw InvalidPath();

        string directory = PPath.Abs(ContentDir(instance, subdir, version_id));
        string candidate;
        try { candidate = SaveSafety.Child(directory, name, checkLink: false); }
        catch (SaveError) { throw InvalidPath(); }
        if (Py.Lower(new PPath(candidate).Suffix) is not (".zip" or ".jar"))
            throw InvalidPath();
        try
        {
            if ((File.GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw InvalidPath();
            File.GetAttributes(candidate);
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw InvalidPath();
    }

    private static string InstalledPackName(Instance instance)
    {
        if (instance.Meta()["modpack"] is not PyDict pack || !Py.Truthy(pack["name"])) return "";
        string name = Py.Str(pack["name"]);
        return Py.Truthy(pack["version"]) ? name + " " + Py.Str(pack["version"]) : name;
    }

    internal static List<object> InstalledModpacks(Instance instance)
    {
        CatalogManagementPlan.Require();
        string name = InstalledPackName(instance);
        return name.Length == 0 ? new List<object>() : new List<object> { name };
    }

    internal static void RemoveModpack(Instance instance, object filename, object purge)
    {
        using var lease = CompositionHost.Current.Acquire(CatalogManagementPlan.Capability);
        CatalogManagementPlan.Require("remove-pack");
        string name = InstalledPackName(instance);
        if (name.Length == 0) throw new InstanceError(I18nCore.Tr("该实例没有已安装整合包"));
        if (Py.Truthy(filename) && Py.S(filename) != name)
            throw new InstanceError(I18nCore.Tr("整合包已变更，请刷新后重试。"));
        if (purge != null && purge is not bool) throw new ValueError("purge_instance must be boolean");
        if (purge is true) instance.Delete();
        else instance.SetMeta("modpack", null);
    }
}
