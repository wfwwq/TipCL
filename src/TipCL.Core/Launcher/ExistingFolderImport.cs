using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace TipCL.Core.Launcher;

// Importing a local game folder creates a new child. It is not an in-place migration
// of the official launcher and must never copy accounts or overwrite another instance.
internal static class ExistingFolderImport
{
    // The task's cancel request and the irreversible publication must agree which won.
    // Do not unlock cancellation after this point: a later shared-cache error is a
    // partial import, not a cancellation, and the complete local child is visible.
    internal sealed class PublicationGate
    {
        private readonly object sync = new();
        private bool publishing;

        internal bool TryCancel(Action cancel)
        {
            lock (sync)
            {
                if (publishing) return false;
                cancel();
                return true;
            }
        }

        internal void Begin(CancellationToken token)
        {
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                publishing = true;
            }
        }
    }

    internal static int Install(string source, string name, CancellationToken token,
        Action? readyToPublish = null, PublicationGate? publication = null)
    {
        source = Path.GetFullPath(source);
        string root = Path.GetFullPath(Instances.RootDir());
        string target = Path.Combine(root, name);
        void Recheck()
        {
            if (!string.Equals(Path.GetFullPath(Instances.RootDir()), root, SaveSafety.PathComparison)
                || Instances.UniqueInstanceName(name) != name || name == Instances.RootName())
                throw new InstanceError(I18nCore.Tr("目标实例已变更，请重新确认。"));
        }
        Recheck();
        SaveSafety.RejectLink(source);
        string stage = Path.Combine(root, ".tipcl-folder-" + Guid.NewGuid().ToString("N"));
        string content = Path.Combine(stage, "content");
        if (SaveSafety.Inside(source, stage)) throw new InstanceError(I18nCore.Tr("来源与目标目录相同或互相包含，无需重复导入"));
        bool libraries = Py.Truthy(Config.CONFIG.Get("shared_libraries")), assets = Py.Truthy(Config.CONFIG.Get("shared_assets"));
        byte[] buffer = new byte[81920], comparison = new byte[81920];
        var shared = new List<(string Local, string CacheRoot, string Relative)>();
        try
        {
            token.ThrowIfCancellationRequested();
            var instance = new Instance("") { name = name, path = content, is_root = false };
            // Until a shared copy has completed, a newly committed instance still has
            // a complete local set. No shared file or previously selected game is
            // changed by a cancellation or failure during staging.
            instance.Create(PyDict.Of("private_client", libraries || assets));
            string versions = Checked(source, "versions");
            var ids = OfficialMigrate.ScanVersions(source).Cast<string>().ToArray();
            if (ids.Length == 0) throw new InstanceError(I18nCore.Tr("这个文件夹的 versions 里没有可用的版本（需要 versions/<版本名>/<版本名>.json）"));
            foreach (string id in ids)
            {
                string folder = Checked(versions, id);
                string json = id + ".json", jar = id + ".jar";
                string relative = Path.Combine("versions", id, json);
                Copy(Checked(folder, json), Path.Combine(content, relative), token, buffer);
                if (!(Utils.ReadJson(Path.Combine(content, relative)) is PyDict spec)
                    || (spec.Get("inheritsFrom") is object parent && (!(parent is string p) || !ids.Contains(p))))
                    throw new InvalidDataException(I18nCore.Tr("版本定义或父版本无效。"));
                string sourceJar = Checked(folder, jar);
                if (File.Exists(sourceJar)) Copy(sourceJar, Path.Combine(content, "versions", id, jar), token, buffer);
            }
            foreach (string relative in ids.SelectMany(id => OfficialMigrate._library_relpaths(content, id)).Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                string from = Checked(Checked(source, "libraries"), relative);
                if (File.Exists(from)) Stage("libraries", relative, from, libraries, Config.CONFIG.LibrariesDir(content));
            }
            string assetRoot = Checked(source, "assets");
            if (Directory.Exists(assetRoot))
                foreach (string file in SaveSafety.Files(assetRoot, _ => token.ThrowIfCancellationRequested()))
                    Stage("assets", file.Substring(assetRoot.Length + 1), file, assets, Config.CONFIG.AssetsDir(content));

            instance.SetMeta("mc_version", ids[ids.Length - 1]);
            Recheck();
            if (libraries != Py.Truthy(Config.CONFIG.Get("shared_libraries")) || assets != Py.Truthy(Config.CONFIG.Get("shared_assets")))
                throw new InstanceError(I18nCore.Tr("共享设置已变化，请重新确认。"));
            readyToPublish?.Invoke();
            if (publication is null) token.ThrowIfCancellationRequested();
            else publication.Begin(token);
            Directory.Move(content, target); // publication: the complete new child is now visible
            if (shared.Count > 0)
            {
                try
                {
                    foreach (var item in shared)
                        AddShared(Checked(target, item.Local), Checked(item.CacheRoot, item.Relative), buffer, comparison);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new IOException(I18nCore.Tr("新实例已保留完整的本地副本，共享缓存未完成；默认实例未更改。"), e);
                }
            }
            if (libraries || assets)
            {
                var published = new Instance(name);
                published.SetMeta("private_client", false);
            }
            return ids.Length;
        }
        finally { if (Directory.Exists(stage)) Utils.RemoveTree(stage); }

        void Stage(string category, string relative, string from, bool share, string cache)
        {
            string rel = Path.Combine(category, relative.Replace('/', Path.DirectorySeparatorChar));
            string to = Checked(content, rel);
            Copy(from, to, token, buffer);
            if (!share) return;
            string dst = Checked(cache, relative);
            if (File.Exists(dst) && !Same(to, dst, token, buffer, comparison))
                throw new IOException(I18nCore.Tr("共享缓存中已有不同内容；未覆盖，请先检查。"));
            shared.Add((rel, cache, relative));
        }
    }

    // Keep every path component rooted in the selected tree; never follow a file
    // or a directory link supplied by the imported folder.
    private static string Checked(string root, string relative)
    {
        SaveSafety.RejectLink(root);
        string path = root;
        foreach (string part in relative.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == "." || part == ".." || part.Contains(":") || Path.IsPathRooted(part))
                throw new InvalidDataException(I18nCore.Tr("无效的游戏文件路径。"));
            path = Path.Combine(path, part);
            SaveSafety.RejectLink(path);
        }
        return path;
    }

    private static void Copy(string from, string to, CancellationToken token, byte[] buffer)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var input = File.OpenRead(from);
        using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            output.Write(buffer, 0, count);
        }
    }

    private static bool Same(string first, string second, CancellationToken token, byte[] left, byte[] right)
    {
        using var a = File.OpenRead(first); using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        int size;
        while ((size = a.Read(left, 0, left.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            int filled = 0;
            while (filled < size) { int count = b.Read(right, filled, size - filled); if (count == 0) return false; filled += count; }
            for (int i = 0; i < size; i++) if (left[i] != right[i]) return false;
        }
        return true;
    }

    // Only add missing cache files after publication. A competing writer wins if it
    // supplied the same contents; never replace or roll back somebody else's file.
    private static void AddShared(string from, string to, byte[] buffer, byte[] comparison)
    {
        if (File.Exists(to) && Same(from, to, CancellationToken.None, buffer, comparison)) return;
        string part = to + ".tipcl-" + Guid.NewGuid().ToString("N");
        try
        {
            Copy(from, part, CancellationToken.None, buffer);
            try { File.Move(part, to); }
            catch (IOException) when (File.Exists(to) && Same(from, to, CancellationToken.None, buffer, comparison)) { }
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }
}
