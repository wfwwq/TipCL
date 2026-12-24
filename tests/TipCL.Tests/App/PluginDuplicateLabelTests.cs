using Avalonia.Controls;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginDuplicateLabelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormattingDoesNotHideTheStoredChoiceOrPreventSelectingItsNeighbor(bool numeric) => TestApp.Run(() =>
    {
        var host = Runtime.Host;
        string id = "select-form-" + Guid.NewGuid().ToString("N");
        var temp = Directory.CreateTempSubdirectory("tipcl-select-form-");
        var window = new Window();
        try
        {
            object first = numeric ? (object)1e-20 : "first", second = numeric ? (object)2e-20 : "second";
            string fieldJson = numeric
                ? """{"type":"select","key":"mode","options":[{"value":1e-20,"label":"Small"},{"value":2e-20,"label":"Large"}]}"""
                : """{"type":"select","key":"mode","options":[{"value":"first","label":"Same"},{"value":"second","label":"Same"}]}""";
            File.WriteAllText(Path.Combine(temp.FullName, PluginManifest.FileName),
                "{\"id\":\"" + id + "\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\",\"contributes\":{\"settingsSections\":[{\"id\":\"choices\",\"fields\":[" + fieldJson + "]}]}}");
            File.WriteAllText(Path.Combine(temp.FullName, "main.js"), "// inert");
            var management = host.Management();
            using (var plan = management.PrepareLocal(temp.FullName)) management.Execute(plan);
            host.SetSettings(id, PyDict.Of("mode", second), fromUi: true);
            var field = PluginSettingsSchema.NormalizeField((PyDict)PyJson.Loads(fieldJson));
            var panel = PluginSettingsForm.Fields(id, "choices", new[] { field }, host.SettingsValuesForUi(id));
            window.Content = panel; window.Show();
            var choice = Assert.Single(panel.GetLogicalDescendants().OfType<ComboBox>());
            Assert.Equal(1, choice.SelectedIndex);
            choice.SelectedIndex = 0;
            Assert.True(SpinWait.SpinUntil(() => Equals(host.StateStore.Get(id).Settings.Get("mode"), first), TimeSpan.FromSeconds(2)));
            Assert.Equal(first, new PluginStateStore(host.Dirs.StateFile).Get(id).Settings.Get("mode"));
        }
        finally
        {
            window.Close();
            if (host.StateStore.Get(id) != null) host.Uninstall(id, true);
            temp.Delete(true);
        }
    });
}
