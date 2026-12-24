using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class LaunchBatLiteralTests
{
    [Fact]
    public void ExportEscapesPercentAndDisablesDelayedExpansion()
    {
        using var home = new TestHome();
        string dest = Path.Combine(home.Dir, "launch.bat");
        VersionOps.ExportLaunchBat(dest, new object[] { @"C:\Java %JAVA%\bin\java.exe", "literal%PATH%", "!literal!", "%0" }, @"C:\Games\%world%!test!");
        string text = File.ReadAllText(dest);
        Assert.Contains("setlocal DisableDelayedExpansion\r\n", text);
        Assert.Contains("cd /d \"C:\\Games\\%%world%%!test!\" || exit /b 1\r\n", text);
        Assert.Contains("\"C:\\Java %%JAVA%%\\bin\\java.exe\" literal%%PATH%% !literal! %%0\r\n", text);
    }

    [Fact]
    public void ExportKeepsEmptyAndParenthesizedArguments()
    {
        using var home = new TestHome();
        string dest = Path.Combine(home.Dir, "launch.bat");
        VersionOps.ExportLaunchBat(dest, new object[] { "java", "-Dflag=plain", "", @"C:\Games\pack(1)\mods", "two words" }, @"C:\Games");
        string text = File.ReadAllText(dest);
        Assert.Contains("java -Dflag=plain \"\" \"C:\\Games\\pack(1)\\mods\" \"two words\"\r\n", text);
    }

    [Fact]
    public void ExportUsesSingleWindowsLineBreaksAndStopsWhenDirectoryChangeFails()
    {
        using var home = new TestHome();
        string dest = Path.Combine(home.Dir, "launch.bat");
        VersionOps.ExportLaunchBat(dest, new object[] { "java", "-version" }, @"C:\Games");
        string text = File.ReadAllText(dest);
        Assert.Equal("@echo off\r\nsetlocal DisableDelayedExpansion\r\nchcp 65001 >nul\r\ncd /d \"C:\\Games\" || exit /b 1\r\njava -version\r\npause\r\n", text);
    }

    [Fact]
    public void MultilineArgumentCannotOverwritePreviouslyExportedScript()
    {
        using var home = new TestHome();
        string dest = Path.Combine(home.Dir, "launch.bat");
        File.WriteAllText(dest, "prior script");
        Assert.Throws<VersionOpError>(() => VersionOps.ExportLaunchBat(dest, new object[] { "java", "line1\r\nline2" }, @"C:\Games"));
        Assert.Equal("prior script", File.ReadAllText(dest));
    }
    [Fact]
    public void ExportDoublesTheTrailingBackslashInsideAnArgumentQuote()
    {
        using var home = new TestHome();
        string dest = Path.Combine(home.Dir, "launch.bat");
        VersionOps.ExportLaunchBat(dest, new object[] { "java", @"C:\Game Dir\", "next" }, @"C:\Games");
        Assert.Contains("java \"C:\\Game Dir\\\\\" next\r\n", File.ReadAllText(dest));
    }

}
