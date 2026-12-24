using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginFractionalControlTests
{
    [Fact]
    public void OpeningAnExistingSmallNumberDoesNotDisplayZero() => TestApp.Run(() =>
    {
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "number"));
        var row = PluginSettingsForm.Fields("fractional-read", "s", new[] { f }, PyDict.Of("n", 1e-20));
        string text = Assert.Single(row.GetLogicalDescendants().OfType<TextBox>()).Text!;
        Assert.Equal(1e-20, double.Parse(text, CultureInfo.InvariantCulture));
    });

    [Fact]
    public Task UserCanSaveAndReadASmallSliderStep() => TestApp.RunAsync(async () =>
    {
        const string json = """{"type":"slider","key":"gain","min":0,"max":2e-10,"step":1e-10}""";
        var host = Runtime.Host;
        string id = "small-slider-" + Guid.NewGuid().ToString("N");
        var temp = Directory.CreateTempSubdirectory("tipcl-small-slider-");
        var window = new Window();
        try
        {
            File.WriteAllText(Path.Combine(temp.FullName, PluginManifest.FileName),
                "{\"id\":\"" + id + "\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\",\"contributes\":{\"settingsSections\":[{\"id\":\"gain\",\"fields\":[" + json + "]}]}}");
            File.WriteAllText(Path.Combine(temp.FullName, "main.js"), "// inert");
            var management = host.Management();
            using (var plan = management.PrepareLocal(temp.FullName)) management.Execute(plan);
            var field = PluginSettingsSchema.NormalizeField((PyDict)PyJson.Loads(json));
            var row = PluginSettingsForm.Fields(id, "gain", new[] { field }, host.SettingsValuesForUi(id));
            window.Content = row; window.Show();
            var slider = Assert.Single(row.GetLogicalDescendants().OfType<Slider>());
            slider.Value = 1e-10;
            Assert.Equal(1e-10, slider.Value);
            var timer = Stopwatch.StartNew();
            while (!host.StateStore.Get(id).Settings.ContainsKey("gain") && timer.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(25);
            Assert.Equal(1e-10, new PluginStateStore(host.Dirs.StateFile).Get(id).Settings.Get("gain"));
            Assert.Contains(row.GetLogicalDescendants().OfType<TextBlock>(), t =>
                double.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n == slider.Value);
        }
        finally
        {
            window.Close();
            if (host.StateStore.Get(id) != null) host.Uninstall(id, true);
            temp.Delete(true);
        }
    });
}
