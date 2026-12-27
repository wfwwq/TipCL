using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class JavaExecutablePreferenceTests
{
    [Theory]
    [InlineData("bin")]
    [InlineData("Vendor.jdk/Contents/Home/bin")]
    public void InstalledMixedRuntimeKeepsTheNativeExecutableAndRespectsExplicitHints(string relativeBin)
    {
        using var home = new TempTipclHome();
        string root = Path.Combine(Config.CONFIG.java_dir, "mixed-jdk");
        string bin = Directory.CreateDirectory(Path.Combine(root, relativeBin)).FullName;
        string windows = Path.Combine(bin, "java.exe"), unix = Path.Combine(bin, "java");
        File.WriteAllText(windows, "inert Windows fixture");
        File.WriteAllText(unix, "inert Unix fixture");
        File.WriteAllText(Path.Combine(root, "runtime.meta.json"), "{\"major\":21}");

        string native = OperatingSystem.IsWindows() ? windows : unix;
        Assert.Equal(native, Path.GetFullPath(Utils.FindExecutable(root)));
        var installed = Java.ListInstalledJavas().Cast<PyDict>().Single(j => Py.S(j.Get("name")) == "mixed-jdk");
        Assert.Equal(native, Path.GetFullPath(Py.S(installed.Get("exe"))));
        Assert.Equal(windows, Path.GetFullPath(Utils.FindExecutable(root, "java.exe")));
        File.Delete(native);
        Assert.Equal(OperatingSystem.IsWindows() ? unix : windows, Path.GetFullPath(Utils.FindExecutable(root)));
    }
}
