using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core;

public partial class BackendApi
{
	internal AccountManager accounts;

	internal volatile bool _ai_busy;

	internal PyDict _ai_pending_card;

	internal volatile bool _ai_cancel;

	internal readonly object _ai_lock = new object();

	internal List<object> _ai_steer = new List<object>();

	internal object _ai_confirm_ok;

	internal readonly ManualResetEventSlim _ai_confirm_ev = new ManualResetEventSlim(initialState: false);

	internal (string name, PyDict args)? _ai_confirm_ctx;

	internal object _ai_ask_result;

	internal readonly ManualResetEventSlim _ai_ask_ev = new ManualResetEventSlim(initialState: false);

	/// <summary>确认卡等用户回答的最长时间,超时按拒绝处理。默认 120 秒,与 MCP 外部确认(McpServer.ConfirmTimeout)同一口径。</summary>
	public static TimeSpan ConfirmCardTimeout { get; set; } = TimeSpan.FromSeconds(120);

	/// <summary>
	/// 等一张卡片回答:返回 false 表示被取消或超时(超时由调用方按拒绝处理);timeout &lt;= TimeSpan.Zero 表示不超时。
	/// clock 只给测试注入,生产用 Py.Monotonic(秒)。
	/// public 是刻意的:仓库没有 InternalsVisibleTo,net8 测试宿主(不同程序集)要能直接钉住这条超时口径。
	/// </summary>
	public static bool WaitCardAnswered(ManualResetEventSlim ev, Func<bool> cancelled, TimeSpan timeout, Func<double> clock = null)
	{
		Func<double> now = clock ?? (() => Py.Monotonic());
		double start = now();
		while (!ev.Wait(200))
		{
			if (cancelled != null && cancelled())
			{
				return false;
			}
			if (timeout > TimeSpan.Zero && now() - start >= timeout.TotalSeconds)
			{
				return false;
			}
		}
		return cancelled == null || !cancelled();
	}

	/// <summary>
	/// 确认卡超时后发给界面的状态事件:超时按拒绝处理,并在状态行上说清「是超时,不是有人点了拒绝」。
	/// 单独一个方法是为了让这条说明能被真实调用钉住(界面文案走 I18nCore.Tr,缺 en 词条时回退成中文原文)。
	/// </summary>
	public static PyDict ConfirmTimeoutStatus(TimeSpan timeout, string chatId)
	{
		return PyDict.Of("kind", "confirm_timeout", "chat_id", chatId ?? "", "label", Py.Fmt(I18nCore.Tr("等你确认超过 {0} 秒,这一次已按拒绝处理"), (long)timeout.TotalSeconds));
	}

	internal Action _ai_http_abort;

	internal readonly EventBus _bus;

	private long _counter;

	internal readonly Dictionary<string, BackendWorker> _workers = new Dictionary<string, BackendWorker>();

	internal readonly Dictionary<string, object> _titles = new Dictionary<string, object>();

	internal readonly object _lock = new object();

	private readonly Dictionary<string, Process> _gameProcesses = new Dictionary<string, Process>();

	internal readonly object _game_lock = new object();

	// Protected by _lock, together with the worker collection.
	private readonly HashSet<string> _launchTasks = new HashSet<string>();

	internal readonly PyDict _crashes = new PyDict();

	private readonly List<KeyValuePair<string, (bool ok, string msg)>> _task_results = new List<KeyValuePair<string, (bool, string)>>();

	private readonly object _resultsLock = new object();

	internal List<object> _pack_cache = new List<object>();

	internal List<object> _mod_cache = new List<object>();

	internal PyDict _ui_launch = new PyDict();

	internal volatile List<object> _inst_cache;

	internal double _inst_cache_at;

	internal static readonly string[] _INTERACTIVE_TITLES;

	internal static readonly string[] _NAV_SECTIONS;

	internal static readonly string[] _SECRET_SETTING_KEYS;

	internal static readonly HashSet<string> _PERM_MODES;

	internal static readonly string[] _WINDOW_ASPECTS;

	private static readonly string[][] LOADER_TAGS;

	public static Func<List<object>> AllJavasHook;

	private static readonly Regex _B64_OK;

	private static readonly Regex _UPLOAD_BAD;

	public EventBus Bus => _bus;

	private static LauncherConfig CONFIG => Config.CONFIG;

	public object get_accounts()
	{
		List<object> list = new List<object> { I18nCore.Tr("离线模式") };
		foreach (PyDict account in accounts.accounts)
		{
			object obj = account["name"];
			if (Py.Truthy(obj) && !Py.In(obj, list))
			{
				list.Add(obj);
			}
		}
		return list;
	}

	public object get_account_rows()
	{
		return accounts.StatusRows();
	}

	public object remove_account(object name)
	{
		accounts.RemoveAccount(name);
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object set_active_account(object name)
	{
		accounts.SetActive(name);
		Emit("ui_changed", new PyDict());
		return accounts.active;
	}

	public object add_offline_account(object username, [Def("")] object skin = null)
	{
		PyDict pyDict = accounts.OfflineAccount(username, Py.Or(skin, CONFIG.Get("offline_skin"), "default"));
		PyDict account = new PyDict(pyDict) { ["type"] = "offline" };
		accounts.AddAccount(account);
		Emit("ui_changed", new PyDict());
		return pyDict["name"];
	}

	public object start_microsoft_login()
	{
		AuthHttp.Warmup("https://login.live.com/");
		return StartTask("微软登录", _microsoft_login_impl);
	}

	private object _microsoft_login_impl(TaskContext ctx)
	{
		MicrosoftAuthenticator microsoftAuthenticator = new MicrosoftAuthenticator(Config.MsClientId());
		TaskContext worker = TaskContext.Current ?? ctx;
		PyDict pyDict = microsoftAuthenticator.Login(on_code, on_status);
		accounts.AddAccount(pyDict);
		ctx.Log("登录成功：" + Py.Str(pyDict.Get("name")));
		return Py.Fmt(I18nCore.Tr("已登录 {0}"), pyDict.Get("name"));
		void on_code(object code, object uri, object exp)
		{
			worker?.LoginCode(code, uri);
			long num = Py.Int(exp);
			long num2 = ((num >= 0) ? (num / 60) : (-((-num + 59) / 60)));
			ctx.Log($"请打开 {Py.Str(uri)} 并输入代码 {Py.Str(code)}（{num2} 分钟内有效）");
		}
		void on_status(string st)
		{
			worker?.LoginStatus(st);
			ctx.Log(st);
			ctx.Progress(0L, 0L, st);
		}
	}

	public object start_authlib_login(object api, object username, object password)
	{
		return StartTask("皮肤站登录", delegate(TaskContext ctx)
		{
			Authlib.EnsureInjector(_dm(ctx), delegate(string t)
			{
				ctx.Log(t);
			});
			PyDict pyDict = Authlib.Login(api, username, password);
			accounts.AddAccount(pyDict);
			ctx.Log("皮肤站登录成功：" + Py.Str(pyDict.Get("name")));
			return Py.Fmt(I18nCore.Tr("已登录 {0}"), pyDict.Get("name"));
		});
	}

	public object start_nide8_login(object server_id, object username, object password)
	{
		return StartTask("统一通行证登录", delegate(TaskContext ctx)
		{
			Nide8.EnsureJar(_dm(ctx), delegate(string t)
			{
				ctx.Log(t);
			});
			PyDict pyDict = Nide8.Login(server_id, username, password);
			accounts.AddAccount(pyDict);
			ctx.Log("统一通行证登录成功：" + Py.Str(pyDict.Get("name")));
			return Py.Fmt(I18nCore.Tr("已登录 {0}"), pyDict.Get("name"));
		});
	}

	private static byte[] B64Strict(string raw)
	{
		for (int i = 0; i < raw.Length; i++)
		{
			if (raw[i] > '\u007f')
			{
				throw new ValueError("string argument should contain only ASCII characters");
			}
		}
		int num = 0;
		int num2 = raw.Length;
		while (num2 > 0 && raw[num2 - 1] == '=')
		{
			num++;
			num2--;
		}
		for (int j = 0; j < num2; j++)
		{
			char c = raw[j];
			if ((c < 'A' || c > 'Z') && (c < 'a' || c > 'z') && (c < '0' || c > '9') && c != '+' && c != '/')
			{
				throw new ValueError("Only base64 data is allowed");
			}
		}
		if (num > 2 || raw.Length % 4 != 0)
		{
			throw new ValueError("Incorrect padding");
		}
		try
		{
			return Convert.FromBase64String(raw);
		}
		catch (FormatException)
		{
			throw new ValueError("Incorrect padding");
		}
	}

	public object set_account_skin(object name, [Def("")] object path = null, [Def("classic")] object model = null, [Def("")] object data = null)
	{
		PyDict account = accounts.GetAccount(name);
		if (!Py.Truthy(account))
		{
			throw new ValueError(Py.Fmt(I18nCore.Tr("没有这个账号：{0}"), name));
		}
		if (!Py.Eq(account.Get("type"), "offline"))
		{
			throw new ValueError(I18nCore.Tr("自定义皮肤只对离线账号有效；正版和皮肤站账号的皮肤在各自的网站上改"));
		}
		string text = Py.Strip(Py.AsStr(Py.Or(data, ""), "strip"));
		if (text.Length > 0)
		{
			string raw = (text.StartsWith("data:", StringComparison.Ordinal) ? Py.Split(text, ",", 1)[Py.Split(text, ",", 1).Count - 1] : text);
			byte[] data2;
			try
			{
				data2 = B64Strict(raw);
			}
			catch (ValueError)
			{
				throw new ValueError(I18nCore.Tr("皮肤数据不是有效的 base64"));
			}
			Skin.ValidateSkin(data2);
			account["skin_file"] = Skin.SaveSkinBytes(name, data2);
			account["skin_model"] = ((Py.Lower(Py.Str(model)) == "slim") ? "slim" : "classic");
		}
		else if (Py.Strip(Py.AsStr(Py.Or(path, ""), "strip")).Length == 0)
		{
			Skin.RemoveSkin(account);
			account.Remove("skin_file");
			account.Remove("skin_model");
		}
		else
		{
			account["skin_file"] = Skin.ImportSkin(name, Py.Str(path));
			account["skin_model"] = ((Py.Lower(Py.Str(model)) == "slim") ? "slim" : "classic");
		}
		accounts.Save();
		Emit("ui_changed", new PyDict());
		return PyDict.Of("name", name, "skin_file", Py.Or(account.Get("skin_file"), ""), "skin_model", Skin.SkinModel(account));
	}

	public object get_account_skin(object name)
	{
		PyDict pyDict = accounts.GetAccount(name) ?? new PyDict();
		byte[] array = Skin.LoadSkinPng(pyDict);
		return PyDict.Of("name", name, "skin_file", Py.Or(pyDict.Get("skin_file"), ""), "skin_model", Skin.SkinModel(pyDict), "data_url", (array != null && array.Length != 0) ? ("data:image/png;base64," + Convert.ToBase64String(array)) : "");
	}

	public object ai_rewind([Def("")] object chat_id = null)
	{
		if (_ai_busy)
		{
			return PyDict.Of("ok", false, "truncated", false, "restored_files", 0L, "restored_bytes", 0L, "rollbackable", false, "disk_changed", false, "message", I18nCore.Tr("回合还在跑，先停止再撤回"));
		}
		string text = Py.Strip(Py.Str(Py.Truthy(chat_id) ? chat_id : ""));
		if (text.Length == 0)
		{
			text = Py.Str(Py.Or(Store.Load()["active_id"], ""));
		}
		return Rewind.RewindLastRound(text);
	}

	public object ai_stop()
	{
		bool ai_busy = _ai_busy;
		_ai_cancel = true;
		Action ai_http_abort = _ai_http_abort;
		if (ai_http_abort != null)
		{
			try
			{
				ai_http_abort();
			}
			catch (Exception)
			{
			}
		}
		ai_confirm(false);
		ai_answer();
		return PyDict.Of("ok", true, "busy", ai_busy);
	}

	public object ai_confirm([Def(false)] object ok = null, [Def(false)] object always = null, [Def("instance")] object scope = null)
	{
		object ai_confirm_ok = Py.Truthy(ok);
		(string, PyDict)? ai_confirm_ctx = _ai_confirm_ctx;
		if (Py.Truthy(ok) && Py.Truthy(always) && ai_confirm_ctx.HasValue)
		{
			(string, PyDict) value = ai_confirm_ctx.Value;
			string item = value.Item1;
			PyDict item2 = value.Item2;
			ai_confirm_ok = new AiRule(item, Permission.RuleContentFromInput(item2 ?? new PyDict()), "allow", Py.Eq(scope, "global") ? "global" : "instance");
		}
		_ai_confirm_ok = ai_confirm_ok;
		_ai_confirm_ev.Set();
		return PyDict.Of("ok", true);
	}

	public object ai_permission_rules()
	{
		return Permission.ListStoredRules();
	}

	public object ai_permission_rule_add(object tool, [Def("allow")] object behavior = null, [Def("")] object content = null, [Def("")] object instance = null)
	{
		if (!(tool is string text) || ToolMeta.Get(text) == null)
		{
			if (tool is List<object> || tool is PyDict)
			{
				throw new TypeError("unhashable type: '" + Py.TypeName(tool) + "'");
			}
			throw new ValueError(Py.Fmt(I18nCore.Tr("未知工具：{0}"), tool));
		}
		string behavior2;
		try
		{
			behavior2 = Permission.BehaviorOf(Py.Str(Py.Or(behavior, "allow")));
		}
		catch (ValueError)
		{
			throw new ValueError(Py.Fmt(I18nCore.Tr("未知行为：{0}"), behavior));
		}
		string text2 = Py.Strip(Py.AsStr(Py.Truthy(content) ? content : "", "strip"));
		Permission.AppendRule(new AiRule(text, (text2.Length > 0) ? text2 : null, behavior2), Py.Truthy(instance) ? Py.Str(instance) : null);
		return Permission.ListStoredRules();
	}

	public object ai_permission_rule_remove(object key, [Def("")] object instance = null)
	{
		Permission.RemoveRule(key, Py.Truthy(instance) ? Py.Str(instance) : "");
		return Permission.ListStoredRules();
	}

	public object ai_answer(object result = null)
	{
		_ai_ask_result = result;
		_ai_ask_ev.Set();
		return PyDict.Of("ok", true);
	}

	public object ai_steer(object text)
	{
		string text2 = Py.Strip(Py.Str(Py.Truthy(text) ? text : ""));
		if (text2.Length == 0)
		{
			return PyDict.Of("ok", false, "message", I18nCore.Tr("内容为空"));
		}
		lock (_ai_lock)
		{
			if (!_ai_busy)
			{
				return PyDict.Of("ok", false, "message", I18nCore.Tr("当前没有在跑的回合"));
			}
			_ai_steer.Add(text2);
		}
		return PyDict.Of("ok", true, "queued", (long)_ai_steer.Count);
	}

	public object test_ai_connection(object settings = null)
	{
		return Client.TestConnection(_with_stored_secrets(settings));
	}

	public object ai_vision_status(object settings = null, object force = null)
	{
		VisionCaps.Result r = VisionCaps.Detect(_with_stored_secrets(settings), Py.Truthy(force));
		return PyDict.Of("supported", r.Supported, "source", r.Source, "model", r.Model, "mode", VisionCaps.Mode, "text", VisionCaps.Describe(r));
	}

	public object ai_vision_set_mode(object mode = null)
	{
		VisionCaps.Mode = Py.S(mode);
		return PyDict.Of("ok", true, "mode", VisionCaps.Mode);
	}

	public object ai_list_models(object settings = null)
	{
		PyDict settings2 = _with_stored_secrets(settings);
		List<object> list;
		try
		{
			list = Client.ListModels(settings2);
		}
		catch (AIClientError aIClientError)
		{
			return PyDict.Of("ok", false, "models", new List<object>(), "error", aIClientError.Message);
		}
		catch (Exception e)
		{
			return PyDict.Of("ok", false, "models", new List<object>(), "error", "拉取模型列表失败：" + Py.ExcStr(e));
		}
		return PyDict.Of("ok", true, "models", list, "error", "");
	}

	public object ai_list_chats()
	{
		PyDict pyDict = _localize_chats(Store.Load());
		pyDict["busy"] = _ai_busy;
		pyDict["pending_card"] = ai_pending_card();
		return pyDict;
	}

	public object ai_pending_card()
	{
		PyDict pyDict = _ai_pending_card;
		if (pyDict == null || pyDict.Count == 0 || !_ai_busy)
		{
			return null;
		}
		return pyDict.Copy();
	}

	public object ai_new_chat([Def("")] object preset = null, [Def("")] object view = null)
	{
		PyDict data = Store.Load();
		PyDict chat = Store.NewChat(data);
		// 插件预设：对话记录带 preset / view（DESIGN §5）
		string presetId = TipCL.Core.Plugins.PluginSessions.ResolvePresetLenient(Py.S(preset));
		string viewId = Py.S(view);
		if (presetId.Length > 0 && viewId.Length == 0)
		{
			viewId = TipCL.Core.Plugins.AgentPresets.Get(presetId)?.View ?? "";
		}
		if (presetId.Length > 0 || viewId.Length > 0)
		{
			chat["preset"] = presetId;
			chat["view"] = viewId;
			Store.Save(data);
		}
		_bus.Emit("ai.chat.created", PyDict.Of("chatId", chat["id"], "preset", presetId, "view", viewId, "plugin", ""));
		return _localize_chats(data);
	}

	// AI 预设清单(插件通过 contributes.agentPresets / presets.register 注册,DESIGN §2)。
	// WPF 侧 AiViewStrip 一直调这个 RPC,但 Windows 后端从来没有实现它 —— TryCallAsync 把
	// 「unknown method: ai_presets」静默吞掉,于是「新对话」下拉永远只剩「还没有插件提供预设」,
	// 预设名/预设标记也解析不出来(Windows 上整条预设链路是死的)。这里把已有能力接上。
	public object ai_presets()
	{
		List<object> list = new List<object>();
		foreach (TipCL.Core.Plugins.AgentPreset item in TipCL.Core.Plugins.AgentPresets.All())
		{
			list.Add(item.ToInfo());
		}
		return list;
	}

	public object ai_delete_chat(object chat_id)
	{
		PyDict data = Store.Load();
		Store.DeleteChat(data, chat_id);
		TipCL.Core.Plugins.ChatEventLog.Forget(Py.S(chat_id));
		_bus.Emit("ai.chat.deleted", PyDict.Of("chatId", Py.S(chat_id)));
		return _localize_chats(data);
	}

	public object ai_set_active(object chat_id)
	{
		PyDict data = Store.Load();
		Store.SetActive(data, chat_id);
		return _localize_chats(data);
	}

	internal static PyDict _localize_chats(PyDict data)
	{
		if (data == null)
		{
			return data;
		}
		List<object> list = new List<object>();
		foreach (object item2 in Py.ListOr(Py.Or(data.Get("chats"), new List<object>())))
		{
			object item;
			if ((item = item2) is PyDict pyDict && Py.In(pyDict.Get("title"), Py.L("", "新对话")))
			{
				PyDict pyDict2 = pyDict.Copy();
				pyDict2["title"] = I18nCore.Tr("新对话");
				item = pyDict2;
			}
			list.Add(item);
		}
		PyDict pyDict3 = data.Copy();
		pyDict3["chats"] = list;
		return pyDict3;
	}

	internal static string _stop_note(AgentResult result)
	{
		string text = result?.stop_reason;
		if (text == null || text == "completed")
		{
			return "";
		}
		string text2 = Py.Strip(result.detail ?? "");
		string text3 = text switch
		{
			"no_tool_call" => I18nCore.Tr("它没有真的开始执行：模型只回了文字，没有调用任何工具。"), 
			"max_rounds" => I18nCore.Tr("步骤太多，先停在这里。你可以让我继续。"), 
			"pending_task" => I18nCore.Tr("下载/安装还在后台跑，可以在「下载任务」里看进度。"), 
			"stream_failed" => I18nCore.Tr("接口这轮没有返回内容，已停止。"), 
			"empty_response" => I18nCore.Tr("接口返回了空回复。"), 
			_ => null, 
		};
		if (string.IsNullOrEmpty(text3))
		{
			return "";
		}
		if (text2.Length > 0 && !text3.Contains(text2))
		{
			text3 = text3 + I18nCore.Tr("（") + text2 + I18nCore.Tr("）");
		}
		return I18nCore.Tr("（提示：") + text3 + I18nCore.Tr("）");
	}

	public object ai_send(object text, [Def("")] object chat_id = null, object launch = null, object context = null, object images = null, [Def("user")] object source = null)
	{
		lock (_ai_lock)
		{
			if (_ai_busy)
			{
				return PyDict.Of("ok", false, "message", I18nCore.Tr("上一条还在处理"));
			}
			_ai_busy = true;
			_ai_cancel = false;
			_ai_steer = new List<object>();
		}
		_ui_launch = Py.DictCtor(Py.Truthy(launch) ? launch : new PyDict());
		Thread thread = new Thread((ThreadStart)delegate
		{
			_ai_run(text, chat_id, context, images, source);
		});
		thread.IsBackground = true;
		thread.Name = "ai-send";
		thread.Start();
		return PyDict.Of("ok", true, "started", true);
	}

	private void _ai_run(object text0, object chat_id, object context, object images = null, object source = null)
	{
		string text1 = ((text0 == null) ? null : ((text0 as string) ?? Py.Str(text0)));
		PyDict pyDict = Store.Load();
		string runCid;
		if (Py.Truthy(chat_id) && Store.GetChat(pyDict, chat_id) == null)
		{
			// 自带的 chat_id 还不存在(如 AiFixWindow 的 fix-xxxx):按这个 id 建对话并在上面跑,不抢主界面当前对话。
			// 以前 SetActive 静默失败,回合跑到了主界面当前对话上,事件带的 chat_id 对不上,调用方把回复全过滤掉了。
			Store.EnsureChat(pyDict, chat_id, I18nCore.Tr("AI 修复"));
			runCid = Py.Str(chat_id);
		}
		else
		{
			if (Py.Truthy(chat_id))
			{
				Store.SetActive(pyDict, chat_id);
			}
			runCid = Py.S(pyDict.Get("active_id"));
		}
		_ai_running_chat = runCid;
		List<object> history = Store.ApiMessages(Py.ListOr(Py.Or((Store.GetChat(pyDict, runCid) ?? new PyDict()).Get("messages"), new List<object>())));
		HttpCancel httpCancel = new HttpCancel();
		_ai_http_abort = httpCancel.Abort;
		List<string> notes = new List<string>();
		StringBuilder buf = new StringBuilder();
		double last = 0.0;
		Timer delayed = null;
		object deltaLock = new object();
		List<object> unsent = new List<object>();
		bool released = false;
		PyDict pyDict2 = _settings_full().Copy();
		pyDict2["ai_session_id"] = ((runCid.Length > 0) ? runCid : "active");
		// 插件：对话用的预设、这条消息的来源（user / plugin）
		string chatPreset = Py.S((Store.GetChat(pyDict, runCid) ?? new PyDict()).Get("preset"));
		if (chatPreset.Length > 0)
		{
			pyDict2["ai_preset"] = chatPreset;
		}
		pyDict2["ai_input_source"] = Py.Truthy(source) ? Py.Str(source) : "user";
		if (Py.Truthy(context))
		{
			pyDict2["ai_extra_context"] = Py.Str(context);
		}
		try
		{
			AgentResult agentResult = Agent.RunAgent(this, pyDict2, history, text1, OnDelta, OnStatus, ConfirmFn, AskFn, Cancelled, httpCancel, DrainInputs, images as List<object>);
			FlushDelta(force: true);
			if (_ai_cancel)
			{
				throw new AgentCancelled();
			}
			string text2 = agentResult?.Text ?? "";
			List<string> list;
			lock (notes)
			{
				list = new List<string>(notes);
			}
			if (list.Count > 0)
			{
				string text3 = I18nCore.Tr("（本轮：{0}）").Replace("{0}", string.Join(I18nCore.Tr("；"), list.Take(8)));
				if (!text2.Contains(text3))
				{
					text2 = Py.Strip(text2 + "\n\n" + text3);
				}
			}
			string text4 = _stop_note(agentResult);
			string text5 = ((text4.Length > 0) ? (text2 + text4) : text2);
			PyDict pyDict3 = PyDict.Of("role", "assistant", "content", text2);
			if (text4.Length > 0)
			{
				pyDict3["note"] = text4;
			}
			(List<object> compacts, List<object> rows) tuple = TurnCompactAndTrajectory(agentResult);
			List<object> item = tuple.compacts;
			List<object> item2 = tuple.rows;
			List<object> list2 = new List<object>(item);
			list2.Add(PyDict.Of("role", "user", "content", text1));
			List<object> list3 = list2;
			list3.AddRange(item2);
			list3.Add(pyDict3);
			PyDict pyDict4 = Persist(list3);
			Release();
			try
			{
				if (agentResult.plan != null && agentResult.plan.Count > 0)
				{
					Store.SetPlan(Store.Load(), runCid, PyDict.Of("turn_id", runCid, "items", new List<object>(agentResult.plan)));
				}
			}
			catch (Exception)
			{
			}
			_bus.Emit("ai.done", PyDict.Of("text", text5, "note", text4, "store", pyDict4, "chat_id", runCid, "stop_reason", agentResult.stop_reason, "detail", agentResult.detail ?? "", "pending_tasks", new List<object>(agentResult.pending_tasks ?? new List<object>()), "plan", new List<object>(agentResult.plan ?? new List<object>()), "usage", (agentResult.usage ?? new PyDict()).Copy(), "unsent", new List<object>(unsent)));
		}
		catch (AgentCancelled)
		{
			Fail(I18nCore.Tr("已停止"), stopped: true);
		}
		catch (AIClientError aIClientError)
		{
			Fail(aIClientError.Message, stopped: false);
		}
		catch (Exception e)
		{
			Fail(Py.ExcStr(e), stopped: false);
		}
		finally
		{
			lock (deltaLock)
			{
				if (delayed != null)
				{
					delayed.Dispose();
					delayed = null;
				}
			}
			Release();
		}
		object AskFn(List<object> questions, string title)
		{
			if (_ai_cancel)
			{
				return null;
			}
			_ai_ask_ev.Reset();
			_ai_ask_result = null;
			PyDict pyDict5 = PyDict.Of("questions", questions ?? new List<object>(), "title", title ?? "", "chat_id", runCid);
			PyDict pyDict6 = PyDict.Of("kind", "ask");
			foreach (KeyValuePair<string, object> item3 in pyDict5)
			{
				pyDict6[item3.Key] = item3.Value;
			}
			_ai_pending_card = pyDict6;
			_bus.Emit("ai.ask", pyDict5);
			try
			{
				if (!WaitCard(_ai_ask_ev))
				{
					return null;
				}
				return _ai_ask_result;
			}
			finally
			{
				_ai_pending_card = null;
			}
		}
		bool Cancelled()
		{
			return _ai_cancel;
		}
		object ConfirmFn(string name, PyDict args, string label, string reason)
		{
			if (_ai_cancel)
			{
				return false;
			}
			_ai_confirm_ev.Reset();
			_ai_confirm_ctx = (name, (args ?? new PyDict()).Copy());
			PyDict pyDict5;
			try
			{
				pyDict5 = Preview.ChangePreview(this, name, args ?? new PyDict());
			}
			catch (Exception)
			{
				pyDict5 = null;
			}
			ToolMetaInfo toolMetaInfo = ToolMeta.Get(name);
			// AI-timemachine:时光机的两个写工具永不「本对话都允许」——每次回滚都要先看清预览再点
			PyDict pyDict6 = PyDict.Of("name", name, "args", args ?? new PyDict(), "label", label, "reason", reason ?? "", "rule_content", Py.Or(Permission.RuleContentFromInput(args ?? new PyDict()), ""), "preview", pyDict5 ?? new PyDict(), "allow_always", toolMetaInfo != null && toolMetaInfo.side_effect != "delete" && !TimeMachineTools.NeverAlwaysAllow(name), "chat_id", runCid);
			PyDict pyDict7 = PyDict.Of("kind", "confirm");
			foreach (KeyValuePair<string, object> item4 in pyDict6)
			{
				pyDict7[item4.Key] = item4.Value;
			}
			_ai_pending_card = pyDict7;
			_bus.Emit("ai.confirm", pyDict6);
			try
			{
				TimeSpan timeout = ConfirmCardTimeout;
				if (!WaitCard(_ai_confirm_ev, timeout))
				{
					if (!_ai_cancel && timeout > TimeSpan.Zero)
					{
						// 超时不等于用户点了「拒绝」,但结果一样是不执行:在状态行上说清楚,别让人以为卡片被谁点过
						_bus.Emit("ai.status", ConfirmTimeoutStatus(timeout, runCid));
					}
					return false;
				}
				return _ai_confirm_ok;
			}
			finally
			{
				_ai_pending_card = null;
			}
		}
		List<object> DrainInputs()
		{
			lock (_ai_lock)
			{
				List<object> result = new List<object>(_ai_steer);
				_ai_steer = new List<object>();
				return result;
			}
		}
		void Fail(string shown, bool stopped)
		{
			FlushDelta(force: true);
			Release();
			try
			{
				Persist(Py.L(PyDict.Of("role", "user", "content", text1), PyDict.Of("role", "error", "content", shown)));
			}
			catch (Exception)
			{
			}
			_bus.Emit("ai.fail", PyDict.Of("text", shown, "stopped", stopped, "chat_id", runCid, "unsent", new List<object>(unsent)));
		}
		void FlushDelta(bool force)
		{
			lock (deltaLock)
			{
				if (buf.Length != 0)
				{
					double num = Py.Monotonic();
					if (!force && num - last < 0.033)
					{
						if (delayed == null)
						{
							delayed = new Timer(delegate
							{
								FlushDelta(force: true);
							}, null, 33, -1);
						}
					}
					else
					{
						if (delayed != null)
						{
							delayed.Dispose();
							delayed = null;
						}
						last = num;
						_bus.Emit("ai.delta", PyDict.Of("text", buf.ToString(), "chat_id", runCid));
						buf.Clear();
					}
				}
			}
		}
		void OnDelta(string piece)
		{
			if (!string.IsNullOrEmpty(piece))
			{
				lock (deltaLock)
				{
					buf.Append(piece);
				}
				FlushDelta(force: false);
			}
		}
		void OnStatus(string kind, PyDict payload)
		{
			payload = payload ?? new PyDict();
			if (kind == "tool_done" && Py.Truthy(payload.Get("label")))
			{
				lock (notes)
				{
					notes.Add(Py.Str(payload.Get("label")));
				}
			}
			PyDict pyDict5 = PyDict.Of("kind", kind, "chat_id", runCid);
			foreach (KeyValuePair<string, object> item5 in payload)
			{
				pyDict5[item5.Key] = item5.Value;
			}
			_bus.Emit("ai.status", pyDict5);
		}
		PyDict Persist(List<object> newMessages)
		{
			PyDict pyDict5 = Store.Load();
			PyDict chat = Store.GetChat(pyDict5, runCid);
			if (chat != null)
			{
				Store.UpsertMessages(pyDict5, runCid, Py.ListOr(Py.Or(chat.Get("messages"), new List<object>())).Concat<object>(newMessages).ToList());
			}
			return pyDict5;
		}
		void Release()
		{
			if (released)
			{
				return;
			}
			released = true;
			_ai_http_abort = null;
			lock (_ai_lock)
			{
				_ai_busy = false;
				unsent.AddRange(_ai_steer);
				_ai_steer = new List<object>();
			}
		}
		static (List<object> compacts, List<object> rows) TurnCompactAndTrajectory(AgentResult reply)
		{
			List<object> list4 = new List<object>();
			List<object> list5 = new List<object>();
			foreach (object item6 in reply?.turn_messages ?? new List<object>())
			{
				if (item6 is PyDict pyDict5)
				{
					object a = pyDict5.Get("role");
					if (Py.Eq(a, "tool") || (Py.Eq(a, "assistant") && Py.Truthy(pyDict5.Get("tool_calls"))) || Store.IsSteerMessage(pyDict5))
					{
						list5.Add(pyDict5.Copy());
					}
					else if (Py.Eq(a, "user") && Py.S(pyDict5.Get("id")).StartsWith("compact_", StringComparison.Ordinal) && !Py.Truthy(pyDict5.Get("reused")))
					{
						list4.Add(pyDict5.Copy());
					}
				}
			}
			return (compacts: list4, rows: list5);
		}
		bool WaitCard(ManualResetEventSlim ev, TimeSpan timeout = default(TimeSpan))
		{
			return WaitCardAnswered(ev, () => _ai_cancel, timeout);
		}
	}

	internal static string ResolveModsDirForInstall(Instance inst, object version)
	{
		if (!Py.Truthy(version))
		{
			return null;
		}
		PyDict settings = VersionSettings.Load(inst, version);
		if (!VersionSettings.IsIsolated(settings))
		{
			return null;
		}
		return VersionSettings.ModsDir(inst, version, settings);
	}

	internal string _mods_folder(Instance inst, object version = null)
	{
		if (Py.Truthy(version))
		{
			return VersionSettings.ModsDir(inst, version);
		}
		return PPath.Join(inst.path, "mods");
	}

	public object delete_mod(object instance, object filename, [Def("")] object version = null)
	{
		Instance instance2 = _instance_existing(instance);
		string mods_dir = _mods_folder(instance2, ExistingModProfile(instance2, version));
		Mods.DeleteMod(instance2, filename, mods_dir);
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object disable_mod(object instance, object filename, [Def("")] object version = null)
	{
		Instance instance2 = _instance_existing(instance);
		string result = Mods.SetModEnabled(instance2, filename, enabled: false, _mods_folder(instance2, ExistingModProfile(instance2, version)));
		Emit("ui_changed", new PyDict());
		return result;
	}

	public object enable_mod(object instance, object filename, [Def("")] object version = null)
	{
		Instance instance2 = _instance_existing(instance);
		string result = Mods.SetModEnabled(instance2, filename, enabled: true, _mods_folder(instance2, ExistingModProfile(instance2, version)));
		Emit("ui_changed", new PyDict());
		return result;
	}

	public object get_installed_mods(object instance, [Def("")] object version = null)
	{
		Instance inst = _instance_ro(instance);
		return (from PyDict r in Mods.ListModEntriesAt(_mods_folder(inst, version))
			where Py.Truthy(r["enabled"])
			select r["filename"]).ToList();
	}

	public object get_installed_mod_entries(object instance, [Def("")] object version = null)
	{
		Instance instance2 = _instance_ro(instance);
		if (Py.Truthy(version))
		{
			return Mods.ListModEntriesAt(_mods_folder(instance2, version));
		}
		return Mods.ListInstanceModEntries(instance2);
	}

	private List<object> ContentNames(object instance, string sub, object version = null)
	{
		return ((IEnumerable<string>)Mods.ListContentFiles(_instance_ro(instance), sub, version)).Select((Func<string, object>)((string p) => new PPath(p).Name)).ToList();
	}

	public object get_installed_shaders(object instance, [Def("")] object version = null)
	{
		return ContentNames(instance, "shaderpacks", version);
	}

	public object get_installed_resourcepacks(object instance, [Def("")] object version = null)
	{
		return ContentNames(instance, "resourcepacks", version);
	}

	public object get_installed_datapacks(object instance, [Def("")] object version = null)
	{
		return ContentNames(instance, "datapacks", version);
	}

	private object DeleteContent(object instance, string sub, object filename, object version = null)
	{
		Instance target = _instance_existing(instance);
		Mods.DeleteContentFile(target, sub, filename, ExistingModProfile(target, version));
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object delete_shader(object instance, object filename, [Def("")] object version = null)
	{
		return DeleteContent(instance, "shaderpacks", filename, version);
	}

	public object delete_resourcepack(object instance, object filename, [Def("")] object version = null)
	{
		return DeleteContent(instance, "resourcepacks", filename, version);
	}

	public object delete_datapack(object instance, object filename, [Def("")] object version = null)
	{
		return DeleteContent(instance, "datapacks", filename, version);
	}

	public object get_mods_targets(object instance)
	{
		Instance instance2 = _instance_ro(instance);
		List<object> list = new List<object>();
		list.Add(PyDict.Of("label", I18nCore.Tr("实例共享 mods 目录"), "value", ""));
		List<object> list2 = list;
		foreach (string item in instance2.InstalledIds())
		{
			object a = VersionSettings.Load(instance2, item)["isolation"];
			if (Py.Eq(a, "mods") || Py.Eq(a, "all"))
			{
				list2.Add(PyDict.Of("label", item + " · " + I18nCore.Tr("独立 mods"), "value", item));
			}
		}
		return list2;
	}

	public object get_saves_targets([Def("")] object instance = null)
	{
		Instance instance2 = _instance_ro(instance);
		List<object> list = new List<object>();
		list.Add(PyDict.Of("label", I18nCore.Tr("大锅饭（所有版本共用）"), "value", ""));
		List<object> list2 = list;
		foreach (string item in instance2.InstalledIds())
		{
			object a = VersionSettings.Load(instance2, item)["isolation"];
			if (Py.Eq(a, "saves") || Py.Eq(a, "all"))
			{
				list2.Add(PyDict.Of("label", item + " · " + I18nCore.Tr("独立存档"), "value", item));
			}
		}
		return list2;
	}

	public object open_mods_folder(object instance, [Def("")] object version = null)
	{
		string text = _mods_folder(_instance(instance), version);
		Utils.EnsureDir(text);
		Crash.ShellOpen(text);
		return text;
	}

	public object open_global_mods()
	{
		string path = GlobalMods.Root();
		Utils.EnsureDir(path);
		Crash.ShellOpen(path);
		return null;
	}

	public object get_installed_modpacks(object instance)
	{
		if (_instance_ro(instance).Meta()["modpack"] is PyDict pyDict && Py.Truthy(pyDict["name"]))
		{
			object o = pyDict["name"];
			if (Py.Truthy(pyDict["version"]))
			{
				o = Py.Str(o) + " " + Py.Str(pyDict["version"]);
			}
			return new List<object> { Py.Str(o) };
		}
		return new List<object>();
	}

	public object delete_modpack(object instance, [Def("")] object filename = null, [Def(false)] object purge_instance = null)
	{
		Instance instance2 = _instance(instance);
		if (!(instance2.Meta()["modpack"] is PyDict pyDict) || !Py.Truthy(pyDict["name"]))
		{
			throw new InstanceError(I18nCore.Tr("该实例没有已安装整合包"));
		}
		if (Py.Truthy(purge_instance))
		{
			instance2.Delete();
		}
		else
		{
			instance2.SetMeta("modpack", null);
		}
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object cleaner_preview()
	{
		return Cleaner.Preview();
	}

	public object cleaner_apply(object kinds = null)
	{
		return Cleaner.Apply(kinds);
	}

	// R36-F5:清理“应用数据”——启动器自身目录下的缓存/日志/临时文件。
	// 默认 scope=all_but_games(缓存+日志+临时);红线:只在 Utils.ROOT 之下,且绝不触碰游戏目录与存档。
	public object app_data_info()
	{
		long num = 0L;
		long num2 = 0L;
		foreach (string text in _app_data_targets("all_but_games"))
		{
			(long, long) tuple = _tree_size(text);
			num += tuple.Item1;
			num2 += tuple.Item2;
		}
		return PyDict.Of("root", Utils.ROOT, "instances_dir", Config.CONFIG.instances_dir, "cache_dir", Config.CONFIG.cache_dir, "count", num, "bytes", num2);
	}

	public object clean_app_data([Def("all_but_games")] object scope = null)
	{
		string text = Py.Strip(Py.Lower(Py.S(scope)));
		if (text.Length == 0)
		{
			text = "all_but_games";
		}
		long num = 0L;
		long num2 = 0L;
		foreach (string text2 in _app_data_targets(text))
		{
			(long, long) tuple = _tree_size(text2);
			if (_remove_app_data(text2))
			{
				num += tuple.Item1;
				num2 += tuple.Item2;
			}
		}
		Emit("ui_changed", new PyDict());
		return PyDict.Of("scope", text, "removed", num, "bytes", num2);
	}

	// 可安全清理的应用数据目录集合(scope: cache / logs / temp / all_but_games)。
	// 双重红线:目标必须在 Utils.ROOT 之下;且不得等于/位于 instances_dir 之内(游戏目录与存档永不清理)。
	private List<string> _app_data_targets(string scope)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		foreach (string item in scope.Split(','))
		{
			string text = Py.Strip(item);
			if (text.Length != 0)
			{
				hashSet.Add(text);
			}
		}
		bool flag = hashSet.Contains("all_but_games");
		List<string> list = new List<string>();
		if (flag || hashSet.Contains("cache"))
		{
			list.Add(Config.CONFIG.cache_dir);
		}
		if (flag || hashSet.Contains("logs"))
		{
			list.Add(PPath.Join(Utils.ROOT, "logs"));
		}
		if (flag || hashSet.Contains("temp"))
		{
			list.Add(PPath.Join(Utils.ROOT, "tmp"));
			list.Add(PPath.Join(Utils.ROOT, "temp"));
		}
		string root = PPath.Abs(Utils.ROOT).TrimEnd('\\', '/');
		string games = PPath.Abs(Config.CONFIG.instances_dir).TrimEnd('\\', '/');
		List<string> list2 = new List<string>();
		foreach (string item in list)
		{
			string text = PPath.Abs(item).TrimEnd('\\', '/');
			if (text.Length == 0 || !text.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (text == games || text.StartsWith(games + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (!list2.Contains(item))
			{
				list2.Add(item);
			}
		}
		return list2;
	}

	private static (long, long) _tree_size(string path)
	{
		long num = 0L;
		long num2 = 0L;
		if (LocalFs.IsDir(path))
		{
			foreach (string item in LocalFs.RglobFiles(path))
			{
				try
				{
					num++;
					num2 += new FileInfo(PPath.Abs(item)).Length;
				}
				catch (Exception)
				{
				}
			}
		}
		else if (LocalFs.IsFile(path))
		{
			try
			{
				num++;
				num2 += new FileInfo(PPath.Abs(path)).Length;
			}
			catch (Exception)
			{
			}
		}
		return (num, num2);
	}

	private static bool _remove_app_data(string path)
	{
		try
		{
			if (LocalFs.IsDir(path))
			{
				Utils.RemoveTree(path);
				return true;
			}
			if (LocalFs.IsFile(path))
			{
				File.Delete(PPath.Abs(path));
				return true;
			}
		}
		catch (Exception)
		{
		}
		return false;
	}

	public object ensure_thumb(object url)
	{
		return Thumbnails.EnsureThumb(url);
	}

	public object create_desktop_shortcut(object instance, object version, [Def("")] object username = null, [Def("")] object account = null, [Def("")] object name = null)
	{
		return Shortcut.CreateLaunchShortcut(instance, version, username, account, name);
	}

	public object export_modpack(object instance, [Def("")] object dest = null)
	{
		return StartTask("导出整合包 " + Py.Str(instance), delegate(TaskContext ctx)
		{
			Instance instance2 = _instance_ro(instance);
			string dest2 = (Py.Truthy(dest) ? Py.Str(dest) : PPath.Join(Utils.ROOT, "exports", instance2.name + ".mrpack"));
			DownloadManager dm = _dm(ctx);
			return ExportPack.ExportMrpack(instance2, dest2, dm, delegate(string m, long a, long b)
			{
				ctx.Progress(a, b, m);
			});
		});
	}

	public object install_modpack(object name, [Def("Modrinth")] object source = null, object extra = null)
	{
		string title = "安装整合包 " + new PPath(Py.Str(name)).Name;
		PyDict ex = Py.DictOr(Py.Or(extra, new PyDict()));
		return StartTask(title, (TaskContext ctx) => _install_modpack_impl(ctx, name, source, ex));
	}

	private object _install_modpack_impl(TaskContext ctx, object name, object source, PyDict extra)
	{
		string? member = extra["client_member"] as string;
		Instance instance = string.IsNullOrEmpty(member) ? _instance(extra["instance"]) : new Instance();
		DownloadManager downloadManager = _dm(ctx);
		object o = Py.Or(extra["path"], name);
		Action<string, long, long> on_progress = downloadManager.on_progress;
		string text = Py.Lower(Py.S(source));
		if (string.IsNullOrEmpty(member)) ctx.Log(I18nCore.Tr("整合包安装引擎：按声明的 Forge/Fabric 版本直装（不依赖残缺的 Maven 列表）"));
		PyDict pyDict;
		if (text.StartsWith("本地", StringComparison.Ordinal) || LocalFs.IsFile(Py.Str(o)))
		{
			string text2 = PPath.Norm(Py.Str(o));
			ctx.Log("从本地文件安装: " + text2);
			if (string.IsNullOrEmpty(member)) ctx.Log("实例: " + instance.name + "  路径: " + instance.path);
			pyDict = Modpack.InstallAuto(downloadManager, text2, instance, on_progress, downloadManager.cancel,
				version_name: string.IsNullOrEmpty(member) ? null : name, clientMember: member);
			if (Py.Eq(pyDict["source"], "full-client")) return FullClientArchive.Summary(pyDict);
		}
		else if (extra["url"] is string link && !string.IsNullOrWhiteSpace(link))
		{
			pyDict = ModpackLink.Install(downloadManager, link, instance, on_progress, downloadManager.cancel);
		}
		else
		{
			pyDict = _install_modpack_online(ctx, downloadManager, instance, name, source, extra, text);
		}
		ctx.Log("整合包安装完成: " + Py.Str(Py.Or(pyDict?["name"], name)));
		return null;
	}

	// Only accept an installed profile identifier, never a client-supplied directory.
	private static string ExistingModProfile(Instance inst, object version)
	{
		string id = Py.S(version);
		if (id.Length != 0 && !inst.InstalledIds().Contains(id))
			throw new InstanceError(Py.Fmt("版本 {0} 不存在。", id));
		return id;
	}

	public object check_mod_updates(object instance, [Def("")] object version = null)
	{
		Instance inst = _instance_existing(instance);
		string id = ExistingModProfile(inst, version);
		if (id.Length == 0) return ModUpdate.CheckUpdates(inst);
		var target = CatalogProfile.ModTarget(inst, id);
		return ModUpdate.CheckUpdates(inst, mods_path: _mods_folder(inst, id),
			mc_version: target.GameVersion, loader: target.Loader, selectedProfile: true);
	}

	public object start_mod_updates(object instance)
	{
		return StartTask("检查模组更新 " + Py.Str(instance), delegate(TaskContext ctx)
		{
			Instance instance2 = _instance(instance);
			DownloadManager dm = _dm(ctx);
			List<object> list = ModUpdate.CheckUpdates(instance2, dm);
			if (list.Count == 0)
			{
				return I18nCore.Tr("没有可更新的模组");
			}
			for (int i = 0; i < list.Count; i++)
			{
				PyDict pyDict = (PyDict)list[i];
				ModUpdate.ApplyUpdate(instance2, pyDict, dm);
				ctx.Progress(i + 1, list.Count, Py.Str(Py.Or(pyDict["name"], "")));
			}
			return Py.Fmt(I18nCore.Tr("已更新 {0} 个模组"), (long)list.Count);
		});
	}

	public object apply_mod_update(object instance, object row, [Def("")] object version = null)
	{
		Instance instance2 = _instance_existing(instance);
		string id = ExistingModProfile(instance2, version);
		if (!(row is PyDict row2))
		{
			throw new AttributeError("'" + Py.TypeName(row) + "' object has no attribute 'get'");
		}
		string result = ModUpdate.ApplyUpdate(instance2, row2, mods_path: _mods_folder(instance2, id));
		Emit("ui_changed", new PyDict());
		return result;
	}

	private static object Gx(object o, string k)
	{
		return Mods.Gt(o, k);
	}

	private PyDict _lookup_pack(object name, object source)
	{
		string text = Py.Strip(Py.Lower(Py.S(name)));
		foreach (object item in _pack_cache)
		{
			string text2 = Py.Lower(Py.S(Gx(item, "name")));
			string text3 = Py.Lower(Py.S(Gx(item, "slug")));
			string text4 = Py.Lower(Py.S(Gx(item, "id")));
			if (text.Length > 0 && (text == text2 || text == text3 || text == text4))
			{
				return (PyDict)item;
			}
		}
		string text5 = (Py.Lower(Py.AsStr(source, "lower")).StartsWith("curse", StringComparison.Ordinal) ? "curseforge" : "modrinth");
		object[][] pOPULAR_MODPACKS = Catalog.POPULAR_MODPACKS;
		foreach (object[] obj in pOPULAR_MODPACKS)
		{
			string text6 = (string)obj[0];
			string text7 = (string)obj[1];
			object obj2 = obj[2];
			object obj3 = obj[3];
			if (Py.Lower(text6) == text || Py.Lower(Py.Str(obj2)) == text)
			{
				return PyDict.Of("name", text6, "source", text7, "id", (text7 == "curseforge") ? obj2 : null, "slug", (text7 == "curseforge") ? obj3 : obj2);
			}
		}
		return PyDict.Of("name", name, "source", text5, "slug", name);
	}

	private PyDict _lookup_mod(object name, object source)
	{
		string text = Py.Strip(Py.Lower(Py.S(name)));
		foreach (object item in _mod_cache)
		{
			string text2 = Py.Lower(Py.S(Gx(item, "name")));
			string text3 = Py.Lower(Py.S(Gx(item, "slug")));
			string text4 = Py.Lower(Py.S(Gx(item, "id")));
			if (text.Length > 0 && (text == text2 || text == text3 || text == text4))
			{
				return (PyDict)item;
			}
		}
		object[][] pOPULAR_MODS = Catalog.POPULAR_MODS;
		foreach (object[] obj in pOPULAR_MODS)
		{
			string text5 = (string)obj[0];
			string text6 = (string)obj[1];
			object obj2 = obj[2];
			if (Py.Lower(text5) == text || Py.Lower(Py.Str(obj2)) == text)
			{
				return PyDict.Of("name", text5, "source", text6, "id", (text6 == "curseforge") ? obj2 : null, "slug", (text6 != "curseforge") ? obj2 : null);
			}
		}
		string text7 = (Py.Lower(Py.AsStr(source, "lower")).StartsWith("curse", StringComparison.Ordinal) ? "curseforge" : "modrinth");
		return PyDict.Of("name", name, "source", text7, "slug", name);
	}

	private static string _project_url(PyDict hit, string kind = "mod")
	{
		object o = hit["slug"];
		if (Py.Lower(Py.S(hit["source"])).StartsWith("curse", StringComparison.Ordinal))
		{
			string text = Py.S(hit["website_url"]);
			if (text.Length > 0)
			{
				return text;
			}
			if (!Py.Truthy(o))
			{
				return "";
			}
			string text2 = ((kind == "modpack") ? "modpacks" : "mc-mods");
			return "https://www.curseforge.com/minecraft/" + text2 + "/" + Py.Str(o);
		}
		if (Py.Truthy(o))
		{
			return "https://modrinth.com/" + kind + "/" + Py.Str(o);
		}
		return "";
	}

	private PyDict _modpack_row(PyDict hit, string default_source = "")
	{
		string a = Py.Lower(Py.Str(Py.Or(hit["source"], default_source, "")));
		return PyDict.Of("name", Py.Or(hit["title"], hit["name"], "?"), "author", Py.Or(hit["author"], "?"), "downloads", Py.Int(Py.Or(hit["downloads"], 0L)), "id", hit["id"], "slug", hit["slug"], "source", Py.Or(a, default_source), "description", Py.Or(hit["description"], ""), "icon_url", Py.Or(hit["icon_url"], ""), "project_url", _project_url(hit, "modpack"));
	}

	private static string _catalog_source(object source)
	{
		string text = Py.Lower(Py.Strip(Py.S(source)));
		if ((text != null && text.Length == 0) || text == "全部" || text == "all")
		{
			return "all";
		}
		if (text.StartsWith("curse", StringComparison.Ordinal))
		{
			return "curseforge";
		}
		return "modrinth";
	}

	private static List<object> _gather_hits(List<KeyValuePair<string, Func<List<object>>>> fetchers)
	{
		List<object> list = new List<object>();
		List<Exception> list2 = new List<Exception>();
		foreach (KeyValuePair<string, Func<List<object>>> fetcher in fetchers)
		{
			try
			{
				foreach (object item2 in fetcher.Value() ?? new List<object>())
				{
					if (item2 is PyDict pyDict)
					{
						pyDict.SetDefault("source", fetcher.Key);
						list.Add(pyDict);
					}
				}
			}
			catch (Exception item)
			{
				list2.Add(item);
			}
		}
		if (list2.Count > 0 && list2.Count == fetchers.Count)
		{
			ExceptionDispatchInfo.Capture(list2[0]).Throw();
		}
		return list;
	}

	private PyDict _content_row(PyDict hit, string default_source = "")
	{
		object obj = Py.Or(hit["source"], default_source);
		return PyDict.Of("name", Py.Or(hit["title"], hit["name"], "?"), "author", Py.Or(hit["author"], "?"), "downloads", Py.Int(Py.Or(hit["downloads"], 0L)), "id", hit["id"], "slug", hit["slug"], "source", obj, "description", Py.Or(hit["description"], hit["summary"], ""), "tags", Py.Or(hit["tags"], new List<object>()), "updated", Py.Or(hit["updated"], ""), "icon_url", Py.Or(hit["icon_url"], ""), "project_url", _project_url(hit));
	}

	private static object GvFilter(PyDict extra)
	{
		object obj = Py.Or(extra["game_version"], extra["version"], "");
		if (obj is string text && text.StartsWith("全部", StringComparison.Ordinal))
		{
			obj = "";
		}
		return obj;
	}

	private static PyDict ExtraOr(object extra)
	{
		object obj = Py.Or(extra, new PyDict());
		if (obj is PyDict result)
		{
			return result;
		}
		throw new AttributeError("'" + Py.TypeName(obj) + "' object has no attribute 'get'");
	}

	public object search_modpacks(object query, object source, object extra = null)
	{
		using var serviceLease = Modules.Hold(Modules.Search);
		string requested = _catalog_source(source);
		string src = Modules.SearchSource.SelectSource(requested, "project");
		bool restricted = src != requested;
		PyDict pyDict = ExtraOr(extra);
		string q = Py.Strip(Py.S(query));
		if (q.Length == 0)
		{
			List<object> list = new List<object>();
			HashSet<string> hashSet = new HashSet<string>();
			object[][] pOPULAR_MODPACKS = Catalog.POPULAR_MODPACKS;
			foreach (object[] obj in pOPULAR_MODPACKS)
			{
				string text = (string)obj[0];
				string text2 = (string)obj[1];
				object obj2 = obj[2];
				object obj3 = obj[3];
				bool flag = Py.Eq(obj2, 1238396L);
				if (restricted && src != text2) continue;
				if ((src != "all" && text2 != src && text2 == "modrinth") || (src != "all" && text2 != src && !flag))
				{
					continue;
				}
				PyDict pyDict2 = PyDict.Of("name", text, "author", (text2 == "curseforge") ? "CurseForge" : "Modrinth", "downloads", 0L, "id", (text2 == "curseforge") ? obj2 : null, "slug", (text2 == "curseforge") ? obj3 : obj2, "source", text2, "description", flag ? I18nCore.Tr("Forge 1.20.1 黄铜协奏曲，不是 Create+/CDC") : "");
				string item = Py.Str(pyDict2["source"]) + "\0" + Py.Repr(Py.Or(pyDict2["id"], pyDict2["slug"]));
				if (!hashSet.Contains(item))
				{
					hashSet.Add(item);
					if (flag)
					{
						list.Insert(0, pyDict2);
					}
					else
					{
						list.Add(pyDict2);
					}
				}
			}
			_pack_cache = list;
			return list;
		}
		DownloadManager dm = new DownloadManager(2L);
		string key2 = src == "modrinth" && restricted ? null : Config.CurseforgeKey();
		List<object> list2 = CatalogFiles.CategoryFacets(Py.Or(pyDict["category"], pyDict["type"], ""));
		object obj4 = GvFilter(pyDict);
		object gvArg = (Py.Truthy(obj4) ? obj4 : null);
		List<object> catsArg = ((list2.Count > 0) ? list2 : null);
		List<object> list3;
		try
		{
			list3 = restricted ? new List<object>() : Modpack.SearchModpacksChinese(dm, q, 25L, key2, gvArg, catsArg);
		}
		catch (Exception)
		{
			list3 = new List<object>();
		}
		if (list3.Count > 0 && list3.Any((object h) => Py.Truthy(Gx(h, "matched_alias"))))
		{
			return _pack_cache = ((IEnumerable<object>)list3).Select((Func<object, object>)((object h) => _modpack_row((PyDict)h, src))).ToList();
		}
		if (list3.Count == 0)
		{
			List<KeyValuePair<string, Func<List<object>>>> list4 = new List<KeyValuePair<string, Func<List<object>>>>();
			if (src == "all" || src == "modrinth")
			{
				list4.Add(new KeyValuePair<string, Func<List<object>>>("modrinth", () => Modpack.ModrinthSearch(dm, q, 25L, gvArg, catsArg)));
			}
			if (src == "all" || src == "curseforge")
			{
				list4.Add(new KeyValuePair<string, Func<List<object>>>("curseforge", () => Modpack.SearchCfModpacks(dm, q, 25L, key2, gvArg, catsArg)));
			}
			list3 = Mods.RankHits(_gather_hits(list4), q, "modpack");
		}
		else
		{
			list3 = Py.Sorted(list3, (object h) => (long)((!Py.Eq(Py.Or(Gx(h, "source"), src), src)) ? 1 : 0));
		}
		return _pack_cache = ((IEnumerable<object>)list3).Select((Func<object, object>)((object h) => _modpack_row((PyDict)h, src))).ToList();
	}

	private List<object> _popular_mods_offline(string src)
	{
		List<object> list = new List<object>();
		object[][] pOPULAR_MODS = Catalog.POPULAR_MODS;
		foreach (object[] obj in pOPULAR_MODS)
		{
			string text = (string)obj[0];
			string text2 = (string)obj[1];
			object obj2 = obj[2];
			if (!(src != "all") || !(text2 != src))
			{
				list.Add(PyDict.Of("name", text, "author", (text2 == "curseforge") ? "CurseForge" : "Modrinth", "downloads", 0L, "id", (text2 == "curseforge") ? obj2 : null, "slug", (text2 == "curseforge") ? null : obj2, "source", text2));
			}
		}
		_mod_cache = list;
		return list;
	}

	public object search_mods(object query, object source, object extra = null)
	{
		using var serviceLease = Modules.Hold(Modules.Search);
		string requested = _catalog_source(source);
		string src = Modules.SearchSource.SelectSource(requested, "project");
		bool restricted = src != requested;
		string q = Py.Strip(Py.S(query));
		DownloadManager dm = new DownloadManager(2L);
		PyDict pyDict = ExtraOr(extra);
		object obj = GvFilter(pyDict);
		object gvArg = (Py.Truthy(obj) ? obj : null);
		object label = Py.Or(pyDict["category"], pyDict["type"], "");
		List<object> cats = CatalogFiles.CategoryFacets(label);
		List<object> cfCats = CatalogFiles.CfCategoryTokens(label);
		if (!restricted && q.Length > 0)
		{
			List<object> list;
			try
			{
				list = Mods.SearchModsChinese(dm, q, 30L, Config.CurseforgeKey());
			}
			catch (Exception e)
			{
				Utils.log.Warning("中文别名搜索失败，回退英文搜索: %s", Py.ExcStr(e));
				list = new List<object>();
			}
			if (list.Count > 0 && list.Any((object h) => Py.Truthy(Gx(h, "matched_alias"))))
			{
				return _mod_cache = ((IEnumerable<object>)list).Select((Func<object, object>)((object h) => _content_row((PyDict)h, src))).ToList();
			}
		}
		List<KeyValuePair<string, Func<List<object>>>> list2 = new List<KeyValuePair<string, Func<List<object>>>>();
		if (src == "all" || src == "modrinth")
		{
			list2.Add(new KeyValuePair<string, Func<List<object>>>("modrinth", () => Mods.SearchMods(dm, q, 30L, gvArg, cats)));
		}
		if (src == "all" || src == "curseforge")
		{
			list2.Add(new KeyValuePair<string, Func<List<object>>>("curseforge", () => Mods.SearchCurseforge(dm, (q.Length > 0) ? q : null, 30L, Config.CurseforgeKey(), 6L, null, gvArg, (cfCats.Count > 0) ? cfCats : null)));
		}
		List<object> list3;
		try
		{
			list3 = _gather_hits(list2);
		}
		catch (Exception)
		{
			if (q.Length > 0)
			{
				throw;
			}
			list3 = new List<object>();
		}
		if (q.Length == 0 && list3.Count == 0)
		{
			return _popular_mods_offline(src);
		}
		return _mod_cache = ((IEnumerable<object>)Mods.RankHits(list3, q)).Select((Func<object, object>)((object h) => _content_row((PyDict)h, src))).ToList();
	}

	private List<object> _search_content(string kind, object query, object source, object extra)
	{
		using var serviceLease = Modules.Hold(Modules.Search);
		PyDict spec = Mods.CONTENT_KINDS[kind];
		string text = Modules.SearchSource.SelectSource(Py.Lower(Py.S(source)), kind);
		PyDict pyDict = ExtraOr(extra);
		int num = (((text != null && text.Length == 0) || text == "全部" || text == "all" || text == "modrinth") ? 1 : 0);
		bool flag = (byte)num != 0;
		int num2 = (((text != null && text.Length == 0) || text == "全部" || text == "all" || text.StartsWith("curse", StringComparison.Ordinal)) ? 1 : 0);
		bool flag2 = (byte)num2 != 0;
		if (text.StartsWith("modrinth", StringComparison.Ordinal))
		{
			flag2 = false;
		}
		if (text.StartsWith("curse", StringComparison.Ordinal))
		{
			flag = false;
		}
		DownloadManager dm = new DownloadManager(2L);
		List<object> list = new List<object>();
		string q = Py.Strip(Py.S(query));
		object obj = GvFilter(pyDict);
		object gvArg = (Py.Truthy(obj) ? obj : null);
		object label = Py.Or(pyDict["category"], pyDict["type"], "");
		List<object> cats = CatalogFiles.CategoryFacets(label);
		List<object> cfCats = CatalogFiles.CfCategoryTokens(label);
		List<KeyValuePair<string, Func<List<object>>>> list2 = new List<KeyValuePair<string, Func<List<object>>>>();
		if (flag)
		{
			list2.Add(new KeyValuePair<string, Func<List<object>>>("modrinth", () => Mods.SearchModrinthProjects(dm, q, (string)spec["mr"], 30L, gvArg, cats)));
		}
		if (flag2)
		{
			list2.Add(new KeyValuePair<string, Func<List<object>>>("curseforge", () => Mods.SearchCurseforge(dm, (q.Length > 0) ? q : null, 30L, Config.CurseforgeKey(), (long)spec["cf"], null, gvArg, (cfCats.Count > 0) ? cfCats : null)));
		}
		foreach (PyDict item in Mods.RankHits(_gather_hits(list2), q, kind))
		{
			PyDict pyDict3 = _content_row(item, Py.S(Py.Or(item["source"], "")));
			if (Py.Eq(item["source"], "curseforge"))
			{
				pyDict3["description"] = Py.Or(item["summary"], pyDict3["description"]);
			}
			list.Add(pyDict3);
		}
		return list;
	}

	public object search_shaders(object query, object source, object extra = null)
	{
		return _search_content("shader", query, source, extra);
	}

	public object search_resourcepacks(object query, object source, object extra = null)
	{
		return _search_content("resourcepack", query, source, extra);
	}

	public object search_datapacks(object query, object source, object extra = null)
	{
		return _search_content("datapack", query, source, extra);
	}

	public object list_catalog_files(object extra = null)
	{
		return CatalogFiles.ListProjectFiles(new DownloadManager(2L), Py.DictCtor(Py.Or(extra, new PyDict())));
	}

	public object search_worlds(object query, [Def("CurseForge")] object source = null, object extra = null)
	{
		PyDict pyDict = Py.DictCtor(Py.Or(extra, new PyDict()));
		pyDict.SetDefault("source", source);
		return Worlds.SearchWorlds(new DownloadManager(2L), query, pyDict);
	}

	private static string TitleName(object name)
	{
		return new PPath(Py.Str(name)).Name;
	}

	public object install_mod(object name, [Def("default")] object instance = null, object extra = null)
	{
		object ex = Py.Or(extra, new PyDict());
		return StartTask("安装模组 " + TitleName(name), (TaskContext ctx) => _install_mod_impl(ctx, name, instance, ex));
	}

	public object install_shader(object name, [Def("default")] object instance = null, object extra = null)
	{
		object ex = Py.Or(extra, new PyDict());
		return StartTask("安装光影 " + TitleName(name), (TaskContext ctx) => _install_content_impl(ctx, "shader", name, instance, ex));
	}

	public object install_resourcepack(object name, [Def("default")] object instance = null, object extra = null)
	{
		object ex = Py.Or(extra, new PyDict());
		return StartTask("安装资源包 " + TitleName(name), (TaskContext ctx) => _install_content_impl(ctx, "resourcepack", name, instance, ex));
	}

	public object install_datapack(object name, [Def("default")] object instance = null, object extra = null)
	{
		object ex = Py.Or(extra, new PyDict());
		return StartTask("安装数据包 " + TitleName(name), (TaskContext ctx) => _install_content_impl(ctx, "datapack", name, instance, ex));
	}

	public object install_world(object name, [Def("default")] object instance = null, object extra = null)
	{
		object ex = Py.Or(extra, new PyDict());
		return StartTask("安装世界 " + TitleName(name), (TaskContext ctx) => _install_world_impl(ctx, name, instance, ex));
	}

	private string _install_mod_impl(TaskContext ctx, object name, object instance, object extra0)
	{
		PyDict pyDict = ExtraOr(extra0);
		object requested = Py.Or(instance, pyDict["instance"]);
		Instance instance2 = Py.Truthy(pyDict["version"]) ? _instance_existing(requested) : _instance(requested);
		string profile = ExistingModProfile(instance2, pyDict["version"]);
		DownloadManager downloadManager = _dm(ctx);
		Action<string, long, long> on_progress = downloadManager.on_progress;
		string text = Py.Lower(Py.S(pyDict["source"]));
		object version_id = pyDict["version_id"];
		object obj = pyDict["file_id"];
		var target = CatalogProfile.ModTarget(instance2, pyDict["version"]);
		object mc_version = Py.Or(Py.Or(pyDict["game_version"], pyDict["mc_version"]), target.GameVersion);
		List<object> list = new List<object>();
		string modsDir = ResolveModsDirForInstall(instance2, profile);
		if (Py.Truthy(modsDir))
		{
			ctx.Log(I18nCore.Tr("安装目标: ") + modsDir);
		}
		if (Py.Truthy(pyDict["path"]) || Py.Truthy(pyDict["url"]))
		{
			object o = Py.Or(pyDict["path"], pyDict["url"]);
			ctx.Log("安装模组: " + Py.Str(o));
			Mods.InstallModFromSource(downloadManager, Py.Str(o), instance2, mc_version, target.Loader, on_progress, version_id, modsDir);
		}
		else if (text.StartsWith("curse", StringComparison.Ordinal) && Py.Truthy(pyDict["id"]))
		{
			ctx.Log("从 CurseForge 安装模组 id=" + Py.Str(pyDict["id"]));
			list = Py.ListOr(Py.Or(Py.DictOr(Py.Or(Mods.InstallCurseforgeMod(downloadManager, pyDict.Req("id"), instance2, mc_version, target.Loader, null, on_progress, obj, modsDir), new PyDict()))["dependencies"], new List<object>()));
		}
		else
		{
			PyDict pyDict2 = (Py.Truthy(pyDict["slug"]) ? pyDict : _lookup_mod(Py.Str(name), Py.Or(pyDict["source"], "Modrinth")));
			if (Py.Truthy(pyDict2["id"]) && Py.Lower(Py.Str(Py.Or(pyDict2["source"], text))).StartsWith("curse", StringComparison.Ordinal))
			{
				ctx.Log("从 CurseForge 安装模组 id=" + Py.Str(pyDict2["id"]));
				list = Py.ListOr(Py.Or(Py.DictOr(Py.Or(Mods.InstallCurseforgeMod(downloadManager, pyDict2.Req("id"), instance2, mc_version, target.Loader, null, on_progress, Py.Or(obj, pyDict["version_id"]), modsDir), new PyDict()))["dependencies"], new List<object>()));
			}
			else
			{
				object o2 = Py.Or(pyDict2["slug"], name);
				ctx.Log("从 Modrinth 安装模组 " + Py.Str(o2));
				Mods.InstallModFromSource(downloadManager, Py.Str(o2), instance2, mc_version, target.Loader, on_progress, version_id, modsDir);
			}
		}
		if (list.Count > 0)
		{
			ctx.Log(I18nCore.Tr("已随装前置：") + string.Join("、", list.Select(Py.Str)));
		}
		ctx.Log(I18nCore.Tr("模组安装完成"));
		return null;
	}

	private string _install_content_impl(TaskContext ctx, string kind, object name, object instance, object extra0)
	{
		PyDict pyDict = Py.DictCtor(Py.Or(extra0, new PyDict()));
		pyDict.SetDefault("name", name);
		pyDict.SetDefault("slug", Py.Or(pyDict["slug"], name));
		object requested = Py.Or(instance, pyDict["instance"]);
		Instance instance2 = Py.Truthy(pyDict["version"]) ? _instance_existing(requested) : _instance(requested);
		string profile = ExistingModProfile(instance2, pyDict["version"]);
		PyDict pyDict2 = Mods.CONTENT_KINDS[kind];
		DownloadManager downloadManager = _dm(ctx);
		// 版本开启隔离时，资源包/光影/数据包要装到 versions\<版本>\ 对应目录（与 --gameDir 一致）
		string version = profile;
		ctx.Log("安装到 " + Mods.ContentDir(instance2, (string)pyDict2["subdir"], version));
		List<object> source = Py.ListOr(Py.Or(Py.DictOr(Py.Or(Mods.InstallContentFromSource(downloadManager, instance2, (string)pyDict2["subdir"], pyDict, downloadManager.on_progress, version), new PyDict()))["files"], new List<object>()));
		string text = string.Join(", ", source.Select(Py.Str));
		ctx.Log("完成: " + ((text.Length > 0) ? text : Py.Str(name)));
		string save = Py.S(pyDict.Get("save"));
		if (kind == "datapack" && save.Length > 0)
		{
			foreach (object file in source)
			{
				ctx.Token.ThrowIfCancellationRequested();
				try
				{
					string path = Saves.InstallDatapackIntoSave(instance2, file, save, version);
					ctx.Log(I18nCore.Tr("已装进存档 ") + save + ": " + path);
				}
				catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SaveError)
				{
					// The downloaded package remains installed; disclose the failed optional world copy.
					string message = Py.Fmt(I18nCore.Tr("数据包已下载，但未装进存档 {0}: {1}"), save, ex.Message);
					ctx.Log(message);
					return message;
				}
			}
		}
		else if (kind == "datapack")
		{
			ctx.Log(I18nCore.Tr("数据包已放到实例 datapacks 目录，请复制到对应存档的 datapacks 文件夹后进入世界。"));
		}
		return null;
	}

	private string _install_world_impl(TaskContext ctx, object name, object instance, object extra0)
	{
		PyDict pyDict = Py.DictCtor(Py.Or(extra0, new PyDict()));
		pyDict.SetDefault("name", name);
		Instance instance2 = _instance(Py.Or(instance, pyDict["instance"]));
		DownloadManager downloadManager = _dm(ctx);
		string version_id = Py.S(pyDict["version"]);
		ctx.Log("安装世界到 " + Worlds.SavesRoot(instance2, version_id));
		List<object> source = Py.ListOr(Py.Or(Py.DictOr(Py.Or(Worlds.InstallWorld(downloadManager, pyDict, instance2, downloadManager.on_progress, version_id), new PyDict()))["files"], new List<object>()));
		string text = string.Join(", ", source.Select(Py.Str));
		ctx.Log("完成: " + ((text.Length > 0) ? text : Py.Str(name)));
		return Py.Fmt(I18nCore.Tr("已安装世界 {0}"), (text.Length > 0) ? text : Py.Str(name));
	}

	private PyDict _install_modpack_online(TaskContext ctx, DownloadManager dm, Instance inst, object name, object source, PyDict extra, string srcL)
	{
		Action<string, long, long> on_progress = dm.on_progress;
		if (srcL.StartsWith("curse", StringComparison.Ordinal))
		{
			PyDict pyDict = ((Py.Truthy(extra["id"]) || Py.Truthy(extra["slug"])) ? extra : _lookup_pack(name, source));
			object obj = pyDict["id"];
			object obj2 = pyDict["slug"];
			if (!Py.Truthy(obj) && !Py.Truthy(obj2))
			{
				throw new RuntimeError(Py.Fmt(I18nCore.Tr("无法解析整合包: {0}"), name));
			}
			ctx.Log("从 CurseForge 安装 " + Py.Str(Py.Or(pyDict["name"], name)) + " (id=" + Py.Str(obj) + " slug=" + Py.Str(obj2) + ")");
			ctx.Log("实例: " + inst.name + "  路径: " + inst.path);
			if (Py.Str(obj) == Py.Str(1238396L) || Py.S(obj2) == "create-the-brass-concerto")
			{
				ctx.Log(I18nCore.Tr("目标包：机械动力：黄铜协奏曲（CBC），Minecraft 1.20.1 Forge。这不是 Create+ / CDC。"));
			}
			else if (Py.Str(obj) == Py.Str(1059094L) || Py.S(obj2) == "create-delight-remake")
			{
				ctx.Log(I18nCore.Tr("目标包：机械动力：齿轮盛宴（CDC），Minecraft 1.20.1 Forge。"));
			}
			if (Py.DictOr(Py.Or(inst.Meta(), new PyDict()))["modpack"] is PyDict pyDict2 && Py.Truthy(pyDict2["name"]))
			{
				ctx.Log("注意：实例 " + inst.name + " 当前已是 " + Py.Str(pyDict2["name"]) + " " + Py.Str(Py.Or(pyDict2["version"], "")) + " / " + Py.Str(Py.Or(pyDict2["mc_version"], "")) + "。覆盖安装会混入旧模组，建议先新建实例再装。");
			}
			return Modpack.InstallCfModpack(dm, obj, inst, Config.CurseforgeKey(), on_progress, dm.cancel, obj2, Py.Or(extra["file_id"], extra["version_id"]));
		}
		PyDict pyDict3 = (Py.Truthy(extra["slug"]) ? extra : _lookup_pack(name, source));
		object obj3 = Py.Or(pyDict3["slug"], name);
		ctx.Log("从 Modrinth 安装 " + Py.Str(Py.Or(pyDict3["name"], obj3)) + " (" + Py.Str(obj3) + ")");
		ctx.Log("实例: " + inst.name + "  路径: " + inst.path);
		return Modpack.InstallMrpackBySlug(dm, obj3, inst, on_progress, dm.cancel, force: false, null, extra["version_id"]);
	}

	public BackendApi(EventBus bus)
	{
		_bus = bus ?? new EventBus();
		InitAccounts();
		EnsureDefaultInstance();
		// 启动后在后台预热微软登录域名（系统代理探测 + DNS + TLS），点「微软登录」时验证码能更快出来
		ThreadPool.QueueUserWorkItem(delegate
		{
			Thread.Sleep(1500);
			AuthHttp.Warmup("https://login.live.com/");
		});
	}

	private void InitAccounts()
	{
		accounts = new AccountManager();
	}

	private void EnsureDefaultInstance()
	{
		// R36-F2:ListInstances() 恒含根实例,这里不再需要“空列表就建一个实例”的兜底。
		// 保留为空,避免启动时凭空创建目录(修“删掉后被重建”的启动侧入口)。
	}

	private void TerracottaStop()
	{
		Terracotta.Stop();
	}

	public void invalidate_instances()
	{
		_inst_cache = null;
	}

	public void Emit(string @event, PyDict data)
	{
		switch (@event)
		{
		case "ui_changed":
		case "finished":
		case "instance_changed":
			_inst_cache = null;
			break;
		}
		if (@event == "crash")
		{
			object obj = (data ?? new PyDict()).Get("task_id");
			if (Py.Truthy(obj))
			{
				lock (_crashes)
				{
					_crashes[Py.HashKey(obj)] = data ?? new PyDict();
					if (_crashes.Count > 40)
					{
						foreach (string item in _crashes.Keys.Take(_crashes.Count - 20).ToList())
						{
							_crashes.Remove(item);
						}
					}
				}
			}
			_bus.Emit("crash", data);
		}
		else if (@event == "finished")
		{
			object obj2 = data.Get("task_id");
			string tid = ((obj2 == null) ? null : Py.HashKey(obj2));
			lock (_resultsLock)
			{
				int num = _task_results.FindIndex((KeyValuePair<string, (bool ok, string msg)> kv) => kv.Key == tid);
				(bool, string) value = (Py.Truthy(data.Get("success")), Py.S(data.Get("message")));
				if (num >= 0)
				{
					_task_results[num] = new KeyValuePair<string, (bool, string)>(tid, value);
				}
				else
				{
					_task_results.Add(new KeyValuePair<string, (bool, string)>(tid, value));
				}
				if (_task_results.Count > 80)
				{
					_task_results.RemoveRange(0, _task_results.Count - 40);
				}
			}
			int count;
			lock (_lock)
			{
				if (tid != null)
				{
					_workers.Remove(tid);
					_launchTasks.Remove(tid);
				}
				count = _workers.Count;
			}
			_bus.Emit("finished", data);
			_bus.Emit("task_count_changed", PyDict.Of("count", (long)count));
			if (Py.Truthy(data.Get("success")))
			{
				_bus.Emit("ui_changed", new PyDict());
			}
		}
		else
		{
			_bus.Emit(@event, data);
		}
	}

	public string StartTask(object title, Func<TaskContext, object> fn) => StartTask(title, fn, false);

	private string StartTask(object title, Func<TaskContext, object> fn, bool launch)
	{
		string text = $"task-{Interlocked.Increment(ref _counter)}";
		BackendWorker backendWorker = new BackendWorker(text, fn, Emit);
		int count;
		lock (_lock)
		{
			_workers[text] = backendWorker;
			if (launch) _launchTasks.Add(text);
			_titles[text] = title;
			count = _workers.Count;
		}
		Emit("task_added", PyDict.Of("task_id", text, "title", title));
		Emit("task_count_changed", PyDict.Of("count", (long)count));
		backendWorker.Start();
		return text;
	}

	public string start_task(object title, object fn, [VarArgs] List<object> args = null, [VarKw] PyDict kwargs = null)
	{
		Func<TaskContext, object> fn2 = (fn as Func<TaskContext, object>) ?? ((Func<TaskContext, object>)delegate
		{
			throw Py.NotCallable(fn);
		});
		return StartTask(title, fn2);
	}

	private static string TaskKey(object task_id)
	{
		if (task_id is PyDict || task_id is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(task_id) + "'");
		}
		if (task_id != null)
		{
			return Py.HashKey(task_id);
		}
		return null;
	}

	public object cancel_task(object task_id)
	{
		string text = TaskKey(task_id);
		BackendWorker value = null;
		lock (_lock)
		{
			if (text != null)
			{
				_workers.TryGetValue(text, out value);
			}
		}
		value?.cancel();
		StopGameTask(text);
		return null;
	}

	private void StopGameTask(string taskId)
	{
		if (taskId == null) return;
		Process process;
		lock (_game_lock) _gameProcesses.TryGetValue(taskId, out process);
		if (process == null) return;
		try { if (!process.HasExited) process.Kill(); }
		catch (Exception) { }
	}

	public object task_title(object task_id)
	{
		string text = TaskKey(task_id);
		lock (_lock)
		{
			if (text != null && _titles.TryGetValue(text, out object value))
			{
				return value;
			}
		}
		return task_id;
	}

	public PyDict shutdown([Def(800L)] object timeout_ms = null)
	{
		long val = Py.Int(timeout_ms);
		double num = Py.Monotonic() + (double)Math.Max(0L, val) / 1000.0;
		List<KeyValuePair<string, BackendWorker>> list;
		lock (_lock)
		{
			list = _workers.Where((KeyValuePair<string, BackendWorker> kv) => !_launchTasks.Contains(kv.Key)).ToList();
		}
		foreach (KeyValuePair<string, BackendWorker> item in list)
		{
			item.Value.cancel();
		}
		foreach (KeyValuePair<string, BackendWorker> item2 in list)
		{
			double num2 = num - Py.Monotonic();
			if (num2 <= 0.0)
			{
				break;
			}
			item2.Value.Join(num2);
		}
		try
		{
			TerracottaStop();
		}
		catch (Exception)
		{
		}
		try
		{
			TipCL.Core.Plugins.PluginManager.Instance?.Shutdown(TimeSpan.FromMilliseconds(Math.Max(300.0, Math.Min(3000.0, (num - Py.Monotonic()) * 1000.0 + 1500.0))));
		}
		catch (Exception)
		{
		}
		List<object> list2 = new List<object>();
		foreach (KeyValuePair<string, BackendWorker> item3 in list)
		{
			if (item3.Value.IsAlive)
			{
				list2.Add(item3.Key);
			}
		}
		return PyDict.Of("pending", list2);
	}

	public object get_crash([Def("")] object task_id = null)
	{
		lock (_crashes)
		{
			if (Py.Truthy(task_id))
			{
				string key = TaskKey(task_id);
				return _crashes.Get(key) ?? new PyDict();
			}
			if (_crashes.Count > 0)
			{
				return _crashes[_crashes.Keys[_crashes.Count - 1]];
			}
		}
		return new PyDict();
	}

	public PyDict wait_task(object task_id, [Def(1800L)] object timeout = null, object cancelled = null)
	{
		double num = Py.Time();
		string key = TaskKey(task_id);
		while (true)
		{
			lock (_resultsLock)
			{
				int num2 = _task_results.FindIndex((KeyValuePair<string, (bool ok, string msg)> kv) => kv.Key == key);
				if (num2 >= 0)
				{
					var (flag, text) = _task_results[num2].Value;
					return PyDict.Of("ok", flag, "message", text, "task_id", task_id);
				}
			}
			if (Py.Truthy(cancelled) && ((cancelled as Func<bool>) ?? throw Py.NotCallable(cancelled))())
			{
				cancel_task(task_id);
				return PyDict.Of("ok", false, "message", I18nCore.Tr("已停止"), "task_id", task_id);
			}
			if (!Py.IsNum(timeout) && !(timeout is bool))
			{
				throw new TypeError("'>' not supported between instances of 'float' and '" + Py.TypeName(timeout) + "'");
			}
			if (Py.Time() - num > Py.Float(timeout))
			{
				break;
			}
			Thread.Sleep(300);
		}
		return PyDict.Of("ok", false, "message", I18nCore.Tr("等待任务超时"), "task_id", task_id, "timeout", true);
	}

	public PyDict list_tasks()
	{
		List<object> list = new List<object>();
		lock (_lock)
		{
			foreach (string item in _workers.Keys.ToList())
			{
				list.Add(PyDict.Of("task_id", item, "title", _titles.TryGetValue(item, out object value) ? value : item));
			}
		}
		List<object> list2 = new List<object>();
		lock (_resultsLock)
		{
			foreach (KeyValuePair<string, (bool, string)> task_result in _task_results)
			{
				list2.Add(PyDict.Of("task_id", task_result.Key, "success", task_result.Value.Item1, "message", task_result.Value.Item2 ?? ""));
			}
		}
		return PyDict.Of("running", list, "finished", list2);
	}

	public static bool is_download_title(object title)
	{
		string t = Py.S(title);
		return !_INTERACTIVE_TITLES.Any((string k) => t.StartsWith(k, StringComparison.Ordinal) || t.StartsWith(I18nCore.Tr(k), StringComparison.Ordinal));
	}

	internal static string _secret_hint(object value)
	{
		string text = Py.Strip(Py.S(value));
		if (text.Length < 12)
		{
			if (text.Length <= 0)
			{
				return "";
			}
			return "••••";
		}
		return "••••" + text.Substring(text.Length - 4);
	}

	internal static bool _is_builtin_secret(string key, string value)
	{
		if (key == "curseforge_api_key")
		{
			return value == Config.BuiltinCurseforgeKey();
		}
		if (key == "ai_api_key")
		{
			if (!string.IsNullOrEmpty(Defaults.DEFAULT_API_KEY))
			{
				return value == Defaults.DEFAULT_API_KEY;
			}
			return false;
		}
		return false;
	}

	internal static string _norm_theme_color(object value)
	{
		string text = Py.Strip(Py.S(value));
		if (text.Length == 9 && text.StartsWith("#") && text.Substring(1, 2).ToUpperInvariant() == "FF")
		{
			text = "#" + text.Substring(3);
		}
		if (text.Length != 7 || !text.StartsWith("#"))
		{
			return "";
		}
		if (!PyHexOk(text.Substring(1)))
		{
			return "";
		}
		return text.ToUpperInvariant();
	}

	private static bool PyHexOk(string s)
	{
		string text = Py.Strip(s);
		if (text.StartsWith("+") || text.StartsWith("-"))
		{
			text = text.Substring(1);
		}
		if (text.StartsWith("0x") || text.StartsWith("0X"))
		{
			text = text.Substring(2).TrimStart('_');
		}
		if (text.Length == 0 || text.StartsWith("_") || text.EndsWith("_") || text.Contains("__"))
		{
			return false;
		}
		string text2 = text;
		foreach (char c in text2)
		{
			if (c != '_' && !Uri.IsHexDigit(c))
			{
				return false;
			}
		}
		return true;
	}

	internal static string _norm_bg_preset(object value)
	{
		string text = Py.Strip(Py.S(value)).ToLowerInvariant();
		switch (text)
		{
		default:
			return "default";
		case "default":
		case "eye":
		case "warm":
		case "mist":
			return text;
		}
	}

	internal static long _clamp_int(object value, long lo, long hi, long fallback)
	{
		long val;
		try
		{
			if (value is double num && !double.IsNaN(num) && !double.IsInfinity(num) && (num > 9.223372036854776E+18 || num < -9.223372036854776E+18))
			{
				return (num > 0.0) ? Math.Max(lo, hi) : lo;
			}
			if (value is BigInteger bigInteger && (bigInteger > long.MaxValue || bigInteger < long.MinValue))
			{
				return (bigInteger.Sign > 0) ? Math.Max(lo, hi) : lo;
			}
			val = Py.Int(value);
		}
		catch (TypeError)
		{
			return fallback;
		}
		catch (ValueError)
		{
			return fallback;
		}
		return Math.Max(lo, Math.Min(hi, val));
	}

	internal static long _clamp_opacity(object value)
	{
		return _clamp_int(value, 30L, 100L, 100L);
	}

	internal static string _window_aspect(object value)
	{
		string text = Py.Strip(Py.S(value));
		if (Array.IndexOf<string>(_WINDOW_ASPECTS, text) < 0)
		{
			return "4:3";
		}
		return text;
	}

	internal static List<object> _nav_keys(object raw)
	{
		HashSet<string> hashSet = new HashSet<string>();
		List<object> list = new List<object>();
		if (raw is List<object> list2)
		{
			foreach (object item in list2)
			{
				string text = Py.Strip(Py.Str(item));
				if (text.Length > 0 && hashSet.Add(text))
				{
					list.Add(text);
				}
			}
		}
		return list;
	}

	internal static PyDict _nav_members(object raw)
	{
		if (!(raw is PyDict pyDict))
		{
			return new PyDict();
		}
		PyDict pyDict2 = new PyDict();
		bool flag = false;
		string[] nAV_SECTIONS = _NAV_SECTIONS;
		foreach (string key in nAV_SECTIONS)
		{
			object obj = (pyDict2[key] = _nav_keys(pyDict.Get(key)));
			if (((List<object>)obj).Count > 0)
			{
				flag = true;
			}
		}
		if (!flag)
		{
			return new PyDict();
		}
		return pyDict2;
	}

	internal static List<object> _nav_groups(object raw)
	{
		List<object> list = new List<object>();
		if (!(raw is List<object> list2))
		{
			return list;
		}
		foreach (object item in list2)
		{
			if (item is PyDict pyDict)
			{
				string text = Py.Strip(Py.S(pyDict.Get("title")));
				if (text.Length > 0)
				{
					list.Add(PyDict.Of("title", text, "keys", _nav_keys(pyDict.Get("keys"))));
				}
			}
		}
		return list;
	}

	public string get_language()
	{
		return I18nCore.CurrentLanguage();
	}

	public object set_language(object lang)
	{
		I18nCore.SetLanguage(lang);
		return null;
	}

	public PyDict available_languages()
	{
		return I18nCore.AvailableLanguages();
	}

	public object translate(object key, [Def("")] object lang = null)
	{
		return I18nCore.TrAny(key, Py.Truthy(lang) ? lang : null);
	}

	public object create_instance(object name)
	{
		Instance.CreateNamed(name);
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object delete_instance(object name)
	{
		new Instance(name).Delete();
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object rename_instance(object name, object new_name)
	{
		new Instance(name).Rename(new_name);
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object open_instance_folder(object name)
	{
		Crash.ShellOpen(_instance_ro(name).path);
		return null;
	}

	public object game_root_name()
	{
		return Instances.RootName();
	}

	public object game_root_path()
	{
		return _instance_ro().path;
	}

	public object set_game_dir(object path)
	{
		string text = Py.AsStr(path, "__fspath__");
		PPath pPath = new PPath(ExpandUser(text));
		string text2 = (pPath.IsAbsolute ? pPath.ToString() : PPath.Join(Utils.ROOT, text));
		try
		{
			MkdirParents(text2);
			string path2 = PPath.Join(text2, ".tipcl-write-test");
			File.WriteAllText(PPath.Abs(path2), "ok");
			File.Delete(PPath.Abs(path2));
		}
		catch (OSError oSError)
		{
			throw new InstanceError(Py.Fmt(I18nCore.Tr("游戏目录不可写: {0}"), text2) + "\n" + oSError.Message);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			throw new InstanceError(Py.Fmt(I18nCore.Tr("游戏目录不可写: {0}"), text2) + "\n" + Py.ExcStr(ex));
		}
		CONFIG.Set("instances_dir", pPath.IsAbsolute ? pPath.ToString() : text);
		CONFIG.Save();
		Emit("ui_changed", new PyDict());
		return CONFIG.instances_dir;
	}

	private static string ExpandUser(string s)
	{
		if (!s.StartsWith("~"))
		{
			return s;
		}
		int num = s.IndexOfAny(new char[2] { '/', '\\' });
		if (((num < 0) ? s : s.Substring(0, num)) != "~")
		{
			return s;
		}
		string text = (Utils.IS_WINDOWS ? Environment.GetEnvironmentVariable("USERPROFILE") : Environment.GetEnvironmentVariable("HOME"));
		if (string.IsNullOrEmpty(text))
		{
			text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		}
		return text + ((num < 0) ? "" : s.Substring(num));
	}

	private static void MkdirParents(string target)
	{
		string path = PPath.Abs(target);
		if (Directory.Exists(path))
		{
			return;
		}
		if (File.Exists(path))
		{
			throw new FileExistsError("[Errno 17] File exists: " + Py.Repr(target));
		}
		PPath pPath = new PPath(target);
		PPath parent = pPath.Parent;
		while (!parent.Equals(pPath))
		{
			string path2 = PPath.Abs(parent.ToString());
			if (Directory.Exists(path2))
			{
				break;
			}
			if (File.Exists(path2))
			{
				throw new OSError("[Errno 20] Not a directory: " + Py.Repr(target));
			}
			pPath = parent;
			parent = pPath.Parent;
		}
		Directory.CreateDirectory(path);
	}

	public object get_installed_versions(object instance, [Def(false)] object include_hidden = null)
	{
		if (Py.Truthy(instance))
		{
			Instance inst = _instance_ro(instance);
			List<object> list = inst.InstalledIds();
			if (Py.Truthy(include_hidden) || Py.Truthy(CONFIG.Get("show_hidden_versions")))
			{
				return list;
			}
			return list.Where((object vid) => !Py.Truthy(VersionSettings.Load(inst, vid)["hidden"])).ToList();
		}
		List<object> list2 = new List<object>();
		foreach (string item in Instances.ListInstances())
		{
			foreach (string item2 in new Instance(item).InstalledIds())
			{
				list2.Add(item + " / " + item2);
			}
		}
		return list2;
	}

	public object loader_of(object version_id)
	{
		string text = Py.Lower(Py.S(version_id));
		string[][] lOADER_TAGS = LOADER_TAGS;
		foreach (string[] array in lOADER_TAGS)
		{
			if (text.Contains(array[0]))
			{
				return new List<object>
				{
					array[1],
					array[2]
				};
			}
		}
		return new List<object>
		{
			I18nCore.Tr("原版"),
			"#8A9099"
		};
	}

	/// <summary>先按版本名识别加载器；名字看不出来（自定义命名的版本）时再读版本 json 的 mainClass / libraries。</summary>
	private List<object> _loader_of_version(Instance inst, string version_id)
	{
		List<object> list = (List<object>)loader_of(version_id);
		string text = Py.Str(list[0]);
		if (LOADER_TAGS.Any((string[] t) => t[1] == text))
		{
			return list;
		}
		try
		{
			PyDict pyDict = (inst.VersionJson(version_id) as PyDict) ?? new PyDict();
			StringBuilder sb = new StringBuilder();
			sb.Append(Py.Lower(Py.S(pyDict["mainClass"]))).Append('\n');
			foreach (object item in Py.ListOr(Py.Or(pyDict["libraries"], new List<object>())))
			{
				if (item is PyDict lib)
				{
					sb.Append(Py.Lower(Py.S(lib["name"]))).Append('\n');
				}
			}
			string blob = sb.ToString();
			string[][] array = new string[6][]
			{
				new string[2] { "net.neoforged", "NeoForge" },
				new string[2] { "org.quiltmc", "Quilt" },
				new string[2] { "net.fabricmc", "Fabric" },
				new string[2] { "net.minecraftforge", "Forge" },
				new string[2] { "optifine", "OptiFine" },
				new string[2] { "liteloader", "LiteLoader" }
			};
			foreach (string[] pair in array)
			{
				if (blob.Contains(pair[0]))
				{
					string[] tag = LOADER_TAGS.First((string[] t) => t[1] == pair[1]);
					return new List<object> { tag[1], tag[2] };
				}
			}
		}
		catch (Exception)
		{
		}
		return list;
	}

	private static string _version_mc_id(Instance inst, string version_id)
	{
		PyDict pyDict = (inst.VersionJson(version_id) as PyDict) ?? new PyDict();
		return Py.Str(Py.Or(pyDict["inheritsFrom"], pyDict["id"], version_id));
	}

	private static long _count_mods(string folder)
	{
		if (!LocalFs.IsDir(folder))
		{
			return 0L;
		}
		return LocalFs.Children(folder).LongCount((string f) => LocalFs.IsFile(f) && Py.Lower(new PPath(f).Name).EndsWith(".jar"));
	}

	public object get_version_rows([Def(false)] object include_hidden = null, object instance = null)
	{
		Instance selected = _instance_ro(instance);
		List<object> list = new List<object>();
		foreach (string item in selected.InstalledIds())
		{
			PyDict pyDict = VersionSettings.Load(selected, item);
			bool flag = Py.Truthy(pyDict["hidden"]);
			if (!flag || Py.Truthy(include_hidden) || Py.Truthy(CONFIG.Get("show_hidden_versions")))
			{
				bool flag2 = VersionSettings.IsIsolated(pyDict);
				string text2 = VersionSettings.ModsDir(selected, item, pyDict);
				List<object> list2 = _loader_of_version(selected, item);
				object obj = Py.Or(pyDict["isolation"], "none");
				object obj2 = ((obj is string key) ? VersionSettings.ISOLATION_LABELS.Get(key, "") : "");
				list.Add(PyDict.Of("id", item, "loader", list2[0], "loader_color", list2[1], "mc", _version_mc_id(selected, item), "isolation", obj, "isolation_label", I18nCore.Tr((string)obj2), "isolated", flag2, "mods", _count_mods(text2), "mods_dir", text2, "hidden", flag, "java", Py.Or(pyDict["java"], "自动选择"), "memory_mb", Py.Or(pyDict["memory_mb"], 0L)));
			}
		}
		return list;
	}

	public object uninstall_version(object spec)
	{
		string text = Py.AsStr(spec, "split");
		int num = text.IndexOf(" / ", StringComparison.Ordinal);
		object name;
		string s;
		if (num >= 0)
		{
			name = text.Substring(0, num);
			s = text.Substring(num + 3);
		}
		else
		{
			name = Instances.EffectiveDefault();
			s = text;
		}
		new Installer(_instance_existing(name)).UninstallVersion(Py.Strip(s));
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object rename_version(object instance, object version, object new_id)
	{
		return VersionOps.RenameVersion(_instance_existing(instance), version, new_id);
	}

	public object copy_version(object instance, object version, object new_id)
	{
		return VersionOps.CopyVersion(_instance_existing(instance), version, new_id);
	}

	public object hide_version(object instance, object version, [Def(true)] object hidden = null)
	{
		return VersionOps.SetHidden(_instance_existing(instance), version, hidden);
	}

	public object open_version_folder(object instance, [Def("")] object version = null, [Def("root")] object which = null)
	{
		return VersionOps.OpenFolder(_instance_existing(instance), version, which);
	}

	public object get_version_settings(object instance, object version, object for_edit = null)
	{
		return VersionSettings.Load(_instance_ro(instance), version, forEdit: for_edit is true);
	}

	public object save_version_settings(object instance, object version, object data)
	{
		PyDict result = VersionSettings.SaveEdited(_instance_existing(instance), version, Py.Truthy(data) ? data : new PyDict(), Py.Truthy(is_game_running()));
		Emit("ui_changed", new PyDict());
		return result;
	}

	public object get_version_isolation(object version, object instance = null)
	{
		return Py.Or(VersionSettings.Load(_instance_ro(instance), version)["isolation"], "none");
	}

	public object set_version_isolation(object version, object mode, [Def(false)] object seed = null, object instance = null)
	{
		PyDict result = VersionSettings.SaveIsolationChoice(_instance_existing(instance), version, mode, Py.Truthy(seed), Py.Truthy(is_game_running()));
		Emit("ui_changed", new PyDict());
		return result;
	}

	public object toggle_version_isolation(object version, object isolated, [Def(false)] object seed = null, object instance = null)
	{
		string mode = (Py.Truthy(isolated) ? "all" : "none");
		return set_version_isolation(version, mode, seed, instance);
	}

	public object normalize_java_pref(object java)
	{
		if (!Py.Truthy(java) || Py.Eq(java, "自动选择") || Py.Eq(java, "auto") || Py.Eq(java, "default"))
		{
			return "自动选择";
		}
		foreach (object item in AllJavasHook?.Invoke() ?? new List<object>())
		{
			if (item is PyDict pyDict && (Py.Eq(pyDict["name"], java) || Py.Eq(pyDict["exe"], java)))
			{
				return Py.Or(pyDict["exe"], java);
			}
		}
		PPath pPath = new PPath(Py.AsStr(java, "__fspath__"));
		if (pPath.IsFile())
		{
			return pPath.ToString();
		}
		return java;
	}

	public object set_instance_java(object name, object java)
	{
		_instance(name).SetJavaPref(normalize_java_pref(java));
		return null;
	}

	public object allow_multi_instance()
	{
		return Py.Truthy(CONFIG.Get("allow_multi_instance", false));
	}

	public object set_multi_instance(object allow)
	{
		CONFIG.Set("allow_multi_instance", Py.Truthy(allow));
		CONFIG.Save();
		return null;
	}

	public object default_export_dir()
	{
		return ContentExport.DefaultExportDir();
	}

	public object remember_export_dir(object path)
	{
		return ContentExport.RememberExportDir(path);
	}

	static BackendApi()
	{
		_INTERACTIVE_TITLES = new string[3] { "启动游戏", "微软登录", "皮肤站登录" };
		_NAV_SECTIONS = new string[2] { "download", "more" };
		_SECRET_SETTING_KEYS = new string[2] { "curseforge_api_key", "ai_api_key" };
		_PERM_MODES = new HashSet<string>
		{
			"default", "plan", "edit", "acceptEdits", "auto", "dontAsk", "autoEdit", "yolo", "bypassPermissions", "build",
			"custom", "standard", "full"
		};
		_WINDOW_ASPECTS = new string[3] { "4:3", "16:9", "free" };
		LOADER_TAGS = new string[6][]
		{
			new string[3] { "neoforge", "NeoForge", "#D84B28" },
			new string[3] { "fabric", "Fabric", "#7C5CD6" },
			new string[3] { "quilt", "Quilt", "#C25BD6" },
			new string[3] { "forge", "Forge", "#E8862E" },
			new string[3] { "optifine", "OptiFine", "#2E9B6B" },
			new string[3] { "liteloader", "LiteLoader", "#4C8BF5" }
		};
		_B64_OK = new Regex("\\A[A-Za-z0-9+/]*={0,2}\\z");
		_UPLOAD_BAD = new Regex("[<>:\"/\\\\|?*\\x00-\\x1f]");
		AllJavasHook = Java.AllJavas;
	}

	internal DownloadManager _dm(TaskContext ctx)
	{
		string lastKey = "";
		return new DownloadManager(Config.CONFIG.Get("download_threads", 8L), onProgress, () => ctx.Cancelled, null, ctx.Token);
		void onProgress(string message, long done, long total)
		{
			string text = message ?? "";
			ctx.Progress(done, total, text);
			if (text.Contains("  |  "))
			{
				string text2 = Py.Strip(Py.Split(text, "  |  ", 1)[0], " ·");
				if (text2.Length > 0 && text2 != lastKey)
				{
					lastKey = text2;
					ctx.Log(text);
				}
			}
			else
			{
				string text3 = Py.Strip(text);
				if (text3.Length > 0 && text3 != lastKey)
				{
					lastKey = text3;
					ctx.Log(text3);
				}
			}
		}
	}

	private static List<object> ArgList(object o)
	{
		if (o == null)
		{
			return null;
		}
		if (o is string source)
		{
			return ((IEnumerable<char>)source).Select((Func<char, object>)((char c) => c.ToString())).ToList();
		}
		if (o is List<object> result)
		{
			return result;
		}
		if (o is PyDict pyDict)
		{
			return pyDict.Keys.Cast<object>().ToList();
		}
		throw new TypeError("'" + Py.TypeName(o) + "' object is not iterable");
	}

	public object install_game(object version, [Def("无")] object loader = null, [Def("")] object loader_version = null, [Def("")] object instance = null, object extra = null)
	{
		object inst = Py.Or(instance, Instances.EffectiveDefault());
		object ex = (Py.Truthy(extra) ? extra : new PyDict());
		PyDict pyDict = Py.DictOr(ex);
		List<string> list = new List<string> { Py.Str(version) };
		if (Py.Truthy(loader) && !Py.Eq(loader, "") && !Py.Eq(loader, "无"))
		{
			list.Add(Py.Str(loader));
		}
		if (Py.Truthy(pyDict.Get("optifine")))
		{
			list.Add("OptiFine");
		}
		if (Py.Truthy(pyDict.Get("liteloader")))
		{
			list.Add("LiteLoader");
		}
		string title = "安装游戏 " + string.Join(" + ", list);
		return StartTask(title, (TaskContext ctx) => _install_game_impl(ctx, version, loader, loader_version, inst, ex));
	}

	private object _install_game_impl(TaskContext ctx, object version, object loader, object loader_version, object instance, object extra0)
	{
		PyDict pyDict = Py.DictCtor(Py.Or(extra0, new PyDict()));
		pyDict.SetDefault("skip_assets", Py.Truthy(Config.CONFIG.Get("skip_assets")));
		Instance instance2 = _instance(instance);
		DownloadManager downloadManager = _dm(ctx);
		Installer installer = new Installer(instance2, downloadManager, downloadManager.on_progress, downloadManager.cancel);
		ctx.Log("安装到实例 " + instance2.name);
		string text = GameInstall.InstallGame(installer, version, loader, loader_version, pyDict);
		ctx.Log("版本安装完成: " + text);
		object obj = Py.Or(Config.CONFIG.Get("default_isolation"), "none");
		if (Py.Truthy(obj) && !Py.Eq(obj, "none"))
		{
			VersionSettings.Save(instance2, text, PyDict.Of("isolation", obj));
		}
		return "版本安装完成: " + text;
	}

	public object repair_version(object instance, object version)
	{
		return StartTask("修复 " + Py.Str(version), delegate(TaskContext ctx)
		{
			Instance instance2 = _instance(instance);
			DownloadManager downloadManager = _dm(ctx);
			return Repair.RepairVersion(new Installer(instance2, downloadManager, downloadManager.on_progress, downloadManager.cancel), version);
		});
	}

	public object get_java_list([Def(false)] object scan_system = null)
	{
		List<object> obj = (Py.Truthy(scan_system) ? Java.AllJavas() : Java.ListInstalledJavas());
		List<object> list = new List<object>();
		foreach (PyDict item in obj)
		{
			list.Add(PyDict.Of("name", Py.Or(item.Get("name"), "Java " + Py.Str(item.Get("major"))), "major", Py.Str(Py.Or(item.Get("major"), "?")), "path", Py.Or(item.Get("exe"), item.Get("path"), "")));
		}
		return list;
	}

	public object java_combo_options(object instance, [Def(false)] object scan_system = null)
	{
		List<object> list = new List<object>();
		list.Add(PyDict.Of("label", "自动选择", "value", "自动选择"));
		List<object> list2 = list;
		HashSet<string> hashSet = new HashSet<string>();
		foreach (PyDict item in (List<object>)get_java_list(scan_system))
		{
			object obj = Py.Or(item.Get("path"), "");
			if (Py.Truthy(obj) && !hashSet.Contains(Py.Str(obj)))
			{
				hashSet.Add(Py.Str(obj));
				list2.Add(PyDict.Of("label", Py.Or(item.Get("name"), obj), "value", obj));
			}
		}
		string text = (string)get_instance_java(instance);
		if (text != "自动选择" && !hashSet.Contains(text))
		{
			list2.Add(PyDict.Of("label", Py.Fmt(I18nCore.Tr("已保存 ({0})"), text), "value", text));
		}
		return list2;
	}

	public object java_combo_label_for(object instance, object options = null)
	{
		string b = (string)get_instance_java(instance);
		foreach (object item in ArgList(Py.Truthy(options) ? options : java_combo_options(instance, false)))
		{
			if (!(item is PyDict pyDict))
			{
				throw new TypeError((Py.TypeName(item) == "str") ? "string indices must be integers, not 'str'" : ("'" + Py.TypeName(item) + "' object is not subscriptable"));
			}
			if (Py.Eq(pyDict.Req("value"), b))
			{
				return pyDict.Req("label");
			}
		}
		return "自动选择";
	}

	public object download_java(object major, [Def("adoptium")] object vendor = null)
	{
		string text = Py.Strip(Py.AsStr(Py.Or(vendor, "adoptium"), "strip"));
		if (text.Length == 0)
		{
			text = "adoptium";
		}
		if (text != "adoptium")
			return install_java(Py.Int(major), text);
		return StartTask("下载 Java " + Py.Str(major), delegate(TaskContext ctx)
		{
			DownloadManager downloadManager = _dm(ctx);
			ctx.Log("下载 Adoptium Java " + Py.Str(major));
			string text2 = Java.InstallAdoptium(downloadManager, Py.Int(major), downloadManager.on_progress);
			ctx.Log("Java " + Py.Str(major) + " 就绪: " + text2);
			return (object)null;
		});
	}

	public object install_java(object major, [Def("adoptium")] object vendor = null)
	{
		Java.CheckVendorMajor(vendor, Py.Int(major));
		return StartTask("下载 " + Py.Str(vendor) + " Java " + Py.Str(major), delegate(TaskContext ctx)
		{
			DownloadManager downloadManager = _dm(ctx);
			string text = Java.InstallJavaVendor(downloadManager, major, vendor, downloadManager.on_progress);
			ctx.Log("Java 已安装: " + text);
			return Py.Fmt(I18nCore.Tr("Java {0} ({1}) 安装完成"), major, vendor);
		});
	}

	private PyDict _require_launch_account(object account, object username = null)
	{
		if (!_is_offline_account(account))
		{
			PyDict account2 = accounts.GetAccount(account);
			if (account2 == null)
			{
				throw new LaunchError(Py.Fmt(I18nCore.Tr("账号不存在: {0}"), account));
			}
			return accounts.EnsureValid(account2);
		}
		if (accounts.accounts.Count == 0)
		{
			throw new LaunchError(I18nCore.Tr("启动游戏前请先创建一个离线用户（「账号」页 → 添加离线账号）"));
		}
		string text = Py.Strip(Py.Str(Py.Or(username, "")));
		if (text.Length > 0)
		{
			PyDict account3 = accounts.GetAccount(text);
			if (account3 == null)
			{
				throw new LaunchError(Py.Fmt(I18nCore.Tr("离线用户「{0}」还没创建，请先到「账号」页添加"), text));
			}
			return accounts.EnsureValid(account3);
		}
		return accounts.EnsureValid(accounts.GetActive() ?? ((PyDict)accounts.accounts[0]));
	}

	public object build_launch_command(object instance, object version, object account, object username, object memory_mb, object width, object height, [Def("自动选择")] object java = null)
	{
		Instance instance2 = _instance_ro(instance);
		if (!Py.Truthy(version))
		{
			throw new LaunchError(I18nCore.Tr("请先选择版本"));
		}
		PyDict account2 = _require_launch_account(account, username);
		PyDict pyDict = accounts.LaunchProps(account2);
		PyDict prep = LaunchFlow.Preview(instance2, Py.Str(version), memory_mb);
		object[] resolution = LaunchFlow.ResolveResolution(prep, width, height);
		string text = Py.Strip(Py.Str(Py.Or(prep.Get("auth_server"), "")));
		if (text.Length > 0 && !Py.Truthy(pyDict.Get("authlib_api")))
		{
			pyDict = new PyDict(pyDict) { ["authlib_api"] = text };
		}
		return McLauncher.BuildLaunchCommand(java_exe: (Py.Eq(java, "自动选择") || Py.Eq(java, "")) ? "自动选择" : java,
			instance: instance2, version_id: Py.Str(version), account_props: pyDict, memory_mb: prep["memory_mb"],
			width: resolution[0], height: resolution[1], extra_game_args: (List<object>)prep["extra_game_args"],
			extra_jvm_args: prep["jvm_args"], game_directory: (string)prep["game_dir"], authlib_api: pyDict.Get("authlib_api")).cmd.Cast<object>().ToList();
	}

	public object get_launch_command(object instance, object version, [Def("")] object account = null, [Def("")] object username = null, [Def(0L)] object memory_mb = null)
	{
		Instance inst = _instance_ro(instance);
		if (!Py.Truthy(version))
		{
			throw new LaunchError(I18nCore.Tr("请先选择版本"));
		}
		string version_id = Py.Str(version);
		PyDict pyDict = (Py.Or(inst.VersionJson(version_id), new PyDict()) as PyDict) ?? new PyDict();
		PyDict version_json;
		try
		{
			version_json = Manifest.ResolveInherits(pyDict, (string pid) => inst.VersionJson(pid) as PyDict);
		}
		catch (Exception)
		{
			version_json = pyDict;
		}
		string text = Java.ResolveLaunchJava(version_json);
		if (string.IsNullOrEmpty(text))
		{
			text = Java.ResolveLaunchJava(version_json, null, new DownloadManager(2L));
		}
		if (string.IsNullOrEmpty(text))
		{
			throw new LaunchError(I18nCore.Tr("无法确定 Java 路径"));
		}
		PyDict account2 = _require_launch_account(account, username);
		PyDict account_props = accounts.LaunchProps(account2);
		PyDict pyDict2 = LaunchFlow.Preview(inst, version_id, Py.Or(memory_mb, Py.Int(Py.Or(Config.CONFIG.Get("memory_mb"), 4096L))));
		object[] resolution = LaunchFlow.ResolveResolution(pyDict2);
		McLauncher.LaunchCommand launchCommand = McLauncher.BuildLaunchCommand(inst, version_id, account_props, text, pyDict2["memory_mb"], resolution[0], resolution[1], (List<object>)pyDict2["extra_game_args"], pyDict2["jvm_args"], (string)pyDict2["game_dir"]);
		return string.Join(" ", launchCommand.cmd);
	}

	public object export_launch_script(object instance, object version, [Def("")] object dest = null)
	{
		return StartTask("导出启动脚本 " + Py.Str(version), delegate(TaskContext ctx)
		{
			Instance instance2 = _instance_ro(instance);
			PyDict account = _require_launch_account("", "");
			PyDict pyDict = accounts.LaunchProps(account);
			string text = Py.Str(version);
			PyDict pyDict2 = LaunchFlow.Prepare(instance2, text, null, Py.Int(Py.Or(Config.CONFIG.Get("memory_mb"), 4096L)));
			string java_exe = Java.ResolveLaunchJava((Py.Or(instance2.VersionJson(text), new PyDict()) as PyDict) ?? new PyDict(), null, null, null, delegate(string t)
			{
				ctx.Log(t);
			});
			object[] resolution = LaunchFlow.ResolveResolution(pyDict2);
			McLauncher.LaunchCommand launchCommand = McLauncher.BuildLaunchCommand(instance2, text, pyDict, java_exe, Py.Or(pyDict2["memory_mb"], 4096L), resolution[0], resolution[1], (List<object>)pyDict2["extra_game_args"], pyDict2["jvm_args"], (string)pyDict2["game_dir"], pyDict.Get("authlib_api"));
			string text2 = VersionOps.ExportLaunchBat(PPath.Norm(Py.Truthy(dest) ? Py.Str(dest) : PPath.Join(Utils.ROOT, "exports", "launch-" + instance2.name + "-" + text + ".bat")), launchCommand.cmd.Cast<object>(), launchCommand.game_dir);
			ctx.Log("已写出 " + text2);
			return text2;
		});
	}

	public object preflight_launch([Def("")] object instance = null, [Def("")] object version = null, [Def(0L)] object memory_mb = null, [Def("")] object java = null)
	{
		string java_exe = "";
		if (Py.Truthy(java) && !Py.Eq(java, "自动选择") && !Py.Eq(java, "auto") && !Py.Eq(java, "default") && !Py.Eq(java, ""))
		{
			java_exe = Py.Str(java);
		}
		return Preflight.CheckLaunch(_instance_ro(Py.Or(instance, "")), Py.Or(version, ""), Py.Int(Py.Or(memory_mb, 0L)), java_exe);
	}

	public object launch_game(object instance, object version, object account, object username, object memory_mb, object width, object height, [Def("自动选择")] object java = null, object extra_game_args = null, [Def(false)] object force = null)
	{
		return StartTask("启动游戏 " + Py.Str(version), (TaskContext ctx) => _launch_game_impl(ctx, instance, version, account, username, memory_mb, width, height, java, extra_game_args, force), launch: true);
	}

	private object _launch_game_impl(TaskContext ctx, object instance, object version, object account, object username, object memory_mb, object width, object height, object java, object extra_game_args, object force)
	{
		using var serviceLease = Modules.Hold(Modules.Launch);
		Action<string> action = delegate(string t)
		{
			ctx.Log(t);
		};
		if (!Py.Truthy(version))
		{
			throw new LaunchError(I18nCore.Tr("请先选择版本（到「版本」页安装）"));
		}
		if (!Py.Truthy(Config.CONFIG.Get("allow_multi_instance", false)) && Py.Truthy(is_game_running()))
		{
			throw new LaunchError(I18nCore.Tr("游戏正在运行中\n若要同时运行多个游戏，请到设置开启「允许多开」"));
		}
		string text = Py.Str(version);
		string text2 = "";
		if (Py.Truthy(java) && !Py.Eq(java, "自动选择"))
		{
			text2 = Py.Str(normalize_java_pref(java));
			if (text2 == "自动选择")
			{
				text2 = "";
			}
		}
		Instance inst = _instance_existing(instance);
		PyDict pyDict = Preflight.CheckLaunch(inst, text, Py.Int(Py.Or(memory_mb, 0L)), text2);
		List<PyDict> list = Py.ListOr(Py.Or(pyDict.Get("items"), new List<object>())).Cast<PyDict>().ToList();
		foreach (string notice in Modules.LaunchView.Notices(list)) action(notice);
		if (!Py.Truthy(pyDict.Get("ok", true)))
		{
			List<PyDict> list2 = list.Where((PyDict it) => Py.Eq(it.Get("level"), "error")).ToList();
			if (!Py.Truthy(force))
			{
				string text3 = string.Join("\n\n", list2.Select((PyDict e) => "· " + Py.Str(e.Get("title")) + "\n" + Py.Str(e.Get("detail"))));
				if (text3.Length == 0)
				{
					text3 = I18nCore.Tr("启动预检未通过");
				}
				throw new LaunchError(I18nCore.Tr("启动预检未通过") + "\n\n" + text3);
			}
			action("[预检:强制启动] 忽略 " + list2.Count + " 条 error 强制启动：" + string.Join("; ", list2.Select((PyDict e) => Py.Str(e.Get("code")) + "·" + Py.Str(e.Get("title")))));
		}
		action("实例: " + inst.name + " | 版本: " + text);
		action("实例 Java 设置: " + inst.JavaPref());
		object obj2 = Py.Or(VersionSettings.Load(inst, text).Get("login_account"), "");
		if (Py.Truthy(obj2))
		{
			account = obj2;
			action("该版本绑定账号: " + Py.Str(obj2));
		}
		PyDict account2 = _require_launch_account(account, username);
		PyDict pyDict2 = accounts.LaunchProps(account2);
		string text4 = (Py.Eq(pyDict2.Get("user_type"), "msa") ? I18nCore.Tr("正版") : (Py.Truthy(pyDict2.Get("authlib_api")) ? I18nCore.Tr("皮肤站") : (Py.Truthy(pyDict2.Get("nide8_id")) ? I18nCore.Tr("统一通行证") : I18nCore.Tr("离线"))));
		action("账号: " + Py.Str(pyDict2.Get("name")) + " (" + text4 + ")");
		action("内存: " + Py.Str(memory_mb) + " MB | 分辨率: " + Py.Str(width) + "x" + Py.Str(height));
		PyDict pyDict3 = LaunchFlow.Prepare(inst, text, ArgList(extra_game_args), memory_mb);
		memory_mb = Py.Or(pyDict3["memory_mb"], memory_mb);
		List<object> extra_game_args2 = (List<object>)pyDict3["extra_game_args"];
		string text5 = (string)pyDict3["game_dir"];
		PyDict pyDict4 = (PyDict)pyDict3["settings"];
		LaunchFlow.RunHook(Py.Str(Py.Or(pyDict4.Get("pre_launch"), "")), text5, action, Py.Truthy(pyDict3.Get("pre_launch_wait", true)));
		ctx.Progress(1L, 4L, I18nCore.Tr("检查 Java"));
		PyDict pyDict5 = (Py.Or(inst.VersionJson(text), new PyDict()) as PyDict) ?? new PyDict();
		PyDict version_json;
		try
		{
			version_json = Manifest.ResolveInherits(pyDict5, (string pid) => inst.VersionJson(pid) as PyDict);
		}
		catch (Exception)
		{
			version_json = pyDict5;
		}
		object obj3 = null;
		object obj4 = java;
		if (Py.Truthy(pyDict4.Get("java")) && !Py.Eq(pyDict4["java"], "自动选择"))
		{
			obj4 = pyDict4["java"];
		}
		if (!Py.Truthy(obj4) || Py.Eq(obj4, "自动选择"))
		{
			obj4 = inst.JavaPref();
		}
		if (!Py.Truthy(obj4) || Py.Eq(obj4, "自动选择"))
		{
			obj4 = Py.Or(Config.CONFIG.Get("default_java"), "");
		}
		if (Py.Truthy(obj4) && !Py.Eq(obj4, "自动选择"))
		{
			foreach (PyDict item2 in Java.AllJavas())
			{
				if (Py.Eq(item2.Get("name"), obj4) || Py.Eq(item2.Get("exe"), obj4))
				{
					obj3 = item2.Get("exe");
					break;
				}
			}
			if (!Py.Truthy(obj3) && new PPath(Py.Str(obj4)).IsFile())
			{
				obj3 = obj4;
			}
		}
		long num = Java.RequiredJavaMajor(version_json);
		string text6 = Java.ResolveLaunchJava(version_json, obj3, null, null, action);
		if (!Java.JavaUsableFor(version_json, text6))
		{
			action("未找到 Java " + num + "，自动下载中…");
			DownloadManager downloadManager = _dm(ctx);
			text6 = Java.ResolveLaunchJava(version_json, null, downloadManager, downloadManager.on_progress, action);
		}
		string text7 = (from l in Py.SplitLines(Java.JavaVersionOutput(text6) ?? "")
			select Py.Strip(l)).FirstOrDefault((string l) => l.Length > 0) ?? "?";
		action("Java -version: " + text7);
		long? javaMajor = Java.GetJavaMajor(text6);
		action("使用 Java " + ((javaMajor.HasValue && javaMajor.Value != 0L) ? javaMajor.Value.ToString() : "?") + ": " + Py.Str(text6));
		ctx.Progress(2L, 4L, I18nCore.Tr("构建启动参数"));
		if (Py.Truthy(pyDict2.Get("authlib_api")))
		{
			Authlib.EnsureInjector(_dm(ctx), action);
		}
		if (Py.Truthy(pyDict2.Get("nide8_id")) || Py.Truthy(pyDict3.Get("nide8_id")))
		{
			Nide8.EnsureJar(_dm(ctx), action);
			if (Py.Truthy(pyDict3.Get("nide8_id")) && !Py.Truthy(pyDict2.Get("nide8_id")))
			{
				pyDict2 = new PyDict(pyDict2);
				pyDict2["nide8_id"] = pyDict3["nide8_id"];
			}
		}
		object[] array = LaunchFlow.ResolveResolution(pyDict3, width, height);
		McLauncher.LaunchCommand launchCommand = McLauncher.BuildLaunchCommand(inst, text, pyDict2, text6, memory_mb, array[0], array[1], extra_game_args2, pyDict3["jvm_args"], text5, pyDict2.Get("authlib_api"));
		text5 = launchCommand.game_dir;
		// 游戏默认中文：这个游戏目录还没选过语言时写 options.txt 的 lang（不覆盖用户的选择）
		try
		{
			string langSet = GameLang.EnsureDefault(text5, version_json, I18nCore.CurrentLanguage());
			if (langSet != null)
			{
				action(I18nCore.Tr("游戏语言已默认设为简体中文") + " (" + langSet + ")");
			}
		}
		catch (Exception exLang)
		{
			action("[语言] 设置默认语言失败，已跳过：" + exLang.Message);
		}
		// 插件 launch.before 钩子：可以改 Java、JVM/游戏参数和环境变量（DESIGN §4 钩子）
		PyDict pluginEnv = null;
		try
		{
			(List<string> cmd, PyDict env) hooked = TipCL.Core.Plugins.LaunchHooks.Before(launchCommand.cmd, Py.S(version_json.Get("mainClass")), inst.name, text, PyDict.Of("name", Py.S(pyDict2.Get("name")), "type", Py.S(Py.Or(pyDict2.Get("user_type"), "offline"))), action);
			launchCommand.cmd = hooked.cmd;
			pluginEnv = hooked.env;
		}
		catch (Exception exHook)
		{
			action("[扩展] 启动前钩子出错，已忽略：" + exHook.Message);
		}
		action("实际启动: " + launchCommand.cmd[0]);
		action(I18nCore.Tr("正在启动游戏进程…"));
		ctx.Progress(3L, 4L, I18nCore.Tr("游戏启动中"));
		string pluginInst = inst.name;
		Action<string> gameLine = delegate(string line)
		{
			action(line);
			TipCL.Core.Plugins.PluginManager.GameLog(pluginInst, line);
		};
		// 时光机：游戏打开世界前先拍基线快照（之后只复制变化过的 region）。拍不出来不能挡住启动。
		int tmWorlds = 0;
		try
		{
			tmWorlds = PlayerPack.Timeline?.BeginSession(inst, text5, pyDict5, launchCommand.cmd, delegate(string m, long d, long t)
			{
				ctx.Progress(d, t, I18nCore.Tr("时光机快照") + ": " + m);
			}) ?? 0;
			if (tmWorlds > 0)
			{
				action(I18nCore.Tr("时光机: 已为") + " " + tmWorlds + " " + I18nCore.Tr("个世界拍基线快照"));
			}
		}
		catch (Exception exTm)
		{
			action("[时光机] " + I18nCore.Tr("基线快照失败,已跳过: ") + exTm.Message);
		}
		ctx.Progress(3L, 4L, I18nCore.Tr("游戏启动中"));
		GameProcess gameProcess = new GameProcess(launchCommand.cmd, text5, gameLine, pluginEnv, Py.Str(pyDict3["priority"]), Py.Str(Py.Or(pyDict3.Get("window_title"), "")), start_readers: false);
		lock (_game_lock) _gameProcesses[ctx.TaskId] = gameProcess.proc;
		// Cancellation can arrive between Process.Start and insertion into the registry.
		if (ctx.Cancelled) StopGameTask(ctx.TaskId);
		long gamePid = 0L;
		try
		{
			gamePid = gameProcess.proc.Id;
		}
		catch (Exception)
		{
		}
		Emit("game_started", PyDict.Of("instance", inst.name, "version", text, "pid", gamePid));
		TipCL.Core.Plugins.PluginHooks.Fire("launch.after", PyDict.Of("instance", inst.name, "version", text, "pid", gamePid));
		gameProcess.StartReaders();
		object obj5 = null;
		PlaytimeTracker playtimeTracker = null;
		try
		{
			playtimeTracker = new PlaytimeTracker(inst.name, text);
		}
		catch (Exception)
		{
			playtimeTracker = null;
		}
		playtimeTracker?.Start();
		try
		{
			obj5 = gameProcess.Wait();
		}
		finally
		{
			if (playtimeTracker != null)
			{
				try
				{
					long num2 = playtimeTracker.Stop();
					if (Py.Truthy(num2))
					{
						action("本次游玩 " + Py.Str(Playtime.FormatDuration(num2)));
					}
				}
				catch (Exception)
				{
				}
			}
			lock (_game_lock) _gameProcesses.Remove(ctx.TaskId);
			Emit("game_exited", PyDict.Of("code", obj5, "instance", inst.name, "version", text, "pid", gamePid));
			// 时光机：退出后算 diff、聚类成「操作」并落时间线；放后台，别让「游戏已退出」等它。
			if (tmWorlds > 0)
			{
				TimeMachineAfterExit(inst, text5, action);
			}
		}
		if (ctx.Cancelled)
		{
			action(I18nCore.Tr("已停止游戏"));
			return null;
		}
		action("游戏已退出，退出码 " + Py.Str(obj5));
		LaunchFlow.RunHook(Py.Str(Py.Or(pyDict4.Get("post_launch"), "")), text5, action);
		PyDict pyDict7 = Crash.AnalyzeLaunch(inst, obj5, gameProcess.LastLines(), gameProcess.started_at, cancelled: false, text, new object[1] { text5 });
		TipCL.Core.Plugins.PluginHooks.Fire("game.exit", PyDict.Of("instance", inst.name, "version", text, "code", obj5, "crashed", Py.Truthy(pyDict7.Get("is_crash"))));
		if (Py.Truthy(pyDict7.Get("is_crash")))
		{
			action("[崩溃分析] " + Py.Str(Py.Or(pyDict7.Get("summary"), pyDict7.Get("headline"))));
			throw new GameCrashError(pyDict7);
		}
		return I18nCore.Tr("游戏已退出");
	}

	/// <summary>
	/// 时光机退出挂接：EndSession → （开关打开时）AI 识别与命名 → 推 timemachine_sessions 事件。
	/// 全程后台、全程吞异常：时间线落不了盘只记日志，绝不影响启动流程。
	/// </summary>
	private void TimeMachineAfterExit(Instance inst, string gameDir, Action<string> action)
	{
		System.Threading.Tasks.Task.Run(delegate
		{
			try
			{
				PlayerPack.Timeline?.EndSession(inst, gameDir, action, (world, id, count) =>
					Emit("timemachine_sessions", PyDict.Of("world", world, "session", id, "ops", (long)count)),
					() => _settings_full() as PyDict);
			}
			catch (Exception ex)
			{
				action("[时光机] " + ex.Message);
			}
		});
	}

	public object export_crash_report([Def("")] object task_id = null, [Def("")] object dest = null)
	{
		PyDict obj = get_crash(task_id) as PyDict;
		if (!Py.Truthy(obj))
		{
			throw new LaunchError(I18nCore.Tr("没有可导出的错误报告"));
		}
		return Crash.ExportReport(obj, Py.Truthy(dest) ? Py.Str(dest) : null);
	}

	public object open_crash_file([Def("")] object path = null, [Def("")] object task_id = null)
	{
		object obj = Py.Or(path, Py.Or(Py.DictOr(get_crash(task_id)).Get("direct_file"), ""));
		if (!Py.Truthy(obj))
		{
			throw new LaunchError(I18nCore.Tr("没有可打开的日志文件"));
		}
		if (!Crash.OpenPath(obj))
		{
			throw new LaunchError(Py.Fmt(I18nCore.Tr("无法打开: {0}"), obj));
		}
		return obj;
	}

	public object apply_crash_action(object action = null, object report = null)
	{
		PyDict pyDict = Py.DictOr(Py.Or(action, new PyDict()));
		PyDict pyDict2 = Py.DictOr(Py.Or(report, new PyDict()));
		string text = Py.Strip(Py.AsStr(Py.Or(pyDict.Get("id"), ""), "strip"));
		object obj = Py.Or(Py.Or(pyDict.Get("instance"), pyDict2.Get("instance")), Instances.EffectiveDefault());
		object obj2 = Py.Or(pyDict.Get("version"), pyDict2.Get("version"), "");
		switch (text)
		{
		case "disable_mods":
		{
			List<object> list = Py.ListCtor(Py.Or(pyDict.Get("mods"), new List<object>()));
			List<object> list2 = new List<object>();
			List<string> list3 = new List<string>();
			foreach (object item in list)
			{
				try
				{
					disable_mod(obj, item, obj2);
					list2.Add(item);
				}
				catch (Exception e)
				{
					list3.Add(Py.Str(item) + ": " + Py.ExcStr(e));
				}
			}
			if (list2.Count == 0 && list3.Count > 0)
			{
				return PyDict.Of("ok", false, "message", I18nCore.Tr("未能禁用：") + string.Join("; ", list3));
			}
			string text3 = Py.Fmt(I18nCore.Tr("已禁用 {0} 个 Mod"), (long)list2.Count);
			if (list3.Count > 0)
			{
				text3 = text3 + I18nCore.Tr("；部分失败：") + string.Join("; ", list3);
			}
			return PyDict.Of("ok", true, "message", text3);
		}
		case "repair_version":
		{
			if (!Py.Truthy(obj2))
			{
				return PyDict.Of("ok", false, "message", I18nCore.Tr("报告里没有版本号，无法修复"));
			}
			object obj3 = repair_version(obj, obj2);
			return PyDict.Of("ok", true, "message", Py.Fmt(I18nCore.Tr("已开始修复 {0}"), obj2), "task_id", obj3);
		}
		case "need_java":
		{
			long num = Py.Int(Py.Or(pyDict.Get("major"), 17L));
			object obj4 = download_java(num.ToString(), "adoptium");
			return PyDict.Of("ok", true, "message", Py.Fmt(I18nCore.Tr("已开始下载 Java {0}"), num), "task_id", obj4);
		}
		case "bump_memory":
		{
			long val = Py.Int(Py.Or(pyDict.Get("memory_mb"), 6144L));
			val = Math.Max(1024L, Math.Min(32768L, val));
			Config.CONFIG.Set("memory_mb", val);
			Config.CONFIG.Save();
			Emit("ui_changed", new PyDict());
			return PyDict.Of("ok", true, "message", Py.Fmt(I18nCore.Tr("默认内存已设为 {0} MB"), val));
		}
		case "open_mods_folder":
		{
			Instance inst = _instance(obj);
			string path = _mods_folder(inst, obj2);
			Directory.CreateDirectory(Utils.AbsPath(path));
			Crash.OpenPath(path);
			return PyDict.Of("ok", true, "message", I18nCore.Tr("已打开 Mods 文件夹"));
		}
		case "open_crash_file":
		{
			string text2 = Py.Strip(Py.AsStr(Py.Or(pyDict.Get("path"), pyDict2.Get("direct_file"), ""), "strip"));
			if (text2.Length == 0 || !new PPath(text2).IsFile())
			{
				return PyDict.Of("ok", false, "message", I18nCore.Tr("没有可打开的崩溃文件"));
			}
			Crash.OpenPath(text2);
			return PyDict.Of("ok", true, "message", I18nCore.Tr("已打开崩溃报告"));
		}
		case "open_gpu_hint":
			return PyDict.Of("ok", true, "message", I18nCore.Tr("显卡/OpenGL 相关崩溃：请更新显卡驱动，关闭独显强制、超采样/滤镜，并确认不是远程桌面/虚拟机缺 OpenGL。"));
		case "reset_jvm_args":
			Config.CONFIG.Set("default_jvm_args", "");
			Config.CONFIG.Save();
			try
			{
				Instance instance = _instance(obj);
				if (Py.Truthy(obj2))
				{
					PyDict pyDict3 = VersionSettings.Load(instance, obj2);
					pyDict3["jvm_args"] = "";
					VersionSettings.Save(instance, obj2, pyDict3);
				}
			}
			catch (Exception)
			{
			}
			Emit("ui_changed", new PyDict());
			return PyDict.Of("ok", true, "message", I18nCore.Tr("已清空自定义 JVM 参数"));
		default:
			return PyDict.Of("ok", false, "message", Py.Fmt(I18nCore.Tr("未知动作: {0}"), text));
		}
	}

	public object get_smart_recommendation()
	{
		return Sysinfo.GetSmartRecommendation();
	}

	public PyDict get_layout()
	{
		RequireLayoutExtension();
		(LayoutDoc doc, string profile, PyDict profiles) tuple = UiLayout.LayoutSnapshot();
		LayoutDoc item = tuple.doc;
		string item2 = tuple.profile;
		PyDict item3 = tuple.profiles;
		PyDict pyDict = new PyDict();
		foreach (KeyValuePair<string, (long, long)> item4 in UiLayout.CARD_MIN_SIZE)
		{
			pyDict[item4.Key] = Py.L(item4.Value.Item1, item4.Value.Item2);
		}
		return PyDict.Of("doc", item.ToDict(), "profile", item2, "profiles", Py.Sorted(item3.Keys.Cast<object>()), "default", UiLayout.DefaultDoc().ToDict(), "min_sizes", pyDict);
	}

	public PyDict save_layout(object doc, object profile = null)
	{
		RequireLayoutExtension();
		var (flag, text) = UiLayout.SaveCurrent(UiLayout.ParseDoc(doc) ?? throw new ValueError(I18nCore.Tr("不是有效的布局文档")), profile as string);
		return PyDict.Of("profile", text, "saved", flag);
	}

	public PyDict save_layout_profile(object name, object doc = null)
	{
		RequireLayoutExtension();
		string text = Py.Strip(Py.AsStr(Py.Or(name, ""), "strip"));
		if (text.Length == 0)
		{
			throw new ValueError(I18nCore.Tr("方案名称不能为空"));
		}
		LayoutDoc layoutDoc;
		if (doc == null)
		{
			layoutDoc = UiLayout.LoadActiveDoc();
		}
		else
		{
			layoutDoc = UiLayout.ParseDoc(doc);
			if (layoutDoc == null)
			{
				throw new ValueError(I18nCore.Tr("不是有效的布局文档"));
			}
		}
		UiLayout.SaveProfile(text, layoutDoc);
		return get_layout();
	}

	public PyDict activate_layout_profile([Def("")] object name = null)
	{
		RequireLayoutExtension();
		UiLayout.ActivateProfile(Py.AsStr(Py.Or(name, ""), "strip"));
		return get_layout();
	}

	public PyDict delete_layout_profile(object name)
	{
		RequireLayoutExtension();
		if (!UiLayout.DeleteProfile(Py.AsStr(Py.Or(name, ""), "strip")))
		{
			throw new ValueError(Py.Fmt(I18nCore.Tr("布局方案「{0}」不存在"), name));
		}
		return get_layout();
	}

	public PyDict reset_layout()
	{
		RequireLayoutExtension();
		UiLayout.ResetToDefault();
		return get_layout();
	}

	public PyDict import_layout(object doc)
	{
		RequireLayoutExtension();
		UiLayout.SaveActiveDoc(UiLayout.ParseDoc(doc) ?? throw new ValueError(I18nCore.Tr("不是有效的布局文件")));
		return get_layout();
	}

	internal Instance _instance(object name = null)
	{
		name = Py.Or(name, Instances.EffectiveDefault());
		Instance instance = new Instance(name);
		if (!LocalFs.IsDir(instance.path))
		{
			instance.Create();
		}
		else
		{
			instance.EnsureStandardDirs();
		}
		return instance;
	}

	// R36-F1:只读解析实例。目录不存在时绝不 Create()——修“手动删掉实例文件夹后又被重建”。
	// 只读后端(列举版本/存档/服务器/导出/启动命令等)一律走这里。
	internal Instance _instance_ro(object name = null)
	{
		name = Py.Or(name, Instances.EffectiveDefault());
		return Instance.LookupNamed(name);
	}

	// The editor refers to an existing instance, not a new installation. A stale
	// named target must never resolve to the shared game root or be recreated.
	private Instance _instance_existing(object name)
	{
		Instance instance = _instance_ro(name);
		if (!instance.is_root && !LocalFs.IsDir(instance.path))
			throw new InstanceError(Py.Fmt("实例 {0} 不存在。", instance.name));
		return instance;
	}

	public object get_instances()
	{
		double num = Py.Monotonic();
		List<object> inst_cache = _inst_cache;
		if (inst_cache != null && num - _inst_cache_at < 2.5)
		{
			return ((IEnumerable<object>)inst_cache).Select((Func<object, object>)((object r) => Py.DictCtor(r))).ToList();
		}
		EnsureDefaultInstance();
		List<object> list = new List<object>();
		foreach (string item in Instances.ListInstances())
		{
			Instance instance = new Instance(item);
			List<object> list2 = instance.InstalledIds();
			PyDict pyDict = instance.Meta();
			PyDict pyDict2 = (pyDict["modpack"] as PyDict) ?? new PyDict();
			object a = ((pyDict2.Count > 0) ? pyDict2["name"] : null);
			object o = Py.Or(a, pyDict["mc_version"], (list2.Count > 0) ? list2[0] : I18nCore.Tr("未安装版本"));
			list.Add(PyDict.Of("name", item, "path", instance.path, "versions", (long)list2.Count, "mc", Py.Str(o), "pack", Py.Or(a, ""), "pack_version", Py.Or((pyDict2.Count > 0) ? pyDict2["version"] : "", ""), "mc_version", Py.Or((pyDict2.Count > 0) ? pyDict2["mc_version"] : null, pyDict["mc_version"], ""), "java", instance.JavaPref(), "java_label", instance_java_label(item)));
		}
		_inst_cache = list;
		_inst_cache_at = num;
		return ((IEnumerable<object>)list).Select((Func<object, object>)((object r) => Py.DictCtor(r))).ToList();
	}

	public object get_instance_java(object name)
	{
		return _instance_ro(name).JavaPref();
	}

	public object instance_java_label(object name)
	{
		string text = (string)get_instance_java(name);
		if (text == "自动选择")
		{
			return "自动选择";
		}
		foreach (object item in AllJavasHook?.Invoke() ?? new List<object>())
		{
			if (item is PyDict pyDict && Py.Eq(pyDict["exe"], text))
			{
				return "Java " + Py.Str(Py.Or(pyDict["major"], "?"));
			}
		}
		return new PPath(text).Name;
	}

	public object get_playtime([Def("")] object instance = null)
	{
		return Playtime.GetPlaytime(Py.Or(instance, Instances.EffectiveDefault()));
	}

	public object get_all_playtime()
	{
		return Playtime.GetAllPlaytime();
	}

	public object get_total_playtime()
	{
		return Playtime.GetTotalPlaytime();
	}

	public object format_playtime(object seconds)
	{
		return Playtime.FormatDuration(seconds);
	}

	public object clear_playtime([Def("")] object instance = null, [Def("")] object version = null)
	{
		Playtime.ClearPlaytime(instance, version);
		return null;
	}

	public object list_themes()
	{
		return Themes.ListThemes();
	}

	public object save_theme(object name)
	{
		return Themes.SaveTheme(name);
	}

	public object load_theme(object name)
	{
		return Themes.LoadTheme(name);
	}

	public object delete_theme(object name)
	{
		Themes.DeleteTheme(name);
		return null;
	}

	public object import_theme(object path)
	{
		return Themes.ImportTheme(path);
	}

	public object export_theme(object name, object dest)
	{
		return Themes.ExportTheme(name, dest);
	}

	public object list_global_mods()
	{
		return GlobalMods.ListEntries();
	}

	public object set_global_mod_enabled(object filename, object enabled)
	{
		return GlobalMods.SetEnabled(filename, enabled);
	}

	public object catalog_favorites()
	{
		return Py.ListCtor(Py.Or(Config.CONFIG.Get("catalog_favorites"), new List<object>()));
	}

	private static List<object> FavKey(object r)
	{
		PyDict pyDict = (r as PyDict) ?? throw new AttributeError("'" + Py.TypeName(r) + "' object has no attribute 'get'");
		return new List<object>
		{
			Py.S(pyDict["source"]),
			Py.Str(Py.Or(Py.Or(pyDict["slug"], pyDict["id"], pyDict["name"]), ""))
		};
	}

	public object toggle_favorite(object item)
	{
		List<object> list = Py.ListCtor(Py.Or(Config.CONFIG.Get("catalog_favorites"), new List<object>()));
		List<object> list2 = FavKey(item);
		List<object> list3 = new List<object>();
		bool flag = false;
		foreach (object item2 in list)
		{
			List<object> list4 = FavKey(item2);
			if (Py.Eq(list4[0], list2[0]) && Py.Eq(list4[1], list2[1]))
			{
				flag = true;
			}
			else
			{
				list3.Add(item2);
			}
		}
		if (!flag)
		{
			PyDict pyDict = (PyDict)item;
			list3.Add(PyDict.Of("name", pyDict["name"], "source", pyDict["source"], "slug", pyDict["slug"], "id", pyDict["id"]));
		}
		Config.CONFIG.Set("catalog_favorites", list3);
		Config.CONFIG.Save();
		return list3;
	}

	public object help_articles([Def("")] object query = null)
	{
		return (from a in HelpContent.SearchArticles(query)
			select _localize_article(a)).ToList();
	}

	public object help_article(object article_id)
	{
		return _localize_article(HelpContent.GetArticle(article_id) ?? new PyDict());
	}

	private static object _localize_article(object article)
	{
		if (!(article is PyDict pyDict) || !Py.Truthy(pyDict["title"]))
		{
			return article;
		}
		PyDict pyDict2 = new PyDict(pyDict);
		pyDict2["title"] = I18nCore.Tr(Py.Str(pyDict2["title"]));
		return pyDict2;
	}

	public object feedback_history()
	{
		return Feedback.History();
	}

	public object cached_news()
	{
		return News.LoadCached();
	}

	private static bool _is_offline_account(object account)
	{
		string text = Py.S(account);
		if (text.Length != 0 && !(text == "离线模式"))
		{
			return text == I18nCore.Tr("离线模式");
		}
		return true;
	}

	public object skin_urls([Def("")] object account_name = null)
	{
		PyDict account = ((!_is_offline_account(account_name)) ? (accounts.GetAccount(account_name) ?? PyDict.Of("type", "offline", "name", account_name)) : PyDict.Of("type", "offline", "name", "Steve"));
		return PyDict.Of("avatar", Skin.AvatarUrl(account), "body", Skin.BodyUrl(account));
	}

	public object authlib_presets()
	{
		return ((IEnumerable<string[]>)Authlib.PRESETS).Select((Func<string[], object>)((string[] p) => PyDict.Of("name", p[0], "api", p[1]))).ToList();
	}

	public object java_vendor_list()
	{
		return Java.JavaVendorList();
	}

	public object java_vendor_label(object vendor)
	{
		return Java.JavaVendorLabel(vendor);
	}

	public object thumb_path(object url)
	{
		return Thumbnails.ThumbPath(url);
	}

	public object is_game_running() => _game_on();

	public object export_content(object kind, object name, [Def("")] object dest_dir = null, [Def("")] object version = null, [Def("")] object instance = null)
	{
		Instance target = _instance_existing(instance);
		return ContentExport.ExportOne(target, kind, name, dest_dir, ExistingModProfile(target, version));
	}

	public object export_contents(object kind, object names, [Def("")] object dest_dir = null, [Def("")] object version = null, [Def("")] object instance = null)
	{
		Instance target = _instance_existing(instance);
		return ContentExport.ExportMany(target, kind, names, dest_dir, ExistingModProfile(target, version));
	}

	public object get_version_list()
	{
		object obj = Utils.ReadJson(PPath.Join(Utils.ROOT, "cache", "version_manifest.json"));
		PyDict pyDict = (Py.Truthy(obj) ? (obj as PyDict) : null);
		if (obj != null && Py.Truthy(obj) && pyDict == null)
		{
			throw new AttributeError("'" + Py.TypeName(obj) + "' object has no attribute 'get'");
		}
		PyDict pyDict2 = new PyDict();
		if ((pyDict?.Get("versions", new List<object>()) ?? new List<object>()) is List<object> list)
		{
			foreach (object item in list)
			{
				if (item is PyDict pyDict3 && Py.Truthy(pyDict3["id"]))
				{
					if (pyDict3["id"] is PyDict || pyDict3["id"] is List<object>)
					{
						throw new TypeError("unhashable type: '" + Py.TypeName(pyDict3["id"]) + "'");
					}
					pyDict2[Py.HashKey(pyDict3["id"])] = pyDict3;
				}
			}
		}
		return _version_rows(pyDict2);
	}

	internal static List<object> _version_rows(PyDict versions)
	{
		List<PyDict> list = new List<PyDict>();
		foreach (KeyValuePair<string, object> version in versions)
		{
			PyDict pyDict = (version.Value as PyDict) ?? new PyDict();
			object obj = Py.Or(pyDict["type"], "snapshot");
			string text = ((!Py.Eq(obj, "release")) ? ((!Py.Eq(obj, "old_alpha") && !Py.Eq(obj, "old_beta")) ? "snapshot" : ((string)obj)) : "release");
			list.Add(PyDict.Of("version", version.Key, "type", text, "date", Py.Slice(Py.Str(Py.Or(pyDict["releaseTime"], pyDict["time"], "")), 0, 10)));
		}
		return Py.Sorted(list, (PyDict r) => r["date"], reverse: true).Cast<object>().ToList();
	}

	private static byte[] B64DecodeStrict(string raw)
	{
		if (!_B64_OK.IsMatch(raw))
		{
			return null;
		}
		string text = raw.TrimEnd('=');
		int num = raw.Length - text.Length;
		int length = text.Length;
		if (raw.Length % 4 != 0)
		{
			return null;
		}
		if (num != (4 - length % 4) % 4)
		{
			return null;
		}
		try
		{
			return Convert.FromBase64String(raw);
		}
		catch (FormatException)
		{
			return null;
		}
	}

	public object stash_upload(object name, object data)
	{
		string text = Py.Strip(Py.AsStr(Py.Or(data, ""), "strip"));
		byte[] array = B64DecodeStrict(text.StartsWith("data:") ? Py.Split(text, ",", 1).Last() : text);
		if (array == null)
		{
			throw new ValueError(I18nCore.Tr("上传的数据不是有效的 base64"));
		}
		if (array.Length == 0)
		{
			throw new ValueError(I18nCore.Tr("上传的文件是空的"));
		}
		string text2 = Py.AsStr(Py.Or(name, ""), "__fspath__");
		string input = (Utils.IS_WINDOWS ? text2.Substring(Math.Max(text2.LastIndexOf('/'), text2.LastIndexOf('\\')) + 1) : text2.Substring(text2.LastIndexOf('/') + 1));
		string text3 = Py.Strip(_UPLOAD_BAD.Replace(input, "_"), " .");
		string text4 = PPath.Join(Utils.ROOT, "uploads");
		Directory.CreateDirectory(PPath.Abs(text4));
		_prune_uploads(text4, 86400L);
		string text5 = PPath.Join(text4, (text3.Length > 0) ? text3 : "upload.bin");
		FileStream stream;
		try { stream = new FileStream(PPath.Abs(text5), FileMode.CreateNew, FileAccess.Write, FileShare.None); }
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && LocalFs.Exists(text5))
		{
			PPath pPath = new PPath(text5);
			text5 = PPath.Join(text4, pPath.Stem + "-" + Guid.NewGuid().ToString("N") + pPath.Suffix);
			stream = new FileStream(PPath.Abs(text5), FileMode.CreateNew, FileAccess.Write, FileShare.None);
		}
		try { using (stream) stream.Write(array, 0, array.Length); }
		catch
		{
			try { File.Delete(PPath.Abs(text5)); }
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
			throw;
		}
		return text5;
	}

	private static void _prune_uploads(string folder, long keep_seconds = 86400L)
	{
		double num = Py.Time() - (double)keep_seconds;
		foreach (string item in LocalFs.Children(folder))
		{
			try
			{
				if (LocalFs.IsFile(item) && LocalFs.MTime(item) < num)
				{
					File.Delete(PPath.Abs(item));
				}
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
			}
		}
	}

	public object collect_sysinfo([Def(false)] object force = null, [Def(false)] object scan_system_java = null)
	{
		return Sysinfo.Collect(Py.Truthy(force), Py.Truthy(scan_system_java));
	}

	public object sysinfo_text(object info = null)
	{
		return Sysinfo.FormatText(info);
	}

	public object submit_feedback(object category, object title, object body, [Def("")] object contact = null, [Def(true)] object include_sysinfo = null)
	{
		return Feedback.Submit(category, title, body, contact, include_sysinfo);
	}

	public object submit_crash_feedback(object report, [Def("")] object extra = null)
	{
		return Feedback.SubmitCrash(report, extra);
	}

	public object submit_crash_report([Def("")] object task_id = null)
	{
		object obj = get_crash(task_id);
		if (!Py.Truthy(obj))
		{
			throw new LaunchError(I18nCore.Tr("没有可上传的崩溃报告"));
		}
		return Py.Or(Feedback.SubmitCrash(obj)["message"], I18nCore.Tr("已上传"));
	}

	public object check_update()
	{
		return Updater.Check();
	}

	public object fetch_news()
	{
		return News.Fetch();
	}

	public object start_self_update()
	{
		return StartTask("更新启动器", delegate(TaskContext ctx)
		{
			PyDict pyDict = Updater.Check(_dm(ctx));
			if (!Py.Truthy(pyDict["ok"])) throw new InvalidOperationException(Py.S(pyDict["message"]));
			if (!Py.Truthy(pyDict["has_update"]))
			{
				return Py.Str(Py.Or(pyDict["message"], I18nCore.Tr("已是最新")));
			}
			ctx.Log(Py.Str(Py.Or(pyDict["message"], I18nCore.Tr("下载更新"))));
			string text = Updater.Download(pyDict, _dm(ctx));
			ctx.Log("更新包已下载: " + text);
			Emit("update_staged", PyDict.Of("package", text, "version", Py.Or(pyDict["latest"], "")));
			return I18nCore.Tr("更新包已下载，重启启动器即可完成更新");
		});
	}

	public object detect_official_launcher()
	{
		return OfficialMigrate.DetectOfficial();
	}

	public object official_launcher_dir()
	{
		return OfficialMigrate.OfficialDir();
	}

	public object scan_official_versions()
	{
		return OfficialMigrate.ScanVersions(OfficialMigrate.OfficialDir());
	}

	public object import_existing_folder(object path, [Def(null)] object name = null)
	{
		string src = PPath.Norm(Py.SS(path));
		if (src.Length == 0 || !LocalFs.IsDir(src) || !LocalFs.IsDir(PPath.Join(src, "versions")))
		{
			throw new ValueError(I18nCore.Tr("选中的文件夹不是游戏目录（需要包含 versions 子目录）"));
		}
		string srcKey = PPath.Abs(src).TrimEnd('\\', '/');
		foreach (string item in Instances.ListInstances())
		{
			string other = PPath.Abs(Instances.GetInstancePath(item)).TrimEnd('\\', '/');
			if (string.Equals(other, srcKey, Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
			{
				throw new ValueError(I18nCore.Tr("这个文件夹已经在实例列表里了"));
			}
		}
		if (OfficialMigrate.ScanVersions(src).Count == 0)
		{
			throw new ValueError(I18nCore.Tr("这个文件夹的 versions 里没有可用的版本（需要 versions/<版本名>/<版本名>.json）"));
		}
		string text2 = Instances.UniqueInstanceName(Py.Truthy(name) ? Py.SS(name) : new PPath(src).Name);
		return StartTask(I18nCore.Tr("导入文件夹 ") + text2, delegate(TaskContext ctx)
		{
			ctx.Log(I18nCore.Tr("正在从 ") + src + I18nCore.Tr(" 导入到实例 ") + text2);
			ctx.Progress(1L, 3L, I18nCore.Tr("扫描版本"));
			List<object> list = Py.ListOr(Py.Or(OfficialMigrate.Migrate(src, text2, wantVersions: true, wantAssets: true, wantAccounts: false)["versions"], new List<object>()));
			ctx.Progress(3L, 3L, I18nCore.Tr("完成"));
			string msg = Py.Fmt(I18nCore.Tr("已导入 {0} 个版本"), (long)list.Count);
			ctx.Log(msg);
			CONFIG.Set("default_instance", text2);
			CONFIG.Save();
			Emit("ui_changed", new PyDict());
			return msg;
		});
	}

	public object migrate_official_launcher([Def("default")] object instance = null)
	{
		return StartTask("导入官方启动器", delegate(TaskContext ctx)
		{
			string text = OfficialMigrate.OfficialDir();
			ctx.Log("正在从 " + text + " 迁移…");
			ctx.Progress(1L, 3L, I18nCore.Tr("扫描版本"));
			List<object> list = OfficialMigrate.ScanVersions(text);
			if (list.Count == 0)
			{
				ctx.Log(I18nCore.Tr("未发现版本"));
				return I18nCore.Tr("无版本可导入");
			}
			ctx.Log($"发现 {list.Count} 个版本");
			ctx.Progress(2L, 3L, Py.Fmt(I18nCore.Tr("导入 {0} 个版本（含依赖库）"), (long)list.Count));
			PyDict pyDict = OfficialMigrate.Migrate(text, instance);
			List<object> list2 = Py.ListOr(Py.Or(pyDict["versions"], new List<object>()));
			List<object> list3 = Py.ListOr(Py.Or(pyDict["accounts"], new List<object>()));
			ctx.Log($"已导入 {list2.Count} 个版本（含各版本用到的 libraries）");
			if (list3.Count > 0)
			{
				ctx.Log("已导入账号: " + string.Join("、", list3.Select(Py.Str)));
				ctx.Log(I18nCore.Tr("官方只存了访问令牌、没有刷新令牌，过期后需要重新登录"));
			}
			Emit("ui_changed", new PyDict());
			string text2 = Py.Fmt(I18nCore.Tr("已导入 {0} 个版本"), (long)list2.Count);
			if (list3.Count > 0)
			{
				text2 += Py.Fmt(I18nCore.Tr("、{0} 个账号"), (long)list3.Count);
			}
			return text2;
		});
	}

	public object fetch_version_list()
	{
		return _version_rows(Manifest.ListRemoteVersions(new DownloadManager(2L)) ?? new PyDict());
	}

	public object list_loader_versions(object mc_version, object loader)
	{
		return LoaderMeta.ListLoaderVersions(new DownloadManager(2L), mc_version, loader);
	}

	public object backup_save(object instance, object name, [Def("")] object version = null)
	{
		return StartTask("备份存档 " + Py.Str(name), delegate(TaskContext ctx)
		{
			PyDict pyDict = Saves.BackupSave(_instance_existing(instance), name, version, delegate(string text, long cur, long total)
			{
				ctx.Progress(cur, total, text);
			});
			ctx.Log("备份完成: " + Py.Str(pyDict["path"]));
			Emit("ui_changed", new PyDict());
			return Py.Fmt(I18nCore.Tr("已备份到 {0}"), pyDict["name"]);
		});
	}

	public object list_save_backups(object instance, [Def("")] object name = null, [Def("")] object version = null)
	{
		return Saves.ListBackups(_instance_ro(instance), name, version);
	}

	public object restore_save_backup(object instance, object backup_name, [Def("")] object version = null, [Def(false)] object overwrite = null)
	{
		PyDict result = Saves.RestoreBackup(_instance_existing(instance), backup_name, version, "", Py.Truthy(overwrite));
		Emit("ui_changed", new PyDict());
		return result;
	}

	public object delete_save_backup(object instance, object backup_name, [Def("")] object version = null)
	{
		Saves.DeleteBackup(_instance_existing(instance), backup_name, version);
		Emit("ui_changed", new PyDict());
		return null;
	}

	public object export_save(object instance, object name, object dest, [Def("")] object version = null)
	{
		return Saves.ExportSave(_instance_ro(instance), name, dest, version);
	}

	public object list_saves(object instance, [Def("")] object version = null)
	{
		return Saves.ListSaves(_instance_ro(instance), version);
	}

	public object delete_save(object instance, object name, [Def("")] object version = null)
	{
		Saves.DeleteSave(_instance_existing(instance), name, version);
		return null;
	}

	public object open_save(object instance, object name, [Def("")] object version = null)
	{
		return Saves.OpenSave(_instance_ro(instance), name, version);
	}

	public object install_datapack_into_save(object instance, object filename, object save_name, [Def("")] object version = null)
	{
		return Saves.InstallDatapackIntoSave(_instance_existing(instance), filename, save_name, version);
	}

	public object list_media(object instance, object kind, [Def("")] object version = null)
	{
		return Saves.ListMedia(_instance_ro(instance), kind, version);
	}

	public object open_media(object path)
	{
		return Crash.OpenPath(path);
	}

	public object list_servers([Def("")] object instance = null)
	{
		return Servers.ListServers(_instance_ro(instance));
	}

	private Instance _server_instance(object name)
	{
		Instance instance = _instance_existing(name);
		if (!LocalFs.IsDir(instance.path)) instance.Create();
		else instance.EnsureStandardDirs();
		return instance;
	}

	public object add_server(object instance, object name, object ip, [Def(25565L)] object port = null, [Def("")] object description = null)
	{
		return Servers.AddServer(_server_instance(instance), name, ip, port, description);
	}

	public object update_server(object instance, object index, [VarKw] PyDict kwargs = null)
	{
		return Servers.UpdateServer(_server_instance(instance), index, kwargs, kwargs?.Get("expected") as PyDict);
	}

	[RpcHidden]
	public object delete_server(object instance, object index) => delete_server(instance, index, null);

	public object delete_server(object instance, object index, [Def(null)] PyDict expected = null)
	{
		Servers.DeleteServer(_server_instance(instance), index, expected);
		return null;
	}

	public object import_servers(object instance, object text)
	{
		return Servers.ImportServersTxt(_server_instance(instance), text);
	}

	public object export_servers(object instance)
	{
		return Servers.ExportServersTxt(_instance_ro(instance));
	}

	public object get_setting(object key, object @default = null)
	{
		PyDict settings = get_settings();
		if (key is PyDict || key is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(key) + "'");
		}
		if (!(key is string key2))
		{
			return @default;
		}
		return settings.Get(key2, @default);
	}

	public PyDict get_settings()
	{
		PyDict pyDict = new PyDict(_settings_full());
		string[] sECRET_SETTING_KEYS = _SECRET_SETTING_KEYS;
		foreach (string text in sECRET_SETTING_KEYS)
		{
			string text2 = Py.Strip(Py.S(CONFIG.Get(text)));
			pyDict[text] = "";
			pyDict[text + "_set"] = text2.Length > 0;
			pyDict[text + "_hint"] = _secret_hint(text2);
		}
		return pyDict;
	}

	internal PyDict _with_stored_secrets(object settings)
	{
		PyDict pyDict = ((settings is PyDict other) ? new PyDict(other) : new PyDict());
		PyDict pyDict2 = _settings_full();
		string[] sECRET_SETTING_KEYS = _SECRET_SETTING_KEYS;
		foreach (string key in sECRET_SETTING_KEYS)
		{
			if (Py.Strip(Py.S(pyDict.Get(key))).Length == 0)
			{
				pyDict[key] = Py.Strip(Py.S(CONFIG.Get(key)));
			}
		}
		foreach (string item in new List<string>(pyDict.Keys))
		{
			if (item.EndsWith("_set") || item.EndsWith("_hint"))
			{
				pyDict.Pop(item);
			}
		}
		foreach (KeyValuePair<string, object> item2 in pyDict2)
		{
			pyDict.SetDefault(item2.Key, item2.Value);
		}
		return pyDict;
	}

	private static string StripAttr(object v)
	{
		return Py.Strip(Py.AsStr(v, "strip"));
	}

	internal PyDict _settings_full()
	{
		LauncherConfig c = CONFIG;
		PyDict pyDict = new PyDict();
		pyDict["share_libraries"] = Py.Truthy(GD("shared_libraries", false));
		pyDict["share_assets"] = Py.Truthy(GD("shared_assets", false));
		pyDict["download_threads"] = Py.Int(GD("download_threads", 8L));
		pyDict["download_segments"] = Py.Int(GD("download_segments", 4L));
		pyDict["default_memory_mb"] = Py.Int(GD("memory_mb", 4096L));
		pyDict["default_resolution"] = Py.L(Py.Int(GD("width", 854L)), Py.Int(GD("height", 480L)));
		pyDict["ms_client_id"] = Py.Or(G("microsoft_client_id"), "");
		pyDict["curseforge_api_key"] = Py.Or(G("curseforge_api_key"), "");
		// 内置网关的地址和令牌只在 Client.ResolveEndpoint 里用，不往设置里填，界面和导出都看不到
		pyDict["ai_base_url"] = StripAttr(Py.Or(G("ai_base_url"), ""));
		pyDict["ai_api_key"] = StripAttr(Py.Or(G("ai_api_key"), ""));
		pyDict["ai_mode"] = Client.Mode(PyDict.Of("ai_mode", G("ai_mode"), "ai_base_url", pyDict["ai_base_url"]));
		pyDict["ai_model"] = Py.S(G("ai_model"));
		pyDict["ai_confirm_writes"] = Py.Truthy(GD("ai_confirm_writes", true));
		pyDict["ai_permission_mode"] = Permission.NormalizePermissionMode(G("ai_permission_mode"), Py.Truthy(GD("ai_confirm_writes", true)));
		pyDict["ai_permission_rules"] = Py.ListCtor(Py.Or(G("ai_permission_rules"), new List<object>()));
		pyDict["ai_permission_dont_ask"] = Py.Truthy(GD("ai_permission_dont_ask", false));
		// 上下文窗口 / 输出上限的唯一口径:窗口走 ContextWindow(内置网关强制 264,192,自定义按用户值夹取),
		// 输出上限默认 8192、夹在 512–32768(requested 不含「已降级到的档位」)。
		pyDict["ai_context_window"] = ContextWindow.Clamp(Py.Int(Py.Or(G("ai_context_window"), ContextWindow.DefaultCustomTokens)));
		pyDict["ai_max_tokens"] = Client.RequestedMaxTokens(PyDict.Of("ai_max_tokens", G("ai_max_tokens")));
		pyDict["ai_fallback_model"] = Py.S(G("ai_fallback_model"));
		pyDict["root"] = Utils.ROOT;
		pyDict["feedback_url"] = Py.Or(G("feedback_url"), "http://114.66.28.184:53611", "");
		pyDict["feedback_heartbeat"] = Py.Truthy(GD("feedback_heartbeat", true));
		object obj = G("feedback_consent");
		bool flag = false;
		int num;
		if (obj is bool)
		{
			flag = (bool)obj;
			num = 1;
		}
		else
		{
			num = 0;
		}
		pyDict["feedback_consent"] = (byte)(num & (flag ? 1 : 0)) != 0;
		pyDict["default_isolation"] = Py.Or(G("default_isolation"), "none");
		pyDict["default_jvm_args"] = Py.Or(G("default_jvm_args"), "");
		pyDict["update_url"] = Py.Or(G("update_url"), "");
		pyDict["download_source"] = Py.Or(G("download_source"), "auto");
		pyDict["community_source"] = Py.Or(G("community_source"), "auto");
		pyDict["use_system_proxy"] = Py.Truthy(GD("use_system_proxy", true));
		pyDict["launcher_visibility"] = Py.Or(G("launcher_visibility"), "keep");
		pyDict["gc_preset"] = Py.Or(G("gc_preset"), "auto");
		pyDict["download_limit_kbps"] = Py.Int(Py.Or(G("download_limit_kbps"), 0L));
		pyDict["auto_check_update"] = Py.Truthy(GD("auto_check_update", true));
		pyDict["custom_homepage"] = Py.Or(G("custom_homepage"), "");
		pyDict["homepage_mode"] = Py.Or(G("homepage_mode"), "news");
		pyDict["window_mode"] = Py.Or(G("window_mode"), "window");
		pyDict["game_dir"] = c.instances_dir;
		pyDict["offline_skin"] = Py.Or(G("offline_skin"), "default");
		pyDict["default_java"] = Py.Or(G("default_java"), "");
		pyDict["default_instance"] = Py.Or(G("default_instance"), "default");
		pyDict["ui_dark"] = Py.Truthy(GD("ui_dark", false));
		pyDict["theme_color"] = Py.Or(_norm_theme_color(G("theme_color")), "#2E9B6B");
		pyDict["ui_bg_preset"] = _norm_bg_preset(G("ui_bg_preset"));
		pyDict["ui_background"] = Py.Or(G("ui_background"), "");
		pyDict["ui_background_folder"] = Py.Or(G("ui_background_folder"), "");
		pyDict["ui_background_shuffle"] = Py.Truthy(GD("ui_background_shuffle", false));
		pyDict["ui_background_interval"] = _clamp_int(GD("ui_background_interval", 10L), 1L, 1440L, 10L);
		pyDict["ui_background_history"] = Config.HistoryPaths(G("ui_background_history"));
		pyDict["ui_background_blur"] = _clamp_int(GD("ui_background_blur", 0L), 0L, 40L, 0L);
		pyDict["ui_background_dim"] = _clamp_int(GD("ui_background_dim", 0L), 0L, 80L, 0L);
		pyDict["ui_sidebar_opacity"] = _clamp_opacity(GD("ui_sidebar_opacity", 100L));
		pyDict["ui_window_aspect"] = _window_aspect(G("ui_window_aspect"));
		pyDict["ui_motion"] = Py.Truthy(GD("ui_motion", true));
		pyDict["ui_fly_animation"] = Py.Truthy(GD("ui_fly_animation", true));
		pyDict["ui_fly_duration_ms"] = Py.Int(Py.Or(GD("ui_fly_duration_ms", 620L), 620L));
		pyDict["first_run"] = Py.Truthy(GD("first_run", true));
		pyDict["skip_assets"] = Py.Truthy(GD("skip_assets", false));
		pyDict["allow_multi_instance"] = Py.Truthy(GD("allow_multi_instance", false));
		pyDict["show_hidden_versions"] = Py.Truthy(GD("show_hidden_versions", false));
		pyDict["export_dir"] = Py.Or(G("export_dir"), "");
		pyDict["default_priority"] = Py.Or(G("default_priority"), "normal");
		pyDict["global_mods_dir"] = Py.Or(G("global_mods_dir"), "");
		pyDict["instances_dir"] = Py.Str(Py.Or(G("instances_dir"), ".minecraft"));
		pyDict["ui_nav_order"] = Py.ListCtor(Py.Or(G("ui_nav_order"), new List<object>()));
		pyDict["ui_nav_pinned"] = Py.ListCtor(Py.Or(G("ui_nav_pinned"), new List<object>()));
		pyDict["ui_nav_hidden"] = Py.ListCtor(Py.Or(G("ui_nav_hidden"), new List<object>()));
		pyDict["ui_nav_style"] = Py.Or(G("ui_nav_style"), "");
		pyDict["ui_nav_defaults"] = Py.Or(G("ui_nav_defaults"), "");
		pyDict["ui_nav_groups"] = _nav_groups(G("ui_nav_groups"));
		pyDict["ui_section_members"] = _nav_members(G("ui_section_members"));
		pyDict["ui_sidebar_width"] = Py.Int(Py.Or(G("ui_sidebar_width"), 0L));
		// 插件市场（DESIGN §9）：未配置时只使用官方索引
		List<string> marketIndexes = Py.ListOr(G("plugin_market_indexes")).Select(Py.S).Where((string u) => u.Trim().Length > 0).ToList();
		pyDict["plugin_market_indexes"] = (marketIndexes.Count > 0) ? marketIndexes.Cast<object>().ToList() : Plugins.PluginMarket.DefaultIndexUrls.Cast<object>().ToList();
		// Preserve disabled rows so a user can opt in or restore an older preference.
		{
			var mirrorsOut = Plugins.PluginMarket.SettingsMirrors(c.Get(Plugins.PluginMarket.SettingMirrors));
			pyDict["plugin_mirrors"] = mirrorsOut.Select((Plugins.PluginMarket.GhMirror m) => (object)PyDict.Of(
				"id", m.Id,
				"name", m.Label,
				"raw_prefix", m.RawPrefix,
				"download_prefix", m.DownloadPrefix,
				"enabled", m.Enabled,
				"priority", (long)m.Priority)).ToList();
		}
		pyDict["plugin_allow_unverified"] = Py.Truthy(GD("plugin_allow_unverified", false));
		return pyDict;
		object G(string k)
		{
			return c.Get(k);
		}
		object GD(string k, object d)
		{
			return c.Get(k, d);
		}
	}

	internal PyDict _current_background()
	{
		return PyDict.Of("image", Py.S(CONFIG.Get("ui_background")), "folder", Py.S(CONFIG.Get("ui_background_folder")));
	}

	internal void _after_background_change()
	{
		Emit("ui_changed", new PyDict());
	}

	public List<object> background_history()
	{
		return Config.BackgroundHistory().images;
	}

	public bool can_undo_background()
	{
		return Config.BackgroundHistory().images.Count > 0;
	}

	public PyDict undo_background()
	{
		var (list, list2) = Config.BackgroundHistory();
		if (list.Count == 0)
		{
			return _current_background();
		}
		PyDict pyDict = PyDict.Of("image", list[list.Count - 1], "folder", list2[list2.Count - 1]);
		list.RemoveAt(list.Count - 1);
		list2.RemoveAt(list2.Count - 1);
		CONFIG.Update(PyDict.Of("ui_background_history", list, "ui_background_folder_history", list2, "ui_background", pyDict["image"], "ui_background_folder", pyDict["folder"]));
		CONFIG.Save();
		_after_background_change();
		return pyDict;
	}

	public PyDict reset_background()
	{
		PyDict pyDict = PyDict.Of("image", Py.S(Config.DEFAULT_CONFIG.Get("ui_background")), "folder", Py.S(Config.DEFAULT_CONFIG.Get("ui_background_folder")));
		PyDict pyDict2 = _current_background();
		PyDict pyDict3 = PyDict.Of("ui_background", pyDict["image"], "ui_background_folder", pyDict["folder"]);
		if (!Py.Eq(pyDict2, pyDict))
		{
			(List<object> images, List<object> folders) tuple = Config.PushBackgroundHistory(pyDict2["image"], pyDict2["folder"]);
			List<object> item = tuple.images;
			List<object> item2 = tuple.folders;
			pyDict3["ui_background_history"] = item;
			pyDict3["ui_background_folder_history"] = item2;
		}
		CONFIG.Update(pyDict3);
		CONFIG.Save();
		_after_background_change();
		return pyDict;
	}

	public object update_settings(object settings = null, [VarKw] PyDict extra = null)
	{
		if (extra != null && extra.ContainsKey("data"))
		{
			throw new TypeError("BackendAPI.save_settings() got multiple values for argument 'data'");
		}
		save_settings(settings, extra);
		return null;
	}

	private static object Idx(object seq, int i)
	{
		if (seq is List<object> list)
		{
			if (i >= list.Count)
			{
				throw new IndexError("list index out of range");
			}
			return list[i];
		}
		if (seq is string text)
		{
			if (i >= text.Length)
			{
				throw new IndexError("string index out of range");
			}
			return text[i].ToString();
		}
		if (seq is PyDict)
		{
			throw new KeyError((long)i);
		}
		throw new TypeError("'" + Py.TypeName(seq) + "' object is not subscriptable");
	}

	private static string StripOrEmpty(object v)
	{
		return Py.Strip(Py.AsStr(Py.Or(v, ""), "strip"));
	}

	public object save_settings(object data = null, [VarKw] PyDict extra = null)
	{
		PyDict d = new PyDict();
		if (data is PyDict other)
		{
			d.Update(other);
		}
		if (extra != null)
		{
			d.Update(extra);
		}
		PyDict pyDict = new PyDict();
		if (Has("default_resolution"))
		{
			object seq = Py.Or(G("default_resolution"), Py.L(854, 480));
			pyDict["width"] = Py.Int(Idx(seq, 0));
			pyDict["height"] = Py.Int(Idx(seq, 1));
		}
		if (Has("share_libraries"))
		{
			pyDict["shared_libraries"] = Py.Truthy(G("share_libraries"));
		}
		if (Has("share_assets"))
		{
			pyDict["shared_assets"] = Py.Truthy(G("share_assets"));
		}
		if (Has("download_threads"))
		{
			pyDict["download_threads"] = Py.Int(Py.Or(G("download_threads"), 8L));
		}
		if (Has("download_segments"))
		{
			pyDict["download_segments"] = Math.Max(1L, Math.Min(16L, Py.Int(Py.Or(G("download_segments"), 1L))));
		}
		if (Has("default_memory_mb"))
		{
			pyDict["memory_mb"] = Py.Int(Py.Or(G("default_memory_mb"), 4096L));
		}
		if (Has("ms_client_id"))
		{
			string text = StripOrEmpty(G("ms_client_id"));
			pyDict["microsoft_client_id"] = ((text.Length > 0) ? text : CONFIG.Get("microsoft_client_id"));
		}
		string[] sECRET_SETTING_KEYS = _SECRET_SETTING_KEYS;
		bool flag = false;
		string[] array = sECRET_SETTING_KEYS;
		foreach (string text2 in array)
		{
			object obj = d.Get(text2 + "_clear");
			int num;
			if (obj is bool)
			{
				flag = (bool)obj;
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (((uint)num & (flag ? 1u : 0u)) != 0)
			{
				pyDict[text2] = "";
			}
			else if (Has(text2))
			{
				string text3 = Py.Strip(Py.S(G(text2)));
				if (text3.Length > 0)
				{
					pyDict[text2] = (_is_builtin_secret(text2, text3) ? "" : text3);
				}
			}
		}
		if (Has("ai_mode"))
		{
			pyDict["ai_mode"] = (Py.Lower(Py.Strip(Py.S(G("ai_mode")))) == "custom") ? "custom" : "builtin";
		}
		if (Has("ai_base_url"))
		{
			pyDict["ai_base_url"] = StripOrEmpty(G("ai_base_url"));
		}
		if (Has("ai_model"))
		{
			pyDict["ai_model"] = StripOrEmpty(G("ai_model"));
		}
		if (Has("ai_permission_mode"))
		{
			string text4 = Py.S(G("ai_permission_mode"));
			if (!_PERM_MODES.Contains(text4))
			{
				text4 = ((Has("ai_confirm_writes") ? Py.Truthy(d.Req("ai_confirm_writes")) : Py.Truthy(CONFIG.Get("ai_confirm_writes", true))) ? "default" : "yolo");
			}
			pyDict["ai_permission_mode"] = text4;
		}
		if (Has("ai_confirm_writes"))
		{
			pyDict["ai_confirm_writes"] = Py.Truthy(G("ai_confirm_writes"));
		}
		if (Has("ai_permission_rules"))
		{
			pyDict["ai_permission_rules"] = Py.ListCtor(Py.Or(G("ai_permission_rules"), new List<object>()));
		}
		if (Has("ai_permission_dont_ask"))
		{
			pyDict["ai_permission_dont_ask"] = Py.Truthy(G("ai_permission_dont_ask"));
		}
		if (Has("ai_context_window"))
		{
			pyDict["ai_context_window"] = ContextWindow.Clamp(Py.Int(Py.Or(G("ai_context_window"), ContextWindow.DefaultCustomTokens)));
		}
		if (Has("ai_max_tokens"))
		{
			pyDict["ai_max_tokens"] = Client.RequestedMaxTokens(PyDict.Of("ai_max_tokens", G("ai_max_tokens")));
		}
		if (Has("ai_fallback_model"))
		{
			pyDict["ai_fallback_model"] = Py.Strip(Py.S(G("ai_fallback_model")));
		}
		if (Has("feedback_url"))
		{
			pyDict["feedback_url"] = StripOrEmpty(G("feedback_url"));
		}
		if (Has("feedback_heartbeat"))
		{
			pyDict["feedback_heartbeat"] = Py.Truthy(G("feedback_heartbeat"));
		}
		if (Has("feedback_consent"))
		{
			pyDict["feedback_consent"] = Py.Truthy(G("feedback_consent"));
		}
		if (Has("default_isolation"))
		{
			pyDict["default_isolation"] = Py.Or(G("default_isolation"), "none");
		}
		if (Has("default_jvm_args"))
		{
			pyDict["default_jvm_args"] = Py.Or(G("default_jvm_args"), "");
		}
		if (Has("update_url"))
		{
			pyDict["update_url"] = Py.Or(G("update_url"), "");
		}
		if (Has("download_source"))
		{
			pyDict["download_source"] = Py.Or(G("download_source"), "auto");
		}
		if (Has("community_source"))
		{
			pyDict["community_source"] = Py.Or(G("community_source"), "auto");
		}
		if (Has("use_system_proxy"))
		{
			pyDict["use_system_proxy"] = Py.Truthy(G("use_system_proxy"));
		}
		array = new string[8] { "launcher_visibility", "gc_preset", "custom_homepage", "homepage_mode", "window_mode", "offline_skin", "instances_dir", "default_java" };
		foreach (string text5 in array)
		{
			if (Has(text5))
			{
				pyDict[text5] = G(text5);
			}
		}
		if (Has("default_instance"))
		{
			string text6 = Py.Strip(Py.S(G("default_instance")));
			if (text6.Length > 0)
			{
				pyDict["default_instance"] = text6;
			}
		}
		if (Has("download_limit_kbps"))
		{
			pyDict["download_limit_kbps"] = Py.Int(Py.Or(G("download_limit_kbps"), 0L));
		}
		if (Has("auto_check_update"))
		{
			pyDict["auto_check_update"] = Py.Truthy(G("auto_check_update"));
		}
		if (Has("skip_assets"))
		{
			pyDict["skip_assets"] = Py.Truthy(G("skip_assets"));
		}
		if (Has("ui_dark"))
		{
			pyDict["ui_dark"] = Py.Truthy(G("ui_dark"));
		}
		if (Has("theme_color"))
		{
			string text7 = _norm_theme_color(G("theme_color"));
			if (text7.Length > 0)
			{
				pyDict["theme_color"] = text7;
			}
		}
		if (Has("ui_bg_preset"))
		{
			pyDict["ui_bg_preset"] = _norm_bg_preset(G("ui_bg_preset"));
		}
		array = new string[6] { "ui_motion", "ui_fly_animation", "allow_multi_instance", "show_hidden_versions", "first_run", "ui_background_shuffle" };
		foreach (string text8 in array)
		{
			if (Has(text8))
			{
				pyDict[text8] = Py.Truthy(G(text8));
			}
		}
		if (Has("ui_fly_duration_ms"))
		{
			pyDict["ui_fly_duration_ms"] = _clamp_int(G("ui_fly_duration_ms"), 1L, 10000L, 620L);
		}
		if (Has("ui_background_interval"))
		{
			pyDict["ui_background_interval"] = _clamp_int(G("ui_background_interval"), 1L, 1440L, 10L);
		}
		if (Has("ui_background_blur"))
		{
			pyDict["ui_background_blur"] = _clamp_int(G("ui_background_blur"), 0L, 40L, 0L);
		}
		if (Has("ui_background_dim"))
		{
			pyDict["ui_background_dim"] = _clamp_int(G("ui_background_dim"), 0L, 80L, 0L);
		}
		if (Has("ui_sidebar_opacity"))
		{
			pyDict["ui_sidebar_opacity"] = _clamp_opacity(G("ui_sidebar_opacity"));
		}
		if (Has("ui_window_aspect"))
		{
			pyDict["ui_window_aspect"] = _window_aspect(G("ui_window_aspect"));
		}
		array = new string[2] { "export_dir", "global_mods_dir" };
		foreach (string text9 in array)
		{
			if (Has(text9))
			{
				pyDict[text9] = Py.Strip(Py.S(G(text9)));
			}
		}
		if (Has("default_priority"))
		{
			pyDict["default_priority"] = Py.Str(Py.Or(G("default_priority"), "normal"));
		}
		if (Has("ui_background") || Has("ui_background_folder"))
		{
			string text10 = Py.S(CONFIG.Get("ui_background"));
			string text11 = Py.S(CONFIG.Get("ui_background_folder"));
			string text12 = Py.S(d.Get("ui_background", text10));
			string text13 = Py.S(d.Get("ui_background_folder", text11));
			if (text12 != text10 || text13 != text11)
			{
				(List<object> images, List<object> folders) tuple = Config.PushBackgroundHistory(text10, text11);
				List<object> item = tuple.images;
				List<object> item2 = tuple.folders;
				pyDict["ui_background_history"] = item;
				pyDict["ui_background_folder_history"] = item2;
			}
			pyDict["ui_background"] = text12;
			pyDict["ui_background_folder"] = text13;
		}
		array = new string[3] { "ui_nav_order", "ui_nav_pinned", "ui_nav_hidden" };
		foreach (string text14 in array)
		{
			if (Has(text14))
			{
				pyDict[text14] = _nav_keys(G(text14));
			}
		}
		if (Has("ui_section_members"))
		{
			PyDict pyDict2 = _nav_members(G("ui_section_members"));
			pyDict["ui_section_members"] = ((pyDict2.Count > 0) ? pyDict2 : null);
		}
		if (Has("ui_nav_groups"))
		{
			List<object> list = _nav_groups(G("ui_nav_groups"));
			pyDict["ui_nav_groups"] = ((list.Count > 0) ? list : null);
		}
		if (Has("ui_nav_style"))
		{
			string text15 = Py.Strip(Py.S(G("ui_nav_style")));
			pyDict["ui_nav_style"] = ((text15 == "compact" || text15 == "grouped") ? text15 : "grouped");
		}
		if (Has("ui_nav_defaults"))
		{
			pyDict["ui_nav_defaults"] = Py.S(G("ui_nav_defaults"));
		}
		if (Has("ui_sidebar_width"))
		{
			long num2;
			try
			{
				num2 = Math.Max(140L, Math.Min(320L, Py.Int(G("ui_sidebar_width"))));
			}
			catch (Exception ex) when (ex is TypeError || ex is ValueError)
			{
				num2 = 0L;
			}
			pyDict["ui_sidebar_width"] = ((num2 != 0L) ? ((object)num2) : null);
		}
		// 插件市场（DESIGN §9）：索引地址列表、是否允许安装未审核插件
		if (Has("plugin_market_indexes"))
		{
			object raw = G("plugin_market_indexes");
			List<object> urls = ((raw is string rawText) ? Py.SplitLines(rawText).Cast<object>().ToList() : Py.ListOr(raw)).Select(Py.S).Select((string u) => u.Trim()).Where((string u) => u.Length > 0).Distinct().Cast<object>().ToList();
			pyDict["plugin_market_indexes"] = urls;
		}
		if (Has("plugin_allow_unverified"))
		{
			pyDict["plugin_allow_unverified"] = Py.Truthy(G("plugin_allow_unverified"));
		}
		// 加速镜像：整份镜像对象列表（id/name/raw_prefix/download_prefix/enabled/priority）
		if (Has("plugin_mirrors"))
		{
			List<object> mirrors = new List<object>();
			HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
			foreach (PyDict m in Py.ListOr(G("plugin_mirrors")).OfType<PyDict>())
			{
				string mid = Py.S(m.Get("id")).Trim();
				if (mid.Length == 0 || !ids.Add(mid))
				{
					continue;
				}
				string rawPrefix = Py.S(m.Get("raw_prefix")).Trim();
				string dlPrefix = Py.S(m.Get("download_prefix")).Trim();
				if (!rawPrefix.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !dlPrefix.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				long priority;
				try
				{
					priority = Py.Int(Py.Or(m.Get("priority"), 999L));
				}
				catch (Exception)
				{
					priority = 999L;
				}
				mirrors.Add(PyDict.Of(
					"id", mid,
					"name", Py.Or(m.Get("name"), mid),
					"raw_prefix", rawPrefix,
					"download_prefix", dlPrefix,
					"enabled", m.Get("enabled") is true,
					"priority", priority));
			}
			pyDict["plugin_mirrors"] = mirrors;
		}
		CONFIG.Update(pyDict);
		CONFIG.Save();
		if (pyDict.ContainsKey("ui_dark") || pyDict.ContainsKey("theme_color"))
		{
			// 插件网页端跟随主题（DESIGN §4 theme.changed）
			_bus.Emit("theme.changed", TipCL.Core.Plugins.PluginManager.Theme());
		}
		if (pyDict.ContainsKey("instances_dir"))
		{
			_inst_cache = null;
		}
		return null;
		object G(string k)
		{
			return d[k];
		}
		bool Has(string k)
		{
			return d.ContainsKey(k);
		}
	}

	public object lan_hint([Def(25565L)] object port = null)
	{
		return Lan.LanHint(port);
	}

	public object local_ips()
	{
		return Lan.LocalIps();
	}

	public object terracotta_player()
	{
		PyDict active = accounts.GetActive();
		if (active != null && active.Count > 0 && Py.Truthy(active["name"]))
		{
			return Py.Str(active["name"]);
		}
		return "Player";
	}

	private bool _game_on()
	{
		lock (_game_lock)
		{
			foreach (Process process in _gameProcesses.Values)
			{
				try { if (!process.HasExited) return true; }
				catch (Exception) { }
			}
		}
		return false;
	}

	public object terracotta_snapshot()
	{
		return Terracotta.Snapshot((string)terracotta_player(), _game_on());
	}

	public object terracotta_prepare()
	{
		return StartTask("准备陶瓦联机", delegate(TaskContext ctx)
		{
			Terracotta.Install(_dm(ctx), delegate(string t)
			{
				ctx.Log(t);
			});
			ctx.Progress(1L, 1L, I18nCore.Tr("启动内核"));
			Terracotta.Start(delegate(string t)
			{
				ctx.Log(t);
			});
			return I18nCore.Tr("陶瓦联机已就绪");
		});
	}

	public object terracotta_host()
	{
		Terracotta.SetScanning((string)terracotta_player());
		return null;
	}

	public object terracotta_join(object room)
	{
		Terracotta.SetGuesting(room, (string)terracotta_player());
		return null;
	}

	public object terracotta_idle()
	{
		Terracotta.SetWaiting();
		return null;
	}

	public object terracotta_allow_firewall()
	{
		return Terracotta.AllowFirewall();
	}

	public object terracotta_open_firewall_settings()
	{
		Terracotta.OpenFirewallSettings();
		return null;
	}

	public object terracotta_shutdown()
	{
		Terracotta.Stop();
		return null;
	}

	public object terracotta_enter_world()
	{
		PyDict obj = (PyDict)terracotta_snapshot();
		string text = Py.Str(Py.Or(obj["url"], ""));
		if (!Py.Eq(obj["state"], "guest-ok") || text.Length == 0)
		{
			throw new TerracottaError(I18nCore.Tr("还没连上房间。请先输入邀请码加入。"));
		}
		return _launch_into_server(text, I18nCore.Tr("请到游戏「多人游戏」双击「陶瓦联机大厅」。"));
	}

	public object terracotta_direct_connect(object address)
	{
		var (text, num) = Terracotta.SplitJoinUrl(address);
		if (text.Length == 0 || text == "127.0.0.1" || text == "localhost")
		{
			throw new TerracottaError(I18nCore.Tr("请输入房主的公网地址，例如 1.2.3.4:25565"));
		}
		return _launch_into_server(Servers.FormatAddress(text, num), I18nCore.Tr("请到游戏「多人游戏」双击「陶瓦联机大厅」。"));
	}

	private object _launch_into_server(string url, string alreadyMsg)
	{
		Instance instance = _instance();
		Terracotta.RememberLobby(url, instance.path);
		if (Py.Truthy(((PyDict)terracotta_snapshot())["game_running"]))
		{
			return alreadyMsg;
		}
		List<object> list = instance.InstalledIds();
		if (list.Count == 0)
		{
			throw new LaunchError(I18nCore.Tr("请先到「启动」页安装一个版本。"));
		}
		string text = null;
		DateTime dateTime = DateTime.MinValue;
		foreach (string item3 in list)
		{
			DateTime lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(Utils.AbsPath(PPath.Join(instance.VersionsDir(), item3)));
			if (text == null || lastWriteTimeUtc > dateTime)
			{
				text = item3;
				dateTime = lastWriteTimeUtc;
			}
		}
		(string host, long port) tuple = Terracotta.SplitJoinUrl(url);
		string item = tuple.host;
		long item2 = tuple.port;
		PyDict active = accounts.GetActive();
		object account;
		object username;
		if (active != null && active.Count > 0 && Py.Eq(active["type"], "microsoft"))
		{
			account = Py.Or(active["name"], I18nCore.Tr("离线模式"));
			username = Py.Or(active["name"], "Player");
		}
		else
		{
			account = I18nCore.Tr("离线模式");
			username = Py.Or((active ?? new PyDict())["name"], terracotta_player());
		}
		return launch_game(instance.name, text, account, username, Py.Int(Py.Or(Config.CONFIG.Get("memory_mb"), 4096L)), Py.Int(Py.Or(Config.CONFIG.Get("width"), 854L)), Py.Int(Py.Or(Config.CONFIG.Get("height"), 480L)), "自动选择", new List<object>
		{
			"--server",
			item,
			"--port",
			Py.Str(item2)
		});
	}
}
