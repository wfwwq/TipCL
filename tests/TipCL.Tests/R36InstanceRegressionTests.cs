using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.App.Common;
using TipCL.App.Common.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.App;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// R36 实例回归修复(Linux 端;设计见 _r36/win/progress/R36-DESIGN.md)。口径与 Windows 端一致:
/// F2 根恒可见 / F1 只读路径不建目录 / F3 默认回落根 / F5 清理应用数据红线;F4 走源码级门禁。
/// 全程用测试隔离根(TestIsolation 模块初始化器),绝不碰真实用户目录。
/// </summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public sealed class R36InstanceRegressionTests
{
    private readonly IApi _api = InProcessApi.Instance;

    private static string NewName() => "r36-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    // ————— F2:根恒可见 —————

    [Fact]
    public void ListInstancesAlwaysPutsRootFirst()
    {
        string child = NewName();
        new Instance(child).Create();
        try
        {
            List<string> list = Instances.ListInstances().Select(Py.Str).ToList();
            Assert.NotEmpty(list);
            Assert.Equal(Instances.RootName(), list[0]);
            Assert.Contains(child, list);
        }
        finally
        {
            try { new Instance(child).Delete(); } catch (Exception) { }
        }
    }

    // ————— F1:只读路径绝不建目录 —————

    [Fact]
    public void ReadPathDoesNotRecreateDeletedInstanceDir()
    {
        string child = NewName();
        new Instance(child).Create();
        string dir = Instances.GetInstancePath(child);
        Assert.True(Directory.Exists(dir));

        Directory.Delete(dir, recursive: true);
        Assert.False(Directory.Exists(dir));

        // 只读后端(列举版本)不得因为目录不存在而把它重建
        TestApp.Run(() => _api.CallAsync<object>("get_installed_versions", new { instance = child }).GetAwaiter().GetResult());
        Assert.False(Directory.Exists(dir), "只读调用把删掉的实例目录重建了");
    }

    [Fact]
    public void ResolveNoCreateNeverCreates()
    {
        string child = NewName();
        string dir = Instances.GetInstancePath(child);
        Assert.False(Directory.Exists(dir));
        Instance inst = InstancesApi.ResolveNoCreate(child);
        Assert.False(Directory.Exists(inst.path), "ResolveNoCreate 建了目录");
    }

    // ————— F3:默认回落根 —————

    [Fact]
    public void EffectiveDefaultFallsBackToRootWhenDefaultMissing()
    {
        string prev = Py.S(Config.CONFIG.Get("default_instance", ""));
        string ghost = NewName();
        Config.CONFIG.Set("default_instance", ghost);
        try
        {
            Assert.Equal(Instances.RootName(), Instances.EffectiveDefault());
            Assert.False(Directory.Exists(Instances.GetInstancePath(ghost)));
            // 不会凭空造出一个名为 default 的子实例
            Assert.False(Directory.Exists(Instances.GetInstancePath("default")));
        }
        finally
        {
            Config.CONFIG.Set("default_instance", prev);
        }
    }

    // ————— F5:清理应用数据红线 —————

    [Fact]
    public void CleanAppDataClearsCacheButNeverTouchesGameDir()
    {
        string root = Utils.ROOT;
        string cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "junk.bin"), "junk");

        string games = Config.CONFIG.instances_dir;
        Directory.CreateDirectory(games);
        string keep = Path.Combine(games, "keep.txt");
        File.WriteAllText(keep, "precious");

        TestApp.Run(() => _api.CallAsync<PyDict>("clean_app_data", new { scope = "all_but_games" }).GetAwaiter().GetResult());

        Assert.False(Directory.Exists(cache), "缓存应被清掉");
        Assert.True(File.Exists(keep), "游戏目录 / 存档绝不能被动");
    }

    // ————— F4 / F5 源码级门禁(界面代码不在测试宿主里跑) —————

    [Fact]
    public void InstallPageDefaultsToCurrentInstanceNotVersionName()
    {
        string src = RepoSource("src/TipCL.App/Pages/Install/InstallPage.cs");
        Assert.Contains("ApplyDefaultInstanceAsync", src);
        Assert.DoesNotContain("_lastAutoName = k == 0 ? _ver", src);
        Assert.DoesNotContain("UiClass.Input(\"\", version)", src);
    }

    [Fact]
    public void CleanAppDataBackendGuardsAgainstGameDirs()
    {
        string api = RepoSource("src/TipCL.App/Common/Api.cs");
        Assert.Contains("case \"clean_app_data\"", api);
        Assert.Contains("AppDataTargets", api);
        string core = RepoSource("src/TipCL.Core/Launcher/Instances.cs");
        Assert.Contains("public static string EffectiveDefault()", core);
        string launch = RepoSource("src/TipCL.App/Common/Launch/LaunchCore.cs");
        Assert.Contains("public static Instance ResolveNoCreate(", launch);
    }

    private static string RepoSource(string rel)
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TipCL.Linux.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, rel.Replace('/', Path.DirectorySeparatorChar)));
    }
}
