using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacHomebrewJavaTests
{
    [Fact]
    public void FindsLinkedOpenJdkBundlesWithoutWalkingOtherFormulae()
    {
        if (OperatingSystem.IsWindows()) return; // Directory links can require elevation on Windows.
        string root = Directory.CreateTempSubdirectory("tipcl-brew-").FullName;
        try
        {
            string opt = Directory.CreateDirectory(Path.Combine(root, "opt")).FullName;
            string java = Path.Combine("libexec", "openjdk.jdk", "Contents", "Home", "bin", "java");
            foreach (string name in new[] { "openjdk", "openjdk@17", "other-tool", "openjdk-docs" })
            {
                string keg = Path.Combine(root, "Cellar", name, "build");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(keg, java))!);
                File.WriteAllText(Path.Combine(keg, java), "fixture only");
                Directory.CreateSymbolicLink(Path.Combine(opt, name), keg);
            }
            Directory.CreateSymbolicLink(Path.Combine(opt, "openjdk@25"), Path.Combine(root, "Cellar", "openjdk", "build"));
            Directory.CreateSymbolicLink(Path.Combine(opt, "openjdk@8"), Path.Combine(root, "missing-keg"));

            var found = new List<string>();
            var seen = new HashSet<string>();
            Java.AddHomebrewJavas(opt, found, seen);
            Java.AddHomebrewJavas(Path.Combine(root, "missing-opt"), found, seen);
            Assert.Equal(new[] { Path.Combine(opt, "openjdk", java), Path.Combine(opt, "openjdk@17", java) }, found);
        }
        finally { Directory.Delete(root, true); }
    }
}
