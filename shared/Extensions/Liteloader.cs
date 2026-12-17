using System;
using System.IO;

namespace TipCL.Core.Launcher;

public static class Liteloader
{
	public const string BMCL = "https://bmclapi2.bangbang93.com";

	public const string OFFICIAL = "https://dl.liteloader.com/versions/versions.json";

	public static object ListVersions(DownloadManager dm)
	{
		try
		{
			object obj = dm.FetchJson(BMCL + "/liteloader/list", 20L);
			if (obj is PyDict pyDict && Py.Truthy(pyDict.Get("versions")))
			{
				return pyDict["versions"];
			}
			if (obj is PyDict)
			{
				return obj;
			}
		}
		catch (Exception ex) when (ex is NetError or HTTPError or DownloadError or IOException)
		{
		}
		return Py.Or(LoaderMeta.G(Py.Or(dm.FetchJson(OFFICIAL, 20L), new PyDict()), "versions"), new PyDict());
	}

	public static string Install(Installer installer, string mc_version, bool force = false) =>
		installer.InstallLoader(LoaderMeta.Choose(installer.dm, mc_version, "liteloader"), force);

	internal static string Install(Installer installer, LoaderMeta.Selection choice, bool force)
	{
		string mc = choice.Mc, build = choice.Build.Id;
		string id = mc + "-LiteLoader-" + build;
		if (installer.instance.IsVersionComplete(id) && !force) return id;
		installer._note("安装原版 " + mc + "（LiteLoader 依赖）", 0L, 1L);
		if (!installer.instance.IsVersionComplete(mc)) installer.InstallVersion(mc);
		choice.Check(installer.dm);
		string jar = "liteloader-" + build + ".jar";
		string destination = PPath.Join(installer.instance.LibrariesDir(), "com", "mumfrey", "liteloader", build, jar);
		string url = BMCL + "/maven/com/mumfrey/liteloader/" + build + "/" + jar;
		installer._note("下载 LiteLoader " + build, 0L, 1L);
		installer.DownloadLoaderJar(choice, url, destination, force, "com/mumfrey/liteloader/launch/LiteLoaderTweaker.class");
		const string wrapper = "net/minecraft/launchwrapper/1.12/launchwrapper-1.12.jar";
		installer.DownloadLoaderJar(choice, BMCL + "/maven/" + wrapper, PPath.Join(installer.instance.LibrariesDir(), wrapper),
			force, "net/minecraft/launchwrapper/Launch.class");
		choice.Check(installer.dm);
		var profile = PyDict.Of("id", id, "inheritsFrom", mc, "jar", mc, "type", "release",
			"mainClass", "net.minecraft.launchwrapper.Launch", "minecraftArguments",
			"--username ${auth_player_name} --version ${version_name} --gameDir ${game_directory} " +
			"--assetsDir ${assets_root} --assetIndex ${assets_index_name} --uuid ${auth_uuid} " +
			"--accessToken ${auth_access_token} --userType ${user_type} --versionType ${version_type} " +
			"--tweakClass com.mumfrey.liteloader.launch.LiteLoaderTweaker",
			"libraries", Py.L(PyDict.Of("name", "com.mumfrey:liteloader:" + build),
				PyDict.Of("name", "net.minecraft:launchwrapper:1.12")));
		installer._install_json(id, profile, force);
		return id;
	}
}
