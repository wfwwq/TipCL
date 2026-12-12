using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

/// <summary>Read the real net48 host resources without making registry internals
/// public or constructing PresentationFramework controls on a Linux test runner.</summary>
public sealed class BundleProfileWpfTests
{
    [Fact]
    public void WpfLockAndTypedServicePoliciesSurviveRestartAndRevocation()
    {
        Assert.Equal("wpf", ExtensionPack.Target);
        var exe = typeof(CompositionHost).Assembly;
        using var manifest = exe.GetManifestResourceStream("TipCL.Composition.lock.json");
        Assert.NotNull(manifest);
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        Assert.Equal("wpf", root.GetProperty("target").GetString());
        Assert.Equal("windows", root.GetProperty("platforms").EnumerateArray().Single().GetString());
        var folder = Directory.CreateTempSubdirectory("tipcl-profile-wpf-");
        try
        {
            string path = Path.Combine(folder.FullName, "composition.json");
            foreach (string id in new[] { "default", "minimal", "replacement" })
            {
                using var resource = exe.GetManifestResourceStream("TipCL.Composition." + id + ".json");
                Assert.NotNull(resource);
                using var bytes = new MemoryStream();
                resource.CopyTo(bytes);
                var data = bytes.ToArray();
                Assert.Equal(root.GetProperty("profiles").GetProperty(id).GetString(),
                    Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
                File.WriteAllBytes(path, data);
                var host = new CompositionHost(path);
                using var actual = new DefaultServiceBundle(host);
                Assert.False(host.SafeMode);
                // This test host deliberately has no GUI; only its page and slot
                // providers should be pending. No declarations should be discarded.
                Assert.Equal(12, host.Pending.Count);
                Assert.DoesNotContain(host.Pending, x => x.StartsWith("service."));
                Assert.Equal(id == "default" ? NewsMode.Official : NewsMode.CacheOnly,
                    host.Resolve<INewsPolicy>("service.news").Mode);
                Assert.Equal(id == "replacement" ? DownloadSourceChoice.Modrinth : DownloadSourceChoice.Auto,
                    host.Resolve<IDownloadSearchPolicy>("service.download.search").Source);
                Assert.Equal(data, File.ReadAllBytes(path));
                if (id == "replacement")
                {
                    Assert.Equal("tipcl.download.serial", host.Provider("service.download.transfer"));
                    host.Select("service.download.transfer", null);
                    Assert.Equal("tipcl.download", host.Provider("service.download.transfer"));
                }
            }
        }
        finally { folder.Delete(true); }
    }
}
