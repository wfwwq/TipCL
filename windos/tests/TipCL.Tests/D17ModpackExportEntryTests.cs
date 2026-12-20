using System;
using System.IO;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// F10(D17)：W 顶栏没有版本管理入口，整合包导出只挂在不可达的 InstancePage/VersionManagePage。
/// 实例库文件夹菜单必须能直接到两种导出格式（WPF 控件在 net8 测试宿主里实例化不了，按源码接线断言）。
/// </summary>
public class D17ModpackExportEntryTests
{
    private static string Root()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TipCL.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Between(string src, string startMarker, string endMarker)
    {
        int a = src.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(a >= 0, "找不到:" + startMarker);
        int b = src.IndexOf(endMarker, a + startMarker.Length, StringComparison.Ordinal);
        Assert.True(b > a, "找不到:" + endMarker);
        return src.Substring(a, b - a);
    }

    [Fact]
    public void LibraryFolderMenuReachesBothModpackExportFormats()
    {
        string src = File.ReadAllText(Path.Combine(Root(), "src", "TipCL", "Pages", "LibraryPage.cs"));
        string menu = Between(src, "private void FolderMenu(", "private async Task PickJavaAsync(");

        Assert.Contains("导出 Modrinth 整合包", menu);
        Assert.Contains("导出 CurseForge 整合包", menu);
        Assert.Contains("ModpackExportPolicy.Require", menu);
        Assert.Contains("Dlg.SaveFile", menu);
        Assert.Contains("StartTaskAsync(\"export_modpack\"", menu);
    }
}
