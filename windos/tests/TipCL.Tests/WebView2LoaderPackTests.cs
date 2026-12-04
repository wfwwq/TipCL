using System;
using System.IO;
using System.Reflection;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests;

// 体积回收守卫:三个 WebView2Loader(TipCL.csproj 的 PackWebView2LoaderResources)在构建期被 gzip 后内嵌,
// 运行时由 WebViewHost.EnsureLoader 用 CoreResources.Ungzip 透明解压再释放到 %TIPCL_HOME%/runtime/webview2/loader/<arch>/。
// 这里钉住「解压出来的确实是指定架构的 PE」:
//   · 构建期压缩被去掉/换错包/漏掉 Ungzip → 魔数不是 MZ、PE 签名不对 → 红;
//   · 三个架构互相串了(x64 拿到了 arm64 的字节)→ Machine 不匹配 → 红。
// 不断言具体字节数,这样 NuGet 包升级换了 loader 版本不会误报。
public class WebView2LoaderPackTests
{
	private static Assembly App()
	{
		return typeof(TipCL.Services.WebViewHost).Assembly;
	}

	public static TheoryData<string, ushort> Archs()
	{
		return new TheoryData<string, ushort>
		{
			{ "x64", 0x8664 },
			{ "x86", 0x014c },
			{ "arm64", 0xaa64 }
		};
	}

	[Theory]
	[MemberData(nameof(Archs))]
	public void EmbeddedLoaderIsPeOfExpectedArchitecture(string arch, ushort machine)
	{
		using Stream res = App().GetManifestResourceStream("TipCL.WebView2Loader." + arch + ".dll");
		Assert.NotNull(res);
		using MemoryStream ms = new MemoryStream();
		res.CopyTo(ms);
		byte[] bytes = CoreResources.Ungzip(ms.ToArray());
		Assert.True(bytes.Length > 50000, $"{arch}: 解压后只有 {bytes.Length} B，不像 loader");
		Assert.Equal((byte)'M', bytes[0]);
		Assert.Equal((byte)'Z', bytes[1]);
		int pe = BitConverter.ToInt32(bytes, 0x3C);
		Assert.Equal(0x00004550u, BitConverter.ToUInt32(bytes, pe));
		Assert.Equal(machine, BitConverter.ToUInt16(bytes, pe + 4));
	}
}
