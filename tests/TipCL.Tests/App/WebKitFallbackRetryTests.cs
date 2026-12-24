using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using TipCL.App.WebView;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

public class WebKitFallbackRetryTests
{
    [Fact]
    public void GtkFailedLoadKeepsItsErrorUntilTheNextSuccessfulLoad() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return;
        const string url = "file:///missing.html";
        var page = new WebKitPage("fixture", url, null, new WebKitCheck(true, ""), null, null);
        page.TryStartEmbed(true, allowExternal: false);
        var embed = Assert.Single(page.GetLogicalDescendants().OfType<WebKitEmbed>());
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var marker = new Process(); // Unstarted: there is no process to signal or terminate.
        var processField = typeof(WebKitEmbed).GetField("_process", flags)!;
        processField.SetValue(embed, marker);
        var receive = typeof(WebKitEmbed).GetMethod("OnHelperLine", flags)!;
        void Emit(string line)
        {
            receive.Invoke(embed, new object[] { line });
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            Emit("WEBKIT-START " + url);
            Emit("WEBKIT-FAIL " + url + " file not found");
            Emit("WEBKIT-DONE " + url); // WebKitGTK always emits FINISHED after failure.
            Assert.False(page.LoadCompleted);
            Assert.Contains("file not found", page.ErrorText);
            Emit("WEBKIT-START " + url);
            Emit("WEBKIT-DONE " + url);
            Assert.True(page.LoadCompleted);
            Assert.Null(page.ErrorText);
        }
        finally { processField.SetValue(embed, null); }
    });

    [Fact]
    public System.Threading.Tasks.Task NavigationAndReloadWaitForTheirOwnResults() => TestApp.RunAsync(async () =>
    {
        var page = new WebKitPage("fixture", "file:///first.html", null, new WebKitCheck(true, ""), null, null);
        page.TryStartEmbed(true, allowExternal: false);
        var embed = Assert.Single(page.GetLogicalDescendants().OfType<IWebViewEmbed>());
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Action Signal(string name) => (Action)embed.GetType().GetField(name, flags)!.GetValue(embed)!;
        Signal("Ready")();
        Signal("LoadFinished")();
        Assert.True(await page.WaitForLoadAsync(TimeSpan.Zero));

        page.Navigate("file:///second.html");
        var second = page.WaitForLoadAsync(TimeSpan.FromSeconds(5));
        Assert.False(page.LoadCompleted);
        Assert.False(second.IsCompleted);
        var fail = (Action<string>)embed.GetType().GetField("LoadFailed", flags)!.GetValue(embed)!;
        fail("missing page");
        Assert.False(await second);
        Assert.Contains("missing page", page.ErrorText);

        var retry = Assert.Single(page.GetLogicalDescendants().OfType<Button>(), b =>
            AutomationProperties.GetName(b) == I18nCore.Tr("重新加载"));
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var retried = page.WaitForLoadAsync(TimeSpan.FromSeconds(5));
        Assert.False(retried.IsCompleted);
        Signal("LoadFinished")();
        Assert.True(await retried);
        Assert.True(page.LoadCompleted);
        Assert.Null(page.ErrorText);
    });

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
        var fallback = page.WaitForLoadAsync(TimeSpan.FromSeconds(5));
        Assert.True(fallback.IsCompletedSuccessfully);
        Assert.False(fallback.GetAwaiter().GetResult());
        const string next = "https://example.invalid/next";
        page.Navigate(next);
        Assert.Empty(attempts);
        Assert.DoesNotContain(I18nCore.Tr("，已在浏览器打开"), page.ErrorText);
        Assert.DoesNotContain(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "https://example.invalid/first");
        Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == next);
    });
}
