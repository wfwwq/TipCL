// M3-C0 启动链门面：参数组装 / 进程拉起 / stdout 日志桥 / 崩溃回传。
// 逻辑对齐 Windows 版 Core/BackendApi.cs 的 _launch_game_impl（插件 launch.before/after 钩子未接入，
// Core/Plugins 宿主运行时按 M2 决定未搬，属 M3-C1 地盘）。
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.App.Common.Launch;

/// <summary>
/// 启动链门面：IApi.launch_game 底层走这里。进程内拉起 Java 子进程，
/// stdout/stderr 逐行回传（TaskProgress 日志 + IApi log 事件），
/// 退出后崩溃分析，崩溃时抛 GameCrashError（Report 字典随任务失败信息回传 UI）。
/// </summary>
public static class LaunchCore
{
    private static readonly object _gameLock = new();
    private static Process _gameProc;

    /// <summary>当前游戏进程是否存活（is_game_running）。</summary>
    public static bool IsRunning
    {
        get
        {
            lock (_gameLock)
            {
                var p = _gameProc;
                if (p == null) return false;
                try { return !p.HasExited; }
                catch (Exception) { return false; }
            }
        }
    }

    /// <summary>杀掉当前游戏进程（stop_game）。</summary>
    public static bool Stop()
    {
        Process p;
        lock (_gameLock) p = _gameProc;
        if (p == null) return false;
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// 启动游戏主流程（在 IApi.StartTaskAsync 的 work 回调里执行）。
    /// args 键与 Windows 版 launch_game 一致：instance/version/account/username/memory_mb/width/height/java/extra_game_args/force。
    /// </summary>
    public static async Task RunAsync(TaskProgress progress, CancellationToken ct, IApi api, PyDict args)
    {
        void Log(string t) => progress.Log(t);

        string version = Py.S(args.Get("version"));
        if (version.Length == 0)
            throw new LaunchError(I18nCore.Tr("请先选择版本（到「版本」页安装）"));

        if (!Py.Truthy(Config.CONFIG.Get("allow_multi_instance", false)) && IsRunning)
            throw new LaunchError(I18nCore.Tr("游戏正在运行中\n若要同时运行多个游戏，请到设置开启「允许多开」"));

        object javaPref = args.Get("java");
        string javaExe = "";
        if (Py.Truthy(javaPref) && !Py.Eq(javaPref, I18nCore.Tr("自动选择")) && !Py.Eq(javaPref, "auto") && !Py.Eq(javaPref, "default") && !Py.Eq(javaPref, ""))
            javaExe = Py.Str(javaPref);

        Instance inst = InstancesApi.EnsureInstance(args.Get("instance"));
        PyDict pre = Preflight.CheckLaunch(inst, version, Py.Int(Py.Or(args.Get("memory_mb"), 0L)), javaExe);
        var items = Py.ListOr(Py.Or(pre.Get("items"), new List<object>())).Cast<PyDict>().ToList();
        foreach (var item in items)
        {
            object level = item.Get("level");
            if (Py.Eq(level, "error") || Py.Eq(level, "warn"))
                Log("[预检:" + Py.Str(level) + "] " + Py.Str(item.Get("title")) + ": " + Py.Str(item.Get("detail")));
        }
        if (!Py.Truthy(pre.Get("ok", true)))
        {
            var errors = items.Where((PyDict it) => Py.Eq(it.Get("level"), "error")).ToList();
            bool force = Py.Truthy(args.Get("force"));
            if (!force)
            {
                string detail = string.Join("\n\n", errors.Select((PyDict e) => "· " + Py.Str(e.Get("title")) + "\n" + Py.Str(e.Get("detail"))));
                if (detail.Length == 0) detail = I18nCore.Tr("启动预检未通过");
                throw new LaunchError(I18nCore.Tr("启动预检未通过") + "\n\n" + detail);
            }
            Log("[预检:强制启动] 忽略 " + errors.Count + " 条 error 强制启动：" + string.Join("; ", errors.Select((PyDict e) => Py.Str(e.Get("code")) + "·" + Py.Str(e.Get("title")))));
        }

        Log("实例: " + inst.name + " | 版本: " + version);
        Log("实例 Java 设置: " + inst.JavaPref());
        // R36-F3:启动不再自动改写 default_instance(改由用户在设置页 / 实例页显式设定)。

        // 版本绑定账号优先
        object bound = Py.Or(VersionSettings.Load(inst, version).Get("login_account"), "");
        object account = args.Get("account");
        if (Py.Truthy(bound))
        {
            account = bound;
            Log("该版本绑定账号: " + Py.Str(bound));
        }
        var accounts = new AccountManager();
        PyDict accountDict = RequireLaunchAccount(accounts, account, args.Get("username"));
        PyDict props = accounts.LaunchProps(accountDict);
        string accountKind = Py.Eq(props.Get("user_type"), "msa") ? I18nCore.Tr("正版")
            : (Py.Truthy(props.Get("authlib_api")) ? I18nCore.Tr("皮肤站")
            : (Py.Truthy(props.Get("nide8_id")) ? I18nCore.Tr("统一通行证") : I18nCore.Tr("离线")));
        Log("账号: " + Py.Str(props.Get("name")) + " (" + accountKind + ")");

        object memoryMb = args.Get("memory_mb");
        object width = args.Get("width");
        object height = args.Get("height");
        // 启动页之外的入口(联机大厅直连 / 崩溃页重试)不带宽高:按设置里的 default_resolution 兜底。
        // Windows 是每条调用链各自把 Config 的 width/height 传进来(BackendApi._launch_into_server:4854),
        // Linux 收在这里,结果一致但只有一处。
        if (!Py.Truthy(width) || !Py.Truthy(height))
        {
            var (defW, defH) = LaunchResolution.Read();
            if (!Py.Truthy(width))
                width = defW;
            if (!Py.Truthy(height))
                height = defH;
        }
        Log("内存: " + Py.Str(memoryMb) + " MB | 分辨率: " + Py.Str(width) + "x" + Py.Str(height));

        PyDict prep = LaunchFlow.Prepare(inst, version, ArgList(args.Get("extra_game_args")), memoryMb);
        memoryMb = Py.Or(prep["memory_mb"], memoryMb);
        var extraGameArgs = (List<object>)prep["extra_game_args"];
        string gameDir = (string)prep["game_dir"];
        PyDict settings = (PyDict)prep["settings"];
        LaunchFlow.RunHook(Py.Str(Py.Or(settings.Get("pre_launch"), "")), gameDir, Log, Py.Truthy(prep.Get("pre_launch_wait", true)));

        ct.ThrowIfCancellationRequested();
        progress.Report(I18nCore.Tr("检查 Java"), 1, 4);

        PyDict versionJson0 = (Py.Or(inst.VersionJson(version), new PyDict()) as PyDict) ?? new PyDict();
        PyDict versionJson;
        try { versionJson = Manifest.ResolveInherits(versionJson0, (string pid) => inst.VersionJson(pid) as PyDict); }
        catch (Exception) { versionJson = versionJson0; }

        // Java 解析：参数 java → 版本设置 java → 实例 JavaPref → 全局 default_java
        object javaSel = null;
        object javaArg = args.Get("java");
        if (Py.Truthy(settings.Get("java")) && !Py.Eq(settings["java"], I18nCore.Tr("自动选择")))
            javaArg = settings["java"];
        if (!Py.Truthy(javaArg) || Py.Eq(javaArg, I18nCore.Tr("自动选择")))
            javaArg = inst.JavaPref();
        if (!Py.Truthy(javaArg) || Py.Eq(javaArg, I18nCore.Tr("自动选择")))
            javaArg = Py.Or(Config.CONFIG.Get("default_java"), "");
        if (Py.Truthy(javaArg) && !Py.Eq(javaArg, I18nCore.Tr("自动选择")))
        {
            foreach (PyDict j in Java.AllJavas())
            {
                if (Py.Eq(j.Get("name"), javaArg) || Py.Eq(j.Get("exe"), javaArg))
                {
                    javaSel = j.Get("exe");
                    break;
                }
            }
            if (!Py.Truthy(javaSel) && new PPath(Py.Str(javaArg)).IsFile())
                javaSel = javaArg;
        }

        long requiredMajor = Java.RequiredJavaMajor(versionJson);
        string javaPath = Java.ResolveLaunchJava(versionJson, javaSel, null, null, Log);
        if (!Java.JavaUsableFor(versionJson, javaPath))
        {
            Log("未找到 Java " + requiredMajor + "，自动下载中…");
            var dm = MakeDownloader(progress, ct);
            javaPath = Java.ResolveLaunchJava(versionJson, null, dm, dm.on_progress, Log);
        }
        string javaVersionLine = (from l in Py.SplitLines(Java.JavaVersionOutput(javaPath) ?? "")
                                  select Py.Strip(l)).FirstOrDefault((string l) => l.Length > 0) ?? "?";
        Log("Java -version: " + javaVersionLine);
        long? major = Java.GetJavaMajor(javaPath);
        Log("使用 Java " + ((major.HasValue && major.Value != 0) ? major.Value.ToString() : "?") + ": " + Py.Str(javaPath));

        progress.Report(I18nCore.Tr("构建启动参数"), 2, 4);
        if (Py.Truthy(props.Get("authlib_api")))
        {
            var dmA = MakeDownloader(progress, ct);
            Authlib.EnsureInjector(dmA, Log);
        }
        if (Py.Truthy(props.Get("nide8_id")) || Py.Truthy(prep.Get("nide8_id")))
        {
            var dmN = MakeDownloader(progress, ct);
            Nide8.EnsureJar(dmN, Log);
            if (Py.Truthy(prep.Get("nide8_id")) && !Py.Truthy(props.Get("nide8_id")))
            {
                props = new PyDict(props);
                props["nide8_id"] = prep["nide8_id"];
            }
        }

        object[] res = LaunchFlow.ResolveResolution(prep, width, height);
        var lc = McLauncher.BuildLaunchCommand(inst, version, props, javaPath, memoryMb, res[0], res[1], extraGameArgs, prep["jvm_args"], gameDir, props.Get("authlib_api"));
        gameDir = lc.game_dir;

        // 插件 launch.before 钩子：可以改 Java / JVM 参数 / 游戏参数 / 环境变量（DESIGN §4）。
        // 钩子自己出错只记一行日志 —— 绝不能让游戏起不来。
        PyDict pluginEnv = null;
        try
        {
            var hooked = TipCL.Core.Plugins.LaunchHooks.Before(
                lc.cmd, Py.S(versionJson.Get("mainClass")), inst.name, version,
                PyDict.Of("name", Py.S(props.Get("name")), "type", Py.S(Py.Or(props.Get("user_type"), "offline"))), Log);
            lc.cmd = hooked.cmd;
            pluginEnv = hooked.env;
        }
        catch (Exception exHook)
        {
            Log("[扩展] " + I18nCore.Tr("启动前钩子出错，已忽略：") + exHook.Message); // i18n:ignore(日志前缀)
        }

        Log("实际启动: " + lc.cmd[0]);
        Log(I18nCore.Tr("正在启动游戏进程…"));
        progress.Report(I18nCore.Tr("游戏启动中"), 3, 4);

        string instName = inst.name;
        void GameLine(string line)
        {
            Log(line);
            api.RaiseEvent(new ApiEvent { Event = "log", Message = line });
            // game.log 只在有插件订阅时才推（这一行每条 stdout/stderr 都会走到）
            PluginHostBridge.PublishIfAny("game.log", PyDict.Of("instance", instName, "line", line));
        }
        // 时光机:游戏打开世界前先把基线快照拍完(之后只复制变化过的 region,很快)。
        // 拍不出来不能挡住启动 —— 失败只记一行日志。上一局还在后台整理 / 回滚正在写回时这里会等它。
        var tmSessionWorlds = 0;
        ITimelineLaunch tmLaunch = null;
        try
        {
            var capture = PlayerPack.Timeline as ITimelineCapture;
            tmLaunch = capture?.BeginLaunch(
                inst, gameDir, versionJson0, lc.cmd, (m, d, t) => progress.Report(I18nCore.Tr("时光机快照") + ": " + m, d, t),
                Log, () => ct.IsCancellationRequested);
            if (tmLaunch != null)
            {
                tmSessionWorlds = tmLaunch.Worlds;
                if (tmSessionWorlds > 0) Log(I18nCore.Tr("时光机: 已为") + " " + tmSessionWorlds + " " + I18nCore.Tr("个世界拍基线快照"));
                foreach (var f in tmLaunch.Failures)
                {
                    string msg = I18nCore.Tr("时光机: 世界「{world}」这次没有拍基线：{reason}").Replace("{world}", f.Key).Replace("{reason}", f.Value);
                    Log("[时光机] ⚠ " + msg); // i18n:ignore(日志前缀)
                    api.RaiseEvent(new ApiEvent { Event = "timemachine_warning", Message = f.Key, Text = msg });
                }
                foreach (string w in tmLaunch.Warnings)
                {
                    Log("[时光机] ⚠ " + w); // i18n:ignore(日志前缀)
                    api.RaiseEvent(new ApiEvent { Event = "timemachine_warning", Message = "", Text = w });
                }
                foreach (var s in tmLaunch.Recovered)
                {
                    Log(I18nCore.Tr("时光机: 已补整理上一局未完成的时间线") + " (" + s.WorldName + ")");
                    api.RaiseEvent(new ApiEvent { Event = "timemachine_sessions", Message = s.WorldName, Text = s.Id, Current = s.OperationCount });
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exTm)
        {
            Log("[时光机] " + I18nCore.Tr("基线快照失败,已跳过: ") + exTm.Message); // i18n:ignore(日志前缀)
        }

        GameProcess gp;
        try
        {
            ct.ThrowIfCancellationRequested();
            gp = new GameProcess(lc.cmd, gameDir, GameLine, pluginEnv, Py.Str(prep["priority"]), Py.Str(Py.Or(prep.Get("window_title"), "")), start_readers: false);
        }
        catch (Exception)
        {
            // 游戏没起来：这一局拍的基线不再等它结束
            tmLaunch?.Discard();
            throw;
        }
        lock (_gameLock) _gameProc = gp.proc;
        // AI3-moddev:按启动任务 id 登记这个进程(run_test_launch 只关自己那次 launch_game 拉起的进程,
        // 开了「允许多开」时不误关用户正在玩的别的实例)。任务在登记前已被取消(测试启动超时 / 用户点了取消)
        // ⇒ 进程刚起来就关掉,不留一个没人管的游戏窗口。
        var tracked = new TipCL.Core.Launcher.Ai.SystemGameProcess(gp.proc);
        TipCL.Core.Launcher.Ai.LaunchedGames.Register(progress.TaskId, tracked, inst.name, version);
        if (ct.IsCancellationRequested)
        {
            try { tracked.Kill(); } catch (Exception) { }
        }
        long pid = 0;
        try { pid = gp.proc.Id; } catch (Exception) { }
        try
        {
            api.RaiseEvent(new ApiEvent { Event = "game_started", Message = instName, Text = version, Current = pid });
            TipCL.Core.Plugins.PluginHooks.Fire("launch.after", PyDict.Of("instance", instName, "version", version, "pid", pid));
            gp.StartReaders();
        }
        catch (Exception)
        {
            // RC-19：游戏已经起来了、还没进入等待就出错：这一局不能一直被当成「仍在运行」。
            // 基线与 pending 留着，下次启动按遗留会话补整理（游戏还开着世界就继续留着）。
            tmLaunch?.Abandon();
            throw;
        }

        PlaytimeTracker playtime = null;
        try { playtime = new PlaytimeTracker(instName, version); }
        catch (Exception) { playtime = null; }
        playtime?.Start();
        object exitCode = null;
        // RC-15：只有崩溃分析判定崩溃才把会话记成 Crashed（固定保留）。分析在退出之后才做，
        // 后台整理线程等它的结论；等不到（出错 / 超时）才退回按退出码判断（用户点停止不算）。
        var tmCrashSignal = tmSessionWorlds > 0
            ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        bool tmCrashFallback = false;
        bool tmWaited = false;
        try
        {
            exitCode = await Task.Run(() => (object)gp.Wait(), CancellationToken.None).ConfigureAwait(false);
            tmWaited = true;
        }
        finally
        {
            // 时光机:在「游戏已退出」之前同步占住这一局的世界(后台整理线程接手),中间不留空档让回滚 / 重新启动插进来。
            IDisposable tmHold = null;
            if (tmSessionWorlds > 0 && tmLaunch != null)
            {
                try { tmHold = tmLaunch.ReserveEnd(); }
                catch (Exception) { tmHold = null; }
            }
            if (playtime != null)
            {
                try
                {
                    long secs = playtime.Stop();
                    if (Py.Truthy(secs)) Log("本次游玩 " + Py.Str(Playtime.FormatDuration(secs)));
                }
                catch (Exception) { }
            }
            lock (_gameLock)
            {
                if (_gameProc == gp.proc) _gameProc = null;
            }
            TipCL.Core.Launcher.Ai.LaunchedGames.Unregister(progress.TaskId, tracked);
            api.RaiseEvent(new ApiEvent { Event = "game_exited", Message = instName, Text = version, Current = pid });

            // 时光机:退出后算 diff、聚类成「操作」并落时间线。放后台,别让「游戏已退出」等它。
            // 整理完无论有没有操作都推一次 timemachine_sessions(界面据此刷新「正在整理」状态)。
            if (tmSessionWorlds > 0 && tmLaunch != null)
            {
                try { tmCrashFallback = !ct.IsCancellationRequested && (exitCode == null || Py.Int(exitCode) != 0L); }
                catch (Exception) { tmCrashFallback = !ct.IsCancellationRequested; }
                // 等待本身出错（不会走到下面的崩溃分析）：直接按退出码的结论
                if (!tmWaited) tmCrashSignal?.TrySetResult(tmCrashFallback);
                var launchForEnd = tmLaunch;
                var holdForEnd = tmHold;
                var crashTask = tmCrashSignal.Task;
                bool crashFallback = tmCrashFallback;
                _ = Task.Run(async () =>
                {
                    IReadOnlyList<TimelineReport> tmSessions = Array.Empty<TimelineReport>();
                    try
                    {
                        bool tmCrashed = crashFallback;
                        try
                        {
                            tmCrashed = await crashTask.WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
                        }
                        catch (TimeoutException) { }
                        tmSessions = launchForEnd.End(
                            l => api.RaiseEvent(new ApiEvent { Event = "log", Message = l }),
                            holdForEnd, tmCrashed);
                        foreach (var tmS in tmSessions)
                        {
                            if (tmS.OperationCount == 0) continue;
                            string msg = I18nCore.Tr("时光机:") + " " + tmS.WorldName + " " + tmS.OperationCount + " " + I18nCore.Tr("个操作") + " (" + tmS.ChangeCount + " " + I18nCore.Tr("块") + ")";
                            api.RaiseEvent(new ApiEvent { Event = "log", Message = msg });
                        }
                    }
                    catch (Exception exTm)
                    {
                        api.RaiseEvent(new ApiEvent { Event = "log", Message = "[时光机] " + exTm.Message });
                    }
                    finally
                    {
                        try { holdForEnd?.Dispose(); } catch (Exception) { }
                        foreach (var tmS in tmSessions)
                        {
                            api.RaiseEvent(new ApiEvent
                            {
                                Event = "timemachine_sessions",
                                Message = tmS.WorldName,
                                Text = tmS.Id,
                                Current = tmS.OperationCount,
                            });
                        }
                        if (tmSessions.Count == 0)
                        {
                            api.RaiseEvent(new ApiEvent { Event = "timemachine_sessions", Message = "", Text = "", Current = 0 });
                        }
                    }
                });
            }
        }
        try
        {
            if (ct.IsCancellationRequested) tmCrashSignal?.TrySetResult(false); // 用户点了停止：不算崩溃
            ct.ThrowIfCancellationRequested();

            Log("游戏已退出，退出码 " + Py.Str(exitCode));
            LaunchFlow.RunHook(Py.Str(Py.Or(settings.Get("post_launch"), "")), gameDir, Log);
            PyDict crash = Crash.AnalyzeLaunch(inst, exitCode, gp.LastLines(), gp.started_at, cancelled: false, version, new object[] { gameDir });
            tmCrashSignal?.TrySetResult(Py.Truthy(crash.Get("is_crash")));
            TipCL.Core.Plugins.PluginHooks.Fire("game.exit", PyDict.Of(
                "instance", instName, "version", version, "code", exitCode, "crashed", Py.Truthy(crash.Get("is_crash"))));
            if (Py.Truthy(crash.Get("is_crash")))
            {
                Log("[崩溃分析] " + Py.Str(Py.Or(crash.Get("summary"), crash.Get("headline"))));
                throw new GameCrashError(crash);
            }
            progress.Log(I18nCore.Tr("游戏已退出"));
        }
        finally
        {
            tmCrashSignal?.TrySetResult(tmCrashFallback);
        }
    }

    /// <summary>带进度/取消的 DownloadManager（对齐 Windows 版 _dm）。</summary>
    public static DownloadManager MakeDownloader(TaskProgress progress, CancellationToken ct)
    {
        string lastKey = "";
        return new DownloadManager(
            Config.CONFIG.Get("download_threads", 8L),
            (message, done, total) =>
            {
                string text = message ?? "";
                progress.Report(text, done, total);
                if (text.Contains("  |  "))
                {
                    string head = Py.Strip(Py.Split(text, "  |  ", 1)[0], " ·");
                    if (head.Length > 0 && head != lastKey)
                    {
                        lastKey = head;
                        progress.Log(text);
                    }
                }
                else
                {
                    string t2 = Py.Strip(text);
                    if (t2.Length > 0 && t2 != lastKey)
                    {
                        lastKey = t2;
                        progress.Log(t2);
                    }
                }
            },
            () => ct.IsCancellationRequested,
            null, ct);
    }

    /// <summary>解析启动账号（对齐 Windows 版 _require_launch_account）。</summary>
    public static PyDict RequireLaunchAccount(AccountManager accounts, object account, object username)
    {
        if (!IsOfflineAccount(account))
        {
            PyDict a = accounts.GetAccount(account);
            if (a == null)
                throw new LaunchError(Py.Fmt(I18nCore.Tr("账号不存在: {0}"), account));
            return accounts.EnsureValid(a);
        }
        if (accounts.accounts.Count == 0)
            throw new LaunchError(I18nCore.Tr("启动游戏前请先创建一个离线用户（「账号」页 → 添加离线账号）"));
        string name = Py.Strip(Py.Str(Py.Or(username, "")));
        if (name.Length > 0)
        {
            PyDict a = accounts.GetAccount(name);
            if (a == null)
                throw new LaunchError(Py.Fmt(I18nCore.Tr("离线用户「{0}」还没创建，请先到「账号」页添加"), name));
            return accounts.EnsureValid(a);
        }
        return accounts.EnsureValid(accounts.GetActive() ?? ((PyDict)accounts.accounts[0]));
    }

    public static bool IsOfflineAccount(object account)
    {
        string s = Py.S(account);
        if (s.Length != 0 && s != I18nCore.Tr("离线模式")) return s == I18nCore.Tr("离线模式");
        return true;
    }

    /// <summary>归一化 Java 偏好：名字 → exe 路径；找不到原样返回（对齐 normalize_java_pref）。</summary>
    public static object NormalizeJavaPref(object java)
    {
        if (!Py.Truthy(java) || Py.Eq(java, I18nCore.Tr("自动选择")) || Py.Eq(java, "auto") || Py.Eq(java, "default"))
            return I18nCore.Tr("自动选择");
        foreach (PyDict j in Java.AllJavas())
        {
            if (Py.Eq(j.Get("name"), java) || Py.Eq(j.Get("exe"), java))
                return j.Get("exe") ?? java;
        }
        return java;
    }

    private static List<object> ArgList(object o)
    {
        if (o == null) return null;
        if (o is IEnumerable<object> seq && o is not string)
            return seq.ToList();
        if (Py.Truthy(o)) return new List<object> { o };
        return null;
    }
}

/// <summary>实例解析助手（对齐 Windows 版 BackendApi._instance）。</summary>
public static class InstancesApi
{
    public static Instance EnsureInstance(object name = null)
    {
        name = Py.Or(name, Instances.EffectiveDefault());
        var inst = new Instance(Py.S(name));
        if (!LocalFs.IsDir(inst.path))
            inst.Create();
        else
            inst.EnsureStandardDirs();
        return inst;
    }

    /// <summary>R36-F1:只读解析实例——目录不存在绝不 Create()(对齐 Windows 版 BackendApi._instance_ro)。
    /// 只读后端(预检 / 导出启动脚本 / 构建启动命令等)一律走这里,修“删掉后被重建”。</summary>
    public static Instance ResolveNoCreate(object name = null)
    {
        name = Py.Or(name, Instances.EffectiveDefault());
        var inst = new Instance(Py.S(name));
        if (LocalFs.IsDir(inst.path))
            inst.EnsureStandardDirs();
        return inst;
    }

    /// <summary>
    /// 只查不改:名字确实指向一个**已存在**的实例才返回它,否则 null。
    /// 与 <see cref="EnsureInstance"/> 的关键差别是**绝不创建**,也绝不把未知名字吞成根实例。
    /// 供 CLI 前置校验使用(实例名打错 / 实例被删时不能静默落到默认实例,
    /// 否则快捷方式会在另一个游戏目录里启动 —— 存档与模组全不对)。
    /// 注意:`Instances.ResolveName` 在「单根模式」下会把任何未知名字解析成根实例,
    /// 所以这里还要比对请求名本身,不能只看解析结果。
    /// </summary>
    public static Instance FindInstance(object name = null)
    {
        if (!Py.Truthy(name))
            return null;
        string requested = Py.SS(name);
        if (requested.Length == 0)
            return null;
        string resolved = Instances.ResolveName(requested);
        if (resolved.Length == 0)
        {
            // 解析成根实例:只有请求名本来就是根实例名时才认(单根模式下未知名字也会落到这里)
            if (!string.Equals(requested, Instances.RootName(), StringComparison.Ordinal))
                return null;
            resolved = Instances.RootName();
        }
        if (!LocalFs.IsDir(Instances.GetInstancePath(resolved)))
            return null;
        return new Instance(resolved);
    }
}
