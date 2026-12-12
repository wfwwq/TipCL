using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace TipCL.Core.Launcher;

// Read-only snapshots for Java and Bedrock worlds. Do not leave lock files or other
// state on the source. Changed files invalidate the staged copy before publication.
internal static class WorldImportFiles
{
    public static Dictionary<string, (long Length, DateTime Modified)> Snapshot(string root, CancellationToken token)
    {
        var files = new Dictionary<string, (long Length, DateTime Modified)>(LauncherDiscovery.PathComparer);
        var dirs = new Stack<string>();
        dirs.Push(root);
        int visited = 0;
        long remaining = BedrockWorlds.MaxBytes;
        while (dirs.TryPop(out var parent))
        {
            SaveSafety.RejectLink(parent);
            foreach (var path in Directory.EnumerateFileSystemEntries(parent))
            {
                token.ThrowIfCancellationRequested();
                if (++visited > BedrockWorlds.MaxFiles) throw new IOException(I18nCore.Tr("世界文件数量超出限制"));
                SaveSafety.RejectLink(path);
                if (Directory.Exists(path)) dirs.Push(path);
                else
                {
                    var file = new FileInfo(path);
                    if ((remaining -= file.Length) < 0) throw new IOException(I18nCore.Tr("世界大小超出限制"));
                    files.Add(path, (file.Length, file.LastWriteTimeUtc));
                }
            }
        }
        return files;
    }

    public static void Unchanged(string root, Dictionary<string, (long Length, DateTime Modified)> before, CancellationToken token)
    {
        var after = Snapshot(root, token);
        if (after.Count == before.Count && before.All(pair => after.TryGetValue(pair.Key, out var value) && value == pair.Value)) return;
        throw new IOException(I18nCore.Tr("来源世界在复制期间发生变化，请退出游戏后重试"));
    }
}
