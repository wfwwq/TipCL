using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static class Worlds
{
    public static List<object> SearchWorlds(DownloadManager dm, object query, PyDict extra = null)
    {
        extra = new PyDict(extra ?? new PyDict());
        extra["kind"] = "world";
        return CatalogFiles.SearchProjects(dm, "world", query, Py.Or(extra["source"], "CurseForge"), extra);
    }

    public static string SavesRoot(Instance instance, object version_id = null)
    {
        return SavesRoot(instance, version_id, out _);
    }

    internal static void RequireAvailableVersion(Instance instance, object version_id)
    {
        if (Py.Truthy(version_id)
#if !NETFRAMEWORK
            && !instance.IsExternal
#endif
        )
        {
            string versions = instance.VersionsDir();
            SaveSafety.RejectLink(versions);
            string version = Utils.SafeChildPath(versions, Utils.SafeVersionId(version_id));
            SaveSafety.RejectLink(version);
            // A missing isolated version must never fall back to the shared world with the same name.
            if (!Directory.Exists(version)) throw new SaveError(I18nCore.Tr("存档目录已变更，请刷新后重试。"));
        }
    }

    internal static string SavesRoot(Instance instance, object version_id, out string game)
    {
        RequireAvailableVersion(instance, version_id);
        game = Saves._game_dir(instance, version_id);
        SaveSafety.RejectLink(game);
        string root = Path.Combine(game, "saves");
        // Only the launcher's known mods-only isolation link may redirect writes.
        if (Py.Truthy(version_id) && SingleRoot.IsSymlink(root))
        {
            string shared = Path.Combine(instance.path, "saves");
            if (Py.Eq(VersionSettings.Load(instance, version_id)["isolation"], "mods") &&
                string.Equals(WorldLocks.Key(root), WorldLocks.Key(shared), SaveSafety.PathComparison))
                root = shared;
        }
        SaveSafety.RejectLink(root);
        return root;
    }

    // Freeze the explicit selection before a desktop queues its worker. Empty version
    // denotes the shared saves directory, not a request to use the current UI selection.
    public sealed class Selection
    {
        public string Root { get; }
        internal PyDict Extra { get; }
        internal WorldImportPlan Plan { get; }
        public Selection(Instance instance, PyDict extra, object version = null)
        {
            Extra = new PyDict(extra ?? new PyDict());
            Root = SavesRoot(instance, version ?? Py.S(Extra["version"]));
            Plan = WorldImportPlan.Current(CompositionHost.Current);
        }
    }

    public static PyDict InstallWorld(DownloadManager dm, PyDict extra, Instance instance,
        Action<string, long, long> on_progress = null, object version_id = null)
        => InstallWorld(dm, new Selection(instance, extra, version_id), on_progress);

    public static PyDict InstallWorld(DownloadManager dm, Selection selected, Action<string, long, long> on_progress = null)
    {
        using var lease = BusinessServices.Hold(WorldImportPlan.Capability);
        var plan = WorldImportPlan.Current(CompositionHost.Current);
        plan.RequireAvailable();
        if (!ReferenceEquals(plan, selected.Plan))
            throw new WorldError(I18nCore.Tr("存档导入规则已变更，请重新确认。"));
        string root = selected.Root;
        var extra = selected.Extra;
        bool Cancelled() => dm != null && (dm.cancel() || dm.Token.IsCancellationRequested);
        if (Cancelled()) throw new TaskCancelled();
        PyDict Import(string path)
        {
            try
            {
                string target = SaveManager.ImportWorld(path, root, plan, true, on_progress, Cancelled);
                return PyDict.Of("files", Py.L(Path.GetFileName(target)), "source", Directory.Exists(path) ? "directory" : "zip");
            }
            catch (InvalidDataException ex) { throw new WorldError(ex.Message); }
        }
        if (Py.Truthy(extra["path"])) return Import(Py.Str(extra["path"]));

        string filename;
        var urls = new List<object>();
        if (Py.Truthy(extra["url"]))
        {
            string address = Py.Str(extra["url"]);
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new WorldError(I18nCore.Tr("世界下载地址无效"));
            urls.Add(address);
            filename = Uri.UnescapeDataString(uri.AbsolutePath.Split('/').Last());
            if (filename.Length == 0) filename = "world.zip";
        }
        else
        {
            object id = extra["id"];
            if (!Py.Truthy(id)) throw new WorldError(I18nCore.Tr("缺少 CurseForge 世界项目 id"));
            object fileId = Py.Or(extra["file_id"], extra["version_id"]);
            object mc = Py.Or(extra["game_version"], extra["mc_version"]);
            var files = Mods.CfFiles(dm, id, null, !Py.Truthy(fileId) && Py.Truthy(mc) ? mc : null, null, 50L);
            object file = Py.Truthy(fileId)
                ? files.FirstOrDefault(f => Py.Str(Mods.Gt(f, "id")) == Py.Str(fileId))
                    ?? throw new WorldError(I18nCore.Tr("找不到指定世界文件"))
                : files.FirstOrDefault() ?? throw new WorldError(I18nCore.Tr("该世界没有可下载文件"));
            filename = Py.Str(Py.Or(Mods.Gt(file, "fileName"), "world-" + Py.Str(id) + ".zip"));
            if (Py.Truthy(Mods.Gt(file, "downloadUrl"))) urls.Add(Mods.Gt(file, "downloadUrl"));
            urls.AddRange(Mods.CfModDownloadUrls(id, Mods.Gt(file, "id"), filename));
        }

        // Two unrelated projects can have the same filename. Never reuse an unverified file
        // (or let a remote filename select an existing local path).
        string cache = Path.Combine(Utils.ROOT, "cache");
        SaveSafety.RejectLink(cache);
        string staging = Path.Combine(cache, ".world-" + Guid.NewGuid().ToString("N"));
        string dest = SaveSafety.Child(staging, filename);
        Directory.CreateDirectory(staging);
        try
        {
            Exception? error = null;
            foreach (object url in urls)
            {
                if (Cancelled()) throw new TaskCancelled();
                on_progress?.Invoke(I18nCore.Tr("下载世界") + " " + filename, 0L, 1L);
                try { dm.Download(url, dest, null, null, force: true, 900L); }
                catch (Exception ex) when (ex is not (TaskCancelled or OperationCanceledException))
                {
                    if (Cancelled()) throw new TaskCancelled();
                    error = ex;
                    continue;
                }
                return Import(dest);
            }
            throw new WorldError(I18nCore.Tr("下载世界失败") + (error == null ? "" : ": " + Py.ExcStr(error)));
        }
        finally { Utils.RemoveTree(staging); }
    }
}
