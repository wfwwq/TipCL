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
