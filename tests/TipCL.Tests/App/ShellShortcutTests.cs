// 全局快捷键回归(Windows→Linux 功能盘点):F5 刷新 / Ctrl+1..9 切页 / Ctrl+, 设置 / Ctrl+K AI。
// 按键走无头会话的真实输入管线(win.KeyPress → Tunnel 路由到 MainWindow),不是直接调 handler。
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Shell;
using Xunit;

namespace TipCL.Tests.App;

/// <summary>
/// 对照 Windows 版 windos/src/TipCL/MainWindow.xaml.cs:1072 的四条分支:
/// 页签编号取「当前布局文档里可见的页签顺序」,被隐藏的页签不占编号。
/// </summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class ShellShortcutTests
{
    [Fact]
    public void Shortcuts_SwitchPages_LikeWindows() => TestApp.Run(() =>
    {
        var win = new MainWindow();
        win.Show();
        try
        {
            RunShortcuts(win);
        }
        finally
        {
            win.Close();
        }
    });

    private static void RunShortcuts(MainWindow win)
    {
        Pump();
        Assert.Equal("launch", win.CurrentPageId);

        // Ctrl+3 = 默认页签顺序里的第 3 个(启动/实例库/下载/插件/设置)
        win.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
        Assert.Equal("download", win.CurrentPageId);

        win.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
        Assert.Equal("launch", win.CurrentPageId);

        win.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
        Assert.Equal("settings", win.CurrentPageId);

        // 设置页自己也带输入框:焦点落在那儿时 Ctrl+K 按设计让给输入框,
        // 所以先把焦点收回窗口再按 —— 这条断言的是「没有输入焦点时才切 AI」。
        win.FocusManager?.ClearFocus();
        // 整批 App 用例共用一个无头会话,别的用例可能弹出过模态框且永远没关
        //(ShowDialog 的 await 不返回),Dlg.AnyOpen 就一直是 true,而 Ctrl+K 在有对话框时按设计不抢。
        // 本用例只验证按键映射,把那个进程级标志复位到「没有对话框」。
        typeof(TipCL.App.Common.Dlg)
            .GetProperty("AnyOpen", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .SetValue(null, false);
        Pump();
        win.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        Assert.Equal("ai", win.CurrentPageId);

        // F5 落到当前页的刷新钩子上:至少不能抛、不能把页面切走
        win.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
        Assert.Equal("ai", win.CurrentPageId);
    }

    /// <summary>
    /// 输入框聚焦时 Ctrl+K 必须留给输入框:AI 输入框/搜索框里它是打字语境,
    /// 全局抢走会让用户打不出字(Windows 版同样用 TextBoxBase 焦点判断挡掉)。
    /// </summary>
    [Fact]
    public void CtrlK_IsNotStolen_WhileTyping() => TestApp.Run(() =>
    {
        var win = new MainWindow();
        win.Show();
        try
        {
            win.Navigate("library");
            Pump();

            TextBox box = win.GetVisualDescendants().OfType<TextBox>().First();
            box.Focus();
            Assert.True(box.IsFocused, "没有把焦点放进输入框,用例前提不成立");

            win.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
            Assert.Equal("library", win.CurrentPageId);
        }
        finally
        {
            win.Close();
        }
    });

    /// <summary>无头会话不自动跑布局/渲染计时器:推进一次让可视树与模板就位。</summary>
    private static void Pump()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }
}
