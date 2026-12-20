using System.Collections.Generic;
using System.IO;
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
}
