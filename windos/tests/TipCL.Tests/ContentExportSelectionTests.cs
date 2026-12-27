using System.Collections.Generic;
using System.IO;
using System;
using System.Threading.Tasks;
using TipCL.Models;
using TipCL.Services;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ContentExportSelectionTests
{
    [Fact]
    public void SingleFilenameIsOneSelectionAndListsStillReportFailuresPerFile()
    {
        using var home = new TestHome();
        var inst = new Instance("export") { path = home.Dir };
        string mods = Directory.CreateDirectory(Path.Combine(home.Dir, "mods")).FullName;
        File.WriteAllText(Path.Combine(mods, "Forest.jar"), "forest");
        string dest = Path.Combine(home.Dir, "out");
        PyDict single = ContentExport.ExportMany(inst, "mod", "Forest.jar", dest);
        Assert.Empty(Py.ListOr(single.Get("failed")));
        string path = (string)Assert.Single(Py.ListOr(single.Get("exported")));
        Assert.Equal("forest", File.ReadAllText(path));

        PyDict many = ContentExport.ExportMany(inst, "mod", new List<object>{ "Forest.jar", "Missing.jar" }, dest);
        Assert.Single(Py.ListOr(many.Get("exported")));
        PyDict missing = (PyDict)Assert.Single(Py.ListOr(many.Get("failed")));
        Assert.Equal("Missing.jar", missing.Get("name"));
    }

    [Fact]
    public async Task TheCatalogReadsSuccessfulAndFailedExportsFromTheActualBridge()
    {
        using var home = new TestHome(); Config.Reset();
        var instance = Instances.CreateUniqueInstance("catalog-export");
        string mods = Directory.CreateDirectory(Path.Combine(instance.path, "mods")).FullName;
        File.WriteAllText(Path.Combine(mods, "Forest.jar"), "forest");
        var bus = new EventBus();
        using var server = new BridgeServer(new BackendApi(bus), bus);
        using var client = new BridgeClient(new Uri("http://127.0.0.1:" + server.Start()), server.Token);
        var report = await client.CallAsync<ExportResult>("export_contents", new {
            instance = instance.name, kind = "mod", names = new[] { "Forest.jar", "Missing.jar" }, dest_dir = Path.Combine(home.Dir, "out")
        });
        Assert.NotNull(report);
        Assert.Equal("forest", File.ReadAllText(Assert.Single(report.Exported)));
        var failure = Assert.Single(report.Failed);
        Assert.Equal("Missing.jar", failure.Name);
        Assert.False(string.IsNullOrWhiteSpace(failure.Error));
    }
}
