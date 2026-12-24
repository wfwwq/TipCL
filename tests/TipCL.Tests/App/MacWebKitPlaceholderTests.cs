using System;
using System.Reflection;
using Avalonia.Controls.Platform;
using Avalonia.Platform;
using Avalonia.Threading;
using TipCL.App.WebView;
using Xunit;

namespace TipCL.Tests.App;

public class MacWebKitPlaceholderTests
{
    private sealed class Placeholder : INativeControlHostDestroyableControlHandle
    {
        public IntPtr Handle => new(17);
        public string HandleDescriptor => "NSView";
        public int Destroys { get; private set; }
        public void Destroy() => Destroys++;
    }

    [Fact]
    public void LaterNavigationReportsItsOwnResultAndIgnoresSupersededCallbacks() => TestApp.Run(() =>
    {
        var embed = new MacWebKitEmbed("file:///first.html");
        int completed = 0;
        string? error = null;
        embed.LoadFinished += () => ++completed;
        embed.LoadFailed += reason => error = reason;

        embed.OnLoadStarted(new IntPtr(1));
        embed.OnLoadEnded(new IntPtr(1), null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, completed);

        // WebKit, not Navigate(), starts a navigation when a user follows a link.
        embed.OnLoadStarted(new IntPtr(2));
        embed.OnLoadEnded(new IntPtr(2), "missing page");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("missing page", error);

        embed.OnLoadStarted(new IntPtr(3));
        embed.OnLoadEnded(new IntPtr(3), null); // queued before the replacement
        embed.OnLoadStarted(new IntPtr(4));
        embed.OnLoadEnded(new IntPtr(3), "cancelled");
        embed.OnLoadEnded(new IntPtr(4), null);
        embed.OnLoadEnded(new IntPtr(4), null); // duplicate terminal callback
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, completed);
        Assert.Equal("missing page", error);
    });

    [Fact]
    public void MissingWebKitReturnsOwnedPlatformPlaceholderAndReportsFallback() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return; // The absent WebKit probe is deterministic off macOS.
        var embed = new MacWebKitEmbed("about:blank");
        var placeholder = new Placeholder();
        var parent = new PlatformHandle(new IntPtr(11), "NSView");
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        string? fatal = null;
        embed.Fatal += message => fatal = message;
        var child = embed.CreateForHost(parent, p =>
        {
            Assert.Same(parent, p);
            return placeholder;
        });
        Assert.Same(placeholder, child);
        Dispatcher.UIThread.RunJobs();
        Assert.False(string.IsNullOrWhiteSpace(fatal));
        typeof(MacWebKitEmbed).GetMethod("DestroyNativeControlCore", instance)!.Invoke(embed, new object[] { child });
        Assert.Equal(1, placeholder.Destroys);
    });
}
