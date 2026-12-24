using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher;

public static partial class Java
{
	// Installation IDs are already persisted as osx[-arm64]. Only the upstream
	// index uses mac-os[-arm64]; prefer that key without renaming an existing JRE.
	internal static PyDict RuntimePlatform(PyDict index, string platformKey)
	{
		string official = platformKey switch
		{
			"osx" => "mac-os",
			"osx-arm64" => "mac-os-arm64",
			_ => platformKey
		};
		return index.Get(official) as PyDict ?? index.Get(platformKey) as PyDict;
	}

	public static string InstallMojangRuntime(DownloadManager dm, string component,
		Action<string, long, long> on_progress = null, bool force = false)
		=> InstallMojangRuntimeCore(dm, component, on_progress, force, null);

	private static string InstallMojangRuntimeCore(DownloadManager dm, string component,
		Action<string, long, long> on_progress, bool force, long? minimumMajor)
	{
		var platform = RuntimePlatform(Py.DictOr(GetRuntimeManifest(dm)), PLATFORM_KEY);
		if (!Py.Truthy(platform))
		{
			Utils.log.Warning("Mojang 运行时清单中没有平台 %s", PLATFORM_KEY);
			return null;
		}
		if (!(platform.Get(component) is List<object> versions) || versions.Count == 0) return null;

		var release = Py.DictOr(versions[versions.Count - 1]);
		var manifest = Py.DictOr(release.Get("manifest"));
		object manifestUrl = manifest.Get("url");
		if (!Py.Truthy(manifestUrl)) return null;

		string version = Py.Str(Py.DictOr(release.Get("version")).Get("name", "?"));
		string dir = Config.CONFIG.java_dir;
		string id = component + "-" + PLATFORM_KEY;
		string target = PPath.Join(dir, id);
		string existing = Utils.FindExecutable(target);
		if (!force && existing != null)
		{
			if (!minimumMajor.HasValue || GetJavaMajor(existing) >= minimumMajor.Value) return existing;
			force = true;
		}
		Utils.EnsureDir(dir);
		_SafeUnlink(PPath.Join(dir, id + ".zip"));
		on_progress?.Invoke("下载 Mojang Java 运行时 " + component + " (" + version + ")", 0L, 1L);

		long? detectedMajor = null;
		return InstallStagedRuntime(target, force, (job, payload) =>
		{
			// A second installer can refresh the cache, but cannot change the manifest
			// between this attempt's verification, parsing and file transfer.
			string cached = Utils.AbsPath(PPath.Join(dir, id + ".manifest.json"));
			string local = Path.Combine(job, "manifest.json");
			if (!force)
			{
				try { File.Copy(cached, local); }
				catch (FileNotFoundException) { }
			}
			object manifestSize = manifest.Get("size");
			dm.Download(manifestUrl, local, manifest.Get("sha1") as string,
				manifestSize == null ? (long?)null : Py.Int(manifestSize), force);
			var files = Py.DictOr(Py.DictOr(Utils.ReadJson(local)).Get("files"));
			if (files.Count == 0) throw new DownloadError("Mojang 运行时清单无效: " + component);
			try
			{
				if (File.Exists(cached)) File.Replace(local, cached, null);
				else File.Move(local, cached);
			}
			catch (IOException) { } // optional cache, including a concurrent publication
			catch (UnauthorizedAccessException) { }

			var downloads = new List<DownloadTask>();
			var executables = new List<string>();
			foreach (var item in files)
			{
				var entry = Py.DictOr(item.Value);
				string path = PPath.Join(payload, item.Key);
				if (Py.Eq(entry.Get("type"), "directory"))
				{
					Directory.CreateDirectory(Utils.AbsPath(path));
					continue;
				}
				if (!Py.Eq(entry.Get("type"), "file")) continue;
				var raw = Py.DictOr(Py.DictOr(entry.Get("downloads")).Get("raw"));
				if (!Py.Truthy(raw.Get("url")))
					throw new DownloadError("Mojang 运行时缺少 raw 下载: " + item.Key);
				Directory.CreateDirectory(Path.GetDirectoryName(Utils.AbsPath(path)));
				object size = raw.Get("size");
				downloads.Add(new DownloadTask(raw.Get("url"), path, raw.Get("sha1") as string,
					size == null ? (long?)null : Py.Int(size)));
				if (!Utils.IS_WINDOWS && Py.Truthy(entry.Get("executable"))) executables.Add(path);
			}
			if (downloads.Count != 0) dm.DownloadAll(downloads, "下载 Mojang Java " + component);
			foreach (string path in executables) Chmod755(path);

			string exe = Utils.FindExecutable(payload);
			if (exe == null)
			{
				Utils.log.Warning("Mojang 运行时安装后未找到 java 可执行文件: %s", target);
				return null;
			}
			detectedMajor = GetJavaMajor(exe);
			lock (_MAJOR_LOCK) _MAJOR_CACHE.Remove(exe);
			if (minimumMajor.HasValue && !(detectedMajor >= minimumMajor.Value))
				throw new DownloadError("Mojang Java " + component + ": 无法提供所需的 Java " + minimumMajor + "。");
			Utils.WriteJson(PPath.Join(payload, "runtime.meta.json"), PyDict.Of("kind", "mojang",
				"name", "Mojang " + component + " (" + version + ")", "component", component,
				"version", version, "major", MajorObj(detectedMajor)));
			return exe;
		}, () =>
		{
			if (!detectedMajor.HasValue)
				throw new DownloadError("Mojang Java " + component + ": 无法确认 Java 版本；已保留原有运行时。");
		});
	}
}
