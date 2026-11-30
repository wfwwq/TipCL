// i18n:ignore-file（宿主↔插件的密钥存储错误文案，不是界面文案；界面文案一律走 Tr）
// 插件密钥存储（Linux 版 SecretStore）：DESIGN §2 credentials。
//
// 两条后端，按可用性选择：
//   1. secret-tool（libsecret，桌面环境里的 GNOME Keyring / KWallet）：优先。
//      值只经 stdin 传进去，命令行参数里只有「服务名 / 插件 id / 凭据名」，不会有明文；
//   2. 文件 <plugin-data>/<id>/secrets.json：没有 secret-tool、或某次 libsecret 操作失败时退回。
//      文件权限 0600、目录 0700，写入走「同目录临时文件 → rename」的原子替换。
//
// 无论走哪条后端，值都**不写日志、不进异常消息**：本文件没有任何日志调用；错误只报操作名。
// 文件里有一个 names 索引（只有名字，没有值），用作 credentials.status 的依据；libsecret 后端下
// 值不在文件里，文件只剩这个索引。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>一次 secret-tool 调用的结果（测试可以换成假实现）。</summary>
public readonly record struct SecretToolResult(int Code, string StdOut, string StdErr)
{
	public bool Ok => Code == 0;
}

/// <summary>name → value 的插件私有存储。线程安全；一个插件一个实例。</summary>
public sealed class SecretStore
{
	public const string FileName = "secrets.json";

	/// <summary>libsecret 的 service 属性（固定值，便于用户在 seahorse 里按它查）。</summary>
	public const string LibsecretService = "tipcl-plugin";

	private const int TimeoutMs = 10000;

	private static readonly byte[] Utf8Bom = new byte[] { 239, 187, 191 };

	private readonly string _path;

	private readonly string _plugin;

	private readonly string? _secretTool;

	private readonly Func<string, IReadOnlyList<string>, string, SecretToolResult> _runner;

	private readonly object _lock = new object();

	/// <param name="path">文件后端路径（通常 plugin-data/&lt;id&gt;/secrets.json）。</param>
	/// <param name="plugin">插件 id，用作 libsecret 的区分属性。</param>
	/// <param name="secretToolPath">null = 自动探测 PATH；显式路径用于测试或排障。</param>
	/// <param name="runner">null = 真起进程；测试可换成假的。</param>
	public SecretStore(string path, string plugin = "", string? secretToolPath = null, Func<string, IReadOnlyList<string>, string, SecretToolResult>? runner = null)
	{
		_path = System.IO.Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
		_plugin = plugin ?? "";
		_secretTool = secretToolPath ?? LocateSecretTool();
		_runner = runner ?? RunProcess;
	}

	/// <summary>文件的绝对路径（诊断/测试用）。</summary>
	public string Path => _path;

	/// <summary>这次实例是否走 libsecret。</summary>
	public bool UsesLibsecret => !string.IsNullOrEmpty(_secretTool);

	/// <summary>在 PATH 里找 secret-tool；TIPCL_SECRET_TOOL 可显式指定（排障/测试）。</summary>
	public static string? LocateSecretTool()
	{
		try
		{
			string env = (Environment.GetEnvironmentVariable("TIPCL_SECRET_TOOL") ?? "").Trim();
			if (env.Length > 0)
			{
				return File.Exists(env) ? env : null;
			}
			string path = Environment.GetEnvironmentVariable("PATH") ?? "";
			foreach (string dir in path.Split(System.IO.Path.PathSeparator))
			{
				if (dir.Length == 0)
				{
					continue;
				}
				string candidate = System.IO.Path.Combine(dir, "secret-tool");
				if (File.Exists(candidate))
				{
					return candidate;
				}
			}
		}
		catch (Exception)
		{
		}
		return null;
	}

	/// <summary>凭据名合法性：非空、≤128、不以 config: 开头（那是配置项的命名空间，不是密钥）。</summary>
	public static bool IsValidName(string name, out string error)
	{
		error = "";
		if (string.IsNullOrEmpty(name))
		{
			error = "缺少 name";
			return false;
		}
		if (name.Length > 128)
		{
			error = "name 太长（最多 128 个字符）";
			return false;
		}
		if (name.StartsWith("config:", StringComparison.Ordinal))
		{
			error = "config: 前缀的名字不是密钥";
			return false;
		}
		foreach (char c in name)
		{
			if (char.IsControl(c))
			{
				error = "name 里不能有控制字符";
				return false;
			}
		}
		return true;
	}

	/// <summary>读一个值；没有返回 null。绝不抛「找不到」。</summary>
	public string? Get(string name)
	{
		if (!IsValidName(name, out _))
		{
			return null;
		}
		lock (_lock)
		{
			FileData data = ReadFile();
			if (UsesLibsecret)
			{
				SecretToolResult r = Libsecret(new[] { "lookup" }, null, name);
				if (r.Ok)
				{
					return TrimSecret(r.StdOut);
				}
			}
			return data.Values.TryGetValue(name, out string? v) ? v : null;
		}
	}

	/// <summary>value 为 null 或空串 = 删除。写失败会抛（不让调用方以为存住了）。</summary>
	public void Set(string name, string? value)
	{
		if (!IsValidName(name, out string error))
		{
			throw new PluginRpcException("invalid_args", error);
		}
		lock (_lock)
		{
			FileData data = ReadFile();
			bool delete = string.IsNullOrEmpty(value);
			if (delete)
			{
				if (UsesLibsecret)
				{
					Libsecret(new[] { "clear" }, null, name);
				}
				data.Values.Remove(name);
				data.Names.Remove(name);
				WriteFile(data);
				return;
			}
			if (UsesLibsecret)
			{
				SecretToolResult r = Libsecret(new[] { "store" }, value, name);
				if (r.Ok)
				{
					// 值在 keyring 里；文件只留名字索引
					data.Values.Remove(name);
					if (!data.Names.Contains(name))
					{
						data.Names.Add(name);
					}
					WriteFile(data);
					return;
				}
				// keyring 写不进去（没有 secret service / 会话总线）：退回文件后端，值不丢
			}
			data.Values[name] = value!;
			if (!data.Names.Contains(name))
			{
				data.Names.Add(name);
			}
			WriteFile(data);
		}
	}

	/// <summary>所有存过的名字（含 libsecret 后端下只存在于索引里的）。</summary>
	public List<string> Names()
	{
		lock (_lock)
		{
			FileData data = ReadFile();
			List<string> names = new List<string>(data.Names);
			foreach (string key in data.Values.Keys)
			{
				if (!names.Contains(key))
				{
					names.Add(key);
				}
			}
			names.Sort(StringComparer.Ordinal);
			return names;
		}
	}

	public bool Configured(string name)
	{
		return !string.IsNullOrEmpty(Get(name));
	}

	public void DeleteAll()
	{
		lock (_lock)
		{
			FileData data = ReadFile();
			if (UsesLibsecret)
			{
				foreach (string name in data.Names)
				{
					Libsecret(new[] { "clear" }, null, name);
				}
			}
			try
			{
				if (File.Exists(_path))
				{
					File.Delete(_path);
				}
			}
			catch (Exception)
			{
			}
		}
	}

	// ───────────────────────────── libsecret ─────────────────────────────

	private SecretToolResult Libsecret(string[] verb, string? value, string name)
	{
		if (string.IsNullOrEmpty(_secretTool))
		{
			return new SecretToolResult(1, "", "");
		}
		List<string> args = new List<string>(verb);
		if (verb[0] == "store")
		{
			// label 只含插件 id 与凭据名，不含值
			args.Add("--label=" + "TipCL " + _plugin + " " + name);
		}
		args.Add("service");
		args.Add(LibsecretService);
		args.Add("plugin");
		args.Add(_plugin);
		args.Add("account");
		args.Add(name);
		try
		{
			return _runner(_secretTool!, args, value ?? "");
		}
		catch (Exception)
		{
			return new SecretToolResult(1, "", "");
		}
	}

	private static string TrimSecret(string stdout)
	{
		string s = stdout ?? "";
		return s.TrimEnd('\r', '\n');
	}

	private static SecretToolResult RunProcess(string path, IReadOnlyList<string> args, string stdin)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo(path)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = new UTF8Encoding(false),
				StandardErrorEncoding = new UTF8Encoding(false)
			};
			foreach (string a in args)
			{
				psi.ArgumentList.Add(a);
			}
			using Process p = Process.Start(psi) ?? throw new IOException("secret-tool 启动失败");
			if (stdin.Length > 0)
			{
				p.StandardInput.Write(stdin);
			}
			p.StandardInput.Close();
			System.Threading.Tasks.Task<string> err = p.StandardError.ReadToEndAsync();
			string output = p.StandardOutput.ReadToEnd();
			if (!p.WaitForExit(TimeoutMs))
			{
				try
				{
					p.Kill();
				}
				catch (Exception)
				{
				}
				return new SecretToolResult(1, "", "timeout");
			}
			return new SecretToolResult(p.ExitCode, output, err.GetAwaiter().GetResult());
		}
		catch (Exception)
		{
			return new SecretToolResult(1, "", "");
		}
	}

	// ───────────────────────────── 文件后端 ─────────────────────────────

	private sealed class FileData
	{
		public readonly List<string> Names = new List<string>();

		public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
	}

	private FileData ReadFile()
	{
		FileData data = new FileData();
		try
		{
			if (!File.Exists(_path))
			{
				return data;
			}
			byte[] raw = File.ReadAllBytes(_path);
			int skip = raw.Length >= 3 && raw[0] == Utf8Bom[0] && raw[1] == Utf8Bom[1] && raw[2] == Utf8Bom[2] ? 3 : 0;
			string text = Encoding.UTF8.GetString(raw, skip, raw.Length - skip);
			object parsed = PyJson.Loads(text);
			if (parsed is not PyDict root)
			{
				return data;
			}
			foreach (string n in Py.ListOr(root.Get("names")).Select(Py.S))
			{
				if (n.Length > 0 && !data.Names.Contains(n))
				{
					data.Names.Add(n);
				}
			}
			if (root.Get("values") is PyDict values)
			{
				foreach (KeyValuePair<string, object> kv in values)
				{
					if (kv.Value is string s && s.Length > 0 && !data.Values.ContainsKey(kv.Key))
					{
						data.Values[kv.Key] = s;
					}
				}
			}
			else
			{
				// 兼容「扁平对象」的旧/手工文件：{ "NAME": "value" }
				foreach (KeyValuePair<string, object> kv in root)
				{
					if (kv.Key == "names" || kv.Value is not string s || s.Length == 0)
					{
						continue;
					}
					data.Values[kv.Key] = s;
					if (!data.Names.Contains(kv.Key))
					{
						data.Names.Add(kv.Key);
					}
				}
			}
		}
		catch (Exception)
		{
			// 文件坏了当空；下次写入会整份覆盖（值已经读不出来，不能假装还在）
			return new FileData();
		}
		return data;
	}

	private void WriteFile(FileData data)
	{
		if (data.Names.Count == 0 && data.Values.Count == 0)
		{
			try
			{
				if (File.Exists(_path))
				{
					File.Delete(_path);
				}
			}
			catch (Exception)
			{
			}
			return;
		}
		string dir = System.IO.Path.GetDirectoryName(_path) ?? ".";
		Directory.CreateDirectory(dir);
		LockDownDirectory(dir);
		PyDict values = new PyDict();
		foreach (KeyValuePair<string, string> kv in data.Values)
		{
			values[kv.Key] = kv.Value;
		}
		List<string> names = new List<string>(data.Names);
		names.Sort(StringComparer.Ordinal);
		string json = PyJson.Dumps(PyDict.Of("names", names.Cast<object>().ToList(), "values", values), 2, ensureAscii: false);
		string tmp = _path + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
		try
		{
			File.WriteAllText(tmp, json, new UTF8Encoding(false));
			LockDownFile(tmp);
			File.Move(tmp, _path, overwrite: true);
			LockDownFile(_path);
		}
		catch (Exception)
		{
			try
			{
				File.Delete(tmp);
			}
			catch (Exception)
			{
			}
			throw;
		}
	}

	private static void LockDownFile(string path)
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		try
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
		catch (Exception)
		{
		}
	}

	private static void LockDownDirectory(string path)
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		try
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		catch (Exception)
		{
		}
	}
}
