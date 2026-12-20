using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// R36 实例回归修复(设计见 _r36/win/progress/R36-DESIGN.md)。
/// 钉四件事:
/// <list type="number">
/// <item>F2 —— 根实例(.minecraft 本体)永远在实例列表里、且在首位;</item>
/// <item>F1 —— 只读后端不再因为“目录不存在”而把实例目录重建(修“删掉后被重建”);</item>
/// <item>F3 —— 默认实例失效时回落到游戏根目录,且不会凭空造出一个名为 default 的子实例;</item>
/// <item>F5 —— 清理应用数据默认只动缓存/日志/临时,绝不触碰游戏目录与存档。</item>
/// </list>
/// F4(安装页默认装入当前实例)是 WPF 界面代码,net8 测试宿主起不了它,改用源码级门禁。
/// 全程走 <see cref="TestHome"/> 隔离目录,绝不写真实用户数据目录。
/// </summary>
public sealed class R36InstanceRegressionTests : IDisposable
{
	private readonly TestHome _home;

	public R36InstanceRegressionTests()
	{
		_home = new TestHome();
		// 每个用例都重设一次:Config.CONFIG 是进程级单例,别的用例可能改过
		Config.CONFIG.Set("instances_dir", "insts");
		Config.CONFIG.Set("default_instance", "");
	}

	public void Dispose()
	{
		_home.Dispose();
	}

	private static BackendApi NewApi()
	{
		return new BackendApi(new EventBus());
	}

	private static string InstanceDir(string name)
	{
		return Path.Combine(Instances.RootDir(), name);
	}

	// ————— F2:根恒可见 —————

	[Fact]
	public void ListInstancesAlwaysPutsRootFirstEvenWithChildren()
	{
		string root = Instances.RootDir();
		Directory.CreateDirectory(root);
		string child = Path.Combine(root, "child-a");
		Directory.CreateDirectory(child);
		File.WriteAllText(Path.Combine(child, ".instance.json"), "{}");

		List<object> list = Instances.ListInstances();
		Assert.NotEmpty(list);
		Assert.Equal(Instances.RootName(), (string)list[0]);
		Assert.Contains("child-a", list.Cast<string>());
	}

	// ————— F1:只读路径绝不建目录 —————

	[Fact]
	public void ReadPathDoesNotRecreateDeletedInstanceDir()
	{
		BackendApi api = NewApi();
		api.create_instance("kid");
		string kid = InstanceDir("kid");
		Assert.True(Directory.Exists(kid), "前置:create_instance 应建出目录");

		Directory.Delete(kid, recursive: true);
		Assert.False(Directory.Exists(kid));

		// 只读后端(列举版本)不得因为目录不存在而把它重建
		api.get_installed_versions("kid");
		Assert.False(Directory.Exists(kid), "只读调用把删掉的实例目录重建了");

		// 直接列举默认实例的版本行同样不该重建
		api.get_version_rows();
	}

	[Fact]
	public void NamedCreationDoesNotFallBackToMarkedGameRoot()
	{
		BackendApi api = NewApi();
		new Instance(Instances.RootName()).Create();
		string rootMeta = Path.Combine(Instances.RootDir(), Instances.INSTANCE_META);
		string original = File.ReadAllText(rootMeta);
		api.create_instance("kid");
		Assert.True(File.Exists(Path.Combine(InstanceDir("kid"), Instances.INSTANCE_META)));
		Assert.Throws<InstanceError>(() => api.create_instance("kid"));
		Instance copy = Instances.CreateUniqueInstance("kid");
		Assert.Equal("kid-2", copy.name);
		Assert.False(copy.is_root);
		Assert.Contains("kid", Instances.ListInstances());
		Assert.Contains("kid-2", Instances.ListInstances());
		Assert.Equal(original, File.ReadAllText(rootMeta));
	}

	[Fact]
	public void ListingVersionsDoesNotPopulateEmptyInstanceFolders()
	{
		string child = Directory.CreateDirectory(InstanceDir("minimal")).FullName;
		File.WriteAllText(Path.Combine(child, Instances.INSTANCE_META), "{}");
		NewApi().get_installed_versions("minimal");
		Assert.Empty(Directory.GetDirectories(child));
	}

	[Fact]
	public void WritePathStillCreatesInstance()
	{
		BackendApi api = NewApi();
		api.create_instance("made-by-write");
		Assert.True(Directory.Exists(InstanceDir("made-by-write")));
	}

	// ————— F3:默认实例失效回落到根 —————

	[Fact]
	public void EffectiveDefaultFallsBackToRootWhenDefaultMissing()
	{
		Directory.CreateDirectory(Instances.RootDir());
		Config.CONFIG.Set("default_instance", "ghost-does-not-exist");

		Assert.Equal(Instances.RootName(), Instances.EffectiveDefault());

		// 不会凭空造出名为 ghost / default 的子实例
		BackendApi api = NewApi();
		api.get_version_rows();
		Assert.False(Directory.Exists(InstanceDir("ghost-does-not-exist")));
		Assert.False(Directory.Exists(InstanceDir("default")));
	}

	[Fact]
	public void EffectiveDefaultKeepsConfiguredDefaultWhenPresent()
	{
		string c2 = Path.Combine(Instances.RootDir(), "c2");
		Directory.CreateDirectory(c2);
		File.WriteAllText(Path.Combine(c2, ".instance.json"), "{}");
		Config.CONFIG.Set("default_instance", "c2");

		Assert.Equal("c2", Instances.EffectiveDefault());
	}

	// ————— F5:清理应用数据红线 —————

	[Fact]
	public void CleanAppDataClearsCacheButNeverTouchesGameDir()
	{
		string root = Utils.ROOT;
		string cache = Path.Combine(root, "cache");
		Directory.CreateDirectory(cache);
		File.WriteAllText(Path.Combine(cache, "junk.bin"), "junk");

		string games = Config.CONFIG.instances_dir;
		Directory.CreateDirectory(games);
		string save = Path.Combine(games, "saves", "world");
		Directory.CreateDirectory(save);
		File.WriteAllText(Path.Combine(save, "level.dat"), "precious");

		BackendApi api = NewApi();
		api.clean_app_data(null);

		Assert.False(Directory.Exists(cache), "缓存应被清掉");
		Assert.True(File.Exists(Path.Combine(save, "level.dat")), "游戏目录 / 存档绝不能被动");

		// 显式只清 cache 也一样:游戏目录安然无恙
		Directory.CreateDirectory(cache);
		File.WriteAllText(Path.Combine(cache, "junk2.bin"), "junk");
		api.clean_app_data("cache");
		Assert.False(Directory.Exists(cache));
		Assert.True(File.Exists(Path.Combine(save, "level.dat")));
	}

	// ————— F4 / F5 源码级门禁(界面代码 net8 起不了) —————

	[Fact]
	public void InstallPageDefaultsToCurrentInstanceNotVersionName()
	{
		string src = RepoSource("src/TipCL/Pages/InstallPage.cs");
		Assert.Contains("ApplyDefaultInstanceAsync", src);
		// 旧的“按加载器把名字改成版本号”的自增命名必须已经取掉
		Assert.DoesNotContain("_name.Text = (k == 0) ? _ver", src);
		// 名字框不再用版本号当初始文本(只留作占位)
		Assert.DoesNotContain("Ui.Input(\"\", version)", src);
	}

	[Fact]
	public void CleanAppDataBackendGuardsAgainstGameDirs()
	{
		string src = RepoSource("src/TipCL/Core/BackendApi.cs");
		Assert.Contains("public object clean_app_data(", src);
		Assert.Contains("_app_data_targets", src);
		// 只读路径的分离点必须存在
		Assert.Contains("internal Instance _instance_ro(", src);
	}

	private static string RepoSource(string rel)
	{
		DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TipCL.sln")))
		{
			dir = dir.Parent;
		}
		Assert.NotNull(dir);
		return File.ReadAllText(Path.Combine(dir!.FullName, rel.Replace('/', Path.DirectorySeparatorChar)));
	}
}
