// AI-workshop：模组工坊的业务层（建工程 → 编译 → 产出 jar → 装进实例 → 清缓存）。 // i18n:ignore-file(工具结果给模型看,界面文案在 WorkshopText.cs)
//
// 模型拿到的四个工具都落到这里；所有落盘路径都从 Utils.ROOT 推导，测试换 root 即隔离。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>模组工坊。</summary>
public static class WorkshopService
{
    /// <summary>带回给模型的构建日志长度（最后这么多字符）。</summary>
    public const int LogTailChars = 6000;

    public static string ProjectsRoot => WorkshopPaths.ProjectsRoot;

    /// <summary>工坊概览：支持哪些组合、工具链装没装、有哪些工程、占多少硬盘。</summary>
    public static PyDict Info()
    {
        var combos = new List<object>();
        foreach (WorkshopCombo c in WorkshopMatrix.All)
        {
            combos.Add(PyDict.Of("id", c.Id, "loader", c.Loader, "mc", c.Mc,
                "loader_version", c.LoaderVersion, "java", (long)c.JavaMajor, "gradle", c.GradleVersion));
        }
        var jdks = new List<object>();
        foreach (int major in WorkshopMatrix.All.Select(c => c.JavaMajor).Distinct().OrderBy(x => x))
        {
            jdks.Add(PyDict.Of("major", (long)major, "installed",
                File.Exists(WorkshopPaths.ReadyMarker(WorkshopPaths.JdkDir(major)))));
        }
        var gradles = new List<object>();
        foreach (string version in WorkshopMatrix.All.Select(c => c.GradleVersion).Distinct().OrderBy(x => x))
        {
            gradles.Add(PyDict.Of("version", version, "installed",
                File.Exists(WorkshopPaths.ReadyMarker(WorkshopPaths.GradleDir(version)))));
        }
        var projects = new List<object>();
        foreach ((string id, string dir) in Projects())
        {
            projects.Add(ProjectRow(id, dir));
        }
        return PyDict.Of(
            "ok", true,
            "root", WorkshopPaths.Root,
            "loaders", WorkshopMatrix.Loaders.ToList<object>(),
            "combos", combos,
            "jdk", jdks,
            "gradle", gradles,
            "projects", projects,
            "cache_bytes", (long)DirSize(WorkshopPaths.Root),
            "projects_bytes", (long)DirSize(ProjectsRoot),
            "toolchain_bytes", (long)DirSize(WorkshopPaths.ToolchainRoot));
    }

    /// <summary>建工程：只写脚手架，不联网、不编译。</summary>
    public static PyDict Create(PyDict args)
    {
        string loader = Py.S(args.Get("loader"));
        string mc = Py.S(args.Get("mc_version"));
        string modId = Py.S(Py.Or(args.Get("mod_id"), "")).Trim().ToLowerInvariant();
        string name = Py.S(Py.Or(args.Get("name"), "" )).Trim();
        string description = Py.S(Py.Or(args.Get("description"), "")).Trim();
        bool overwrite = Py.Truthy(args.Get("overwrite"));

        WorkshopCombo combo = WorkshopMatrix.Find(loader, mc)
            ?? throw new ValueError("不支持的组合：" + loader + " " + mc + "。可用：" + WorkshopMatrix.Describe());
        if (name.Length == 0)
        {
            name = modId;
        }
        if (description.Length == 0)
        {
            description = name;
        }
        if (modId.Length == 0)
        {
            throw new ValueError("缺少 mod_id（小写字母/数字/下划线，如 my_first_mod）");
        }
        if (!WorkshopProject.ModIdRx.IsMatch(modId))
        {
            throw new ValueError("mod_id 只能用小写字母、数字和下划线，且以字母开头（2–64 位）");
        }
        Directory.CreateDirectory(ProjectsRoot);
        string dir = ProjectDir(modId);
        if (Directory.Exists(dir))
        {
            if (!overwrite)
            {
                return PyDict.Of("ok", false, "error", "project_exists",
                    "message", "工坊里已经有 " + modId + " 这个工程了；要重来请带 overwrite=true，或换个 mod_id",
                    "project", modId, "dir", dir);
            }
            Directory.Delete(dir, true);
        }
        Directory.CreateDirectory(dir);
        List<string> files = WorkshopProject.Scaffold(dir, combo, modId, name, description);
        return PyDict.Of("ok", true, "project", modId, "dir", dir, "combo", combo.Id,
            "loader", combo.Loader, "mc_version", combo.Mc, "java", (long)combo.JavaMajor,
            "files", files.Select(f => (object)Relative(dir, f)).ToList(),
            "message", "工程建好了。源码在 src/main/java/com/example/" + modId + "/，改完用 mod_workshop_build 编译");
    }

    /// <summary>编一次：确保工具链 → 跑 gradle build → 找 jar → 校验 → 落到 dist/。</summary>
    public static async Task<PyDict> BuildAsync(string project, Action<string> log, CancellationToken ct)
    {
        string modId = (project ?? "").Trim();
        string dir = ProjectDir(modId);
        if (!Directory.Exists(dir))
        {
            throw new FileNotFoundException("工坊里没有 " + modId + " 这个工程（先用 mod_workshop_create 建）");
        }
        PyDict meta = WorkshopProject.ReadMeta(dir);
        string metaLoader = Py.S(meta.Get("loader"));
        string metaMc = Py.S(meta.Get("mc_version"));
        string metaModId = Py.S(meta.Get("mod_id"));
        WorkshopCombo combo = WorkshopMatrix.Find(metaLoader, metaMc)
            ?? throw new ValueError("工程的版本组合已经不在支持列表里：" + metaLoader + " " + metaMc);

        var watch = Stopwatch.StartNew();
        log("准备工具链（JDK " + combo.JavaMajor + " + Gradle " + combo.GradleVersion + "）…");
        WorkshopToolchain tc = await WorkshopHost.Toolchain.EnsureAsync(combo, log, ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return PyDict.Of("ok", false, "cancelled", true);
        }
        log("开始编译 " + metaModId + "（" + combo.Id + "）…");
        WorkshopRunResult run = await WorkshopHost.CommandRunner.RunAsync(tc, dir,
            new[] { "build", "--no-daemon", "--console=plain", "--stacktrace" },
            WorkshopHost.BuildTimeout, log, ct).ConfigureAwait(false);
        watch.Stop();

        string? jar = WorkshopProject.FindBuiltJar(dir);
        var result = PyDict.Of(
            "ok", false,
            "project", metaModId,
            "combo", combo.Id,
            "exit_code", (long)run.ExitCode,
            "timed_out", run.TimedOut,
            "cancelled", run.Cancelled,
            "seconds", Math.Round(watch.Elapsed.TotalSeconds, 1));
        if (!run.Ok)
        {
            result["message"] = run.Cancelled ? "构建被取消" : (run.TimedOut ? "构建超时" : "编译失败");
            result["log_tail"] = Tail(run.Output, LogTailChars);
            meta["last_build_at"] = DateTime.UtcNow.ToString("o");
            meta["last_build_state"] = "failed";
            Utils.WriteJson(Path.Combine(dir, WorkshopProject.MetaFile), meta);
            return result;
        }
        if (jar == null)
        {
            result["message"] = "命令成功了，但 build/libs 里没有 jar";
            result["log_tail"] = Tail(run.Output, LogTailChars);
            return result;
        }
        (bool jarOk, string why) = WorkshopProject.VerifyJar(jar, combo.Loader);
        if (!jarOk)
        {
            result["message"] = "产出的 jar 不合格：" + why;
            result["log_tail"] = Tail(run.Output, LogTailChars);
            return result;
        }
        string dist = Path.Combine(dir, "dist");
        Directory.CreateDirectory(dist);
        string outPath = Path.Combine(dist, Path.GetFileName(jar));
        File.Copy(jar, outPath, overwrite: true);
        meta["last_build_at"] = DateTime.UtcNow.ToString("o");
        meta["last_build_state"] = "succeeded";
        meta["last_jar"] = outPath;
        Utils.WriteJson(Path.Combine(dir, WorkshopProject.MetaFile), meta);
        result["ok"] = true;
        result["jar"] = outPath;
        result["jar_name"] = Path.GetFileName(outPath);
        result["jar_bytes"] = (long)new FileInfo(outPath).Length;
        result["message"] = "编译成功：" + Path.GetFileName(outPath);
        result["log_tail"] = Tail(run.Output, LogTailChars);
        return result;
    }

    /// <summary>把工坊产物装进实例：复用 install_local_mod 的校验 / 检查点 / 旧包备份，不另写一份。</summary>
    public static PyDict Install(PyDict args)
    {
        string modId = (args.Get("project") is string s ? s : "").Trim();
        string dir = ProjectDir(modId);
        if (!Directory.Exists(dir))
        {
            throw new FileNotFoundException("工坊里没有 " + modId + " 这个工程");
        }
        PyDict meta = WorkshopProject.ReadMeta(dir);
        string jar = (args.Get("jar") is string given ? given.Trim() : "");
        if (jar.Length == 0)
        {
            jar = Py.S(meta.Get("last_jar"));
        }
        if (jar.Length == 0 || !File.Exists(jar))
        {
            throw new FileNotFoundException("还没有可装的 jar，先 mod_workshop_build 编一次");
        }
        (bool ok, string why) = WorkshopProject.VerifyJar(jar, Py.S(meta.Get("loader")));
        if (!ok)
        {
            throw new ValueError("这个 jar 装不进游戏：" + why);
        }
        var installArgs = new PyDict();
        installArgs["jar_path"] = jar;
        installArgs["instance"] = args.Get("instance");
        installArgs["allow_non_dev"] = true;
        PyDict result = ModDevOps.InstallLocalMod(installArgs, Py.S(args.Get("instance")));
        result["project"] = Py.S(meta.Get("mod_id"));
        result["jar"] = jar;
        return result;
    }

    /// <summary>清理：projects（工程与产物）/ toolchain（JDK 与 Gradle）/ all。</summary>
    public static PyDict Clean(string what)
    {
        string target = (what ?? "").Trim().ToLowerInvariant();
        var removed = new List<object>();
        long freed = 0;
        void Drop(string path, string label)
        {
            if (!Directory.Exists(path))
            {
                return;
            }
            freed += DirSize(path);
            try
            {
                Directory.Delete(path, true);
                removed.Add(label);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new IOException("删不掉 " + path + "：" + ex.Message);
            }
        }
        switch (target)
        {
            case "":
            case "all":
                Drop(ProjectsRoot, "projects");
                Drop(WorkshopPaths.ToolchainRoot, "toolchain");
                break;
            case "projects":
                Drop(ProjectsRoot, "projects");
                break;
            case "toolchain":
                Drop(WorkshopPaths.ToolchainRoot, "toolchain");
                break;
            default:
                throw new ValueError("what 只能是 projects / toolchain / all");
        }
        return PyDict.Of("ok", true, "removed", removed, "freed_bytes", freed,
            "freed_mb", Math.Round(freed / 1024.0 / 1024.0, 1),
            "message", removed.Count == 0 ? "没有可清理的内容" : "已清理 " + string.Join("、", removed.Select(Py.S)));
    }

    /// <summary>单个工程的状态（不传就列全部）。</summary>
    public static PyDict Status(string? project)
    {
        if (!string.IsNullOrWhiteSpace(project))
        {
            string dir = ProjectDir(project!.Trim());
            if (!Directory.Exists(dir))
            {
                return PyDict.Of("ok", false, "error", "project_not_found", "message", "没有这个工程");
            }
            return PyDict.Of("ok", true, "project", ProjectRow(project.Trim(), dir));
        }
        var rows = new List<object>();
        foreach ((string id, string dir) in Projects())
        {
            rows.Add(ProjectRow(id, dir));
        }
        return PyDict.Of("ok", true, "projects", rows);
    }

    // ─────────────────────────────── 路径与统计 ───────────────────────────────

    /// <summary>工程目录（mod_id 已由正则约束，这里再兜一道，防止 ../ 之类的构造）。</summary>
    public static string ProjectDir(string modId)
    {
        if (!WorkshopProject.ModIdRx.IsMatch(modId ?? ""))
        {
            throw new ValueError("工程名不合法：" + modId);
        }
        return Path.Combine(ProjectsRoot, modId);
    }

    public static IEnumerable<(string Id, string Dir)> Projects()
    {
        if (!Directory.Exists(ProjectsRoot))
        {
            yield break;
        }
        foreach (string dir in Directory.GetDirectories(ProjectsRoot).OrderBy(d => d, StringComparer.Ordinal))
        {
            string id = Path.GetFileName(dir);
            if (File.Exists(Path.Combine(dir, WorkshopProject.MetaFile)))
            {
                yield return (id, dir);
            }
        }
    }

    private static PyDict ProjectRow(string id, string dir)
    {
        PyDict meta = WorkshopProject.ReadMeta(dir);
        string? jar = WorkshopProject.FindBuiltJar(dir);
        return PyDict.Of(
            "project", id,
            "combo", Py.S(meta.Get("loader")) + "-" + Py.S(meta.Get("mc_version")),
            "name", Py.S(meta.Get("name")),
            "dir", dir,
            "last_build_state", Py.S(meta.Get("last_build_state")),
            "last_build_at", Py.S(meta.Get("last_build_at")),
            "last_jar", Py.S(meta.Get("last_jar")),
            "bytes", (long)DirSize(dir),
            "source_bytes", (long)DirSize(Path.Combine(dir, "src")),
            "build_libs", jar ?? "");
    }

    public static long DirSize(string path)
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        return total;
    }

    private static string Relative(string root, string path)
    {
        string full = Path.GetFullPath(path);
        string prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.Ordinal) ? full.Substring(prefix.Length) : full;
    }

    private static string Tail(string text, int chars)
    {
        string s = text ?? "";
        return s.Length <= chars ? s : s.Substring(s.Length - chars);
    }
}
