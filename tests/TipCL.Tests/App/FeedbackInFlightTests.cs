using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class FeedbackInFlightTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OnePendingDraftSendsOnceAndUnlocksAfterAcceptanceOrRejection(bool rejectFirst) => TestApp.RunAsync(async () =>
    {
        string old = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-feedback-flight-").FullName;
        var field = typeof(AuthHttp).GetField("_proxied", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousClient = field.GetValue(null);
        using var sink = new Pending(rejectFirst); using var client = new HttpClient(sink); Window? window = null;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            Config.CONFIG.Update(PyDict.Of("feedback_url", "https://feedback.invalid", "feedback_consent", true, "device_id", "fixture-only", "use_system_proxy", true));
            field.SetValue(null, client);
            var page = new FeedbackView(); window = new Window { Content = page }; window.Show(); page.ShellAttach(null);
            var title = (TextBox)typeof(FeedbackView).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var checkbox = (CheckBox)typeof(FeedbackView).GetField("_sys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var button = page.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("提交反馈"));
            title.Text = "Fixture"; checkbox.IsChecked = false;
            void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click();
            await sink.First.Task.WaitAsync(TimeSpan.FromSeconds(4));
            bool draftLocked = !title.IsEffectivelyEnabled && !button.IsEffectivelyEnabled;
            Click();
            await Task.WhenAny(sink.Duplicate.Task, Task.Delay(250));
            sink.Release.TrySetResult();
            for (int i = 0; i < 300 && (!button.IsEffectivelyEnabled || (!rejectFirst && title.Text != "")); i++) await Task.Delay(10);
            Assert.Equal(1, sink.Requests);
            Assert.True(draftLocked); Assert.True(title.IsEffectivelyEnabled && button.IsEffectivelyEnabled);
            if (rejectFirst)
            {
                Assert.Equal("Fixture", title.Text);
                Click();
                for (int i = 0; i < 300 && title.Text != ""; i++) await Task.Delay(10);
                Assert.Equal(2, sink.Requests);
            }
            Assert.Equal("", title.Text);
            Assert.Single(Feedback.History());
        }
        finally { sink.Release.TrySetResult(); window?.Close(); field.SetValue(null, previousClient); Utils.SetRoot(old); Config.Reset(); Directory.Delete(home, true); }
    });

    private sealed class Pending(bool rejectFirst) : HttpMessageHandler
    {
        public int Requests;
        public readonly TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Duplicate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("feedback.invalid", request.RequestUri!.Host);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("Fixture", body.RootElement.GetProperty("title").GetString());
            Assert.False(body.RootElement.TryGetProperty("sysinfo", out _));
            int number = Interlocked.Increment(ref Requests);
            if (number == 1) First.TrySetResult(); else Duplicate.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(rejectFirst && number == 1 ? """{"ok":false,"error":"fixture rejected"}""" : """{"ok":true,"id":"accepted-fixture"}""", Encoding.UTF8, "application/json") };
        }
    }
}
