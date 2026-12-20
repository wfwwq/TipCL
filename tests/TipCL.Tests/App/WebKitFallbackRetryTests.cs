using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.WebView;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

public class WebKitFallbackRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitButtonCanReopenOrRetry(bool failFirst) => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return; // Force the GTK fallback in this headless fixture.
        const string url = "https://example.invalid/extension";
        var attempts = new List<string>();
        var page = new WebKitPage("fixture", url, null, new WebKitCheck(false, "libwebkit2gtk unavailable"), target =>
        {
            attempts.Add(target);
            if (failFirst && attempts.Count == 1) throw new InvalidOperationException("fixture browser unavailable");
        }, () => true);
        page.TryStartEmbed(true);
        Assert.Single(attempts);
        if (failFirst) Assert.Contains("fixture browser unavailable", page.ErrorText);
        Button open = Assert.Single(page.GetLogicalDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == I18nCore.Tr("在浏览器打开"));
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new[] { url, url }, attempts);
        Assert.DoesNotContain("fixture browser unavailable", page.ErrorText);
        page.TryStartEmbed(true); // a second attach is not an explicit retry.
        Assert.Equal(2, attempts.Count);
    });

    [Fact]
    public void SuppressedFallbackUpdatesTheAddressWithoutLaunching() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return;
        var attempts = new List<string>();
        var page = new WebKitPage("fixture", "https://example.invalid/first", null,
            new WebKitCheck(false, "libwebkit2gtk unavailable"), attempts.Add, () => true);
        page.TryStartEmbed(true, allowExternal: false);
        const string next = "https://example.invalid/next";
        page.Navigate(next);
        Assert.Empty(attempts);
        Assert.DoesNotContain(I18nCore.Tr("，已在浏览器打开"), page.ErrorText);
        Assert.DoesNotContain(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "https://example.invalid/first");
        Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == next);
    });
}
