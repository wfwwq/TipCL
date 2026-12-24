using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Launcher;

public static class Feedback
{
	public const int MAX_HISTORY = 30;

	public static string HISTORY_FILE => PPath.Join(Utils.ROOT, "feedback_history.json");

	public static string DEVICE_FILE => PPath.Join(Utils.ROOT, "device_id");

	public static List<object> _history_load()
	{
		object obj = Utils.ReadJson(HISTORY_FILE, new List<object>());
		if (!Py.Truthy(obj))
		{
			obj = new List<object>();
		}
		return (obj as List<object>) ?? new List<object>();
	}

	public static List<object> History()
	{
		return _history_load();
	}

	public static string CategoryLabel(object key)
	{
		(string, string)[] cATEGORIES = FeedbackDefaults.CATEGORIES;
		for (int i = 0; i < cATEGORIES.Length; i++)
		{
			var (a, result) = cATEGORIES[i];
			if (Py.Eq(a, key))
			{
				return result;
			}
		}
		if (!Py.Truthy(key))
		{
			return "其他";
		}
		return Py.Str(key);
	}

	public static string DeviceId()
	{
		string text = Py.Strip(Py.AsStr(Py.Or(Config.CONFIG.Get("device_id"), ""), "strip"));
		if (text.Length > 0)
		{
			return text;
		}
		try
		{
			string path = Utils.AbsPath(DEVICE_FILE);
			if (File.Exists(path))
			{
				string text2 = Py.Strip(Utils.DecodeUtf8Strict(File.ReadAllBytes(path)));
				if (text2.Length > 0)
				{
					return text2;
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		string text3 = Guid.NewGuid().ToString("N");
		try
		{
			Utils.EnsureDir(new PPath(DEVICE_FILE).Parent.ToString());
			File.WriteAllBytes(Utils.AbsPath(DEVICE_FILE), Encoding.UTF8.GetBytes(text3));
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
		{
		}
		try
		{
			Config.CONFIG.Set("device_id", text3);
			Config.CONFIG.Save();
		}
		catch (Exception)
		{
		}
		return text3;
	}

	public static string ResolveUrl()
	{
		// P2:默认地址不再写死在函数里，统一取 FeedbackDefaults.DEFAULT_FEEDBACK_URL。
		// 风险：该地址是明文 HTTP（裸 IP + 端口，服务端没有 TLS 端点），反馈正文/诊断信息在链路上
		// 可被嗅探或篡改；要改成 https 必须先让服务端提供证书，届时把常量换成 https:// 即可。
		// 地址仍然可配置：设置项 feedback_url > 环境变量 TIPCL_FEEDBACK_URL > 默认常量。
		string text = Py.Strip(Py.AsStr(Py.Or(Config.CONFIG.Get("feedback_url"), ""), "strip"));
		if (text.Length == 0)
		{
			text = Py.Strip((Py.Or(Environment.GetEnvironmentVariable("TIPCL_FEEDBACK_URL"), FeedbackDefaults.DEFAULT_FEEDBACK_URL, "") as string) ?? "");
		}
		return Py.RStrip(text, "/");
	}

	public static bool HasConsent()
	{
		object obj = Config.CONFIG.Get("feedback_consent");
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
		return (byte)(num & (flag ? 1 : 0)) != 0;
	}

	public static bool ConsentAsked()
	{
		return Config.CONFIG.Get("feedback_consent") != null;
	}

	private static Dictionary<string, string> _headers()
	{
		// ingest 服务器只认 PyMCL 客户端头（与 Android 端共用），X-TipCL-Client 会被 403
		return new Dictionary<string, string> { { "X-PyMCL-Client", "PyMCL/" + AppInfo.APP_VERSION } };
	}

	// ingest 服务器认可的 category 值域（同 Android FeedbackLogic.CATEGORY）
	private static readonly string[] _server_categories = new string[4] { "bug", "feature", "crash", "other" };

	// Sysinfo.Collect 返回 PyDict；服务器/Android 端约定 sysinfo 为多行文本（key: value 每行一条）
	private static string _sysinfo_text(PyDict info)
	{
		if (info == null)
		{
			return "";
		}
		List<string> lines = new List<string>();
		foreach (KeyValuePair<string, object> pair in info)
		{
			lines.Add(pair.Key + ": " + Py.Str(pair.Value));
		}
		return string.Join("\n", lines);
	}

	public static PyDict _post(string path, PyDict payload, double timeout = 20.0)
	{
		string text = ResolveUrl();
		if (text.Length == 0)
		{
			throw new FeedbackError("未配置反馈服务器。开发者请启动 feedback_hub，并在设置里填写地址。");
		}
		string url = text + path;
		AuthResponse authResponse;
		try
		{
			authResponse = AuthHttp.Send("POST", url, null, payload, hasJson: true, _headers(), timeout, "PyMCL/" + AppInfo.APP_VERSION);
		}
		catch (AuthHttpException ex)
		{
			throw new FeedbackError("连不上反馈服务器: " + ex.Message, ex);
		}
		string arg = Py.Slice(authResponse.Text ?? "", 0, 800);
		if (authResponse.StatusCode >= 400)
		{
			throw new FeedbackError($"反馈服务器 HTTP {authResponse.StatusCode}: {arg}");
		}
		object obj;
		try
		{
			obj = authResponse.Json();
		}
		catch (Exception)
		{
			throw new FeedbackError("反馈服务器返回了无法解析的内容");
		}
		if (!(obj is PyDict pyDict))
		{
			throw new FeedbackError("反馈服务器返回格式不对");
		}
		if (pyDict.ContainsKey("ok"))
		{
			object obj2 = pyDict["ok"];
			if (obj2 is bool && !(bool)obj2)
			{
				throw new FeedbackError(Py.Str(Py.Or(pyDict["error"], "提交失败")));
			}
		}
		return pyDict;
	}

	public static void _history_add(PyDict row)
	{
        string path = HISTORY_FILE;
        lock (Utils.JsonFileLock(path))
        {
            List<object> rows;
            try
            {
                rows = PyJson.Loads(Utils.DecodeUtf8Sig(File.ReadAllBytes(Utils.AbsPath(path)))) as List<object>
                    ?? throw new InvalidDataException("Invalid feedback history");
            }
            catch (FileNotFoundException) { rows = new(); }
            catch (DirectoryNotFoundException) { rows = new(); }
            rows.Insert(0, row);
            Ai.AiFs.WriteBytesAtomic(path, Encoding.UTF8.GetBytes(PyJson.Dumps(rows.Take(MAX_HISTORY).ToList(), 2, ensureAscii: false)));
        }
	}

	private static string CpSlice(string s, int n)
	{
		StringBuilder stringBuilder = new StringBuilder();
		int num = 0;
		int num2 = 0;
		while (num2 < s.Length && num < n)
		{
			stringBuilder.Append(s[num2]);
			if (char.IsHighSurrogate(s[num2]) && num2 + 1 < s.Length && char.IsLowSurrogate(s[num2 + 1]))
			{
				stringBuilder.Append(s[++num2]);
			}
			num2++;
			num++;
		}
		return stringBuilder.ToString();
	}

	private static string StripArg(object x)
	{
		return Py.Strip(Py.AsStr(Py.Truthy(x) ? x : "", "strip"));
	}

	public static PyDict Submit(object category, object title, object body, object contact = null, object include_sysinfo = null, object crash = null, bool scan_system_java = true)
	{
		if (!HasConsent())
		{
			throw new FeedbackError("需要先同意上传诊断数据。第一次打开启动器时会询问，也可在设置里开启。");
		}
		string cat = Py.Lower(Py.Strip(Py.AsStr(Py.Truthy(category) ? category : "other", "strip")));
		if (cat == "feature")
		{
			cat = "suggest";
		}
		if (!FeedbackDefaults.CATEGORIES.Any(((string key, string label) c) => c.key == cat))
		{
			cat = "other";
		}
		// 服务器只认 bug/feature/crash/other：建议上送 feature，其余桌面端特有分类归并为 other
		string wireCat = cat == "suggest" ? "feature" : (_server_categories.Contains(cat) ? cat : "other");
		string text = CpSlice(StripArg(title), 120);
		string text2 = CpSlice(StripArg(body), 16000);
		string text3 = CpSlice(StripArg(contact), 120);
		if (text.Length == 0 && text2.Length == 0)
		{
			throw new FeedbackError("请填写标题或内容");
		}
		if (text.Length == 0)
		{
			text = CpSlice((text2.Length > 0) ? Py.SplitLines(text2)[0] : "未命名反馈", 80);
		}
		PyDict pyDict = PyDict.Of("device_id", DeviceId(), "category", wireCat, "title", text, "body", text2, "contact", text3, "app_version", AppInfo.APP_VERSION, "crash", (crash is PyDict) ? crash : null);
		if (Py.Truthy(include_sysinfo))
		{
			pyDict["sysinfo"] = _sysinfo_text(Sysinfo.Collect(force: true, scan_system_java));
		}
		PyDict pyDict2 = _post("/api/v1/feedback", pyDict, 25.0);
        try { _history_add(PyDict.Of("id", Py.Or(pyDict2["id"], ""), "ts", Py.Time(), "category", cat, "title", text, "ok", true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OSError or ValueError or InvalidDataException)
        {
            // The service already accepted this request. A local history failure is not a reason to submit it again.
            pyDict2["history_saved"] = false;
            Utils.log.Warning("反馈已提交，未能保存本地记录: %s", Py.ExcStr(ex)); // i18n:ignore(日志)
        }
		return pyDict2;
	}

	private static object G(object d, string k)
	{
		if (d is PyDict pyDict)
		{
			return pyDict[k];
		}
		throw new AttributeError("'" + Py.TypeName(d) + "' object has no attribute 'get'");
	}

	private static object SliceObj(object x, int n)
	{
		if (!(x is string s))
		{
			List<object> obj = x as List<object>;
			if (obj == null)
			{
				if (x is PyDict)
				{
					throw new PyException("KeyError", $"slice(None, {n}, None)");
				}
				throw new TypeError("'" + Py.TypeName(x) + "' object is not subscriptable");
			}
			return obj.Take(n).ToList();
		}
		return CpSlice(s, n);
	}

	public static PyDict SubmitCrash(object report)
	{
		return SubmitCrash(report, "");
	}

	public static PyDict SubmitCrash(object report, object extra)
	{
		if (!Py.Truthy(report))
		{
			report = new PyDict();
		}
		object obj = SliceObj(Py.Or(G(report, "headline"), G(report, "title"), Py.Or(G(report, "summary"), "游戏崩溃")), 120);
		List<object> source = new List<object>
		{
			Py.Strip(Py.AsStr(extra, "strip")),
			Py.Str(Py.Or(G(report, "summary"), "")),
			SliceObj(Py.Str(Py.Or(G(report, "detail"), G(report, "output_tail"), "")), 8000)
		};
		object obj2 = Py.Strip(string.Join("\n\n", source.Where(Py.Truthy).Cast<string>()));
		if (!Py.Truthy(obj2))
		{
			obj2 = obj;
		}
		PyDict crash = PyDict.Of("headline", Py.Or(G(report, "headline"), ""), "summary", Py.Or(G(report, "summary"), ""), "title", Py.Or(G(report, "title"), ""), "help", Py.Or(G(report, "help"), ""), "direct_file", Py.Or(G(report, "direct_file"), ""));
		return Submit("crash", obj, obj2, "", true, crash);
	}
}
