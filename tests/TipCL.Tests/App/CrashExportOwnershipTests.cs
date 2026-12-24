using System.IO.Compression;
using System.Reflection;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class CrashExportOwnershipTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportOnlyUsesItsOwnTemporaryFiles(bool publishBlocked)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-crash-zip-").FullName;
        string id = "fixture-" + Guid.NewGuid().ToString("N");
        var field = typeof(InProcessApi).GetField("Crashes", BindingFlags.NonPublic | BindingFlags.Static)!;
        var cache = (System.Collections.IDictionary)field.GetValue(null)!;
        var previous = cache.Keys.Cast<string>().Select(k => (Key: k, Value: cache[k])).ToArray();
        try
        {
            cache.Clear();
            string output = Path.Combine(home, "report.zip");
            string neighbor = Directory.CreateDirectory(Path.Combine(home, "report.tmpdir")).FullName;
            string notes = Path.Combine(neighbor, "notes.txt"); File.WriteAllText(notes, "keep these ordinary notes");
            string log = Path.Combine(home, "latest.log"); File.WriteAllText(log, "fixture game log");
            InProcessApi.RememberCrash(id, PyDict.Of("detail", "Fixture explanation", "output_tail", "Fixture tail", "files", Py.L(log)));
            if (publishBlocked) Directory.CreateDirectory(output);
            else File.WriteAllText(output, "prior report"); // a confirmed Save As may replace it
            var error = await Record.ExceptionAsync(() => new InProcessApi().CallAsync<string>("export_crash_report", new { task_id = id, dest = output }));
            Assert.True(File.Exists(notes), "export modified the preexisting sibling directory");
            Assert.Equal("keep these ordinary notes", File.ReadAllText(notes));
            Assert.Equal(new[] {"latest.log", "report.tmpdir", "report.zip"}, Directory.GetFileSystemEntries(home).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
            if (publishBlocked) { Assert.NotNull(error); return; }
            Assert.Null(error);
            using var zip = ZipFile.OpenRead(output);
            Assert.Equal(3, zip.Entries.Count);
            using var reader = new StreamReader(zip.GetEntry("latest.log")!.Open());
            Assert.Equal("fixture game log", reader.ReadToEnd());
            Assert.DoesNotContain(zip.Entries, e => e.FullName == "notes.txt");
        }
        finally { cache.Clear(); foreach (var item in previous) cache.Add(item.Key, item.Value); Directory.Delete(home, true); }
    }
}
