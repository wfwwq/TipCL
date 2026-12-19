// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Config.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher;

public static class Config
{
	public const string ISOLATION_DEFAULTS_VERSION = "2026.09-isolate-all";

	public const string DEFAULT_MS_CLIENT_ID = "00000000402b5328";

	public const string DEFAULT_UPDATE_URL = "https://raw.githubusercontent.com/wfwwq/TipCL/main/update-linux.json";

	/// <summary>微软登录 Client ID：不再开放给用户设置，固定用内置值；开发调试可用环境变量 TIPCL_MS_CLIENT_ID 覆盖。</summary>
	public static string MsClientId()
	{
		string env = (System.Environment.GetEnvironmentVariable("TIPCL_MS_CLIENT_ID") ?? "").Trim();
		return (env.Length > 0) ? env : DEFAULT_MS_CLIENT_ID;
	}

	/// <summary>更新源：不再开放给用户设置，固定用官方 update-linux.json；开发调试可用环境变量 TIPCL_UPDATE_URL 覆盖。</summary>
	public static string UpdateUrl()
	{
		string env = (System.Environment.GetEnvironmentVariable("TIPCL_UPDATE_URL") ?? "").Trim();
		return (env.Length > 0) ? env : DEFAULT_UPDATE_URL;
	}

	internal const string _LEGACY_DEFAULT_ISOLATION = "none";

	public const string AI_GATEWAY_DEFAULTS_VERSION = "2026.11-two-modes";

	private const int _CF_MASK = 77;

	private static readonly byte[] _CF_BYTES = new byte[60]
	{
		105, 127, 44, 105, 124, 125, 105, 34, 117, 61,
		52, 42, 29, 63, 37, 59, 6, 15, 5, 56,
		56, 37, 120, 36, 32, 1, 127, 26, 99, 1,
		14, 3, 11, 37, 15, 124, 120, 55, 15, 20,
		12, 8, 53, 21, 53, 98, 25, 60, 25, 53,
		98, 23, 61, 120, 61, 53, 127, 33, 53, 56
	};

	public static readonly PyDict DEFAULT_CONFIG = BuildDefaults();

	private static LauncherConfig _config;

	private static readonly object _configGuard = new object();

	public const int BG_HISTORY_MAX = 20;

	public static string CONFIG_FILE => PPath.Join(Utils.ROOT, "config.json");

	public static LauncherConfig CONFIG
	{
		get
		{
			LauncherConfig config = _config;
			if (config != null)
			{
				return config;
			}
			lock (_configGuard)
			{
				return _config ?? (_config = new LauncherConfig());
			}
		}
	}

	public static string BuiltinCurseforgeKey()
	{
		char[] array = new char[_CF_BYTES.Length];
		for (int i = 0; i < array.Length; i++)
		{
			int num = (_CF_BYTES[i] ^ 0x4D) & 0xFF;
			array[i] = ((num < 128) ? ((char)num) : '\ufffd');
		}
		return new string(array);
	}

	public static string CurseforgeKey()
	{
		string text = Py.Strip(Py.S(CONFIG.Get("curseforge_api_key")));
		if (text.Length <= 0)
		{
			return BuiltinCurseforgeKey();
		}
		return text;
	}

	private static PyDict BuildDefaults()
	{
		PyDict pyDict = new PyDict();
		pyDict["instances_dir"] = ".minecraft";
		pyDict["default_instance"] = "";
		pyDict["java_dir"] = "java";
		pyDict["shared_libraries"] = false;
		pyDict["shared_assets"] = false;
		pyDict["memory_mb"] = 4096L;
		pyDict["download_threads"] = 8L;
		pyDict["download_segments"] = 4L;
		pyDict["width"] = 854L;
		pyDict["height"] = 480L;
		// 启动分辨率:启动页与设置页共用这一个键(R16)。width/height 是 Windows 侧的存储键,
		// Linux 侧保留只为兼容老 config.json,读写一律走 default_resolution,见 LaunchResolution。
		pyDict["default_resolution"] = Py.L(854L, 480L);
		pyDict["microsoft_client_id"] = "00000000402b5328";
		pyDict["curseforge_api_key"] = "";
		pyDict["github_proxy_prefixes"] = Py.L("https://gitproxy.mrhjx.cn/", "https://ghproxy.vip/", "https://gh-proxy.com/", "https://v6.gh-proxy.org/", "https://cdn.gh-proxy.com/");
		pyDict["force_manifest_refresh"] = false;
		pyDict["download_source"] = "auto";
		pyDict["community_source"] = "auto";
		pyDict["use_system_proxy"] = true;
		pyDict["ai_mode"] = "builtin";
		pyDict["ai_base_url"] = "";
		pyDict["ai_api_key"] = "";
		pyDict["ai_model"] = "";
		pyDict["ai_confirm_writes"] = true;
		pyDict["ai_permission_mode"] = "default";
		pyDict["ai_permission_rules"] = new List<object>();
		pyDict["ai_permission_dont_ask"] = false;
		// AI6:自定义提供商没填时的保守默认 128k(ContextWindow.DefaultCustomTokens);内置网关一律 258K,不看这个键。
		pyDict["ai_context_window"] = 204800L;
		pyDict["ai_max_tokens"] = 8192L;
		// AI5-A7:主对话的轮数上限(AiAgent 不显式指定 MaxRounds 时读它)。默认 20 与 Windows 侧对齐。
		pyDict["ai_max_rounds"] = 20L;
		// AI5-S:子代理的轮数上限;dispatch_subagent 的 max_rounds 参数可在硬上限内覆盖它。
		pyDict["ai_subagent_max_rounds"] = 4L;
		// AI5-A8:主模型被限流/5xx 打不通时的备用模型(空 = 不做降级)。设置页「备用模型(可选)」写的就是它。
		pyDict["ai_fallback_model"] = "";
		pyDict["ai_model_caps_overrides"] = new PyDict();
		pyDict["terracotta_extra_nodes"] = Py.L("https://terracotta.glavo.site/acebc7d8-1208-47fd-b212-d03ac49e36e0");
		pyDict["feedback_url"] = "";
		pyDict["feedback_heartbeat"] = true;
		pyDict["feedback_consent"] = null;
		pyDict["device_id"] = "";
		pyDict["default_isolation"] = "all";
		pyDict["isolation_defaults"] = "";
		pyDict["ai_gateway_defaults"] = "";
		pyDict["default_jvm_args"] = "";
		pyDict["default_priority"] = "normal";
		// 时光机(路线 A/B + 混合)。键名与 docs/timemachine 设计稿 §15 一致。
		pyDict["timemachine.enabled"] = true;
		pyDict["timemachine.keep_sessions"] = 20L;
		pyDict["timemachine.keep_days"] = 30L;
		pyDict["timemachine.cluster_gap"] = 2L;
		pyDict["timemachine.split_min_blocks"] = 30L;
		pyDict["timemachine.split_min_ratio"] = 0.15;
		pyDict["timemachine.ai_naming"] = false;
		pyDict["timemachine.source"] = "auto";
		pyDict["timemachine.world_limit"] = 0L;
		pyDict["update_url"] = "https://raw.githubusercontent.com/wfwwq/TipCL/main/update-linux.json";
		pyDict["theme_color"] = "#2E9B6B";
		pyDict["ui_dark"] = false;
		pyDict["ui_background"] = "";
		pyDict["ui_background_folder"] = "";
		pyDict["ui_background_shuffle"] = false;
		pyDict["ui_background_interval"] = 10L;
		pyDict["ui_background_history"] = new List<object>();
		pyDict["ui_background_folder_history"] = new List<object>();
		pyDict["ui_sidebar_opacity"] = 85L;
		pyDict["ui_background_blur"] = 0L;
		pyDict["ui_background_dim"] = 25L;
		pyDict["ui_fly_animation"] = true;
		pyDict["ui_fly_duration_ms"] = 620L;
		pyDict["ui_motion"] = true;
		// 界面帧率角标(排障用):默认关。开关在设置页左导航栏底部,见 App/Common/FpsOverlay.cs
		pyDict["ui_show_fps"] = false;
		pyDict["ui_layout"] = null;
		pyDict["ui_layouts"] = new PyDict();
		pyDict["ui_layout_profile"] = "";
		pyDict["ui_launch_dock_corner"] = "auto";
		pyDict["ui_window_aspect"] = "4:3";
		pyDict["ui_nav_order"] = new List<object>();
		pyDict["ui_nav_hidden"] = new List<object>();
		pyDict["ui_nav_pinned"] = new List<object>();
		pyDict["ui_nav_groups"] = null;
		pyDict["ui_nav_defaults"] = "";
		pyDict["ui_nav_style"] = "grouped";
		pyDict["ui_section_members"] = new PyDict();
		// 界面偏好(缺口 B):Windows 版单独落 wpf-ui.json;Linux 侧统一进这一份 config.json,
		// 见 TipCL.Core.Launcher.UiPrefs(expanded / vm_favorites / catalog_instance)
		pyDict["ui_prefs"] = new PyDict();
		pyDict["ui_sidebar_width"] = 0L;
		pyDict["default_java"] = "";
		pyDict["global_mods_dir"] = "";
		pyDict["launcher_visibility"] = "keep";
		pyDict["gc_preset"] = "auto";
		pyDict["download_limit_kbps"] = 0L;
		pyDict["auto_check_update"] = true;
		pyDict["custom_homepage"] = "";
		pyDict["homepage_mode"] = "news";
		pyDict["window_mode"] = "window";
		pyDict["skip_assets"] = false;
		pyDict["first_run"] = true;
		pyDict["show_hidden_versions"] = false;
		pyDict["catalog_favorites"] = new List<object>();
		pyDict["offline_skin"] = "default";
		pyDict["allow_multi_instance"] = false;
		pyDict["export_dir"] = "";
		pyDict["language"] = "zh_CN";
		// 插件市场：索引地址（默认空，由项目方自建）、是否允许安装未审核插件
		pyDict["plugin_market_indexes"] = new List<object>();
		pyDict["plugin_allow_unverified"] = false;
		// 时光机：总开关 + 来源模式（auto / snapshot / companion）。界面在存档管理 → 时光机里切换。
		pyDict["timemachine.enabled"] = true;
		pyDict["timemachine.source"] = "auto";
		return pyDict;
	}

	public static void Reset()
	{
		lock (_configGuard)
		{
			_config = null;
		}
	}

	public static List<object> HistoryPaths(object raw)
	{
		List<object> list = new List<object>();
		if (!(raw is List<object> list2))
		{
			return list;
		}
		foreach (object item2 in list2)
		{
			if (item2 is string item)
			{
				list.Add(item);
			}
		}
		return list;
	}

	public static (List<object> images, List<object> folders) BackgroundHistory()
	{
		List<object> list = HistoryPaths(CONFIG.Get("ui_background_history"));
		List<object> list2 = HistoryPaths(CONFIG.Get("ui_background_folder_history"));
		if (list2.Count != list.Count)
		{
			List<object> list3 = new List<object>(list2);
			for (int i = 0; i < list.Count; i++)
			{
				list3.Add("");
			}
			list2 = list3.Take(list.Count).ToList();
		}
		return (images: list, folders: list2);
	}

	internal static (string image, string folder)? UndoBackground(string expectedImage, string expectedFolder)
	{
		var config = CONFIG;
		lock (config._lock)
		{
			if (Py.S(config.Get("ui_background")) != expectedImage ||
				Py.S(config.Get("ui_background_folder")) != expectedFolder) return null;
			var (images, folders) = BackgroundHistory();
			if (images.Count == 0) return null;
			int last = images.Count - 1;
			string image = Py.S(images[last]), folder = Py.S(folders[last]);
			images.RemoveAt(last);
			folders.RemoveAt(last);
			config.Update(PyDict.Of("ui_background", image, "ui_background_folder", folder,
				"ui_background_history", images, "ui_background_folder_history", folders));
			config.Save();
			return (image, folder);
		}
	}

	public static (List<object> images, List<object> folders) PushBackgroundHistory(object old_image, object old_folder)
	{
		(List<object> images, List<object> folders) tuple = BackgroundHistory();
		List<object> item = tuple.images;
		List<object> item2 = tuple.folders;
		string text = Py.S(old_image);
		string text2 = Py.S(old_folder);
		if (item.Count > 0 && Py.Eq(item[item.Count - 1], text) && Py.Eq(item2[item2.Count - 1], text2))
		{
			return (images: item, folders: item2);
		}
		item.Add(text);
		item2.Add(text2);
		return (images: Py.Slice(item, -20), folders: Py.Slice(item2, -20));
	}
}
