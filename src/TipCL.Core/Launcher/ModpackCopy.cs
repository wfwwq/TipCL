using System;
using System.IO;

namespace TipCL.Core.Launcher;

// Shared by both launchers: back up existing files before either pack format replaces them.
internal static class ModpackCopy
{
    internal static void Apply(string source, string dest, Instance instance, bool plain = false)
    {
        var root = new PPath(source).Resolve();
        var target = new PPath(dest).Resolve();
        if (target.Equals(root)) return;
        if (target.IsRelativeTo(root)) throw new IOException("整合包输出目录不能位于来源目录内。");

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
        string backups = PPath.Join(instance.path, ".backup", stamp);
        var instanceRoot = new PPath(instance.path).Resolve();
        string relDest = target.IsRelativeTo(instanceRoot) ? target.RelativeTo(instanceRoot).ToString() : target.Name;
        if (relDest.Length != 0 && relDest != ".") backups = PPath.Join(backups, relDest);
        int count = 0;
        Copy(source, true);
        if (count != 0) Utils.log.Info("整合包覆盖了 %d 个已有文件，原文件已备份到 %s", count, backups);

        void Copy(string dir, bool top)
        {
            foreach (string entry in LocalFs.Children(dir))
            {
                var path = new PPath(entry);
                if (plain && top && (path.Name == "versions" || path.Name == "logs" || path.Name == "crash-reports" || path.Name == ".backup")) continue;
                string rel = path.RelativeTo(source).ToString();
                string output = PPath.Join(dest, rel);
                if (LocalFs.IsDir(entry))
                {
                    Directory.CreateDirectory(PPath.Abs(output));
                    if (!SingleRoot.IsSymlink(entry)) Copy(entry, false);
                }
                else if (LocalFs.IsFile(entry))
                {
                    if (LocalFs.IsFile(output))
                    {
                        string old = PPath.Join(backups, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(PPath.Abs(old))!);
                        LocalFs.Copy2(output, old);
                        count++;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(PPath.Abs(output))!);
                    LocalFs.Copy2(entry, output);
                }
            }
        }
    }
}
