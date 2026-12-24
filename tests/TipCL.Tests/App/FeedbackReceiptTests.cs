using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class FeedbackReceiptTests
{
    [Theory]
    [InlineData("page-blocked")]
    [InlineData("api-blocked")]
    [InlineData("api-damaged")]
    [InlineData("api-ok")]
    [InlineData("api-rejected")]
    public Task AcceptanceDoesNotDependOnLocalHistoryBeingWritable(string scenario) => TestApp.RunAsync(async () =>
    {
        string old = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-feedback-receipt-").FullName;
        var field = typeof(AuthHttp).GetField("_proxied", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousClient = field.GetValue(null);
        using var sink = new Receipt(scenario == "api-rejected"); using var client = new HttpClient(sink);
        Window? window = null;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            Config.CONFIG.Update(PyDict.Of("feedback_url", "https://feedback.invalid", "feedback_consent", true, "device_id", "fixture-only", "use_system_proxy", true));
            field.SetValue(null, client); string history = Feedback.HISTORY_FILE;
            if (scenario.EndsWith("blocked")) Directory.CreateDirectory(history);
            if (scenario == "api-damaged") File.WriteAllText(history, "interrupted history [");
            if (scenario == "page-blocked")
            {
                var page = new FeedbackView(); window = new Window { Content = page }; window.Show(); page.ShellAttach(null);
                var title = (TextBox)typeof(FeedbackView).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                var checkbox = (CheckBox)typeof(FeedbackView).GetField("_sys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                title.Text = "Fixture"; checkbox.IsChecked = false;
                var submit = page.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("提交反馈"));
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 300 && title.Text != ""; i++) await Task.Delay(10);
                Assert.Equal("", title.Text); // The already-accepted form must not invite a duplicate submission.
            }
            else
            {
                var api = new InProcessApi();
                Task<PyDict?> Submit() => api.CallAsync<PyDict>("submit_feedback", new { title = "Fixture", include_sysinfo = false });
                if (scenario == "api-rejected")
                {
                    await Assert.ThrowsAsync<FeedbackError>(Submit); Assert.Empty(Feedback.History());
                }
                else
                {
                    var result = await Submit();
                    Assert.Equal("accepted-fixture", result!.Get("id"));
                    if (scenario == "api-damaged") Assert.Equal("interrupted history [", File.ReadAllText(history));
                    if (scenario != "api-ok") Assert.Equal(false, result.Get("history_saved"));
                    else Assert.Equal("accepted-fixture", Assert.IsType<PyDict>(Assert.Single(Feedback.History())).Get("id"));
                }
            }
            Assert.Equal(1, sink.Count);
            if (scenario.EndsWith("blocked")) Assert.True(Directory.Exists(history));
            if (scenario == "api-damaged") Assert.Equal("interrupted history [", File.ReadAllText(history));
        }
        finally { window?.Close(); field.SetValue(null, previousClient); Utils.SetRoot(old); Config.Reset(); Directory.Delete(home, true); }
    });

    private sealed class Receipt(bool reject) : HttpMessageHandler
    {
        public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("feedback.invalid", request.RequestUri!.Host);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("Fixture", body.RootElement.GetProperty("title").GetString());
            Assert.False(body.RootElement.TryGetProperty("sysinfo", out _));
            Count++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reject ? """{"ok":false,"error":"fixture rejected"}""" : """{"ok":true,"id":"accepted-fixture"}""", Encoding.UTF8, "application/json") };
        }
    }
}
