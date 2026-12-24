using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class CrashExportOwnershipTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportOnlyUsesItsOwnTemporaryFiles(bool publishBlocked)
    {
        using var home = new TestHome();
        string output = Path.Combine(home.Dir, "report.zip");
        string neighbor = Directory.CreateDirectory(Path.Combine(home.Dir, "report.tmpdir")).FullName;
        string notes = Path.Combine(neighbor, "notes.txt"); File.WriteAllText(notes, "keep these ordinary notes");
        string log = Path.Combine(home.Dir, "latest.log"); File.WriteAllText(log, "fixture game log");
        var backend = new BackendApi(new EventBus());
        backend.Emit("crash", PyDict.Of("task_id", "fixture", "detail", "Fixture explanation", "output_tail", "Fixture tail", "files", Py.L(log)));
        var rpc = new RpcDispatcher(backend);
        if (publishBlocked) Directory.CreateDirectory(output);
        else File.WriteAllText(output, "prior report");
        var error = Record.Exception(() => rpc.Call("export_crash_report", PyDict.Of("task_id", "fixture", "dest", output)));
        Assert.True(File.Exists(notes), "export modified the preexisting sibling directory");
        Assert.Equal("keep these ordinary notes", File.ReadAllText(notes));
        Assert.Equal(new[] {"latest.log", "report.tmpdir", "report.zip"}, Directory.GetFileSystemEntries(home.Dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        if (publishBlocked) { Assert.NotNull(error); return; }
        Assert.Null(error);
        using var zip = ZipFile.OpenRead(output);
        Assert.Equal(3, zip.Entries.Count);
        using var reader = new StreamReader(zip.GetEntry("latest.log")!.Open());
        Assert.Equal("fixture game log", reader.ReadToEnd());
        Assert.DoesNotContain(zip.Entries, e => e.FullName == "notes.txt");
    }

    [Fact]
    public void DuplicateLogNamesAndSecretFilteringStillWork()
    {
        using var home = new TestHome();
        string a = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir,"first")).FullName,"Latest.log");
        string b = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir,"second")).FullName,"latest.log");
        File.WriteAllText(a, "first log accessToken=fixture-value");
        File.WriteAllText(b, "second log");
        string output = Path.Combine(home.Dir,"output.zip");
        var report = PyDict.Of("detail","Synthetic detail","files",Py.L(a,b));
        Crash.ExportReport(report,output);
        using var zip = ZipFile.OpenRead(output);
        Assert.Equal(3,zip.Entries.Count);
        string Read(ZipArchiveEntry entry) { using var reader=new StreamReader(entry.Open()); return reader.ReadToEnd(); }
        Assert.Contains(zip.Entries, entry=>Read(entry)=="first log accessToken=***");
        Assert.Contains(zip.Entries, entry=>Read(entry)=="second log");
        Assert.DoesNotContain(zip.Entries, entry => Read(entry).Contains("fixture-value"));
        Assert.Equal(3,zip.Entries.Select(entry=>entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
