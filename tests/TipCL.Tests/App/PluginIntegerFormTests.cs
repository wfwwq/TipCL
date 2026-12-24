using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginIntegerFormTests
{
    [Theory]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("9.223372036854775807e18", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("9007199254740993", 9007199254740993L)]
    [InlineData("13e2", 1300L)]
    [InlineData("1.00000000000000000000000000000001", null)]
    [InlineData("9223372036854775808", null)]
    [InlineData("NaN", null)]
    public void BothEditorsSaveOnlyTheExactInt64(string text, long? expected) => TestApp.Run(() =>
    {
        var host = Runtime.Host;
        string id = "int-form-" + Guid.NewGuid().ToString("N");
        string dir = Directory.CreateTempSubdirectory("tipcl-int-form-").FullName;
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        try
        {
            using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new StringContent("""{"schema":1,"plugins":[]}""") });
            var field = new { type = "number", integer = true, key = "n" };
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), JsonSerializer.Serialize(new {
                id, version = "1.0.0", runtime = "node", main = "main.js",
                config = new { n = new { type = "integer" } },
                contributes = new { settingsSections = new[] { new { id = "values", title = "Values", fields = new[] { field } } } }
            }));
            File.WriteAllText(Path.Combine(dir, "main.js"), "// inert");
            var management = host.Management();
            using (var plan = management.PrepareLocal(dir)) management.Execute(plan);
            window.Show();
            new PluginsPage().FillAutoForm(new PluginInfo { Id = id }, panel);
            var form = Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>());
            form.Text = text;
            Assert.Single(panel.GetLogicalDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == I18nCore.Tr("保存"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var autoValue = new PluginStateStore(host.Dirs.StateFile).Get(id).Config.Get("n");

            var f = PluginSettingsSchema.NormalizeField(PyDict.Of("type","number","integer",true,"key","n"));
            panel.Children.Clear();
            panel.Children.Add(PluginSettingsForm.Fields(id, "values", new[] { f }, host.SettingsValuesForUi(id)));
            var edit = Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>());
            string? initial = edit.Text;
            edit.Text = text;
            edit.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent));
            Assert.True(SpinWait.SpinUntil(() => {
                Dispatcher.UIThread.RunJobs();
                return edit.Text == initial || host.StateStore.Get(id).Settings.ContainsKey("n");
            }, TimeSpan.FromSeconds(3)));
            Assert.Equal(expected, new PluginStateStore(host.Dirs.StateFile).Get(id).Settings.Get("n"));
            Assert.Equal(expected, autoValue);
        }
        finally
        {
            window.Close();
            if (host.StateStore.Get(id) != null) host.Uninstall(id, true);
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public void ExactDeclaredBoundsAlsoChooseAnEditableWideSlider() => TestApp.Run(() =>
    {
        const long lo = 9007199254740993L, hi = 9007199254740995L;
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("type","slider","integer",true,"key","n","min",lo,"max",hi));
        Assert.Equal(lo, f.Get("default"));
        Assert.Equal(lo, PluginSettingsSchema.Coerce(f, lo.ToString()));
        Assert.Equal(hi, PluginSettingsSchema.Coerce(f, hi.ToString()));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, lo - 1));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, hi + 1));
        var manifest = PluginManifest.Parse("""{"id":"bound","version":"1.0.0","main":"main.js","config":{"n":{"type":"integer","min":9007199254740993,"max":9007199254740995}}}""");
        Assert.Equal(lo, manifest.CoerceConfig("n", lo));
        Assert.Throws<ValueError>(() => manifest.CoerceConfig("n", lo - 1));
        Assert.Throws<ValueError>(() => manifest.CoerceConfig("n", hi + 1));
        var narrow = PluginSettingsSchema.NormalizeField(PyDict.Of("type","slider","integer",true,"key","s","min",0,"max",9));
        var controls = PluginSettingsForm.Fields("bound", "values", new[] { f, narrow }, new PyDict()).GetLogicalDescendants().ToArray();
        Assert.Equal(lo.ToString(), Assert.Single(controls.OfType<TextBox>()).Text);
        Assert.Single(controls.OfType<Slider>());
    });
}
