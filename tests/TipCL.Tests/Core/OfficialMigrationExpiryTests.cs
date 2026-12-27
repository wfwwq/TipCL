using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class OfficialMigrationExpiryTests
{
    [Theory]
    [InlineData("2027-01-15T16:20:34+08:00", 1800001234)]
    [InlineData("2027-01-15T04:50:34-03:30", 1800001234)]
    [InlineData("2027-01-15T14:05:34+05:45", 1800001234)]
    [InlineData("2027-01-15T08:20:34.123456789Z", 1800001234)]
    [InlineData("2027-01-15 08:20:34", 1800001234)]
    [InlineData("2027-01-15T08:20:34+29:00", 0)]
    [InlineData("not a date", 0)]
    public void OfficialAccountImportNormalizesIsoExpiry(string stamp, long expected)
    {
        var dir = Directory.CreateTempSubdirectory("tipcl-migration-expiry-");
        try
        {
            var profile = PyDict.Of("name", "Fixture", "id", "00000000000000000000000000000001");
            Utils.WriteJson(Path.Combine(dir.FullName, "launcher_accounts.json"), PyDict.Of("accounts",
                PyDict.Of("fixture", PyDict.Of("minecraftProfile", profile, "accessTokenExpiresAt", stamp))));
            var row = Assert.IsType<PyDict>(OfficialMigrate.ReadOfficialAccounts(dir.FullName).Single());
            Assert.Equal((double)expected, Assert.IsType<double>(row.Get("expires_at")));
        }
        finally { dir.Delete(true); }
    }
}
