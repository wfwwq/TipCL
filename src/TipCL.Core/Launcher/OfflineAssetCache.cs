using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher;

internal static class OfflineAssetCache
{
    // A full-client import can retain the pinned index but intentionally omit its URL.
    // Never guess a replacement source or report a successful repair with an unusable cache.
    internal static void Restore(Installer installer, PyDict index, string assets)
    {
        try
        {
            SaveSafety.RejectLink(assets);
            string id = Py.Str(index.Req("id"));
            string indexPath = SaveSafety.Child(SaveSafety.Child(assets, "indexes"), id + ".json");
            if (index.Get("sha1") is not string expected || !Sha1(expected) ||
                !Utils.FileMatches(indexPath, expected, index.Get("size")) ||
                Utils.ReadJson(indexPath) is not PyDict document ||
                document.Get("objects") is not PyDict objects || objects.Count == 0)
                throw Unavailable();

            string objectsRoot = SaveSafety.Child(assets, "objects");
            var views = new List<string>();
            if (Py.Truthy(document.Get("virtual")))
                views.Add(SaveSafety.Child(SaveSafety.Child(assets, "virtual"), id));
            if (Py.Truthy(document.Get("map_to_resources")))
            {
                SaveSafety.RejectLink(installer.instance.path);
                views.Add(SaveSafety.Child(installer.instance.path, "resources"));
            }
            var copies = new List<(string Source, string Destination, string Digest)>();
            foreach (var entry in objects)
            {
                if (installer.cancel()) throw new TaskCancelled();
                if (entry.Value is not PyDict file || file.Get("hash") is not string digest || !Sha1(digest))
                    throw Unavailable();
                string source = SaveSafety.Child(SaveSafety.Child(objectsRoot, digest.Substring(0, 2)), digest);
                if (!Utils.FileMatches(source, digest, file.Get("size"))) throw Unavailable();
                foreach (string view in views)
                {
                    string destination = view;
                    foreach (string segment in entry.Key.Split('/'))
                        destination = SaveSafety.Child(destination, segment);
                    copies.Add((source, destination, digest));
                }
            }

            // Verify the entire cache before restoring either legacy view.
            foreach (var item in copies)
            {
                if (installer.cancel()) throw new TaskCancelled();
                if (Utils.FileMatches(item.Destination, item.Digest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                Installer.CopyFile2(item.Source, item.Destination);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SaveError or UnicodeDecodeError)
        {
            throw Unavailable();
        }
    }

    private static bool Sha1(string digest) => digest.Length == 40 && digest.All(Uri.IsHexDigit);

    private static InstallError Unavailable() =>
        new InstallError(I18nCore.Tr("无法离线修复游戏资源：本地资源索引或资源文件缺失、损坏，且没有下载地址。"));
}
