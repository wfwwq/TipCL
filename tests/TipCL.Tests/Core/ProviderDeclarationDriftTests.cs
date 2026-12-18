using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class ProviderDeclarationDriftTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TipCL.Linux.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("Cannot locate the repository root from " + AppContext.BaseDirectory);
    }

    [Theory]
    [InlineData("src/TipCL.Core/Resources/plugin-host/tipcl-plugin.d.ts")]
    [InlineData("windos/src/TipCL/Resources/plugin-host/tipcl-plugin.d.ts")]
    public void EveryDeclarableServiceCapabilityAppearsInTheTypeScriptContract(string relative)
    {
        string path = Path.Combine(RepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), "Missing contract: " + path);
        string text = File.ReadAllText(path);
        string[] serviceCapabilities = ProviderManifest.Capabilities
            .Where(capability => capability.StartsWith("service.", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(serviceCapabilities);
        string[] missing = serviceCapabilities
            .Where(capability => !text.Contains("'" + capability + "'", StringComparison.Ordinal))
            .ToArray();
        Assert.True(missing.Length == 0, relative + " does not declare: " + string.Join(", ", missing));
    }
}
