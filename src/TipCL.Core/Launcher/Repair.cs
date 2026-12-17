using System;
using System.IO;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static class Repair
{
    public static string RepairVersion(Installer installer, object version_id0)
    {
#if !NETFRAMEWORK
        ExternalInstances.RequireManaged(installer.instance);
#endif
        using var lease = BusinessServices.Hold(InstanceRepairPlan.Capability);
        var plan = InstanceRepairPlan.Current(CompositionHost.Current);
        if (plan.Kind == "rescue") throw new InstallError(I18nCore.Tr("当前修复规则不可用，请在扩展管理中恢复或重新选择。"));
        string id = Py.Strip(Py.S(version_id0));
        if (id.Length == 0) throw new InstallError("请选择要修复的版本");
        string root = installer.instance.VersionsDir();
        string folder = Utils.SafeChildPath(root, Utils.SafeVersionId(id));
        SaveSafety.RejectLink(root);
        SaveSafety.RejectLink(folder);
        SaveSafety.RejectLink(Path.Combine(folder, id + ".json"));
        SaveSafety.RejectLink(Path.Combine(folder, id + ".jar"));
        if (installer.instance.VersionJson(id) is not PyDict json || json.Count == 0)
            throw new InstallError("版本 " + id + " 未安装");
        if (installer.cancel()) throw new TaskCancelled();
        installer._note("修复 " + id + "：校验并补全缺失文件", 0L, 1L);
        if (plan.Client != "installer" && !LocalClient(installer, json, id, folder, plan.Limit) && plan.Client == "requireLocal")
            throw new InstallError(I18nCore.Tr("找不到校验通过的本地客户端，请切换修复规则后重试。"));
        if (installer.cancel()) throw new TaskCancelled();
        installer._install_json(id, json);
        return "已修复 " + id;
    }

    // A sibling JAR is only a cache candidate. Trust the target's exact expected length and digest,
    // never the extension or the sibling's metadata. Never replace an existing file.
    private static bool LocalClient(Installer installer, PyDict json, string id, string folder, int limit)
    {
        if (Py.Truthy(json.Get("jar")) || Py.Truthy(json.Get("inheritsFrom")) ||
            json.Get("downloads") is not PyDict downloads || downloads.Get("client") is not PyDict client ||
            client.Get("url") is not string url || string.IsNullOrWhiteSpace(url) ||
            client.Get("sha1") is not string sha || sha.Length != 40 || !sha.All(Uri.IsHexDigit) ||
            client.Get("size") is not long size || size < 1 || size > 512L * 1024 * 1024) return false;

        string dest = Path.Combine(folder, id + ".jar");
        lock (Downloader.PathLock(dest))
        {
            if (File.Exists(dest)) return Utils.FileMatches(dest, sha, size);
            string root = installer.instance.VersionsDir();
            foreach (string sibling in Directory.EnumerateDirectories(root).Where(dir => dir != folder).Take(limit))
            {
                if (installer.cancel()) throw new TaskCancelled();
                string name = Path.GetFileName(sibling);
                if (name.StartsWith(".", StringComparison.Ordinal) ||
                    (File.GetAttributes(sibling) & FileAttributes.ReparsePoint) != 0) continue;
                string candidate = Path.Combine(sibling, name + ".jar");
                if (!File.Exists(candidate) || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0 ||
                    !Utils.FileMatches(candidate, sha, size)) continue;
                string temp = dest + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    File.Copy(candidate, temp);
                    if (!Utils.FileMatches(temp, sha, size)) continue;
                    if (installer.cancel()) throw new TaskCancelled();
                    File.Move(temp, dest);
                    installer._note(I18nCore.Tr("已复用校验通过的本地客户端"), 1L, 1L);
                    return true;
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
            }
        }
        return false;
    }
}
