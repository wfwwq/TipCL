using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public partial class Installer
{
	public void _install_assets(PyDict resolved, bool force = false)
	{
		Instance instance = this.instance;
		PyDict pyDict = resolved.Get("assetIndex") as PyDict;
		if (!Py.Truthy(pyDict))
		{
			return;
		}
		string text = instance.AssetsDir();
		if (!Py.Truthy(pyDict.Get("url")))
		{
			OfflineAssetCache.Restore(this, pyDict, text);
			return;
		}

		var host = CompositionHost.Current;
		using var lease = host.Acquire(AssetOrderPlan.Capability);
		var order = AssetOrderPlan.Current(host);
		void CheckOrder()
		{
			if (order != AssetOrderPlan.Current(host))
				throw new InstallError(I18nCore.Tr("资源下载规则已变化，请重新安装。"));
		}
		string text2 = Py.Str(pyDict.Req("id"));
		string text3 = PPath.Join(text, "indexes", text2 + ".json");
		bool flag = force || !Utils.FileMatches(text3, pyDict.Get("sha1"), pyDict.Get("size"));
		if (!Py.Truthy(pyDict.Get("sha1")) && !Py.Truthy(pyDict.Get("size")))
		{
			flag = force || !new PPath(text3).IsFile();
		}
		long? size = ((pyDict.Get("size") == null) ? ((long?)null) : new long?(Py.Int(pyDict["size"])));
		if (flag)
		{
			on_progress?.Invoke("下载资源索引 " + text2, 0L, 1L);
			dm.Download(pyDict["url"], text3, pyDict.Get("sha1") as string, size, force: true);
		}
		PyDict pyDict2 = Py.DictOr(Py.Or(Utils.ReadJson(text3), new PyDict()));
		PyDict pyDict3 = Py.DictOr(Py.Or(pyDict2.Get("objects"), new PyDict()));
		if (pyDict3.Count == 0 && (Py.Truthy(pyDict.Get("sha1")) || Py.Truthy(pyDict.Get("url"))))
		{
			on_progress?.Invoke("资源索引无效，重新下载 " + text2, 0L, 1L);
			dm.Download(pyDict["url"], text3, pyDict.Get("sha1") as string, size, force: true);
			pyDict2 = Py.DictOr(Py.Or(Utils.ReadJson(text3), new PyDict()));
			pyDict3 = Py.DictOr(Py.Or(pyDict2.Get("objects"), new PyDict()));
		}
		if (pyDict3.Count == 0)
		{
			throw new InstallError("资源索引为空或损坏: " + Py.Str(pyDict.Get("id")));
		}
		List<DownloadTask> list = new List<DownloadTask>();
		foreach (KeyValuePair<string, object> item in pyDict3)
		{
			PyDict pyDict4 = Py.DictOr(item.Value);
			object o = pyDict4.Get("hash");
			if (Py.Truthy(o))
			{
				string text4 = Py.Str(o);
				string text5 = PPath.Join(text, "objects", text4.Substring(0, Math.Min(2, text4.Length)), text4);
				if (!Utils.FileMatches(text5, text4, pyDict4.Get("size")))
				{
					list.Add(new DownloadTask("https://resources.download.minecraft.net/" + text4.Substring(0, Math.Min(2, text4.Length)) + "/" + text4, text5, text4, (pyDict4.Get("size") == null) ? ((long?)null) : new long?(Py.Int(pyDict4["size"]))));
				}
			}
		}
		CheckOrder();
		if (list.Count > 0)
		{
			dm.DownloadAll(order.Arrange(list), "下载资源文件 " + text2);
		}
		// Verified content-addressed cache objects remain reusable. A revoked plan
		// must not cause legacy resource copies or a new installed version marker.
		CheckOrder();
		if (Py.Truthy(pyDict2.Get("virtual")))
		{
			_copy_objects(pyDict3, text, PPath.Join(text, "virtual", text2));
		}
		if (Py.Truthy(pyDict2.Get("map_to_resources")))
		{
			_copy_objects(pyDict3, text, PPath.Join(instance.path, "resources"));
		}
	}

	private static void _copy_objects(PyDict objects, string assets_dir, string b)
	{
		b = Utils.EnsureDir(b);
		int num = 0;
		foreach (KeyValuePair<string, object> @object in objects)
		{
			object o = Py.DictOr(@object.Value).Get("hash");
			if (!Py.Truthy(o))
			{
				continue;
			}
			string text = Py.Str(o);
			string text2 = PPath.Join(assets_dir, "objects", text.Substring(0, Math.Min(2, text.Length)), text);
			if (new PPath(text2).IsFile())
			{
				string text3 = PPath.Join(b, @object.Key);
				if (!new PPath(text3).IsFile() || !(Utils.Sha1File(text3) == text))
				{
					Directory.CreateDirectory(Path.GetDirectoryName(Utils.AbsPath(text3)));
					CopyFile2(text2, text3);
					num++;
				}
			}
		}
		if (num > 0)
		{
			Utils.log.Info("复制资源 %s 个 -> %s", num, b);
		}
	}
}
