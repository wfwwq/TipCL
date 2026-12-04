using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Resources;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace TipCL.Tests;

// 体积回收守卫:hero.jpg 与 4 张预设壁纸都内嵌在 TipCL.g.resources,是 WPF 直接解出来当背景用的。
// 2026-12 的体积包把它们降了分辨率/质量(hero 1024x616、壁纸 1024x576),这个用例钉住「降完还能真解出、尺寸还对」:
//   · 截断/写坏的 JPEG → ImageSharp 解码直接抛;
//   · 有人把 1920 的原图塞回来 → 尺寸断言红(体积会悄悄涨 77 KB);
//   · 资源名或 g.resources 结构被动过 → 取不到流。
public class WallpaperAssetTests
{
	private static Assembly App()
	{
		return typeof(TipCL.Services.WebViewHost).Assembly;
	}

	public static TheoryData<string, int, int> Assets()
	{
		return new TheoryData<string, int, int>
		{
			{ "premiumassets/hero.jpg", 1024, 616 },
			{ "resources/wallpapers/preset-dusk.jpg", 1024, 576 },
			{ "resources/wallpapers/preset-morning.jpg", 1024, 576 },
			{ "resources/wallpapers/preset-night.jpg", 1024, 576 },
			{ "resources/wallpapers/preset-sakura.jpg", 1024, 576 }
		};
	}

	[Theory]
	[MemberData(nameof(Assets))]
	public void EmbeddedJpegDecodesAtExpectedSize(string name, int width, int height)
	{
		byte[] bytes = ReadGsResource(name);
		Assert.True(bytes.Length > 2000, $"{name}: 只有 {bytes.Length} B，不像一张真实图片");
		using Image<Rgba32> img = Image.Load<Rgba32>(bytes);
		Assert.Equal(width, img.Width);
		Assert.Equal(height, img.Height);
	}

	private static byte[] ReadGsResource(string name)
	{
		using Stream res = App().GetManifestResourceStream("TipCL.g.resources");
		Assert.NotNull(res);
		using ResourceReader reader = new ResourceReader(res);
		IDictionaryEnumerator it = reader.GetEnumerator();
		while (it.MoveNext())
		{
			if (!string.Equals(it.Key as string, name, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (it.Value is byte[] raw)
			{
				return raw;
			}
			using Stream? s = it.Value as Stream;
			Assert.NotNull(s);
			using MemoryStream ms = new MemoryStream();
			s!.CopyTo(ms);
			return ms.ToArray();
		}
		Assert.Fail($"{name}: TipCL.g.resources 里没有这个资源");
		return Array.Empty<byte>();
	}
}
