// F11：默认布局的版本行必须有「⋯」菜单 —— 复制一份 / 修复(补全缺失文件) / 重命名
// 这些动作不能只挂在版本管理页的行菜单里，实例库与实例详情都要有可达入口。
using System;
using System.IO;
using Xunit;

namespace TipCL.Tests.App;

public class VersionRowMenuEntryTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "TipCL.App", "TipCL.App.csproj")))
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
    public void DefaultLibraryAndInstanceDetailVersionRowsUseTheSharedVersionMenu()
    {
        string library = Source("src/TipCL.App/Pages/Library/LibraryPage.cs");
        string row = Between(library, "private Border BuildVerRow(", "private ");
        Assert.Contains("IconBtn(\"More\"", row);
        Assert.Contains("VersionRowMenu.Show", row);

        string detail = Source("src/TipCL.App/Pages/Library/InstanceDetailPage.cs");
        string settings = Between(detail, "else if (seg == 4)", "if (token != _loadToken");
        Assert.Contains("VersionRowMenu.Show", settings);

        string menu = Source("src/TipCL.App/Pages/Version/VersionRowMenu.cs");
        Assert.Contains("复制一份", menu);
        Assert.Contains("修复(补全缺失文件)", menu);
        Assert.Contains("重命名", menu);
    }
}
