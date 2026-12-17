using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher;

public static partial class Mods
{
	// 版本隔离:实例里可能装了好几个版本，模组实际在哪个目录由「这个实例的版本」+ 该版本的隔离设置决定
	// (default_isolation 默认 all ⇒ versions/<版本>/mods)。导出、模组计数、冲突扫描都从这里取同一个目录，
	// 不能再各自写死 <实例>/mods(否则隔离实例导出的是空包、计数为 0)。
	/// <summary>
	/// 实例的「当前版本」ID:整合包安装时记下的 modpack.version_id → 测试实例的 dev_version →
	/// 唯一已安装版本 → 带加载器的版本(与导出识加载器同口径)。没有版本时返回空串。
	/// </summary>
	public static string ResolveVersion(Instance instance)
	{
		try
		{
			List<string> ids = (from object raw in instance.InstalledIds()
				let id = Py.S(raw)
				where id.Length > 0
				select id).ToList();
			if (ids.Count == 0)
			{
				return "";
			}
			PyDict meta = Py.DictOr(Py.Or(instance.Meta(), new PyDict()));
			PyDict pack = (meta["modpack"] as PyDict) ?? new PyDict();
			foreach (object candidate in new object[2] { pack.Get("version_id"), meta.Get("dev_version") })
			{
				string id = Py.S(candidate);
				if (id.Length > 0 && ids.Contains(id, StringComparer.Ordinal))
				{
					return id;
				}
			}
			if (ids.Count == 1)
			{
				return ids[0];
			}
			string[] loaders = new string[5] { "fabric", "forge", "quilt", "neoforge", "optifine" };
			string loaderId = (from id in ids
				where loaders.Any((string l) => Py.Lower(id).Contains(l))
				orderby id, StringComparer.Ordinal
				select id).LastOrDefault();
			return loaderId ?? (from id in ids orderby id, StringComparer.Ordinal select id).Last();
		}
		catch (Exception)
		{
			return "";
		}
	}

	/// <summary>
	/// 实例实际生效的游戏目录:解析出的版本开了隔离、且该版本的隔离目录已经落地时用 versions/&lt;版本&gt;，
	/// 否则用实例根目录(老实例在开启隔离前装的模组仍在共享 mods;只写了版本 json、还没按隔离启动过的实例也走这里)。
	/// </summary>
	public static string InstanceGameDir(Instance instance)
	{
#if !NETFRAMEWORK
		if (instance.IsExternal) return instance.GameDataPath;
#endif
		string version = ResolveVersion(instance);
		if (version.Length == 0)
		{
			return instance.path;
		}
		try
		{
			PyDict settings = VersionSettings.Load(instance, version);
			if (!VersionSettings.IsIsolated(settings))
			{
				return instance.path;
			}
			string dir = VersionSettings.GameDir(instance, version, settings);
			if (PPath.Norm(dir) == PPath.Norm(instance.path))
			{
				return instance.path;
			}
			// 版本目录里还没有任何游戏目录:隔离没有真正生效过，退回共享目录(与旧行为一致，避免导出空包)。
			foreach (string sub in new string[5] { "mods", "config", "saves", "resourcepacks", "shaderpacks" })
			{
				if (LocalFs.Exists(PPath.Join(dir, sub)))
				{
					return dir;
				}
			}
		}
		catch (Exception)
		{
		}
		return instance.path;
	}

	/// <summary>实例实际使用的模组目录(与启动链同一个解析:<see cref="InstanceGameDir"/> + mods)。</summary>
	public static string InstanceModsDir(Instance instance)
	{
		return PPath.Join(InstanceGameDir(instance), "mods");
	}
}
