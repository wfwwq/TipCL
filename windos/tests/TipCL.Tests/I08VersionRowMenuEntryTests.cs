using System;
using System.IO;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// F11：W 实例库的版本行也要有「⋯」菜单——复制一份 / 修复(补全缺失文件) / 重命名
/// 这些版本动作原来只在 VersionManagePage 的行菜单里。WPF 控件在 net8 测试宿主里
/// 实例化不了，按源码接线断言（同 R35WinFix2Tests 的做法）。
/// </summary>
public class I08VersionRowMenuEntryTests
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

    private static string Source(string rel)
        => File.ReadAllText(Path.Combine(Root(), rel.Replace('/', Path.DirectorySeparatorChar)));

    private static string Between(string src, string startMarker, string endMarker)
    {
        int a = src.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(a >= 0, "找不到:" + startMarker);
        int b = src.IndexOf(endMarker, a + startMarker.Length, StringComparison.Ordinal);
        Assert.True(b > a, "找不到:" + endMarker);
        return src.Substring(a, b - a);
    }

    [Fact]
    public void LibraryVersionRowReachesTheSharedVersionMenu()
    {
        string library = Source("src/TipCL/Pages/LibraryPage.cs");
        string row = Between(library, "private UIElement BuildVerRow(Ver v)", "private ");
        Assert.Contains("版本设置", row);
        Assert.Contains("VersionRowMenu.Show", row);
        Assert.Contains("I18n.L(\"更多\")", row);

        string menu = Source("src/TipCL/Pages/VersionRowMenu.cs");
        Assert.Contains("复制一份", menu);
        Assert.Contains("修复（补全缺失文件）", menu);
        Assert.Contains("重命名", menu);
    }

    [Fact]
    public void VersionManagePageStillUsesTheSameSharedMenu()
    {
        string page = Source("src/TipCL/Pages/VersionManagePage.cs");
        string menu = Between(page, "private void VerMenu(", "private void FolderMenu(");
        Assert.Contains("VersionRowMenu.Show(anchor, _folder, v.Id, v.Hidden, LoadAsync)", menu);
    }
}
