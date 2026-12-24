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
public class FeedbackDiagnosticChoiceTests
{
    [Theory]
    [InlineData("page")]
    [InlineData("submit_feedback")]
    [InlineData("feedback_submit")]
    public Task UncheckedDiagnosticsStayOutOfTheFeedbackPayload(string route) => TestApp.RunAsync(async () =>
    {
        string previous = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-feedback-choice-").FullName;
        var field = typeof(AuthHttp).GetField("_proxied", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? oldClient = field.GetValue(null);
        using var capture = new Capture();
        using var client = new HttpClient(capture);
        Window? window = null;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            Config.CONFIG.Set("feedback_url", "https://feedback.invalid");
            Config.CONFIG.Set("feedback_consent", true); Config.CONFIG.Set("device_id", "fixture-only");
            Config.CONFIG.Set("use_system_proxy", true);
            field.SetValue(null, client); // No network: SendAsync below produces the whole response in memory.
            if (route == "page")
            {
                var page = new FeedbackView();
                window = new Window { Content = page, Width = 1000, Height = 760 };
                window.Show(); page.ShellAttach(null); window.UpdateLayout();
                var title = (TextBox)typeof(FeedbackView).GetField("_title", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                title.Text = "Fixture feedback";
                var check = (CheckBox)typeof(FeedbackView).GetField("_sys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                check.IsChecked = false;
                var submit = page.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("提交反馈"));
                submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 250 && title.Text != ""; i++) await Task.Delay(10);
                Assert.Equal("", title.Text);
            }
            else
            {
                await new InProcessApi().CallAsync<PyDict>(route, new { title = "Fixture feedback", include_sysinfo = false });
            }
            Assert.Equal(1, capture.Requests);
            Assert.False(capture.IncludedDiagnostics);
        }
        finally { window?.Close(); field.SetValue(null, oldClient); Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    });

    private sealed class Capture : HttpMessageHandler
    {
        public int Requests;
        public bool IncludedDiagnostics;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("feedback.invalid", request.RequestUri!.Host);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("Fixture feedback", body.RootElement.GetProperty("title").GetString());
            IncludedDiagnostics = body.RootElement.TryGetProperty("sysinfo", out _);
            Requests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true,"id":"fixture"}""", Encoding.UTF8, "application/json") };
        }
    }
}
