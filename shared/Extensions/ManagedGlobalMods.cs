using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class GlobalMods
{
    private static readonly object Gate = new();
    private const string Disabled = ".disabled";

    public static string Root()
    {
        string root = Py.SS(Config.CONFIG.Get("global_mods_dir"));
        return root.Length == 0 ? PPath.Join(Utils.ROOT, "shared", "mods") : PPath.Norm(root);
    }

    internal static string OpenFolder()
    {
        using var lease = CompositionHost.Current.Acquire(GlobalModPlan.Capability);
        GlobalModPlan.Require("open");
        string path = Root();
        Utils.EnsureDir(path);
        Crash.ShellOpen(path);
        return path;
    }

    private static bool Jar(string name) => name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
    private static bool DisabledJar(string name) => name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);

    public static List<object> ListEntries()
    {
        var plan = GlobalModPlan.Require();
        var rows = new List<object>();
        lock (Gate)
        {
            foreach (string path in LocalFs.SortedChildren(Root()))
            {
                string name = Path.GetFileName(path);
                if ((!Jar(name) && !DisabledJar(name)) || !LocalFs.IsFile(path) || IsSymlink(Utils.AbsPath(path))) continue;
                rows.Add(PyDict.Of("filename", name, "enabled", Jar(name), "bytes", LocalFs.Size(path)));
            }
        }
        return plan.Present(rows);
    }

    public static string SetEnabled(object filename, object enabled)
    {
        if (enabled is not bool on) throw new ValueError("enabled must be boolean");
        using var lease = CompositionHost.Current.Acquire(GlobalModPlan.Capability);
        GlobalModPlan.Require(on ? "enable" : "disable");
        lock (Gate)
        {
            string path = Utils.AbsPath(Mods._mod_file_at(Root(), filename));
            string name = Path.GetFileName(path);
            if ((!Jar(name) && !DisabledJar(name)) || IsSymlink(path))
                throw new ModError(Py.Fmt("非法模组路径: {0}", filename));
            if (!File.Exists(path)) throw new FileNotFoundError(name);
            if (on == Jar(name)) return name;
            string target = on ? path.Substring(0, path.Length - Disabled.Length) : path + Disabled;
            if (File.Exists(target) || Directory.Exists(target) || IsSymlink(target))
                throw new OSError(Py.Fmt(on ? "启用失败，已存在: {0}" : "禁用失败，已存在: {0}", Path.GetFileName(target)));
            File.Move(path, target);
            return Path.GetFileName(target);
        }
    }

    private static bool IsSymlink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public static bool _link_file(string dest, string src)
    {
        dest = Utils.AbsPath(dest);
        src = Utils.AbsPath(src);
        if (File.Exists(dest) || Directory.Exists(dest) || IsSymlink(dest)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (TryLink(dest, src)) return true;

        string temp = dest + ".tipcl-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(src, temp);
            File.Move(temp, dest);
            return true;
        }
        finally { File.Delete(temp); }
    }

    private static string HashPath(string path) => VerifiedPack.Hash(Encoding.UTF8.GetBytes(WorldLocks.Key(path)));

    // A receipt lives with the launcher, never inside the downloaded instance. Its keys cannot
    // supply paths: only real top-level JARs in the host-selected directory are considered.
    private static string CopyStamp(string path)
    {
        var file = new FileInfo(path);
        return "copy:" + file.LastWriteTimeUtc.Ticks + ":" + file.Length + ":";
    }

    private static string Proof(string path) => IsSymlink(path)
        ? "link:" + HashPath(path) : CopyStamp(path) + Utils.Sha256File(path);

    private static List<string> LocalEntries(string directory) => LocalFs.SortedChildren(directory)
        .Where(p => File.Exists(p) && (Jar(p) || DisabledJar(p))).ToList();

    internal static List<string> Preview(string directory, bool managed)
    {
        if (!managed) return LocalEntries(directory);
        var host = CompositionHost.Current;
        lock (Gate)
        {
            return Reconcile(Utils.AbsPath(directory), LaunchWorkflow.Current(host).GlobalMods,
                GlobalModPlan.Current(host), false, out _);
        }
    }

    public static long Apply(string game_mods_dir) =>
        Apply(game_mods_dir, LaunchWorkflow.Current(CompositionHost.Current).GlobalMods);

    internal static long Apply(string directory, bool allowGlobal)
    {
        using var lease = CompositionHost.Current.Acquire(GlobalModPlan.Capability);
        lock (Gate)
        {
            Reconcile(Utils.AbsPath(directory), allowGlobal, GlobalModPlan.Current(CompositionHost.Current), true, out long count);
            return count;
        }
    }

    // The same projection feeds read-only preflight and launch. A policy can only subtract from
    // host-approved active JARs; local files and local disable markers always take precedence.
    private static List<string> Reconcile(string directory, bool allowGlobal, GlobalModPlan plan, bool write, out long count)
    {
        count = 0;
        var result = new List<string>();
        var names = SaveSafety.PathComparison == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string root = Utils.AbsPath(Root());
        var wanted = new Dictionary<string, string>(names);
        if (names.Equals(WorldLocks.Key(root), WorldLocks.Key(directory)))
            return write ? result : LocalEntries(directory);
        if (allowGlobal && plan.Inject)
        {
            foreach (string src in LocalFs.SortedChildren(root))
            {
                string name = Path.GetFileName(src);
                if (!Jar(name) || !plan.Includes(name) || !File.Exists(src) || IsSymlink(src)) continue;
                string disabled = Path.Combine(directory, name + Disabled);
                if (!File.Exists(disabled) && !IsSymlink(disabled)) wanted[name] = src;
            }
        }

        string receipt = Path.Combine(Utils.ROOT, "shared", "global-mod-state", HashPath(directory) + ".json");
        var issued = (PyDict)Utils.ReadJson(receipt, new PyDict());
        if (write && issued.Count == 0 && wanted.Count == 0) return result;
        var next = new PyDict();
        foreach (string path in LocalFs.SortedChildren(directory))
        {
            string name = Path.GetFileName(path);
            if (DisabledJar(name) && File.Exists(path)) result.Add(path);
            if (!Jar(name) || Directory.Exists(path)) continue;
            string previous = issued.Get(name) as string;
            if (!File.Exists(path))
            {
                // Retain ownership of dangling links while the global source is disabled.
                if (previous != null && IsSymlink(path)) next[name] = previous;
                continue;
            }
            if (previous != null)
            {
                bool link = IsSymlink(path);
                // A normal launch need not hash every copied JAR twice. Before withdrawing
                // anything we always recheck the actual target or full SHA-256, not timestamps.
                if (wanted.TryGetValue(name, out var src) && (link
                    ? previous == "link:" + HashPath(src) && previous == Proof(path)
                    : previous.StartsWith(CopyStamp(path), StringComparison.Ordinal) &&
                      previous.StartsWith(CopyStamp(src), StringComparison.Ordinal)))
                {
                    next[name] = previous;
                }
                else if (previous == Proof(path))
                {
                    if (write)
                    {
                        if (link) File.Delete(path);
                        else
                        {
                            // Keep the last copy if the source disappeared or was replaced.
                            string original = Path.Combine(root, name);
                            if (!File.Exists(original)) original += Disabled;
                            if (File.Exists(original) && !IsSymlink(original) && Proof(original) == previous)
                                File.Delete(path);
                            else File.Move(path, path + ".tipcl-old-" + Guid.NewGuid().ToString("N"));
                        }
                    }
                    continue;
                }
            }
            wanted.Remove(name);
            result.Add(path);
        }

        try
        {
            foreach (var pair in wanted)
            {
                string dest = Path.Combine(directory, pair.Key);
                if (Directory.Exists(dest) || (!File.Exists(dest) && IsSymlink(dest))) continue;
                if (write)
                {
                    if (!_link_file(dest, pair.Value)) continue;
                    next[pair.Key] = Proof(dest);
                    count++;
                }
                result.Add(pair.Value);
            }
        }
        finally
        {
            if (write && (issued.Count != next.Count || next.Any(row => !Equals(row.Value, issued.Get(row.Key)))))
                Utils.WriteJson(receipt, next);
        }
        return result;
    }
}
