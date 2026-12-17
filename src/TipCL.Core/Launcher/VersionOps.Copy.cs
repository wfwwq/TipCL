using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class VersionOps
{
    public static string CopyVersion(Instance instance, object old_id, object new_id0)
    {
#if !NETFRAMEWORK
        ExternalInstances.RequireManaged(instance);
#endif
        using var lease = BusinessServices.Hold(InstanceCopyPlan.Capability);
        var plan = InstanceCopyPlan.Current(CompositionHost.Current);
        plan.RequireAvailable();
        string oldId = _checked_id(old_id);
        string newId = _checked_id(SanitizeId(new_id0));
        string root = instance.VersionsDir();
        string source = _vdir(instance, oldId);
        string target = Utils.SafeChildPath(root, newId);
        SaveSafety.RejectLink(root);
        SaveSafety.RejectLink(source);
        SaveSafety.RejectLink(target);
        SaveSafety.RejectLink(Path.Combine(source, oldId + ".json"));
        if (instance.VersionJson(oldId) is not PyDict)
            throw new VersionOpError(I18nCore.Tr("版本文件无效，无法复制。"));
        if (LocalFs.Exists(target)) throw new VersionOpError(Py.Fmt("已存在版本 {0}", newId));

        string staging = Path.Combine(root, ".copy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            CopyContents(source, staging, instance, plan);
            _rewrite_ids(staging, oldId, newId);
            if (Utils.ReadJson(Path.Combine(staging, newId + ".json")) is not PyDict copied || Py.S(copied.Get("id")) != newId)
                throw new VersionOpError(I18nCore.Tr("版本文件无效，无法复制。"));
            Directory.Move(staging, target);
            return newId;
        }
        finally
        {
            if (Directory.Exists(staging)) Utils.RemoveTree(staging);
        }
    }

    /// <summary>Copy only regular children. The launcher recreates managed isolation links at launch.</summary>
    internal static void CopyContents(string source, string target, Instance? instance = null, InstanceCopyPlan? plan = null, bool savesRoot = false)
    {
        string? saves = instance != null ? Path.Combine(source, "saves") : savesRoot ? source : null;
        var pending = new Stack<(string Input, string Output)>();
        pending.Push((source, target));
        while (pending.Count > 0)
        {
            var (input, output) = pending.Pop();
            SaveSafety.RejectLink(input);
            SaveSafety.RejectLink(output);
            Directory.CreateDirectory(output);
            foreach (string child in Directory.EnumerateFileSystemEntries(input))
            {
                string name = Path.GetFileName(child);
                bool directory = Directory.Exists(child);
                if (instance != null && input == source && directory)
                {
                    if (plan != null && !plan.IncludeFolder(name)) continue;
                    if ((VersionSettings.SHARED_LINKS.Contains(name) || name == "saves" || name == "screenshots") &&
                        (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0 &&
                        string.Equals(WorldLocks.Key(child), WorldLocks.Key(Path.Combine(instance.path, name)), SaveSafety.PathComparison))
                        continue;
                }
                SaveSafety.RejectLink(child);
                string dest = Path.Combine(output, name);
                if (directory && string.Equals(input, saves, SaveSafety.PathComparison) && SaveManager.LooksLikeWorld(child))
                    SaveManager.StageClonedWorld(child, dest);
                else if (directory) pending.Push((child, dest));
                else File.Copy(child, dest);
            }
        }
    }
}
