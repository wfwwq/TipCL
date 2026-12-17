using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

// 漂移守卫(D-38)：源文件无论经离线打包还是构建期生成，内嵌后都必须逐字节一致。
// 它同时验证 TipCL.csproj 里 EmbeddedResource / LogicalName 的映射:某个源文件读不到(null),
// 说明那条 EmbeddedResource 没覆盖到它,或 LogicalName 写错了。
// 未压缩的树(例如 mac/linux 端口尚未跟进改造)同样通过:ReadBytes 对没有 gzip 魔数的资源原样返回。
public class CoreResourcesPackTests
{
	private static readonly string[] Groups = { "locales", "ai", "plugin-host" };

	private static DirectoryInfo RepoRoot()
	{
		DirectoryInfo? d = new DirectoryInfo(AppContext.BaseDirectory);
		while (d != null && !File.Exists(Path.Combine(d.FullName, "TipCL.sln")))
		{
			d = d.Parent;
		}
		Assert.NotNull(d);
		return d!;
	}

	public static TheoryData<string> Sources()
	{
		TheoryData<string> data = new TheoryData<string>();
		string resources = Path.Combine(RepoRoot().FullName, "src", "TipCL", "Resources");
		foreach (string group in Groups)
		{
			string dir = Path.Combine(resources, group);
			if (!Directory.Exists(dir))
			{
				continue;
			}
			foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
			{
				if (file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				string rel = group + "/" + Path.GetRelativePath(dir, file).Replace('\\', '/');
				data.Add(rel);
			}
		}
		return data;
	}

	[Theory]
	[MemberData(nameof(Sources))]
	public void EmbeddedResourceMatchesSourceFile(string rel)
	{
		string path = Path.Combine(RepoRoot().FullName, "src", "TipCL", "Resources",
			rel.Replace('/', Path.DirectorySeparatorChar));
		byte[] expected = File.ReadAllBytes(path);
		byte[]? actual = CoreResources.ReadBytes(rel);
		Assert.True(actual != null,
			"内嵌资源读不到:" + rel + " —— TipCL.csproj 的 EmbeddedResource/LogicalName 没有覆盖它");
		Assert.Equal(expected.Length, actual!.Length);
		Assert.True(expected.SequenceEqual(actual),
			"内嵌资源与源文件不一致:" + rel);
	}

	[Theory]
	[InlineData("en", "Search settings")]
	[InlineData("zh_CN", "搜索设置")]
	public void BuildLocaleRemainsCompressedAndDiscoverableByRuntime(string lang, string placeholder)
	{
		string file = lang + ".json";
		using Stream? packed = typeof(CoreResources).Assembly.GetManifestResourceStream("TipCL.Core.locales." + file);
		Assert.NotNull(packed);
		Assert.Equal(0x1f, packed!.ReadByte());
		Assert.Equal(0x8b, packed.ReadByte());
		Assert.Equal(0x08, packed.ReadByte());
		Assert.Contains(file, CoreResources.ListDir("locales"));
		Assert.Equal(placeholder, I18nCore.Tr("Settings.Search.Placeholder", lang));
	}

	[Theory]
	[InlineData("en", "Can't repair game assets offline: the local asset index or files are missing or damaged, and no download URL is available.")]
	[InlineData("zh_CN", "无法离线修复游戏资源：本地资源索引或资源文件缺失、损坏，且没有下载地址。")]
	public void OfflineAssetRepairFailureUsesEmbeddedTranslation(string lang, string expected)
	{
		const string key = "无法离线修复游戏资源：本地资源索引或资源文件缺失、损坏，且没有下载地址。";
		byte[]? text = CoreResources.ReadBytes("locales/" + lang + ".json");
		Assert.NotNull(text);
		using var locale = JsonDocument.Parse(text!);
		Assert.Equal(expected, locale.RootElement.GetProperty(key).GetString());
		Assert.Equal(expected, I18nCore.Tr(key, lang));
	}

	[Fact]
	public void NodeSdkDeclarationExtractsUnchangedFromCompressedBuildResource()
	{
		const string file = "tipcl-plugin.d.ts";
		using Stream? packed = typeof(CoreResources).Assembly.GetManifestResourceStream(NodeRuntime.HostResourcePrefix + file);
		Assert.NotNull(packed);
		Assert.Equal(0x1f, packed!.ReadByte());
		Assert.Equal(0x8b, packed.ReadByte());
		Assert.Equal(0x08, packed.ReadByte());

		using var home = new TestHome();
		var dirs = new PluginDirs(home.Dir);
		const string overrideName = "TIPCL_PLUGIN_HOST_DIR";
		string? previous = Environment.GetEnvironmentVariable(overrideName);
		try
		{
			Environment.SetEnvironmentVariable(overrideName, null);
			Assert.Equal(Path.Combine(dirs.HostDir, "host.mjs"), NodeRuntime.ExtractHost(dirs));
			byte[] expected = File.ReadAllBytes(Path.Combine(RepoRoot().FullName, "src", "TipCL", "Resources", "plugin-host", file));
			Assert.Equal(expected, File.ReadAllBytes(Path.Combine(dirs.HostDir, file)));
		}
		finally
		{
			Environment.SetEnvironmentVariable(overrideName, previous);
		}
	}
}
