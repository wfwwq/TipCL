using System;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// 测试隔离守卫:测试进程里 GameDirDetector 必须关闭。否则新建配置时会扫各固定盘根的
/// .minecraft,把 instances_dir 指到用户真实的游戏目录(曾经是 E:\.minecraft,被塞进几百个
/// 测试实例与存档,还让依赖「目录里没有同名世界」的用例随上一轮残留而失败)。见 TestIsolation.cs。
/// </summary>
public class GameDirIsolationTests
{
    [Fact]
    public void TestProcess_DisablesGameDirScan()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable(GameDirDetector.DisableEnvVar));
    }

    [Fact]
    public void FindExisting_ReturnsNull_WhenScanDisabled()
    {
        Assert.Null(GameDirDetector.FindExisting());
    }
}
