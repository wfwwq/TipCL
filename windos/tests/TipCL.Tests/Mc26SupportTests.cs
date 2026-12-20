using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class Mc26SupportTests
{
	[Fact]
	public void MicrosoftJava8ReportsSupportedAlternativeBeforeDownload()
	{
		using (new TestHome())
		{
			var error = Assert.Throws<DownloadError>(() => Java.InstallJavaVendor(
				new DownloadManager(cancel: () => true), 8, "microsoft",
				(message, current, total) => throw new System.InvalidOperationException("unsupported download started")));
			Assert.Contains("Adoptium Temurin", error.Message);
		}
	}

	[Theory]
	[InlineData(8L, 8L)]
	[InlineData(11L, 11L)]
	[InlineData(17L, 17L)]
	[InlineData(18L, 21L)]
	[InlineData(21L, 21L)]
	[InlineData(22L, 25L)]
	[InlineData(25L, 25L)]
	[InlineData(26L, 26L)]
	public void VendorDownloadKeepsRequiredMajor(long requested, long expected)
	{
		Assert.Equal(expected, Java.AdoptiumMajor(requested));
	}

	[Theory]
	[InlineData("26.3", 25L)]
	[InlineData("26.1.2", 25L)]
	[InlineData("1.21.11", 21L)]
	[InlineData("1.20.5", 21L)]
	[InlineData("1.20.4", 17L)]
	[InlineData("1.18.2", 17L)]
	public void InstallerJava(string mc, long expected)
	{
		Assert.Equal(expected, Installer.InstallerJavaMajor(mc));
	}

	[Theory]
	[InlineData("26.3", "26.3.0")]
	[InlineData("26.1.2", "26.1.2")]
	[InlineData("26.1", "26.1.0")]
	[InlineData("1.21.1", "21.1")]
	[InlineData("1.21.11", "21.11")]
	[InlineData("1.20.1", "47.1")]
	public void NeoforgePrefix(string mc, string expected)
	{
		Assert.Equal(expected, LoaderMeta.NeoforgePrefix(mc));
	}
}
