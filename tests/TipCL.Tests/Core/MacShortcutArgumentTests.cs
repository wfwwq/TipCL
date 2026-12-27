using System.Diagnostics;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacShortcutArgumentTests
{
    [Fact]
    public void SharedFrameworkShortcutKeepsTheApplicationAsTheFirstArgument()
    {
        string app = System.IO.Path.GetFullPath("App Folder/TipCL.App.dll");
        string host = System.IO.Path.GetFullPath("Shared Runtime/dotnet");
        Assert.Equal(new[] { host, app }, Shortcut.ResolveLauncherCommand(host, app, null, null));
        // A self-contained application starts directly and never gets its DLL as a second argument.
        string packed = System.IO.Path.GetFullPath("App Folder/TipCL.App");
        Assert.Equal(new[] { packed }, Shortcut.ResolveLauncherCommand(packed, app, null, null));
    }

    [Theory]
    [InlineData("O'Brien")]
    [InlineData("Weekend World")]
    [InlineData("周末 \"世界\"")]
    [InlineData("")]
    public void ShReceivesOneUnchangedArgument(string name)
    {
        if (OperatingSystem.IsWindows()) return;
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("set -- " + Shortcut.MacShellQuote(name) + "; printf '%s:%s' \"$#\" \"$1\"");
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        Assert.Equal("1:" + name, output);
    }
}
