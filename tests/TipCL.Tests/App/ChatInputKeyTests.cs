using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using TipCL.App.Pages.Ai;
using Xunit;

namespace TipCL.Tests.App;

public class ChatInputKeyTests
{
    private static void Press(Window window, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, mods);
        window.KeyReleaseQwerty(key, mods);
    }

    [Fact]
    public void EnterSubmitsButNotDuringCompositionOrWithShift() => TestApp.Run(() =>
    {
        int sends = 0;
        var input = new ChatInput(() => sends++, () => { });
        var win = new Window { Content = input };
        try
        {
            win.Show(); win.UpdateLayout(); Assert.True(input.Box.Focus());
            input.Text = "draft";
            input.Box.CaretIndex = input.Text.Length;
            Press(win, PhysicalKey.Enter);
            Assert.Equal(1, sends);
            Assert.Equal("draft", input.Text);
            Press(win, PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Equal(1, sends);
            Assert.Equal("draft\n", input.Text.Replace("\r\n", "\n"));
            var presenter = Assert.Single(input.Box.GetVisualDescendants().OfType<TextPresenter>());
            presenter.PreeditText = "ni";
            Press(win, PhysicalKey.Enter);
            Assert.Equal(1, sends);
            presenter.PreeditText = "";
            Press(win, PhysicalKey.Enter);
            Assert.Equal(2, sends);
        }
        finally { win.Close(); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PasteWaitsForAttachmentBeforeDefaultText(bool attached) => TestApp.RunAsync(async () =>
    {
        var pending = new TaskCompletionSource<bool>();
        int attempts = 0;
        var input = new ChatInput(() => { }, () => { })
        {
            TryPasteImage = () => { attempts++; return pending.Task; }
        };
        var win = new Window { Content = input };
        try
        {
            win.Show(); win.UpdateLayout(); Assert.True(input.Box.Focus());
            var clipboard = win.Clipboard!;
            await clipboard.SetTextAsync("fixture text");
            input.Text = "replace me"; input.Box.SelectAll();
            if (attached)
            {
                var gesture = TextBox.PasteGesture!;
                Assert.Equal(Key.V, gesture.Key);
                var mods = gesture.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Press(win, PhysicalKey.V, mods);
            }
            else input.Box.Paste(); // The menu invokes the same TextBox command.
            Assert.Equal(1, attempts);
            Assert.Equal("replace me", input.Text);
            pending.SetResult(attached);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { },
                Avalonia.Threading.DispatcherPriority.Background);
            Assert.Equal(1, attempts);
            Assert.Equal(attached ? "replace me" : "fixture text", input.Text);
        }
        finally { win.Close(); }
    });
}
