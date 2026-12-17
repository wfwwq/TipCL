// AI-perf-saves:存档回滚的「先备份当前状态再回滚」封装(复用 Saves 的 BackupSave / RestoreBackup)。
// i18n:ignore-file —— 本文件的中文只在异常信息里(与 Saves.cs 同口径),由工具结果交给模型转述。
//
// Saves.RestoreBackup 在覆盖前持锁自动备份；此封装提供纯读计划及恢复为副本时的附加备份。
// 旧实现覆盖时只把旧存档挪到临时目录、成功后删掉——
// 也就是说直接调它覆盖回滚,回滚前的那份存档就没了。界面(SavesDialog)与 AI 工具都应该先把当前
// 同名存档打一份 zip,这里把两步收成一个入口,并把「会落到哪个目录」提前算好(确认卡预览与检查点
// 要在执行前就知道目标路径,算法必须与执行时一致,所以执行时把算好的名字显式传给 RestoreBackup)。
using System;
using System.IO;
using System.Text;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>存档回滚计划与带安全备份的回滚。</summary>
public static class SaveBackups
{
    // Advisory UI state only; execution rechecks policy under a lease.
    public static bool AllowsOverwrite => RestorePlan.Current(CompositionHost.Current).AllowsOverwrite;
    // One snapshot for both the checkbox's enabled state and its initial value.
    public static (bool Allowed, bool Suggested) OverwriteOptions => RestorePlan.Current(CompositionHost.Current).OverwriteOptions;

    internal static string Destination(string saves, string world, bool overwrite, RestorePlan policy)
    {
        policy.CheckChoice(overwrite);
        string candidate = SaveSafety.Child(saves, world);
        if (!overwrite)
            for (int n = 1; LocalFs.Exists(candidate); n++)
                candidate = SaveSafety.Child(saves, world + policy.CopySuffix(n));
        return candidate;
    }

    /// <summary>
    /// 算出这次回滚会做什么(纯读,不改盘):
    /// <c>{backup, backup_path, backup_exists, world, current_path, current_exists, target, target_path,
    /// overwrite, will_backup_current}</c>。
    /// world = 备份文件名去掉时间戳(与 Saves.ListBackups 的 save 字段同算法);
    /// overwrite=false 且同名存档已存在时目标改成「world-还原」「world-还原2」…(与 RestoreBackup 同算法)。
    /// </summary>
    public static PyDict PlanRestore(Instance instance, string backupName, object? version, bool overwrite) =>
        PlanRestore(instance, backupName, version, overwrite, RestorePlan.Current(CompositionHost.Current));

    private static PyDict PlanRestore(Instance instance, string backupName, object? version, bool overwrite, RestorePlan policy)
    {
        string saves = Worlds.SavesRoot(instance, version, out var game);
        string backups = PPath.Join(game, Saves.BACKUP_DIR_NAME);
        SaveSafety.RejectLink(backups);
        string backupPath = SaveSafety.Child(backups, backupName ?? "");
        string world = Saves.StripStamp(new PPath(backupPath).Stem);
        string current = SaveSafety.Child(saves, world);
        bool currentExists = LocalFs.Exists(current);
        string targetPath = Destination(saves, world, overwrite, policy);
        string target = Path.GetFileName(targetPath);
        return PyDict.Of(
            "backup", new PPath(backupPath).Name,
            "backup_path", backupPath,
            "backup_exists", LocalFs.IsFile(backupPath),
            "world", world,
            "current_path", current,
            "current_exists", currentExists && LocalFs.IsDir(current),
            "target", target,
            "target_path", targetPath,
            "overwrite", overwrite,
            "will_backup_current", currentExists && LocalFs.IsDir(current));
    }

    // Bind confirmation to the actual paths without adding a private absolute path to the
    // tool arguments. A supplied fingerprint can only veto a change, never choose a target.
    private static string Selection(PyDict plan)
    {
        string key = Py.S(plan.Get("backup_path")) + "\0" + Py.S(plan.Get("target_path")) + "\0"
            + Py.Truthy(plan.Get("overwrite")) + "\0" + Py.Truthy(plan.Get("current_exists"));
        return VerifiedPack.Hash(Encoding.UTF8.GetBytes(key));
    }

    internal static PyDict ReviewRestore(Instance instance, PyDict args, object? version)
    {
        var plan = PlanRestore(instance, Py.S(args.Get("backup_name")), version, Py.Truthy(args.Get("overwrite")));
        args["_restore_selection"] = Selection(plan);
        return plan;
    }

    /// <summary>
    /// 先备份、再回滚:同名存档存在时**一律**先用 <see cref="Saves.BackupSave"/> 打一份 zip(覆盖与否都打 ——
    /// 回滚前留一份当前状态是硬规矩,不赌「这次不覆盖所以不用备」),备份失败就不回滚;
    /// 然后把 <see cref="PlanRestore"/> 算出的目标名显式交给 <see cref="Saves.RestoreBackup"/>。
    /// 返回 <c>{name, path, from, overwrite, safety_backup, safety_backup_path}</c>(safety_backup 为空 = 当时没有同名存档)。
    /// </summary>
    public static PyDict RestoreWithSafetyBackup(Instance instance, string backupName, object? version, bool overwrite,
        Action<string, long, long>? onProgress = null) =>
        RestoreReviewed(instance, backupName, version, overwrite, null, onProgress);

    public static PyDict RestoreConfirmedClassic(Instance instance, string backupName, object? version, bool overwrite,
        (string Saves, string Archive) shown) =>
        RestoreReviewed(instance, backupName, version, overwrite, null, confirmedScope: shown);

    internal static PyDict RestoreReviewed(Instance instance, string backupName, object? version, bool overwrite,
        PyDict? args, Action<string, long, long>? onProgress = null, (string Saves, string Archive)? confirmedScope = null)
    {
        using var lease = BusinessServices.Hold(RestorePlan.Capability);
        var policy = RestorePlan.Current(CompositionHost.Current);
        PyDict plan = PlanRestore(instance, backupName, version, overwrite, policy);
        if (args?.Get("_restore_selection") is string reviewed && reviewed != Selection(plan))
            throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
        if (!Py.Truthy(plan.Get("backup_exists")))
        {
            throw new SaveError(Py.Fmt("备份不存在: {0}", backupName));
        }
        return Saves.RestoreCore(instance, backupName, version, plan.Get("target"), overwrite, onProgress, policy, plan, confirmedScope);
    }
}
