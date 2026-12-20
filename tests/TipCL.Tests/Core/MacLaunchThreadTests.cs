using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacLaunchThreadTests
{
    [Theory]
    [InlineData("17w18b", false, false)]
    [InlineData("17w42a", false, false)]
    [InlineData("17w43a", false, true)]
    [InlineData("18w01a", false, true)]
    [InlineData("1.12.2", false, false)]
    [InlineData("1.13", false, true)]
    [InlineData("晨光", true, true)]
    [InlineData("26.1", true, true)]
    [InlineData("未知版本", false, false)]
    public void FallbackUsesActiveGlfwOrTheActualVanillaBoundary(string id, bool glfw, bool expected)
        => Assert.Equal(expected, McLauncher.NeedsStartOnFirstThread(id, glfw));
}
