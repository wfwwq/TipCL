using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class InstalledPackageReceiptTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedFinalReceiptDoesNotExposeUnacceptedPackageBytes(bool existing)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-publish-").FullName;
        try
        {
            var dirs = new PluginDirs(home);
            using var host = new PluginHost(dirs);
            const string id = "receipt-test";
            string src = Directory.CreateDirectory(Path.Combine(home, "package")).FullName;
            string dest = dirs.PluginDir(id), blocked = dirs.StateFile + ".tmp";
            void Write(string version)
            {
                File.WriteAllText(Path.Combine(src, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                    "id", id, "version", version, "runtime", "node", "main", "index.js")));
                File.WriteAllText(Path.Combine(src, "index.js"), "// inert " + version);
            }
            string data = Path.Combine(Directory.CreateDirectory(dirs.DataDir(id)).FullName, "unchanged.txt");
            File.WriteAllText(data, "user settings");
            if (existing) { Write("1.0.0"); host.InstallLocal(src); }
            Write("2.0.0");
            var error = Record.Exception(() => host.InstallLocal(src, log: message =>
            {
                // Simulate loss of write access only after the fail-closed reservation.
                if (message == I18nCore.Tr("替换已安装版本")) Directory.CreateDirectory(blocked);
            }));
            Assert.True(error is IOException || error is UnauthorizedAccessException, error?.ToString());
            Assert.Equal(existing, Directory.Exists(dest));
            if (existing)
            {
                Assert.Equal("1.0.0", PluginManifest.LoadDir(dest).Version);
                Assert.Equal("// inert 1.0.0", File.ReadAllText(Path.Combine(dest, "index.js")));
            }
            var reserved = new PluginStateStore(dirs.StateFile).Get(id);
            Assert.False(reserved.Enabled);
            Assert.True(reserved.RequiresConsent);
            Assert.Equal(existing ? "1.0.0" : "", reserved.Version);
            Assert.Equal("user settings", File.ReadAllText(data));
            Directory.Delete(blocked);
            host.InstallLocal(src);
            Assert.Equal("// inert 2.0.0", File.ReadAllText(Path.Combine(dest, "index.js")));
            var accepted = new PluginStateStore(dirs.StateFile).Get(id);
            Assert.Equal("2.0.0", accepted.Version);
            Assert.Equal(64, accepted.ContentHash.Length);
            Assert.False(accepted.Enabled);
            Assert.True(accepted.RequiresConsent);
            Assert.Equal("user settings", File.ReadAllText(data));
        }
        finally { Directory.Delete(home, true); }
    }
}
