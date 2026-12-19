using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.App.Common;
using TipCL.App.Common.Ai;
using TipCL.App.Pages.Ai;
using TipCL.App.Shell;
using TipCL.Core;
using Client = TipCL.Core.Launcher.Ai.Client;

using Xunit;

namespace TipCL.Tests.App;

/// <summary>
/// M4-H P5 AI 页回归:AI 助手不再是占位页 —— 页面能构建、外壳能导航进去,标题栏 AI 药丸钮有落点。
/// (对话本身的流式解析由 Core/AiClientTests 覆盖;这里不做联网断言。)
/// </summary>
public class AiPageTests
{
    [Fact]
    public void NegativeVisionKeepsTextAndDoesNotInspectPendingImages()
    {
        const string text = "  user text, including literal.png  ";
        int reads = 0, encodes = 0;
        IEnumerable<string> Pending()
        {
            reads++;
            yield return "pending-label.png";
        }

        var content = AiImageInput.ComposeUserContent(text, Pending(), false, _ => { encodes++; return "symbol"; });
        Assert.Equal(text, Assert.IsType<string>(content));
        Assert.Equal(0, reads);
        Assert.Equal(0, encodes);
    }

    [Fact]
    public void ImagePathNotesOnlyDescribeSuccessfullyComposedImageBlocks()
    {
        const string text = "keep original text";
        var labels = new[] { "included-label.png", "omitted-label.png", "included-label.jpg" };
        var content = AiImageInput.ComposeUserContent(text, labels, true,
            label => label == "omitted-label.png" ? "" : "symbol");
        var blocks = Assert.IsType<List<object>>(content).Cast<PyDict>().ToArray();
        string note = Py.S(blocks[0].Get("text"));
        Assert.StartsWith(text, note);
        Assert.Contains("included-label.png", note);
        Assert.DoesNotContain("omitted-label.png", note);
        Assert.DoesNotContain("included-label.jpg", note);
        Assert.Equal(new[] { "text", "image_url", "image_url" }, blocks.Select(block => Py.S(block.Get("type"))));
        Assert.Equal(text, AiImageInput.ComposeUserContent(text, labels, true, _ => ""));
    }

    [Fact]
    public void AiPage_Constructs() => TestApp.Run(() =>
    {
        var page = new AiPage();
        Assert.Equal("ai", page.PageId);
        Assert.Equal("AI 助手", page.PageTitle);
        Assert.NotNull(page.Content);
    });

    [Fact]
    public void Shell_Navigates_ToAiPage() => TestApp.Run(() =>
    {
        var win = new MainWindow();
        win.Navigate("ai");
        Assert.Equal("ai", win.CurrentPageId);
        Assert.IsType<AiPage>(win.CurrentPage);
    });

    /// <summary>
    /// 端点解析的键要与 Core 真实输出一致(mode/model/url)——页面头部按 mode 显示「内置网关 / 自定义端点」,
    /// 并据此判断「是否已配置」。自定义端点缺地址时必须抛错(页面折成「未配置」引导)。
    /// </summary>
    [Fact]
    public void Endpoint_ExposesModeAndModel()
    {
        var custom = Client.ResolveEndpoint(PyDict.Of(
            "ai_mode", "custom",
            "ai_base_url", "http://127.0.0.1:1/v1",
            "ai_model", "test-model"));
        Assert.Equal("custom", Py.S(custom.Get("mode")));
        Assert.Equal("test-model", Py.S(custom.Get("model")));
        Assert.EndsWith("/chat/completions", Py.S(custom.Get("url")));

        // 地址为空时 Core 判定为内置模式(不抛),页面据此显示内置网关标签
        var builtin = Client.ResolveEndpoint(PyDict.Of("ai_mode", "custom", "ai_base_url", ""));
        Assert.Equal("builtin", Py.S(builtin.Get("mode")));
    }
}
