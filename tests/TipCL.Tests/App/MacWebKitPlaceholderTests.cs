using System;
using System.Reflection;
using Avalonia.Controls;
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

    private sealed class Host : INativeControlHostImpl
    {
        public readonly Placeholder Child = new();
        public IPlatformHandle? Parent;
        public INativeControlHostDestroyableControlHandle CreateDefaultChild(IPlatformHandle parent)
        {
            Parent = parent;
            return Child;
        }
        public INativeControlHostControlTopLevelAttachment CreateNewAttachment(Func<IPlatformHandle, IPlatformHandle> create) => throw new NotSupportedException();
        public INativeControlHostControlTopLevelAttachment CreateNewAttachment(IPlatformHandle child) => throw new NotSupportedException();
        public bool IsCompatibleWith(IPlatformHandle child) => ReferenceEquals(child, Child);
    }

    [Fact]
    public void MissingWebKitReturnsOwnedPlatformPlaceholderAndReportsFallback() => TestApp.Run(() =>
    {
        if (OperatingSystem.IsMacOS()) return; // The absent WebKit probe is deterministic off macOS.
        var embed = new MacWebKitEmbed("about:blank");
        var host = new Host();
        var parent = new PlatformHandle(new IntPtr(11), "NSView");
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(NativeControlHost).GetField("_currentHost", instance)!.SetValue(embed, host);
        string? fatal = null;
        embed.Fatal += message => fatal = message;
        var child = (IPlatformHandle)typeof(MacWebKitEmbed).GetMethod("CreateNativeControlCore", instance)!
            .Invoke(embed, new object[] { parent })!;
        Assert.Same(host.Child, child);
        Assert.Same(parent, host.Parent);
        Dispatcher.UIThread.RunJobs();
        Assert.False(string.IsNullOrWhiteSpace(fatal));
        typeof(MacWebKitEmbed).GetMethod("DestroyNativeControlCore", instance)!.Invoke(embed, new object[] { child });
        Assert.Equal(1, host.Child.Destroys);
    });
}
