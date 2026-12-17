using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace TipCL.Core.Launcher;

public static class Optifine
{
	public const string BMCL = "https://bmclapi2.bangbang93.com";

	public static List<object> ListBuilds(DownloadManager dm, string mc_version)
	{
		string mc = mc_version?.Trim();
		return LoaderMeta.ListLoaderVersions(dm, mc, "optifine").Cast<PyDict>().Select(row =>
			(object)PyDict.Of("mc", mc, "type", row["type"], "patch", row["patch"],
				"filename", "OptiFine_" + mc + "_" + row["id"] + ".jar",
				"id", mc + "-OptiFine_" + row["id"])).ToList();
	}

	private const string Tweaker = "optifine/OptiFineTweaker.class";
	private const string ForgeTweaker = "optifine/OptiFineForgeTweaker.class";
	private const string Patcher = "optifine/Patcher.class";

	private static string ExtractWrapper(Installer installer, LoaderMeta.Selection choice, string jar)
	{
		using var zip = Utils.OpenZip(jar);
		var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
			&& e.Name.IndexOf("launchwrapper", StringComparison.OrdinalIgnoreCase) >= 0);
		if (entry == null) return "net.minecraft:launchwrapper:1.12";
		string version = Path.GetFileNameWithoutExtension(entry.Name).Split('-')
			.FirstOrDefault(part => part.Length > 0 && char.IsDigit(part[0])) ?? "2.3";
		if (!LoaderMeta.IsVersionToken(version)) throw new InstallError("无效的 launchwrapper 版本。");
		string dir = PPath.Join(installer.instance.LibrariesDir(), "net", "minecraft", "launchwrapper", version);
		Utils.EnsureDir(dir);
		string staged = Utils.MkStemp(".wrapper-", ".jar", dir);
		try
		{
			using (var source = entry.Open())
			using (var target = File.Create(staged)) source.CopyTo(target);
			Installer.RequireLoaderClass(staged, "net/minecraft/launchwrapper/Launch.class");
			choice.Commit(installer.dm, staged, Utils.AbsPath(PPath.Join(dir, "launchwrapper-" + version + ".jar")));
			return "net.minecraft:launchwrapper:" + version;
		}
		finally { File.Delete(staged); }
	}

	private static PyDict _profile(string mc_version, string typ, string patch, string wrapper, string tweaker)
	{
		string text = Py.RStrip(mc_version + "-OptiFine_" + typ + "_" + patch, "_");
		string text2 = Py.RStrip("optifine:OptiFine:" + mc_version + "_" + typ + "_" + patch, "_");
		List<object> list = new List<object>();
		list.Add(PyDict.Of("name", text2));
		List<object> list2 = list;
		list2.Add(PyDict.Of("name", wrapper));
		PyDict pyDict = PyDict.Of("id", text, "inheritsFrom", mc_version, "jar", mc_version, "type", "release", "mainClass", "net.minecraft.launchwrapper.Launch", "libraries", list2);
		List<long> list3 = Manifest.McVersionTuple(mc_version);
		if (Py.Cmp((list3 != null && list3.Count > 0) ? ((object)list3.Cast<object>().ToList()) : ((object)Py.L(1, 0)), Py.L(1, 13)) >= 0)
		{
			pyDict["arguments"] = PyDict.Of("game", Py.L("--tweakClass", tweaker));
		}
		else
		{
			pyDict["minecraftArguments"] = "--username ${auth_player_name} --version ${version_name} --gameDir ${game_directory} --assetsDir ${assets_root} --assetIndex ${assets_index_name} --uuid ${auth_uuid} --accessToken ${auth_access_token} --userType ${user_type} --tweakClass " + tweaker;
		}
		return pyDict;
	}

	private static string _java_exe() => Java.PickPatchRuntime();

	private static void RunPatcher(Installer installer, LoaderMeta.Selection choice, string jar, string id)
	{
		string original = PPath.Join(installer.instance.VersionsDir(), choice.Mc, choice.Mc + ".jar");
		if (!new PPath(original).IsFile()) throw new InstallError("OptiFine 缺少原版客户端。");
		string java = _java_exe() ?? throw new InstallError("没有可用的 Java，无法运行 OptiFine Patcher。");
		string dir = PPath.Join(installer.instance.VersionsDir(), id);
		Utils.EnsureDir(dir);
		string staged = Utils.MkStemp(".patcher-", ".jar", dir);
		try
		{
			installer._note("运行 OptiFine Patcher", 0L, 1L);
			choice.Check(installer.dm);
			int exit = Utils.RunProcess(new[] { java, "-cp", jar, "optifine.Patcher", original, staged, jar }, timeout: 180);
			if (exit != 0) throw new InstallError("OptiFine Patcher 未成功完成。");
			using (var zip = Utils.OpenZip(staged))
				if (!zip.Entries.Any(e => e.Length > 0 && e.Name.EndsWith(".class", StringComparison.Ordinal)))
					throw new InstallError("OptiFine Patcher 未生成有效客户端。");
			choice.Commit(installer.dm, staged, Utils.AbsPath(PPath.Join(dir, id + ".jar")));
		}
		catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
		{
			throw new InstallError("OptiFine Patcher 失败：" + ex.Message);
		}
		finally { File.Delete(staged); }
	}

	public static string InstallAsMod(Installer installer, string mc_version, string dest_dir, string typ = "", string patch = "") =>
		InstallAsMod(installer, LoaderMeta.Choose(installer.dm, mc_version, "optifine", type: typ, patch: patch), dest_dir);

	internal static string InstallAsMod(Installer installer, LoaderMeta.Selection choice, string dest_dir)
	{
		choice.Check(installer.dm);
		string name = "OptiFine_" + choice.Mc + "_" + choice.Build.Id + ".jar";
		string url = BMCL + "/optifine/" + choice.Mc + "/" + choice.Build.Type + "/" + choice.Build.Patch;
		string path = PPath.Join(dest_dir, name);
		installer._note("下载 OptiFine " + choice.Build.Id + " 到 mods", 0L, 1L);
		installer.DownloadLoaderJar(choice, url, path, true, Tweaker, ForgeTweaker, "optifine/OptiFineTransformationService.class");
		return name;
	}

	public static string Install(Installer installer, string mc_version, string typ = "", string patch = "", bool force = false) =>
		installer.InstallLoader(LoaderMeta.Choose(installer.dm, mc_version, "optifine", type: typ, patch: patch), force);

	internal static string Install(Installer installer, LoaderMeta.Selection choice, bool force)
	{
		var dm = installer.dm;
		string mc_version = choice.Mc, typ = choice.Build.Type, patch = choice.Build.Patch;
		string text = mc_version + "-OptiFine_" + choice.Build.Id;
		if (installer.instance.IsVersionComplete(text) && !force)
		{
			installer._note("已安装 " + text, 0L, 1L);
			return text;
		}
		installer._note("安装原版 " + mc_version + "（OptiFine 依赖）", 0L, 1L);
		if (!installer.instance.IsVersionComplete(mc_version)) installer.InstallVersion(mc_version);
		string url = BMCL + "/optifine/" + mc_version + "/" + typ + "/" + patch;
		string build = mc_version + "_" + choice.Build.Id;
		string jar = PPath.Join(installer.instance.LibrariesDir(), "optifine", "OptiFine", build, "OptiFine-" + build + ".jar");
		installer._note("下载 OptiFine " + choice.Build.Id, 0L, 1L);
		string entry = installer.DownloadLoaderJar(choice, url, jar, force, Tweaker, ForgeTweaker, Patcher);
		choice.Check(dm);
		PyDict profile;
		if (entry == Patcher)
		{
			RunPatcher(installer, choice, jar, text);
			profile = PyDict.Of("id", text, "inheritsFrom", mc_version, "jar", text, "type", "release");
		}
		else
		{
			string wrapper = ExtractWrapper(installer, choice, jar);
			string tweaker = entry == Tweaker ? "optifine.OptiFineTweaker" : "optifine.OptiFineForgeTweaker";
			profile = _profile(mc_version, typ, patch, wrapper, tweaker);
		}
		choice.Check(dm);
		installer._note("写入版本 " + text, 0L, 1L);
		installer._install_json(text, profile, force);
		return text;
	}
}
