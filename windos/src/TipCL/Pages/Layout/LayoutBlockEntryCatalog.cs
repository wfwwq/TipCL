using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TipCL.Pages.Layout;
using TipCL.Services;

using TipCL.Core.Launcher.Layout;

namespace TipCL.Pages;

public static class LayoutBlockEntryCatalog
{
	/// <summary>一个页面区块入口:pageId + 导航 id + 设置页视图下标(-1 = 不在设置页里)+ 文案 key。</summary>
	public sealed class Entry
	{
		/// <summary>布局文档里的 pageId(与 BlockHost 构造时传的 pageId 一致)。</summary>
		public string PageId { get; set; } = "";

		/// <summary>MainWindow 的导航 id(先跳到该页,再找它的 BlockHost)。</summary>
		public string NavId { get; set; } = "";

		/// <summary>该页在设置页里时先切到哪个视图;≥ 0 表示先 Select(该视图)再找宿主,-1 = 不在设置页里。</summary>
		public int SettingsView { get; set; } = -1;

		/// <summary>入口文案的 I18n key(复用既有导航文案)。</summary>
		public string Label { get; set; } = "";

		/// <summary>是否单块页(只有一个块:能调外观 / 标题 / 隐藏,不能重排)。</summary>
		public bool SingleBlock { get; set; }

		/// <summary>
		/// 找不到宿主时的提示文案 key(空 = 通用提示)。安装页 / 实例详情里的版本管理这类"子视图"
		/// 不能直接跳过去,只能先把它打开再右键,提示就写清楚怎么打开。
		/// </summary>
		public string Hint { get; set; } = "";
	}

	/// <summary>
	/// 18 个宿主:设置页内 8 个 + 顶栏导航 8 个(R35 按 GOAL §5.4 补上实例库 library:main)+ 子视图 2 个(安装页、实例详情里内嵌的版本管理)。
	/// </summary>
	public static readonly Entry[] All = new Entry[18]
	{
		new Entry
		{
			PageId = "settings:general",
			NavId = "settings",
			SettingsView = 0,
			Label = "通用"
		},
		new Entry
		{
			PageId = "settings:network",
			NavId = "settings",
			SettingsView = 3,
			Label = "下载与网络",
			SingleBlock = true
		},
		new Entry
		{
			PageId = "settings:about",
			NavId = "settings",
			SettingsView = 6,
			Label = "反馈与关于",
			SingleBlock = true
		},
		new Entry
		{
			PageId = "java",
			NavId = "settings",
			SettingsView = 2,
			Label = "Java"
		},
		new Entry
		{
			PageId = "servers",
			NavId = "settings",
			SettingsView = 4,
			Label = "服务器"
		},
		new Entry
		{
			PageId = "playtime",
			NavId = "settings",
			SettingsView = 5,
			Label = "游戏时长"
		},
		new Entry
		{
			PageId = "feedback",
			NavId = "settings",
			SettingsView = 6,
			Label = "反馈与帮助"
		},
		new Entry
		{
			PageId = "launch",
			NavId = "launch",
			Label = "启动"
		},
		new Entry
		{
			PageId = "download",
			NavId = "download",
			Label = "下载"
		},
		new Entry
		{
			PageId = "account",
			NavId = "account",
			Label = "账号"
		},
		new Entry
		{
			PageId = "tasks",
			NavId = "tasks",
			Label = "下载任务"
		},
		new Entry
		{
			PageId = "multiplayer",
			NavId = "multiplayer",
			Label = "联机"
		},
		new Entry
		{
			PageId = "library:main",
			NavId = "library",
			Label = "实例库"
		},
		new Entry
		{
			PageId = "settings:layout",
			NavId = "settings",
			SettingsView = SettingsPage.LayoutView,
			Label = "布局"
		},
		new Entry
		{
			PageId = "ai",
			NavId = "ai",
			Label = "AI 助手"
		},
		new Entry
		{
			PageId = "version-manage",
			NavId = "instance",
			Label = "版本管理"
		},
		new Entry
		{
			PageId = "install",
			NavId = "download",
			Label = "版本安装",
			Hint = "先在「下载」页点某个版本的「安装」打开安装页,再在页面上右键「自定义布局...」"
		},
		new Entry
		{
			PageId = "version-manage:embedded",
			NavId = "library",
			Label = "实例详情 · 设置",
			Hint = "先在「实例库」打开实例详情并切到「设置」分段,再在页面上右键「自定义布局...」"
		}
	};

	/// <summary>设置 → 布局「页面」卡片默认显示的 6 页(GOAL §5.4),顺序即卡片顺序。</summary>
	public static readonly string[] PrimaryCardPages = new string[6] { "launch", "download", "library:main", "multiplayer", "account", "ai" };

	/// <summary>
	/// 设置 → 布局「页面」卡片(GOAL §5.4):入口表去掉 SingleBlock 的页和「布局」页自己(settings:layout),共 15 张;
	/// 常用 6 页(<see cref="PrimaryCardPages"/>)排前面,其余按入口表顺序。纯函数,测试直接断言。
	/// </summary>
	public static List<Entry> PageCardEntries()
	{
		List<Entry> list = new List<Entry>();
		foreach (string id in PrimaryCardPages)
		{
			Entry? entry = Find(id);
			if (entry != null && IsPageCard(entry))
			{
				list.Add(entry);
			}
		}
		foreach (Entry entry in All)
		{
			if (!list.Contains(entry) && IsPageCard(entry))
			{
				list.Add(entry);
			}
		}
		return list;
	}

	private static bool IsPageCard(Entry entry)
	{
		return !entry.SingleBlock && entry.PageId != "settings:layout";
	}

	/// <summary>单块页的 pageId 列表(报告与测试用)。</summary>
	public static List<string> SingleBlockPageIds()
	{
		List<string> list = new List<string>();
		foreach (Entry entry in All)
		{
			if (entry.SingleBlock)
			{
				list.Add(entry.PageId);
			}
		}
		return list;
	}

	/// <summary>按 pageId 取入口(没有返回 null)。</summary>
	public static Entry? Find(string? pageId)
	{
		if (string.IsNullOrEmpty(pageId))
		{
			return null;
		}
		foreach (Entry entry in All)
		{
			if (entry.PageId == pageId)
			{
				return entry;
			}
		}
		return null;
	}
}
