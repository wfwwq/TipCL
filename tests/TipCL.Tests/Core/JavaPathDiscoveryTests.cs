using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class JavaPathDiscoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PathExecutableDoesNotSearchSiblingsOrDuplicateJavaHome(bool alias)
    {
        if (OperatingSystem.IsWindows()) return; // Do not scan unrelated Windows drives in this fixture.
        string tmp = Directory.CreateTempSubdirectory("tipcl-javapath-").FullName;
        string prefix = Path.Combine(tmp, "prefix");
        static string MakeJava(string root)
        {
            string bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            string exe = Path.Combine(bin, "java");
            File.WriteAllText(exe, "fixture"); // The version hook below never executes these files.
            return exe;
        }
        string configured = Path.Combine(tmp, "configured");
        string first = MakeJava(configured);
        string chosen = Path.Combine(Directory.CreateDirectory(Path.Combine(prefix, "bin")).FullName, "java");
        if (alias) File.CreateSymbolicLink(chosen, first);
        else File.WriteAllText(chosen, "fixture");
        string? sample = alias ? null : MakeJava(Path.Combine(prefix, "share", "samples", "archived-jdk"));
        string? path = Environment.GetEnvironmentVariable("PATH"), home = Environment.GetEnvironmentVariable("HOME"),
            javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        var old = Java.VersionOutputHook;
        try
        {
            Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(chosen));
            Environment.SetEnvironmentVariable("HOME", tmp);
            Environment.SetEnvironmentVariable("JAVA_HOME", configured);
            Java.VersionOutputHook = _ => "openjdk version \"21\"";
            Java.ResetCaches();
            var found = Java.FindSystemJavas().Cast<PyDict>().Select(x => (string)x["exe"])
                .Where(x => x.StartsWith(tmp + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
            if (sample != null) Assert.DoesNotContain(sample, found);
            Assert.Equal(alias ? new[] { first } : new[] { first, chosen }, found);
        }
        finally
        {
            Java.VersionOutputHook = old;
            Java.ResetCaches();
            Environment.SetEnvironmentVariable("JAVA_HOME", javaHome);
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("PATH", path);
            Directory.Delete(tmp, recursive: true);
        }
    }
}
