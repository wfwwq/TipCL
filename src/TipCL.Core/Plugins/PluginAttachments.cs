// i18n:ignore-file（宿主↔插件的附件错误文案）
// 插件附件（DESIGN §4 attachments.save）：插件把字节交给宿主，宿主存进插件自己的数据目录并回路径。
//
// 落盘位置：<plugin-data>/<id>/attachments/<att_xxx>.<ext>（在 DataDir 之下，跟着插件数据一起被
// 「卸载时删除数据」清掉；Windows 版放在 cache/attachments，Linux 版用同一数据目录下的独立子目录）。
// 上限 20MB（与 Windows 版一致），超限 / 空 / 非 base64 一律 invalid_args，不静默截断。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace TipCL.Core.Plugins;

public static class PluginAttachments
{
	public const long MaxBytes = 20L * 1024 * 1024;

	private static readonly Regex IdOk = new Regex("^att_[0-9a-f]{20}$", RegexOptions.CultureInvariant);

	/// <summary>保存一张图 / 一个附件，返回 {id, path, mediaType, name, size}。</summary>
	public static PyDict Save(PluginDirs dirs, string plugin, byte[] data, string mediaType, string name)
	{
		if (data == null || data.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "附件是空的");
		}
		if (data.Length > MaxBytes)
		{
			throw new PluginRpcException("invalid_args", "附件太大（" + data.Length + " 字节，上限 " + MaxBytes / 1024 / 1024 + "MB）");
		}
		string mime = string.IsNullOrEmpty(mediaType) ? "application/octet-stream" : mediaType.Trim();
		string ext = ExtOf(mime);
		string id = "att_" + Guid.NewGuid().ToString("N").Substring(0, 20);
		string dir = Path.Combine(dirs.DataDir(plugin), "attachments");
		Directory.CreateDirectory(dir);
		string path = Path.Combine(dir, id + ext);
		File.WriteAllBytes(path, data);
		return PyDict.Of(
			"id", id,
			"path", path,
			"mediaType", mime,
			"name", string.IsNullOrEmpty(name) ? Path.GetFileName(path) : name,
			"size", (long)data.Length);
	}

	/// <summary>att_xxx → 绝对路径；id 不合法或文件不在就返回 null（不接受任意 id 拼路径）。</summary>
	public static string Resolve(PluginDirs dirs, string plugin, string id)
	{
		if (string.IsNullOrEmpty(id) || !IdOk.IsMatch(id))
		{
			return null;
		}
		string dir = Path.Combine(dirs.DataDir(plugin), "attachments");
		foreach (string path in Directory.EnumerateFiles(dir, id + ".*"))
		{
			return path;
		}
		return null;
	}

	/// <summary>把 data:image/png;base64,… 的头部去掉。</summary>
	public static string StripDataUrl(string b64)
	{
		string s = b64 ?? "";
		int comma = s.IndexOf(',');
		if (s.StartsWith("data:", StringComparison.Ordinal) && comma > 0)
		{
			return s.Substring(comma + 1);
		}
		return s;
	}

	private static string ExtOf(string mime)
	{
		return mime switch
		{
			"image/png" => ".png",
			"image/jpeg" => ".jpg",
			"image/gif" => ".gif",
			"image/webp" => ".webp",
			"image/svg+xml" => ".svg",
			"application/json" => ".json",
			"text/plain" => ".txt",
			"application/pdf" => ".pdf",
			"application/zip" => ".zip",
			_ => ".bin",
		};
	}

	/// <summary>attachments.save 的整批处理：images 数组 → 结果数组。</summary>
	public static List<object> SaveAll(PluginDirs dirs, string plugin, object images)
	{
		List<object> rows = new List<object>();
		List<object> list = Py.ListOr(images);
		if (list.Count == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 images");
		}
		if (list.Count > 20)
		{
			throw new PluginRpcException("invalid_args", "一次最多保存 20 个附件");
		}
		foreach (object item in list)
		{
			if (item is not PyDict im)
			{
				throw new PluginRpcException("invalid_args", "images 里每一项都要是 {data, mediaType?, name?}");
			}
			string raw = StripDataUrl(Py.S(im.Get("data")));
			if (raw.Length == 0)
			{
				throw new PluginRpcException("invalid_args", "附件缺少 data");
			}
			byte[] bytes;
			try
			{
				bytes = Convert.FromBase64String(raw);
			}
			catch (FormatException)
			{
				throw new PluginRpcException("invalid_args", "附件 data 不是 base64");
			}
			rows.Add(Save(dirs, plugin, bytes, Py.S(im.Get("mediaType")), Py.S(im.Get("name"))));
		}
		return rows;
	}
}
