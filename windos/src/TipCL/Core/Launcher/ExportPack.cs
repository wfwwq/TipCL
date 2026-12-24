using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static class ExportPack
{
	public const string MODRINTH_HASH = "https://api.modrinth.com/v2/version_file/{hash}";

	public static readonly string[] OVERRIDE_DIRS = new string[4] { "config", "resourcepacks", "shaderpacks", "datapacks" };

	public static string ExportMrpack(Instance inst, string dest, DownloadManager dm = null, Action<string, long, long> on_note = null)
	{
		dest = PPath.Norm(dest);
		string output = PPath.Abs(dest);
		Utils.EnsureDir(new PPath(dest).Parent.ToString());
		dm = dm ?? new DownloadManager(4L);
		PyDict pyDict4 = Py.DictOr(Py.Or(inst.Meta(), new PyDict()));
		PyDict pyDict5 = (pyDict4["modpack"] as PyDict) ?? new PyDict();
		var installed = inst.InstalledIds();
		string selected = Py.S(Py.Or(pyDict5["version_id"], pyDict4["mc_version"]));
		if (selected.Length == 0 && installed.Count == 1) selected = Py.S(installed[0]);
		string gameDir = inst.path;
		if (installed.Contains(selected))
		{
			string scoped = VersionSettings.GameDir(inst, selected);
			// Older installs can have just a profile JSON and all game contents still in the shared root.
			if (scoped != inst.path && OVERRIDE_DIRS.Concat(new[] { "mods", "saves" }).Any(d => LocalFs.IsDir(PPath.Join(scoped, d))))
				gameDir = scoped;
		}
		string text = PPath.Join(gameDir, "mods");
		List<object> list = new List<object>();
		List<KeyValuePair<string, string>> list2 = new List<KeyValuePair<string, string>>();
		if (LocalFs.IsDir(text))
		{
			List<string> list3 = (from p in LocalFs.Children(text)
				where LocalFs.IsFile(p) && Py.Lower(new PPath(p).Name).EndsWith(".jar", StringComparison.Ordinal)
				select p).ToList();
			for (int num = 0; num < list3.Count; num++)
			{
				string text2 = list3[num];
				string name = new PPath(text2).Name;
				on_note?.Invoke("解析模组 " + name, num, list3.Count);
				string text3 = Utils.Sha1File(text2);
				object obj;
				try
				{
					obj = dm.FetchJson("https://api.modrinth.com/v2/version_file/{hash}".Replace("{hash}", text3), 15L);
				}
				catch (Exception)
				{
					obj = null;
				}
				if (obj is PyDict pyDict)
				{
					// A Modrinth version can have several artifacts; link the installed one, not the primary one.
					var matched = Py.ListOr(pyDict["files"]).OfType<PyDict>().FirstOrDefault(file =>
						string.Equals(Py.S((file["hashes"] as PyDict)?.Get("sha1")), text3, StringComparison.OrdinalIgnoreCase));
					if (matched != null && Py.Truthy(matched["url"]))
					{
						list.Add(PyDict.Of("path", "mods/" + name, "hashes", PyDict.Of("sha1", text3, "sha512", Utils.Sha512File(text2)),
							"downloads", Py.L(matched["url"]), "fileSize", LocalFs.Size(text2)));
						continue;
					}
				}
				list2.Add(new KeyValuePair<string, string>("mods/" + name, text2));
			}
		}
		string[] oVERRIDE_DIRS = OVERRIDE_DIRS;
		foreach (string text4 in oVERRIDE_DIRS)
		{
			string text5 = PPath.Join(gameDir, text4);
			if (!LocalFs.IsDir(text5))
			{
				continue;
			}
			foreach (string item2 in LocalFs.RglobFiles(text5))
			{
				// Re-exporting into an override folder must not bundle the previous export.
				if (string.Equals(PPath.Abs(item2), output, Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
				string text6 = PPath.Join(text4, new PPath(item2).RelativeTo(text5).ToString());
				list2.Add(new KeyValuePair<string, string>(text6.Replace("\\", "/"), item2));
			}
		}
		object obj2 = Py.Or(pyDict5["name"], inst.name);
		object obj3 = Py.Or(pyDict5["version"], "1.0.0");
		object obj4 = Py.Or(pyDict5["mc_version"], pyDict4["mc_version"], "");
		PyDict pyDict6 = (Py.Truthy(obj4) ? PyDict.Of("minecraft", obj4) : new PyDict());
		// A standalone loader install stores its local profile ID (not the game version) in mc_version.
		if (!Py.Truthy(pyDict5["mc_version"]) && obj4 is string profileId && installed.Contains(profileId)
			&& inst.VersionJson(profileId) is PyDict profile && profile["inheritsFrom"] is string parent
			&& Manifest.LooksLikeMinecraftVersion(parent))
		{
			pyDict6["minecraft"] = parent;
			foreach (var lib in Py.ListOr(profile["libraries"]).OfType<PyDict>())
			{
				string[] gav = Py.S(lib["name"]).Split(':');
				if (gav.Length < 3 || gav[2].Length == 0) continue;
				string key = (gav[0] + ":" + gav[1]) switch
				{
					"net.fabricmc:fabric-loader" => "fabric-loader", "org.quiltmc:quilt-loader" => "quilt-loader",
					"net.minecraftforge:forge" => "forge", "net.neoforged:neoforge" => "neoforge", _ => null
				};
				if (key == null) continue;
				pyDict6[key] = key == "forge" && gav[2].StartsWith(parent + "-", StringComparison.Ordinal)
					? gav[2].Substring(parent.Length + 1) : gav[2];
				break;
			}
		}
		// Imported packs store e.g. "fabric-loader-0.16.9" or "forge-47.2.0";
		// older metadata can also store the name and version separately.
		var loader = Regex.Match(Py.Str(Py.Or(pyDict5["loader"], "")),
			@"^(fabric-loader|quilt-loader|fabric|quilt|neoforge|forge)(?:-(.+))?$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		if (loader.Success)
		{
			string key = loader.Groups[1].Value.ToLowerInvariant();
			if (key == "fabric" || key == "quilt") key += "-loader";
			pyDict6[key] = loader.Groups[2].Success ? loader.Groups[2].Value : pyDict5["loader_version"];
		}
		PyDict pyDict7 = new PyDict();
		foreach (KeyValuePair<string, object> item3 in pyDict6)
		{
			if (Py.Truthy(item3.Value))
			{
				pyDict7[item3.Key] = item3.Value;
			}
		}
		PyDict obj5 = PyDict.Of("formatVersion", 1L, "game", "minecraft", "versionId", obj3, "name", obj2, "summary", "由 TipCL 从实例 " + inst.name + " 导出", "files", list.Where((object f) => Py.Truthy(Py.DictOr(((PyDict)f)["hashes"])["sha1"])).ToList(), "dependencies", pyDict7);
		string tmp = Utils.MkStemp(".tipcl-export-", ".tmp", Path.GetDirectoryName(output));
		try
		{
			using (FileStream stream = new FileStream(tmp, FileMode.Truncate, FileAccess.ReadWrite))
			{
				using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Create);
				using (Stream stream2 = zipArchive.CreateEntry("modrinth.index.json", CompressionLevel.Optimal).Open())
				{
					byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(PyJson.Dumps(obj5, 2, ensureAscii: false));
					stream2.Write(bytes, 0, bytes.Length);
				}
				foreach (KeyValuePair<string, string> item4 in list2)
				{
					ZipArchiveEntry zipArchiveEntry = zipArchive.CreateEntry("overrides/" + item4.Key, CompressionLevel.Optimal);
					zipArchiveEntry.LastWriteTime = ContentExport.ClampZipTime(File.GetLastWriteTime(PPath.Abs(item4.Value)));
					using Stream destination = zipArchiveEntry.Open();
					using FileStream fileStream = File.OpenRead(PPath.Abs(item4.Value));
					fileStream.CopyTo(destination);
				}
			}
			if (File.Exists(output)) File.Replace(tmp, output, null);
			else File.Move(tmp, output);
		}
		finally
		{
			try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
		on_note?.Invoke("导出完成", 1L, 1L);
		return dest;
	}
}
