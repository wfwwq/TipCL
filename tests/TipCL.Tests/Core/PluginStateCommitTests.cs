using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class PluginStateCommitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-plugin-state-" + Guid.NewGuid().ToString("N"));
    private string StateFile => Path.Combine(_dir, "plugins.json");
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("add")]
    [InlineData("edit")]
    [InlineData("remove")]
    public void RejectedProviderChangeIsNotPublishedByALaterPluginSave(string operation)
    {
        var store = new PluginStateStore(StateFile);
        store.UpsertProvider(new ProviderRecord { Id = "original", Name = "Before", BaseUrl = "https://example.invalid/" });
        void Change()
        {
            if (operation == "remove") Assert.True(store.RemoveProvider("original"));
            else store.UpsertProvider(new ProviderRecord { Id = operation == "edit" ? "original" : "extra", Name = "After" });
        }
        Directory.CreateDirectory(StateFile + ".tmp");
        var error = Record.Exception(Change);
        Assert.True(error is IOException || error is UnauthorizedAccessException);
        Assert.Equal("Before", Assert.Single(store.Providers()).Name);
        Directory.Delete(StateFile + ".tmp");
        store.Update("neighbor", r => r.Version = "1.0.0");
        Assert.Equal("Before", Assert.Single(new PluginStateStore(StateFile).Providers()).Name);
        Change();
        var current = new PluginStateStore(StateFile);
        Assert.Equal("1.0.0", current.Get("neighbor").Version);
        if (operation == "remove") Assert.Empty(current.Providers());
        else Assert.Contains(current.Providers(), p => p.Id == (operation == "add" ? "extra" : "original") && p.Name == "After");
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("add")]
    [InlineData("remove")]
#if !WPF_CLIENT_TESTS
    [InlineData("replace")]
#endif
    public void RejectedChangeIsNotPublishedOrWrittenByTheNextSave(string operation)
    {
        var store = new PluginStateStore(StateFile);
        var original = store.Update("sample", r =>
        {
            r.Version = "1.0.0";
            r.Settings["window"] = PyDict.Of("layout", "compact");
        });
        string before = PyJson.Dumps(original.ToDict());
        Directory.CreateDirectory(StateFile + ".tmp");
        var error = Record.Exception(() =>
        {
            switch (operation)
            {
                case "edit":
                    store.Update("sample", r =>
                    {
                        r.Version = "2.0.0";
                        ((PyDict)r.Settings["window"])["layout"] = "wide";
                    });
                    break;
                case "add": store.Update("rejected", r => r.Version = "2.0.0"); break;
                case "remove": store.Remove("sample"); break;
#if !WPF_CLIENT_TESTS
                case "replace": store.Replace("sample", PyDict.Of("version", "2.0.0")); break;
#endif
                default: throw new ArgumentException(operation);
            }
        });
        Assert.True(error is IOException || error is UnauthorizedAccessException);
        Assert.Equal(before, PyJson.Dumps(original.ToDict()));
        Assert.NotNull(store.Get("sample"));
        Assert.Equal(before, PyJson.Dumps(store.Get("sample").ToDict()));
        Assert.Null(store.Get("rejected"));

        Directory.Delete(StateFile + ".tmp");
        store.Update("neighbor", r => r.Version = "3.0.0");
        var reopened = new PluginStateStore(StateFile);
        Assert.Equal(before, PyJson.Dumps(reopened.Get("sample").ToDict()));
        Assert.Null(reopened.Get("rejected"));
        Assert.Equal("3.0.0", reopened.Get("neighbor").Version);
        Assert.True(store.Remove("sample"));
        Assert.Null(new PluginStateStore(StateFile).Get("sample"));
    }
}
