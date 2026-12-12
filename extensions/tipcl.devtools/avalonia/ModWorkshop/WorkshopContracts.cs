// AI-workshop（模组工坊）：内置 AI 自己写、自己编译 MC 模组所需的最小契约。
//
// 分工（为什么不把 Gradle 暴露给模型）：
//   · 模型只拿得到「建工程 / 编一次 / 装进实例 / 清缓存」四个工具，永远拿不到任意命令执行；
//   · 真正落到进程的只有一条命令（工具链里那份 Gradle 跑 `build`），可执行文件、工作目录、参数都由本包拼；
//   · 所以「AI 写模组」的能力边界 = 工坊目录 + 一条固定的构建命令。
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>一个受支持的「加载器 × MC 版本」组合；模板、Java 版本、Gradle 版本都钉在这里。</summary>
public sealed record WorkshopCombo(
    string Loader,
    string Mc,
    string LoaderVersion,
    int JavaMajor,
    string GradleVersion,
    string TemplateApiVersion)
{
    /// <summary>给模型 / 界面看的稳定 id：fabric-1.20.1。</summary>
    public string Id => Loader + "-" + Mc;

    public override string ToString() => Id;
}

/// <summary>装好的一套工具链：JDK 目录 + Gradle 目录（都在工坊缓存下）。</summary>
public sealed record WorkshopToolchain(string Home, string JavaHome, string GradleHome, string? GradleUserHome = null)
{
    public string JavaExe => System.IO.Path.Combine(JavaHome, "bin",
        Utils.IS_WINDOWS ? "java.exe" : "java");

    public string GradleExe => System.IO.Path.Combine(GradleHome, "bin",
        Utils.IS_WINDOWS ? "gradle.bat" : "gradle");

    /// <summary>构建子进程用的环境变量：JAVA_HOME 指向这套 JDK，PATH 里只放它和系统目录。</summary>
    public IDictionary<string, string> BuildEnv()
    {
        string sep = Utils.IS_WINDOWS ? ";" : ":";
        string path = System.IO.Path.Combine(JavaHome, "bin") + sep + (Environment.GetEnvironmentVariable("PATH") ?? "");
        var env = new Dictionary<string, string>
        {
            ["JAVA_HOME"] = JavaHome,
            ["PATH"] = path,
            // Gradle 自己的 daemon 也要跟着这套 JDK；关掉 daemon 让一次构建结束就释放内存（本机常是低配）。
            ["GRADLE_OPTS"] = "-Dorg.gradle.daemon=false -Dorg.gradle.java.home=" + JavaHome,
        };
        // 依赖缓存也放进工坊：否则「清理工坊」清不掉 ~/.gradle 里的几百 MB，用户看到的占用和实际不符。
        if (!string.IsNullOrEmpty(GradleUserHome))
        {
            env["GRADLE_USER_HOME"] = GradleUserHome;
        }
        return env;
    }
}

/// <summary>一次构建的结果。输出已经在 <see cref="Output"/> 里截断到上限。</summary>
public sealed record WorkshopRunResult(int ExitCode, string Output, bool TimedOut, bool Cancelled)
{
    public bool Ok => ExitCode == 0 && !TimedOut && !Cancelled;
}

/// <summary>准备工具链（下载 / 解压 / 校验），失败抛异常。</summary>
public interface IWorkshopToolchainProvider
{
    Task<WorkshopToolchain> EnsureAsync(WorkshopCombo combo, Action<string> log, CancellationToken ct);
}

/// <summary>在工坊目录里跑那条固定的构建命令。</summary>
public interface IWorkshopRunner
{
    Task<WorkshopRunResult> RunAsync(WorkshopToolchain tc, string workDir, IReadOnlyList<string> args,
        TimeSpan timeout, Action<string> log, CancellationToken ct);
}

/// <summary>
/// 可替换的实现入口（测试注入假工具链 / 假 runner；见 tests 里的 WorkshopIntegrationTests）。
/// 生产默认值在 <see cref="WorkshopHost.Reset"/> 里创建，跟 ModDevHost 的注入风格一致。
/// </summary>
public static class WorkshopHost
{
    private static readonly object Gate = new();

    public static IWorkshopToolchainProvider? ToolchainProvider { get; set; }

    public static IWorkshopRunner? Runner { get; set; }

    /// <summary>构建的硬超时（默认 20 分钟：首次构建要下依赖 + 反编译，慢机器上 10 分钟打不住）。</summary>
    public static TimeSpan BuildTimeout { get; set; } = TimeSpan.FromMinutes(20);

    public static IWorkshopToolchainProvider Toolchain
    {
        get
        {
            lock (Gate)
            {
                return ToolchainProvider ??= new WorkshopToolchainProvider();
            }
        }
    }

    public static IWorkshopRunner CommandRunner
    {
        get
        {
            lock (Gate)
            {
                return Runner ??= new WorkshopProcessRunner();
            }
        }
    }

    /// <summary>测试用：恢复默认实现与默认超时。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            ToolchainProvider = null;
            Runner = null;
            BuildTimeout = TimeSpan.FromMinutes(20);
        }
    }
}
