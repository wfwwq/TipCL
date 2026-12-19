using System.Collections.Generic;
using TipCL.App.Session;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

public sealed class ShortcutArgumentTests
{
    [Theory]
    [InlineData("run")]
    [InlineData("launch")]
    [InlineData("winter preview")]
    public void ShortcutTargetRoundTripsWithoutExecutingOrWriting(string version)
    {
        const string instance = "Shared profile";
        const string account = "Selected profile";
        Assert.Equal(version, Utils.SafeVersionId(version));
        var target = CommandLine.Parse(Shortcut.LaunchArgs(instance, version, "Unused profile", account));
        Assert.Equal(CliKind.Launch, target.Kind);
        Assert.Empty(target.Error);
        Assert.Equal(instance, target.Instance);
        Assert.Equal(version, target.Version);
        Assert.Equal(account, target.Account);
        Assert.Empty(target.Username);
        Assert.False(target.Force);
        Assert.False(target.PrintOnly);
    }

    [Theory]
    [InlineData("launch", "launch", "--print-command")]
    [InlineData("run", "run", "--print")]
    [InlineData("run", "ordinary version", "--print-command")]
    public void LongInstanceAndRunAliasKeepExistingFlags(string verb, string version, string print)
    {
        var args = new List<string> { "--instance", "Sample instance", verb, version,
            "--username", "Selected local name", "--force", print };
        var target = CommandLine.Parse(args);
        Assert.Equal(CliKind.Launch, target.Kind);
        Assert.Empty(target.Error);
        Assert.Equal("Sample instance", target.Instance);
        Assert.Equal(version, target.Version);
        Assert.Equal("Selected local name", target.Username);
        Assert.Empty(target.Account);
        Assert.True(target.Force);
        Assert.True(target.PrintOnly);
    }

    [Fact]
    public void MissingVersionAndNonLaunchRequestsRemainUnchanged()
    {
        Assert.NotEmpty(CommandLine.Parse(new[] { "-i", "Sample instance", "run" }).Error);
        Assert.Equal(CliKind.None, CommandLine.Parse(new[] { "--smoke" }).Kind);
    }
}
