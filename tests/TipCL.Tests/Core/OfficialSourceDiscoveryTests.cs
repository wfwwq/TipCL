using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class OfficialSourceDiscoveryTests
{
    [Fact]
    public void MissingOfficialInstallNeverUsesTipclDataAsTheImportSource()
    {
        string home = Directory.CreateTempSubdirectory("tipcl-official-").FullName;
        string previousRoot = Utils.ROOT;
        string env = Utils.IS_WINDOWS ? "APPDATA" : "HOME";
        string? old = Environment.GetEnvironmentVariable(env);
        string profile = Path.Combine(home, "profile");
        try
        {
            Utils.SetRoot(home);
            string local = Directory.CreateDirectory(Path.Combine(home, "versions", "local-only")).FullName;
            File.WriteAllText(Path.Combine(local, "local-only.json"), "{}");
            Environment.SetEnvironmentVariable(env, profile);
            Assert.False(OfficialMigrate.DetectOfficial());
            string missing = OfficialMigrate.OfficialDir();
            Assert.Empty(missing);
            Assert.Empty(OfficialMigrate.ScanVersions(missing));
            Assert.Throws<FileNotFoundError>(() => OfficialMigrate.Migrate(missing, wantAccounts: false));

            string official = Utils.IS_MAC ? Path.Combine(profile, "Library", "Application Support", "minecraft")
                : Path.Combine(profile, ".minecraft");
            string version = Directory.CreateDirectory(Path.Combine(official, "versions", "official-only")).FullName;
            File.WriteAllText(Path.Combine(version, "official-only.json"), "{}");
            Assert.True(OfficialMigrate.DetectOfficial());
            Assert.Equal(official, OfficialMigrate.OfficialDir());
            Assert.Equal("official-only", Assert.Single(OfficialMigrate.ScanVersions(official)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(env, old);
            Utils.SetRoot(previousRoot);
            Directory.Delete(home, true);
        }
    }
}
