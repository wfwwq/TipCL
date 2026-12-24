using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Launcher;

public static partial class VersionSettings
{
    // The dedicated isolation menu can explicitly request a repair of the current
    // layout and can seed a newly private mods folder. Never seed an unrelated edit.
    public static PyDict SaveIsolationChoice(Instance instance, object version_id, object mode, bool seed, bool gameRunning)
    {
#if !NETFRAMEWORK
        ExternalInstances.RequireManaged(instance);
#endif
        if (!IsIsoLabel(mode)) throw new ValueError(Py.Fmt("未知的隔离模式: {0!r}", mode));
        return SaveEditedCore(instance, version_id, PyDict.Of("isolation", mode), gameRunning, true, seed);
    }

    // Changing the effective layout is a single operation. Prepare the new JSON first;
    // readers using the settings lock only see its publication after every folder is ready.
    public static PyDict SaveEdited(Instance instance, object version_id, object data, bool gameRunning)
        => SaveEditedCore(instance, version_id, data, gameRunning, false, false);

    private static PyDict SaveEditedCore(Instance instance, object version_id, object data, bool gameRunning,
        bool explicitLayout, bool seed)
    {
        if (!(data is PyDict edit) || !edit.ContainsKey("isolation")) return Save(instance, version_id, data);
        string path = _file(instance, version_id);
        lock (Utils.JsonFileLock(path))
        {
            var previous = Load(instance, version_id);
            object request = edit.Get("isolation");
            string mode = Py.S(ResolveIsolation(instance, IsIsoLabel(request) ? request : null));
            if (!explicitLayout && Py.Eq(previous.Get("isolation"), mode)) return Save(instance, version_id, data);
            if (gameRunning) throw new IOException(I18nCore.Tr("游戏运行中，请先退出游戏"));
            string game = GameDir(instance, version_id, PyDict.Of("isolation", mode));
            foreach (string dir in new[] { GameDir(instance, version_id, previous), game }.Distinct())
            {
                string saves = Path.Combine(dir, "saves");
                if (!Directory.Exists(saves)) continue;
                foreach (string world in Directory.EnumerateDirectories(saves))
                    if (File.Exists(Path.Combine(world, Sync.WorldSessionLock.LockFile))) SaveManager.EnsureNotLocked(world);
            }
            string parent = Utils.EnsureDir(Path.GetDirectoryName(path));
            string staged = Utils.MkStemp(".tipcl-isolation-", ".tmp", parent);
            try
            {
                var result = SaveTo(instance, version_id, data, settings =>
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(PyJson.Dumps(settings, 2, ensureAscii: false));
                    using var file = new FileStream(staged, FileMode.Truncate, FileAccess.Write, FileShare.None);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                });
                ApplyEditedLayout(game, instance.path, mode, () =>
                {
                    if (File.Exists(path)) File.Replace(staged, path, null);
                    else File.Move(staged, path);
                });
                if (seed && IsIsolated(result) && !IsIsolated(previous))
                    _seed_from_shared(instance, Py.Str(version_id));
                return result;
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
    }

    // Only empty directories and verified launcher links may be moved. Keep the original
    // entries (including Windows junctions) until publication, so undo never has to
    // recreate a link or recursively remove files another process wrote in the meantime.
    internal static void ApplyEditedLayout(string game, string instanceDir, string mode, Action publish)
    {
        var changes = new List<(string Path, string Held, string Shared)>();
        try
        {
            if (mode != ISOLATION_NONE)
            foreach (string name in SHARED_LINKS.Concat(SAVES_LINKS).Concat(new[] { "screenshots" }).Distinct())
            {
                string local = Path.Combine(game, name), shared = Path.GetFullPath(Path.Combine(instanceDir, name));
                bool share = mode == ISOLATION_SAVES ? SHARED_LINKS.Contains(name)
                    : mode == ISOLATION_MODS && (name == "saves" || name == "resourcepacks" || name == "shaderpacks" || name == "screenshots");
                bool linked = SingleRoot.IsLink(local);
                bool makePrivate = mode == ISOLATION_ALL ? linked || (name != "downloads" && name != "screenshots")
                    : mode == ISOLATION_MODS ? name == "mods" || name == "config" : name == "saves";
                if (!share && !makePrivate) continue;
                if (linked && (share || !PointsToSharedDirectory(local, shared))) continue;
                if (File.Exists(local)) throw new IOException("隔离目录已被文件占用: " + local);
                bool exists = Directory.Exists(local);
                if (!linked && exists && (!share || Directory.EnumerateFileSystemEntries(local).Any())) continue;

                string held = null;
                if (exists || linked)
                {
                    held = Path.Combine(game, ".tipcl-isolation-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(local, held);
                }
                changes.Add((local, held, shared));
                if (share)
                {
                    CreateSharedLink(local, shared);
                    if (!PointsToSharedDirectory(local, shared)) throw new IOException("无法创建共享目录链接: " + local);
                }
                else Directory.CreateDirectory(local);
            }
            publish();
        }
        catch (Exception error)
        {
            var failures = new List<Exception> { error };
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                var change = changes[i];
                try
                {
                    if (SingleRoot.IsLink(change.Path) && !PointsToSharedDirectory(change.Path, change.Shared))
                        throw new IOException("目录链接已改变");
                    if (File.Exists(change.Path)) throw new IOException("目录位置已被文件占用");
                    if (Directory.Exists(change.Path) || SingleRoot.IsLink(change.Path)) Directory.Delete(change.Path, false);
                    if (change.Held != null) Directory.Move(change.Held, change.Path);
                }
                catch (Exception undo)
                {
                    failures.Add(new IOException("未能恢复隔离目录: " + change.Path +
                        (change.Held == null ? "" : "；原目录保留于: " + change.Held), undo));
                }
            }
            if (failures.Count > 1) throw new AggregateException(failures);
            throw;
        }
        foreach (var change in changes)
        {
            if (change.Held == null) continue;
            try { Directory.Delete(change.Held, false); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            { Utils.log.Warning("旧隔离目录保留于 %s: %s", change.Held, e.Message); } // i18n:ignore(日志)
        }
    }
}
