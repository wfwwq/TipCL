// F8：A 启动页「自定义主页」把本地 HTML 源码原样贴进新闻条，主区域仍是默认英雄区。
// 本构建没有内嵌网页渲染器（WebView 只覆盖 Linux WebKitGTK / macOS WKWebView），
// 所以产品行为改成「自定义主页文本」：只显示剥掉标签后的纯文本摘要，不承诺渲染 HTML。
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CustomHomepageTests
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    private const string Html =
        "<!doctype html>\n" +
        "<html><head><meta charset=\"utf-8\"><title>S08 自定义主页</title>\n" +
        "<style>body{margin:0;background:#123;color:#fff}</style>\n" +
        "</head><body><h1>S08 CUSTOM HOME OK</h1>" +
        "<p>这是本地 HTML 主页的取证标记 2026-12-20</p></body></html>";

    [Fact]
    public void HtmlSource_IsReducedToReadableText()
    {
        string text = CustomHomeText.Extract(Html);

        Assert.DoesNotContain("<!doctype", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<html", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("body{", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<h1", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("S08 自定义主页", text, StringComparison.Ordinal);
        Assert.Contains("S08 CUSTOM HOME OK", text, StringComparison.Ordinal);
        Assert.Contains("取证标记 2026-12-20", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainText_IsKeptAndWhitespaceCollapsed()
    {
        Assert.Equal("第一行 第二行", CustomHomeText.Extract("第一行\n\n  第二行  "));
    }

    [Fact]
    public void EntitiesAreDecoded_AndScriptsAndCommentsDropped()
    {
        string text = CustomHomeText.Extract(
            "<html><body><!-- 隐藏注释 --><script>alert('x')</script><p>a &amp; b &lt;c&gt;</p></body></html>");

        Assert.Equal("a & b <c>", text);
    }

    [Fact]
    public void Clip_AddsEllipsisOnlyWhenTooLong()
    {
        Assert.Equal("abc", CustomHomeText.Clip("abc", 3));
        Assert.Equal("abc…", CustomHomeText.Clip("abcdef", 3));
    }

    [Fact]
    public Task LaunchPage_ShowsPlainText_NotHtmlSource() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previous = Utils.ROOT;
        string home = Directory.CreateTempSubdirectory("tipcl-f8-").FullName;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string path = Path.Combine(home, "homepage.html");
            File.WriteAllText(path, Html);
            Config.CONFIG.Set("homepage_mode", "custom");
            Config.CONFIG.Set("custom_homepage", path);

            var page = new LaunchPage();
            var load = (Task)typeof(LaunchPage).GetMethod("LoadNewsAsync", Flags)!.Invoke(page, null)!;
            await load;

            var host = (StackPanel)typeof(LaunchPage).GetField("_newsHost", Flags)!.GetValue(page)!;
            var ticker = (TextBlock)typeof(LaunchPage).GetField("_newsTicker", Flags)!.GetValue(page)!;
            string shown = string.Join("\n", host.Children.OfType<TextBlock>().Select(t => t.Text));

            Assert.DoesNotContain("<!doctype", shown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<html", shown, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("S08 CUSTOM HOME OK", shown, StringComparison.Ordinal);
            Assert.DoesNotContain("<!doctype", ticker.Text ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("S08 自定义主页", ticker.Text ?? "", StringComparison.Ordinal);
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
