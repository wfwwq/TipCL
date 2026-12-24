using System;
using System.IO;
using Xunit;

namespace TipCL.Tests;

public sealed class CrashExportSourceTests
{
    [Fact]
    public void CrashExportOffersZipExtensionNotText()
    {
        DirectoryInfo? root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "TipCL.Linux.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root!.FullName, "windos", "src", "TipCL", "Pages", "CrashUi.cs"));
        Assert.Contains("I18n.L(\"压缩包 (*.zip)|*.zip\"), \"tipcl-crash.zip\"", source);
        Assert.DoesNotContain("tipcl-crash.txt", source);
    }
}
