using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class JavaVendorInstallTests
{
    [Theory]
    [InlineData("osx", "arm64", "macOS-aarch64.tar.gz")]
    [InlineData("osx", "x64", "macOS-x64.tar.gz")]
    [InlineData("linux", "arm64", "linux-aarch64.tar.gz")]
    [InlineData("linux", "x64", "linux-x64.tar.gz")]
    [InlineData("windows", "arm64", "windows-aarch64.zip")]
    [InlineData("windows", "x64", "windows-x64.zip")]
    public void MicrosoftUsesPublishedPlatformArchive(string os, string arch, string file)
    {
        Assert.Equal("https://aka.ms/download-jdk/microsoft-jdk-21-" + file, Java.MicrosoftJdkUrl(21, os, arch));
    }

    [Theory]
    [InlineData(8, 8)]
    [InlineData(11, 11)]
    [InlineData(17, 17)]
    [InlineData(18, 21)]
    [InlineData(21, 21)]
    [InlineData(22, 25)]
    [InlineData(25, 25)]
    [InlineData(26, 26)]
    public void VendorMajorNeverDowngradesRequiredRuntime(long requested, long expected)
        => Assert.Equal(expected, Java.AdoptiumMajor(requested));

    [Fact]
    public void MicrosoftJava8ReportsSupportedAlternativeBeforeDownload()
    {
        string old = Utils.ROOT;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            var error = Assert.Throws<DownloadError>(() => Java.InstallJavaVendor(
                new DownloadManager(cancel: () => true), 8, "microsoft",
                (_, _, _) => throw new InvalidOperationException("unsupported download started")));
            Assert.Contains("Adoptium Temurin", error.Message);
            Assert.False(Directory.Exists(Config.CONFIG.java_dir));
        }
        finally
        {
            Utils.SetRoot(old);
            Config.Reset();
            home.Delete(true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.OK)]
    public void ZuluCatalogueDistinguishesFailedLookupFromNoMatchingPackage(HttpStatusCode status)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-zulu-response-");
        var old = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            using var fake = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(status) { Content = new StringContent("[]") });
            void Install() => Java.InstallJavaVendor(new DownloadManager(), 21, "zulu");
            if (status == HttpStatusCode.OK)
                Assert.Contains("没有 Java", Assert.Throws<DownloadError>(Install).Message);
            else
                Assert.Equal(400L, Assert.Throws<HTTPError>(Install).StatusCode);
        }
        finally { Utils.SetRoot(old); Config.Reset(); home.Delete(true); }
    }

    [Fact]
    public void SelectedJava25InstallsFromPlatformArchive()
    {
        const string marker = "synthetic JDK fixture";
        var old = Utils.ROOT;
        var probe = Java.VersionOutputHook;
        string home = Directory.CreateTempSubdirectory("tipcl-jdk-url-").FullName;
        var platform = OperatingSystem.IsWindows() ? "windows-x64.zip" : OperatingSystem.IsMacOS() ? "macOS-x64.tar.gz" : "linux-x64.tar.gz";
        var expected = "https://aka.ms/download-jdk/microsoft-jdk-25-" + platform;
        string entry = OperatingSystem.IsWindows() ? "jdk-25/bin/java.exe"
            : OperatingSystem.IsMacOS() ? "jdk-25.jdk/Contents/Home/bin/java" : "jdk-25/bin/java";
        using var archive = new MemoryStream();
        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true);
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(marker);
        }
        else
        {
            using var gzip = new GZipStream(archive, CompressionMode.Compress, leaveOpen: true);
            using var tar = new TarWriter(gzip);
            using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(marker));
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, entry) { DataStream = bytes });
        }
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Java.VersionOutputHook = _ => "openjdk version \"25\""; // Never execute a fixture.
            using var fake = TestNetworkIsolation.Fake(request => new HttpResponseMessage(
                request.RequestUri?.AbsoluteUri == expected ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            {
                Content = new ByteArrayContent(archive.ToArray())
            });
            string result = Java.InstallJavaVendor(new DownloadManager(), 25, "microsoft", arch: "x64");
            Assert.Equal(marker, File.ReadAllText(result));
            Assert.True(File.Exists(Path.Combine(home, "java", "microsoft-25-x64", "runtime.meta.json")));
        }
        finally
        {
            Java.VersionOutputHook = probe;
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    }
}
