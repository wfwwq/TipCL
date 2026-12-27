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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IssuedNavigationOwnsItsResultBeforeItsDelegateStarts(bool rejected) => TestApp.Run(() =>
    {
        var embed = new MacWebKitEmbed("file:///a");
        int completed = 0, failed = 0;
        embed.LoadFinished += () => ++completed;
        embed.LoadFailed += _ => ++failed;
        embed.OnLoadRequested(new IntPtr(21));
        embed.OnLoadRequested(rejected ? IntPtr.Zero : new IntPtr(22));
        if (!rejected) embed.OnLoadStarted(new IntPtr(22));
        embed.OnLoadStarted(new IntPtr(21));
        embed.OnLoadEnded(new IntPtr(21), "superseded");
        if (!rejected) embed.OnLoadEnded(new IntPtr(22), null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(rejected ? 0 : 1, completed);
        Assert.Equal(rejected ? 1 : 0, failed);

        // A subsequent link in the document is not a stale host-initiated request.
        embed.OnLoadStarted(new IntPtr(23));
        embed.OnLoadEnded(new IntPtr(23), null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(rejected ? 1 : 2, completed);
    });

    [Fact]
    public void DetachedHostCannotDeliverPendingFallbackToItsReplacement() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return;
        var embed = new MacWebKitEmbed("about:blank");
        var parent = new PlatformHandle(new IntPtr(11), "NSView");
        var destroy = typeof(MacWebKitEmbed).GetMethod("DestroyNativeControlCore",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        int failures = 0;
        embed.Fatal += _ => ++failures;
        var stale = embed.CreateForHost(parent, _ => new Placeholder());
        destroy.Invoke(embed, new object[] { stale });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, failures);

        var current = embed.CreateForHost(parent, _ => new Placeholder());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, failures);
        destroy.Invoke(embed, new object[] { current });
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
