using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Launcher.Ai;

public static class Store
{
	public const int MAX_CHATS = 40;

	/// <summary>@deprecated 只保留符号:单对话保留不再按条数砍,改用 <see cref="MAX_HISTORY_TOKENS"/>。</summary>
	public const int MAX_MESSAGES = 200;

	/// <summary>单对话保留尾部的 token 预算(估算值,和压缩看得是同一套估算)。</summary>
	public const long MAX_HISTORY_TOKENS = 300000L;

	/// <summary>不管 token 多少都留这么多条兜底,防估算失真时把历史砍光。</summary>
	public const int HARD_MAX_MESSAGES = 2000;

	private static readonly string[] _KEEP_FIELDS = new string[7] { "tool_calls", "tool_call_id", "name", "id", "note", "images", "keep" };

	public const string STEER_ID_PREFIX = "steer_";

	public static string SESSIONS_DIR = null;

	private static readonly object _EVENT_LOCK = new object();

	public const int EVENT_LOG_KEEP_DAYS = 30;

	public const long EVENT_LOG_MAX_BYTES = 4194304L;

	private static bool _event_pruned;

	public static string STORE_FILE => PPath.Join(Utils.ROOT, "ai_chats.json");

	private static PyDict _Empty()
	{
		string text = _NewId();
		return PyDict.Of("active_id", text, "chats", Py.L(_BlankChat(text)));
	}

	public static string _NewId()
	{
		return Guid.NewGuid().ToString("N").Substring(0, 12);
	}

	private static PyDict _BlankChat(string cid = null)
	{
		return PyDict.Of("id", cid ?? _NewId(), "title", "新对话", "updated", (long)Py.Time(), "messages", new List<object>());
	}

	public static bool IsSteerMessage(object m)
	{
		if (m is PyDict pyDict && Py.Eq(pyDict.Get("role"), "user"))
		{
			return Py.S(pyDict.Get("id")).StartsWith("steer_", StringComparison.Ordinal);
		}
		return false;
	}

	private static PyDict _LoadMessage(PyDict m)
	{
		PyDict pyDict = PyDict.Of("role", m.Get("role"), "content", Py.Or(m.Get("content"), ""));
		string[] kEEP_FIELDS = _KEEP_FIELDS;
		foreach (string key in kEEP_FIELDS)
		{
			if (m.Get(key) != null)
			{
				pyDict[key] = m[key];
			}
		}
		return pyDict;
	}

	private static List<object> Tail(List<object> l, int n)
	{
		if (l.Count <= n)
		{
			return l;
		}
		return l.GetRange(l.Count - n, n);
	}

	/// <summary>
	/// 单对话的保留口径:从尾部往前留,直到估算 token 超过 <see cref="MAX_HISTORY_TOKENS"/>;
	/// <see cref="HARD_MAX_MESSAGES"/> 条兜底。以前是「只留最近 200 条」,长对话会平白丢掉仍在校验范围内的历史。
	/// 截断可能把 assistant.tool_calls 和它的 tool 结果切开,故再丢掉开头的孤立 tool 消息。
	/// </summary>
	public static List<object> TrimHistory(List<object> l)
	{
		List<object> list = l ?? new List<object>();
		if (list.Count > HARD_MAX_MESSAGES)
		{
			list = list.GetRange(list.Count - HARD_MAX_MESSAGES, HARD_MAX_MESSAGES);
		}
		long sum = 0L;
		int n = 0;
		for (int i = list.Count - 1; i >= 0; i--)
		{
			long t = Tokens.EstimateMessages(new object[1] { list[i] });
			if (sum + t > MAX_HISTORY_TOKENS)
			{
				break;
			}
			sum += t;
			n++;
		}
		if (n < list.Count)
		{
			list = list.GetRange(list.Count - n, n);
		}
		List<object> result = new List<object>(list);
		while (result.Count > 0 && result[0] is PyDict pyDict && Py.Eq(pyDict.Get("role"), "tool"))
		{
			result.RemoveAt(0);
		}
		return result;
	}

	public static PyDict Load()
	{
		if (!(Utils.ReadJson(STORE_FILE) is PyDict pyDict) || !(pyDict.Get("chats") is List<object> { Count: not 0 } list))
		{
			PyDict pyDict2 = _Empty();
			Save(pyDict2);
			return pyDict2;
		}
		List<object> list2 = new List<object>();
		foreach (object item in list)
		{
			if (!(item is PyDict pyDict3) || !Py.Truthy(pyDict3.Get("id")))
			{
				continue;
			}
			List<object> list3 = new List<object>();
			foreach (object item2 in Py.ListOr(Py.Or(pyDict3.Get("messages"), new List<object>())))
			{
				if (item2 is PyDict pyDict4 && Py.In(pyDict4.Get("role"), Py.L("user", "assistant", "error", "tool")))
				{
					list3.Add(_LoadMessage(pyDict4));
				}
			}
			PyDict pyDict5 = PyDict.Of("id", Py.Str(pyDict3["id"]), "title", Py.Slice(Py.Str(Py.Or(pyDict3.Get("title"), "对话")), null, 40), "updated", Py.Int(Py.Or(pyDict3.Get("updated"), 0L)), "messages", TrimHistory(list3));
			// 上下文账本(可选键 ctx):有存档就恢复,老存档没有这个键照常走估算
			ContextBook.Load(Py.Str(pyDict3["id"]), pyDict3.Get("ctx") as PyDict);
			if (pyDict3.Get("ctx") is PyDict pyDictCtx && !(pyDict5.Get("ctx") is PyDict))
			{
				pyDict5["ctx"] = pyDictCtx;
			}
			if (pyDict3.Get("plan") is PyDict)
			{
				pyDict5["plan"] = pyDict3["plan"];
			}
			// 插件预设对话：preset（plugin:<id>/<预设>）和默认打开的 aiView 标签
			if (Py.S(pyDict3.Get("preset")).Length > 0)
			{
				pyDict5["preset"] = Py.S(pyDict3["preset"]);
			}
			if (Py.S(pyDict3.Get("view")).Length > 0)
			{
				pyDict5["view"] = Py.S(pyDict3["view"]);
			}
			list2.Add(pyDict5);
		}
		if (list2.Count == 0)
		{
			PyDict pyDict6 = _Empty();
			Save(pyDict6);
			return pyDict6;
		}
		string active = Py.S(pyDict.Get("active_id"));
		if (!list2.Any((object c) => Py.Eq(((PyDict)c)["id"], active)))
		{
			active = (string)((PyDict)list2[0])["id"];
		}
		return PyDict.Of("active_id", active, "chats", list2);
	}

	public static void Save(PyDict data)
	{
		List<object> list = Py.ListOr(Py.Or(data.Get("chats"), new List<object>()));
		List<object> list2 = ((list.Count > 40) ? list.GetRange(0, 40) : list);
		string active = Py.S(data.Get("active_id"));
		if (list2.Count > 0 && !list2.Any((object c) => Py.Eq(((PyDict)c).Get("id"), active)))
		{
			active = Py.Str(((PyDict)list2[0])["id"]);
			data["active_id"] = active;
		}
		// 落盘前把内存里的上下文账本刷进 chat 行(可选键 ctx):真值锚点跨重启不丢。
		// 没被 ContextBook 跟踪过的对话照原样写回,不动已有键的语义。
		foreach (object item in list2)
		{
			if (item is PyDict chat)
			{
				PyDict ctx = ContextBook.Save(Py.S(chat.Get("id")));
				if (ctx != null)
				{
					chat["ctx"] = ctx;
				}
			}
		}
		Utils.WriteJson(STORE_FILE, PyDict.Of("active_id", (list2.Count > 0) ? active : "", "chats", list2));
	}

	public static PyDict NewChat(PyDict data) => NewChat(data, makeActive: true);

	internal static PyDict NewChat(PyDict data, bool makeActive, string preset = null, string view = null, string title = null)
	{
		PyDict chat = _BlankChat();
		if (preset != null) chat["preset"] = preset;
		if (view != null) chat["view"] = view;
		if (!string.IsNullOrEmpty(title)) chat["title"] = Py.Slice(title, null, 40);
		List<object> list = new List<object> { chat };
		list.AddRange(Py.ListOr(Py.Or(data.Get("chats"), new List<object>())));
		// Keep the active chat even if it is the oldest row in a full archive.
		if (!makeActive && list.Count > MAX_CHATS && GetChat(data, data.Get("active_id")) is { } active
			&& list.IndexOf(active) >= MAX_CHATS)
			list[MAX_CHATS - 1] = active;
		data["chats"] = list.Count > MAX_CHATS ? list.GetRange(0, MAX_CHATS) : list;
		if (makeActive) data["active_id"] = chat["id"];
		Save(data);
		return chat;
	}

	/// <summary>
	/// 按 id 取对话,不存在就建一个(放在列表最前)并落盘,不改变 active_id。
	/// 用于调用方自带 chat_id 的场景(AiFixWindow 的 fix-xxxx):以前 SetActive 对未知 id 静默返回 null,
	/// 回合会落到主界面当前对话上,调用方按 chat_id 过滤事件就永远等不到自己的回复。
	/// </summary>
	public static PyDict EnsureChat(PyDict data, object cid, string title = null)
	{
		PyDict chat = GetChat(data, cid);
		if (chat != null)
		{
			return chat;
		}
		chat = _BlankChat(Py.Str(cid));
		if (!string.IsNullOrEmpty(title))
		{
			chat["title"] = Py.Slice(title, null, 40);
		}
		List<object> list = new List<object> { chat };
		list.AddRange(Py.ListOr(Py.Or(data.Get("chats"), new List<object>())));
		data["chats"] = ((list.Count > 40) ? list.GetRange(0, 40) : list);
		Save(data);
		return chat;
	}

	public static PyDict GetChat(PyDict data, object cid)	{
		foreach (object item in Py.ListOr(Py.Or(data.Get("chats"), new List<object>())))
		{
			if (Py.Eq(((PyDict)item).Get("id"), cid))
			{
				return (PyDict)item;
			}
		}
		return null;
	}

	public static PyDict SetActive(PyDict data, object cid)
	{
		PyDict chat = GetChat(data, cid);
		if (chat == null)
		{
			return null;
		}
		data["active_id"] = cid;
		Save(data);
		return chat;
	}

	public static List<object> ApiMessages(List<object> messages)
	{
		List<object> list = new List<object>();
		// 失败回合（接口 401、断网、手动停止…）只给用户看，不进模型上下文：
		// 以前把报错当 assistant 发回去，改好设置后模型还会照着旧报错复读「401 Invalid token」。
		// 同时去掉紧挨着报错的那条用户消息——那一轮没有答复，用户会重发。
		List<object> src = messages ?? new List<object>();
		HashSet<int> skip = new HashSet<int>();
		for (int i = 0; i < src.Count; i++)
		{
			if (src[i] is PyDict e && Py.Eq(e.Get("role"), "error"))
			{
				skip.Add(i);
				if (i > 0 && src[i - 1] is PyDict u && Py.Eq(u.Get("role"), "user"))
				{
					skip.Add(i - 1);
				}
			}
		}
		for (int idx = 0; idx < src.Count; idx++)
		{
			object item = src[idx];
			if (skip.Contains(idx) || !(item is PyDict pyDict))
			{
				continue;
			}
			object a = pyDict.Get("role");
			if (Py.Eq(a, "tool"))
			{
				PyDict pyDict2 = PyDict.Of("role", "tool", "content", Py.Or(pyDict.Get("content"), ""));
				if (Py.Truthy(pyDict.Get("tool_call_id")))
				{
					pyDict2["tool_call_id"] = pyDict["tool_call_id"];
				}
				if (Py.Truthy(pyDict.Get("name")))
				{
					pyDict2["name"] = pyDict["name"];
				}
				list.Add(pyDict2);
			}
			else if (Py.Eq(a, "assistant"))
			{
				PyDict pyDict3 = PyDict.Of("role", "assistant", "content", Py.Or(pyDict.Get("content"), ""));
				if (Py.Truthy(pyDict.Get("tool_calls")))
				{
					pyDict3["tool_calls"] = pyDict["tool_calls"];
				}
				list.Add(pyDict3);
			}
			else if (Py.Eq(a, "user"))
			{
				PyDict pyDict4 = PyDict.Of("role", "user", "content", Py.Or(pyDict.Get("content"), ""));
				// 摘要标记要带着 id / keep 进历史，否则 Agent 认不出来，每轮都会从头再摘要一遍
				if (Py.S(pyDict.Get("id")).StartsWith("compact_", StringComparison.Ordinal))
				{
					pyDict4["id"] = pyDict["id"];
					if (pyDict.Get("keep") != null)
					{
						pyDict4["keep"] = pyDict["keep"];
					}
				}
				if (Py.Truthy(pyDict.Get("images")))
				{
					pyDict4["images"] = Py.ListCtor(pyDict["images"]);
				}
				list.Add(pyDict4);
			}
		}
		while (list.Count > 0 && Py.Eq(((PyDict)list[0]).Get("role"), "tool"))
		{
			list.RemoveAt(0);
		}
		return list;
	}

	public static void UpsertMessages(PyDict data, object cid, List<object> messages, string title = null)
	{
		PyDict chat = GetChat(data, cid);
		if (chat == null)
		{
			return;
		}
		List<object> l = (messages ?? new List<object>()).Select((object m) => (m is PyDict m2) ? _LoadMessage(m2) : m).ToList();
		chat["messages"] = TrimHistory(l);
		chat["updated"] = (long)Py.Time();
		if (!string.IsNullOrEmpty(title))
		{
			chat["title"] = Py.Slice(title, null, 40);
		}
		else if (Py.In(chat.Get("title"), Py.L("", "新对话")))
		{
			foreach (PyDict item in (List<object>)chat["messages"])
			{
				if (Py.Eq(item.Get("role"), "user") && Py.Strip(Py.S(item.Get("content"))).Length > 0)
				{
					chat["title"] = Py.Slice(Py.Strip((string)item["content"]).Replace("\n", " "), null, 24);
					break;
				}
			}
		}
		data["chats"] = Py.Sorted((List<object>)data["chats"], (object c) => Py.Or(((PyDict)c).Get("updated"), 0L), reverse: true);
		Save(data);
	}

	public static void PruneEmpty(PyDict data)
	{
		List<object> source = Py.ListOr(Py.Or(data.Get("chats"), new List<object>()));
		List<PyDict> list = source.Where((object c) => !Py.Truthy(((PyDict)c).Get("messages"))).Cast<PyDict>().ToList();
		if (list.Count > 1)
		{
			object active = data.Get("active_id");
			PyDict keep = list.FirstOrDefault((PyDict c) => Py.Eq(c.Get("id"), active)) ?? list[0];
			HashSet<string> drop = new HashSet<string>(from c in list
				where !Py.Eq(c["id"], keep["id"])
				select Py.Str(c["id"]));
			data["chats"] = source.Where((object c) => !drop.Contains(Py.Str(((PyDict)c).Get("id")))).ToList();
			if (active is string item && drop.Contains(item))
			{
				List<object> list2 = (List<object>)data["chats"];
				data["active_id"] = ((list2.Count > 0) ? ((PyDict)list2[0])["id"] : "");
			}
			Save(data);
		}
	}

	public static PyDict DeleteChat(PyDict data, object cid)
	{
		ContextBook.Forget(Py.S(cid));
		data["chats"] = (from c in Py.ListOr(Py.Or(data.Get("chats"), new List<object>()))
			where !Py.Eq(((PyDict)c).Get("id"), cid)
			select c).ToList();
		List<object> list = (List<object>)data["chats"];
		if (list.Count == 0)
		{
			PyDict pyDict = _BlankChat();
			data["chats"] = Py.L(pyDict);
			data["active_id"] = pyDict["id"];
		}
		else if (Py.Eq(data.Get("active_id"), cid))
		{
			data["active_id"] = ((PyDict)list[0])["id"];
		}
		Save(data);
		return GetChat(data, data["active_id"]);
	}

	public static void SetPlan(PyDict data, object cid, PyDict plan)
	{
		PyDict chat = GetChat(data, cid);
		if (chat != null)
		{
			if (plan == null)
			{
				chat.Pop("plan");
			}
			else
			{
				chat["plan"] = plan;
			}
			Save(data);
		}
	}

	private static void _PruneEventLogs(string d)
	{
		if (_event_pruned)
		{
			return;
		}
		_event_pruned = true;
		try
		{
			double num = Py.Time() - 2592000.0;
			string[] files = Directory.GetFiles(d, "*.jsonl");
			foreach (string fileName in files)
			{
				try
				{
					FileInfo fileInfo = new FileInfo(fileName);
					if ((fileInfo.LastWriteTimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds < num || fileInfo.Length > 4194304)
					{
						fileInfo.Delete();
					}
				}
				catch (Exception)
				{
				}
			}
		}
		catch (Exception)
		{
		}
	}

	public static void LogEvent(string sessionId, string ev, PyDict fields = null)
	{
		try
		{
			string text = SESSIONS_DIR ?? PPath.Join(Utils.ROOT, "cache", "ai_sessions");
			Utils.EnsureDir(text);
			_PruneEventLogs(Utils.AbsPath(text));
			PyDict pyDict = PyDict.Of("ts", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"), "event", ev ?? "");
			if (fields != null)
			{
				pyDict.Update(fields);
			}
			string path = Utils.AbsPath(PPath.Join(text, (string.IsNullOrEmpty(sessionId) ? "active" : sessionId) + ".jsonl"));
			lock (_EVENT_LOCK)
			{
				File.AppendAllText(path, PyJson.Dumps(pyDict, null, ensureAscii: false) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			}
		}
		catch (Exception)
		{
		}
	}

	/// <summary>会话事件目录(Rewind 找 turn、AI5-O 的会话汇总都读这里)。</summary>
	public static string SessionDirPath()
	{
		return SESSIONS_DIR ?? PPath.Join(Utils.ROOT, "cache", "ai_sessions");
	}

	/// <summary>
	/// 读回某个会话的事件(AI5-O 加的;坏行跳过、文件不在就返回空,绝不抛)。
	/// 与 Linux 版同义:Rewind 内部那份逐行解析保持原样,这里给会话汇总用。
	/// </summary>
	public static List<PyDict> ReadEvents(string sessionId)
	{
		List<PyDict> list = new List<PyDict>();
		try
		{
			string path = Utils.AbsPath(PPath.Join(SessionDirPath(), (string.IsNullOrEmpty(sessionId) ? "active" : sessionId) + ".jsonl"));
			if (!File.Exists(path))
			{
				return list;
			}
			string[] array = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetString(File.ReadAllBytes(path)).Split('\n');
			foreach (string text in array)
			{
				if (text.Length == 0)
				{
					continue;
				}
				try
				{
					if (PyJson.Loads(text) is PyDict pyDict)
					{
						list.Add(pyDict);
					}
				}
				catch (Exception)
				{
				}
			}
		}
		catch (Exception)
		{
		}
		return list;
	}
}
