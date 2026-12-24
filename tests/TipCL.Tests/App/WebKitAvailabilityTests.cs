// M4-H P6:内嵌 WebKitGTK 网页容器的纯逻辑测试。
//
// 真机渲染不走单测(要 Xvfb + WebKitGTK),由
// `TipCL.App --webview-smoke <url> <out.png>` 截图验证。
// 这里覆盖两块可注入、可判定的部分:
//   1. 运行时探测:libwebkit2gtk / python3 / python3-gi 的 8 种组合中有代表性的几种;
//   2. 降级决策:缺库时必须走外置浏览器,而不是假装内嵌。
using System;
using System.Collections.Generic;
using Avalonia.Controls;
using TipCL.App.Pages.Plugins;
using TipCL.App.WebView;
using Xunit;

namespace TipCL.Tests.App;

public class WebKitAvailabilityTests
{
    [Fact]
    public void GtkEmbedKeepsTheAddressRequestedBeforeAttachment() => TestApp.Run(() =>
    {
        var embed = new WebKitEmbed("file:///first.html");
        embed.Navigate("file:///second.html");
        embed.Reload();
        Assert.Equal("file:///second.html", embed.CurrentUrl);
    });

    private sealed class FakeProbe : IWebKitProbe
    {
        public bool HasLibWebKit { get; init; } = true;
        public bool HasPython { get; init; } = true;
        public bool HasPythonGi { get; init; } = true;
    }

    private sealed class CountingProbe : IWebKitProbe
    {
        public int LibCalls { get; private set; }
        public int PythonCalls { get; private set; }
        public int GiCalls { get; private set; }

        public bool HasLibWebKit
        {
            get { LibCalls++; return true; }
        }

        public bool HasPython
        {
            get { PythonCalls++; return true; }
        }

        public bool HasPythonGi
        {
            get { GiCalls++; return true; }
        }
    }

    [Fact]
    public void Detect_AllPresent_IsAvailable()
    {
        WebKitCheck check = WebKitAvailable.Detect(new FakeProbe());

        Assert.True(check.Available);
        Assert.Equal("", check.Why);
    }

    [Fact]
    public void Detect_MissingLib_ExplainsLibWebKit()
    {
        WebKitCheck check = WebKitAvailable.Detect(new FakeProbe { HasLibWebKit = false });

        Assert.False(check.Available);
        Assert.Contains("libwebkit2gtk-4.1", check.Why);
    }

    [Fact]
    public void Detect_MissingPython_ExplainsPython()
    {
        WebKitCheck check = WebKitAvailable.Detect(new FakeProbe { HasPython = false });

        Assert.False(check.Available);
        Assert.Contains("python3", check.Why);
    }

    [Fact]
    public void Detect_MissingPythonGi_ExplainsGiBinding()
    {
        WebKitCheck check = WebKitAvailable.Detect(new FakeProbe { HasPythonGi = false });

        Assert.False(check.Available);
        Assert.Contains("gi", check.Why);
        Assert.Contains("WebKit2 4.1", check.Why);
    }

    [Fact]
    public void Check_CachesProbeResult()
    {
        var probe = new CountingProbe();
        WebKitAvailable.UseProbeForTests(probe);
        try
        {
            Assert.True(WebKitAvailable.Available);
            Assert.True(WebKitAvailable.Available);
            Assert.Equal(1, probe.LibCalls);
            Assert.Equal(1, probe.PythonCalls);
            Assert.Equal(1, probe.GiCalls);
        }
        finally
        {
            WebKitAvailable.UseProbeForTests(null);
        }
    }

    [Fact]
    public void Policy_MissingLib_OpensExternalBrowser()
    {
        var check = new WebKitCheck(false, "缺 libwebkit2gtk-4.1.so.0");

        WebViewPlan plan = WebViewPolicy.Decide(check, x11: true);

        Assert.False(plan.Embed);
        Assert.True(plan.OpenExternal);
        Assert.Contains("系统缺 libwebkit2gtk-4.1-0，已在浏览器打开", plan.Notice);
    }

    [Fact]
    public void Policy_Mac_AlwaysEmbeds()
    {
        // macOS:WKWebView 是系统框架,不需要 WebKitGTK 探测,也没有 X11 这回事
        WebViewPlan plan = WebViewPolicy.DecideMac();
        Assert.True(plan.Embed);
        Assert.False(plan.OpenExternal);
        Assert.Equal("", plan.Notice);
    }

    [Fact]
    public void Policy_AvailableOnX11_Embeds()
    {
        WebViewPlan plan = WebViewPolicy.Decide(new WebKitCheck(true, ""), x11: true);

        Assert.True(plan.Embed);
        Assert.False(plan.OpenExternal);
        Assert.Equal("", plan.Notice);
    }

    [Fact]
    public void Policy_AvailableButNotX11_DoesNotAutoOpenInHeadless()
    {
        WebViewPlan plan = WebViewPolicy.Decide(new WebKitCheck(true, ""), x11: false, allowExternal: false);

        Assert.False(plan.Embed);
        Assert.False(plan.OpenExternal);
        Assert.Contains("不是 X11", plan.Notice);
    }

    [Fact]
    public void Policy_AvailableButNotX11_OnRealDesktopFallsBackToBrowser()
    {
        WebViewPlan plan = WebViewPolicy.Decide(new WebKitCheck(true, ""), x11: false);

        Assert.False(plan.Embed);
        Assert.True(plan.OpenExternal);
        Assert.Contains("已在浏览器打开", plan.Notice);
    }

    [Fact]
    public void Page_MissingLib_ShowsVisibleNotice_AndCallsOpenerOnce() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS())
        {
            return; // macOS 走 WKWebView,不经过 WebKitGTK 探测/X11 判定(见 DecideMac 的用例)
        }
        var opened = new List<string>();
        var page = new WebKitPage(
            "测试插件",
            "http://127.0.0.1:26890/panel",
            onClose: null,
            availability: new WebKitCheck(false, "缺 libwebkit2gtk-4.1.so.0"),
            externalOpen: opened.Add,
            x11Probe: () => true);

        page.TryStartEmbed(true);

        Assert.False(page.Embedded);
        Assert.True(page.ExternalFallback);
        Assert.NotNull(page.ErrorText);
        Assert.Contains("系统缺 libwebkit2gtk-4.1-0，已在浏览器打开", page.ErrorText);
        Assert.Equal(new[] { "http://127.0.0.1:26890/panel" }, opened);
    });

    [Fact]
    public void Page_NotX11InHeadless_ShowsNoticeButDoesNotOpenBrowser() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS())
        {
            return; // macOS 走 WKWebView,不经过 WebKitGTK 探测/X11 判定(见 DecideMac 的用例)
        }
        var opened = new List<string>();
        var page = new WebKitPage(
            "测试插件",
            "http://127.0.0.1:26890/panel",
            onClose: null,
            availability: new WebKitCheck(true, ""),
            externalOpen: opened.Add,
            x11Probe: () => false);

        page.TryStartEmbed(false, allowExternal: false);

        Assert.False(page.Embedded);
        Assert.DoesNotContain("已在浏览器打开", page.ErrorText);
        Assert.Empty(opened);
    });

    [Fact]
    public void PluginHostPage_WithUrl_UsesEmbeddedWebKitPage() => TestApp.Run(() =>
    {
        var contribution = new UiContribution
        {
            Plugin = "demo",
            Kind = "page",
            Id = "panel",
            Label = "演示面板",
            Url = "http://127.0.0.1:26890/panel",
        };

        var page = new PluginHostPage(contribution);

        var frame = Assert.IsType<Border>(page.Content);
        Assert.IsType<WebKitPage>(frame.Child);
    });
}