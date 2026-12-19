using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class Java
{
    internal static string AutomaticSelectionHint() => AutomaticSelectionHint(CompositionHost.Current);

    private static string AutomaticSelectionHint(CompositionHost host)
    {
        var plan = JavaRuntimePlan.Current(host);
        if (!plan.Available) return I18nCore.Tr("Java 自动选择扩展不可用，请手动指定兼容的 Java。");
        return plan.Provision && LaunchWorkflow.Current(host).DownloadJava
            ? I18nCore.Tr("自动选择：优先使用本机 Java，缺少合适的版本时可自动下载。")
            : I18nCore.Tr("自动选择：只使用本机 Java，启动游戏时不会自动下载。");
    }

    // Bind only the label. No inventory, probing or installation belongs in a policy event.
    internal static IDisposable WatchAutomaticSelectionHint(Action<Action> dispatch, Action<string> show) =>
        new AutomaticHintBinding(CompositionHost.Current, dispatch, show);

    private sealed class AutomaticHintBinding : IDisposable
    {
        private readonly CompositionHost _host;
        private readonly Action<Action> _dispatch;
        private readonly Action<string> _show;
        private int _disposed;

        internal AutomaticHintBinding(CompositionHost host, Action<Action> dispatch, Action<string> show)
        {
            _host = host;
            _dispatch = dispatch;
            _show = show;
            _host.Changed += Changed;
            try { Render(); }
            catch { Dispose(); throw; }
        }

        private void Changed(string capability)
        {
            if ((capability is JavaRuntimePlan.Capability or LaunchWorkflow.Capability) && Volatile.Read(ref _disposed) == 0)
                _dispatch(Render);
        }

        private void Render()
        {
            if (Volatile.Read(ref _disposed) == 0)
                _show(AutomaticSelectionHint(_host));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _host.Changed -= Changed;
        }
    }

    private static long KnownMajor(PyDict row)
    {
        var path = Py.S(row.Get("exe"));
        lock (_MAJOR_LOCK) if (_MAJOR_CACHE.TryGetValue(path, out var known)) return known;
        return row.Get("major") is long major ? major : 0;
    }

    // Metadata is sufficient for a read-only command preview. Before execution, validate
    // the selected candidate with the host probe, never a command supplied by an extension.
    private static string SelectRuntime(JavaRuntimePlan plan, long required, bool installer,
        bool exact = false, bool x86 = false, bool preview = false)
    {
        PyDict[] managed = null, system = null;
        var steps = installer ? plan.Installer : plan.Launch;
        foreach (var step in steps)
        {
            if (required < step.MinRequired) continue;
            plan.CheckActive();
            var rows = step.Managed
                ? (managed ??= ListInstalledJavas(probeMissing: !preview).OfType<PyDict>().ToArray())
                : (system ??= (preview ? CachedSystemJavas() : FindSystemJavas()).OfType<PyDict>().ToArray());
            var majors = rows.Select(KnownMajor).ToArray();
            foreach (var index in step.Rank(majors, required))
            {
                var row = rows[index];
                string path = Py.S(row.Get("exe"));
                if ((exact && majors[index] != required) || !new PPath(path).IsFile()) continue;
                if (x86 && !Py.S(row.Get("dir")).Contains("x86") && !path.Contains("x86")) continue;
                plan.CheckActive();
                if (!preview && GetJavaMajor(path) != majors[index]) continue;
                plan.CheckActive();
                return PPath.Norm(path);
            }
        }
        plan.CheckActive();
        return null;
    }

    private static string ExplicitRuntime(PyDict version, object prefer, bool preview)
    {
        string path = Py.Str(prefer);
        var file = new PPath(path);
        if (file.IsDir()) path = Utils.FindExecutable(path);
        else if (!file.IsFile())
        {
            PyDict Named(IEnumerable<object> rows) => rows.OfType<PyDict>()
                .FirstOrDefault(j => Py.Eq(j.Get("name"), prefer) || Py.Eq(j.Get("exe"), prefer));
            var match = Named(ListInstalledJavas(probeMissing: false)) ??
                Named(preview ? CachedSystemJavas() : FindSystemJavas());
            path = Py.S(match?.Get("exe"));
        }
        if (string.IsNullOrEmpty(path) || !new PPath(path).IsFile()) return null;
        if (!preview) return JavaUsableFor(version, path) ? PPath.Norm(path) : null;
        var row = ListInstalledJavas(probeMissing: false).Concat(CachedSystemJavas()).OfType<PyDict>()
            .FirstOrDefault(j => Py.Eq(j.Get("exe"), path)) ?? PyDict.Of("exe", path);
        return KnownMajor(row) >= RequiredJavaMajor(version) ? PPath.Norm(path) : null;
    }

    internal static string PreviewRuntime(PyDict resolved, object prefer)
    {
        string path = Py.Truthy(prefer)
            ? ExplicitRuntime(resolved, prefer, preview: true)
            : SelectRuntime(JavaRuntimePlan.Require(), RequiredJavaMajor(resolved), installer: false,
                x86: _IsLegacy32bit(resolved), preview: true);
        if (path == null)
            throw new LaunchError(I18nCore.Tr("没有已验证的本机 Java，无法生成启动命令。请先在「Java」页检测或安装合适的版本。"));
        return path;
    }

    public static string PickJavaForVersion(PyDict version_json, object prefer = null)
    {
        if (Py.Truthy(prefer)) return ExplicitRuntime(version_json, prefer, preview: false);
        return SelectRuntime(JavaRuntimePlan.Require(), RequiredJavaMajor(version_json),
            installer: false, x86: _IsLegacy32bit(version_json));
    }

    public static string ResolveLaunchJava(PyDict version_json, object prefer = null, DownloadManager dm = null,
        Action<string, long, long> on_progress = null, Action<string> on_note = null)
    {
        if (Py.Truthy(prefer)) return ExplicitRuntime(version_json, prefer, preview: false);
        using var lease = CompositionHost.Current.Acquire(JavaRuntimePlan.Capability);
        var plan = JavaRuntimePlan.Require();
        long required = RequiredJavaMajor(version_json);
        string path = SelectRuntime(plan, required, installer: false, x86: _IsLegacy32bit(version_json));
        if (path != null || dm == null) return path;
        plan.CheckProvision(required);
        on_note?.Invoke(Py.Fmt(I18nCore.Tr("未找到 Java {0}，自动下载中…"), required));
        return ProvisionGame(plan, version_json, dm, on_progress, false);
    }

    public static string EnsureJavaForVersion(PyDict version_json, DownloadManager dm,
        Action<string, long, long> on_progress = null, bool force = false)
    {
        using var lease = CompositionHost.Current.Acquire(JavaRuntimePlan.Capability);
        var plan = JavaRuntimePlan.Require();
        var selected = force ? null : SelectRuntime(plan, RequiredJavaMajor(version_json),
            installer: false, x86: _IsLegacy32bit(version_json));
        return selected ?? ProvisionGame(plan, version_json, dm, on_progress, force);
    }

    internal static string ProvisionGame(JavaRuntimePlan plan, PyDict version, DownloadManager dm,
        Action<string, long, long> progress, bool force)
    {
        using var lease = CompositionHost.Current.Acquire(JavaRuntimePlan.Capability);
        long required = RequiredJavaMajor(version);
        plan.CheckProvision(required);
        var component = Py.DictOr(version.Get("javaVersion")).Get("component");
        if (Py.Truthy(component) && !Py.Eq(component, "jre-legacy"))
        {
            string result = null;
            try { result = InstallMojangRuntime(dm, Py.Str(component), progress, force); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Utils.log.Warning("Mojang 运行时下载失败，回退 Adoptium: %s", Py.ExcStr(e));
            }
            plan.CheckActive();
            if (JavaUsableFor(version, result)) return result;
        }
        plan.CheckProvision(required);
        string path = InstallAdoptium(dm, required, progress, force, _IsLegacy32bit(version) ? "x86" : null);
        plan.CheckActive();
        if (!JavaUsableFor(version, path)) throw new LaunchError(I18nCore.Tr("下载的 Java 不符合游戏要求。"));
        return path;
    }

    internal static string PickPatchRuntime() => SelectRuntime(JavaRuntimePlan.Require(), 8L, installer: true);

    public static string JavaForInstaller(string loader, DownloadManager dm,
        Action<string, long, long> on_progress = null, long minMajor = 17L)
    {
        using var lease = CompositionHost.Current.Acquire(JavaRuntimePlan.Capability);
        var plan = JavaRuntimePlan.Require();
        bool legacy = loader == "forge-legacy";
        long required = legacy || loader == "patch" ? 8L : Math.Max(17L, minMajor);
        string path = SelectRuntime(plan, required, installer: true, exact: legacy);
        if (path != null) return path;
        plan.CheckProvision(required);
        path = InstallAdoptium(dm, required, on_progress);
        plan.CheckActive();
        if (!Py.Truthy(path) || !new PPath(path).IsFile() || GetJavaMajor(path) != required)
            throw new LaunchError(I18nCore.Tr("安装器所需的 Java 不可用。"));
        return path;
    }
}
