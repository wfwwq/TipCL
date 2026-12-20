using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class JavaPreferenceLocaleTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory();
    private readonly string _root = Utils.ROOT;
    private readonly string _language = I18nCore.CurrentLanguage();
    private readonly Instance _instance;
    private readonly InProcessApi _api = InProcessApi.Instance;

    public JavaPreferenceLocaleTests()
    {
        Utils.SetRoot(_home.FullName);
        Config.Reset();
        Config.CONFIG.Set("instances_dir", Path.Combine(_home.FullName, "instances"));
        _instance = new Instance();
        _instance.Create();
        I18nCore.SetLanguage("en");
    }

    public void Dispose()
    {
        I18nCore.SetLanguage(_language);
        Utils.SetRoot(_root);
        Config.Reset();
        _home.Delete(true);
    }

    [Fact]
    public async Task AutoOption_LocalizesOnlyTheLabel_AndPersistsCanonicalValue()
    {
        var args = new { instance = _instance.name };
        var options = (await _api.CallAsync<List<object>>("java_combo_options", args))!.OfType<PyDict>().ToList();
        Assert.Equal("Auto", options[0]["label"]);
        Assert.Equal(Instances.JAVA_AUTO, options[0]["value"]);
        Assert.Single(options, o => Py.Eq(o.Get("value"), Instances.JAVA_AUTO));

        await _api.CallAsync<object>("set_instance_java", new { name = _instance.name, java = options[0]["value"] });
        Assert.Equal(Instances.JAVA_AUTO, new Instance(_instance.name).Meta()["java"]);
        Assert.Equal("Auto", await _api.CallAsync<string>("instance_java_label", new { name = _instance.name }));
    }

    [Theory]
    [InlineData("zh_CN")]
    [InlineData("en")]
    public async Task LegacyEnglishAuto_IsRecognizedAfterRestartOrLanguageChange(string language)
    {
        _instance.SetMeta("java", "Auto");
        I18nCore.SetLanguage(language);
        Assert.Equal(Instances.JAVA_AUTO, new Instance(_instance.name).JavaPref());
        Assert.Equal(Instances.JAVA_AUTO, await _api.CallAsync<string>("normalize_java_pref", new { java = "Auto" }));
        string path = Path.Combine(_home.FullName, "Auto", "bin", "java");
        _instance.SetJavaPref(path);
        Assert.Equal(path, new Instance(_instance.name).JavaPref());
    }

    [Fact]
    public Task EnglishSettings_RealJavaComboSelectsAuto_NotASavedPath() => TestApp.RunAsync(async () =>
    {
        var view = new JavaView();
        var window = new Window { Content = view };
        window.Show();
        view.ShellAttach(null);
        try
        {
            ComboBox editor = view.DefaultJavaEditor;
            for (int i = 0; i < 200 && editor.SelectedIndex < 0; ++i) await Task.Delay(10);
            Assert.Equal("Auto", editor.SelectedItem);
            Assert.DoesNotContain(editor.Items.OfType<string>(), x => x.Contains(Instances.JAVA_AUTO));
        }
        finally { view.ShellDetach(); window.Close(); }
    });

}
