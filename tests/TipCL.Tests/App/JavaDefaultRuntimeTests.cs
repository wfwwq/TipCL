// F4：「设为默认」必须真正落盘（重启后 config.json 里还是那条 Java），并且 Java 列表能把默认标出来。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class JavaDefaultRuntimeTests
{
    private readonly IApi _api = InProcessApi.Instance;

    [Fact]
    public Task SetDefaultJava_PersistsToConfig_AndTheListMarksIt() => TestApp.RunAsync(async () =>
    {
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-java-default-").FullName;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            Java.ResetCaches();
            string javaDir = Path.Combine(root, "java", "fixture-17");
            string java = Path.Combine(javaDir, "bin", "java.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(java)!);
            File.WriteAllText(java, "fake");
            Utils.WriteJson(Path.Combine(javaDir, "runtime.meta.json"),
                PyDict.Of("name", "Fixture Java 17", "major", 17L));

            var saved = await _api.CallAsync<PyDict>("set_default_java", new { path = java });
            Assert.True(Py.Truthy(saved!.Get("ok")));
            Assert.Equal(PPath.Norm(java), PPath.Norm(Py.S(Config.CONFIG.Get("default_java"))));

            // 写盘产物：重启后读到的就是这份
            var onDisk = Utils.ReadJson(Config.CONFIG_FILE) as PyDict;
            Assert.Equal(PPath.Norm(java), PPath.Norm(Py.S(onDisk!.Get("default_java"))));

            var rows = await _api.CallAsync<List<object>>("get_java_list", new { scan_system = false });
            var mine = Assert.Single(rows!.OfType<PyDict>(),
                r => PPath.Norm(Py.S(r.Get("path"))) == PPath.Norm(java));
            Assert.True(Py.Truthy(mine.Get("is_default")), "列表没有标出刚设为默认的 Java");
            Assert.All(rows.OfType<PyDict>().Where(r => !ReferenceEquals(r, mine)),
                r => Assert.False(Py.Truthy(r.Get("is_default"))));
        }
        finally
        {
            Config.Reset();
            Java.ResetCaches();
            Utils.SetRoot(previous);
            try { Directory.Delete(root, true); } catch (Exception) { }
        }
    });
}
