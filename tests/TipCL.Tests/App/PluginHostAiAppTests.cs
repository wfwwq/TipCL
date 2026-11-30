// 插件宿主 AI 的 App 侧接线：
//   · PluginUiBackend.OpenChat → PluginChatFocus → MainWindow.ShowPluginChat → AiPage 装载对话；
//   · ai.chats.open 真的把 UI 聚焦到存档里的那个会话（active_id + 消息气泡）。
using System;
using System.IO;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.App.Pages.Ai;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class PluginHostAiAppTests
{
    [Fact]
    public void OpenChatFocusesTheStoredChat() => TestApp.Run(() =>
    {
        string prevRoot = Utils.ROOT;
        string prevStore = Store.StoreFileOverride;
        string? prevSessions = Store.SessionsDir;
        string home = Path.Combine(Path.GetTempPath(), "tipcl-app-openchat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Store.StoreFileOverride = Path.Combine(home, "ai_chats.json");
            Store.SessionsDir = Path.Combine(home, "cache", "ai_sessions");
            PluginChatFocus.ResetForTests();

            PyDict data = Store.Load();
            PyDict first = Store.GetChat(data, data.Get("active_id"))!;
            PyDict target = Store.NewChat(data);
            string targetId = Py.S(target.Get("id"));
            Store.UpsertMessages(data, targetId, new System.Collections.Generic.List<object>
            {
                PyDict.Of("role", "user", "content", "历史消息"),
                PyDict.Of("role", "assistant", "content", "历史回复"),
            });
            Store.SetActive(data, Py.S(first.Get("id")));

            MainWindow win = new MainWindow();
            win.Navigate("launch");
            Publisher.Open(win, targetId);

            Assert.Equal("ai", win.CurrentPageId);
            Assert.IsType<AiPage>(win.CurrentPage);
            Assert.Equal(targetId, Py.S(Store.Load().Get("active_id")));
            AiPage page = (AiPage)win.CurrentPage!;
            Assert.Equal(targetId, page.ChatIdForTest);
            Assert.Equal(3, page.HistoryCountForTest); // system + user + assistant
            Assert.Equal(2, page.BubbleCountForTest);
        }
        finally
        {
            Utils.SetRoot(prevRoot);
            Config.Reset();
            Store.StoreFileOverride = prevStore;
            Store.SessionsDir = prevSessions;
            PluginChatFocus.ResetForTests();
            try
            {
                Directory.Delete(home, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    });

    /// <summary>把「Core 的 ai.chats.open → Ui.OpenChat」这一段换成真实的 PluginUiBackend。</summary>
    private static class Publisher
    {
        public static void Open(MainWindow win, string chatId)
        {
            PluginUiBackend ui = new PluginUiBackend();
            ui.OpenChat("test-plugin", chatId, "");
        }
    }
}
