// 来源: Windows 版参考仓库 src/TipCL/Core/Plugins/NodeHostProcess.cs（移植；去掉 Windows 专属的 taskkill，
// 参数改用 ArgumentList 避免手工加引号）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 宿主进程（DESIGN §3.1）：<c>node host.mjs</c>，stdin/stdout 走 NDJSON JSON-RPC，
/// stderr 按 <c>[plugin-id]</c> 前缀分流到扩展日志。
/// 崩溃重启策略由 <see cref="PluginRuntime"/> 决定（<see cref="RestartPolicy"/>）。
/// </summary>
public sealed class NodeHostProcess : IDisposable
{
	private static readonly Regex PrefixRe = new Regex("^\\[([a-z0-9][a-z0-9\\-_.]{1,63})\\]\\s?", RegexOptions.CultureInvariant);

	private Process _proc;

	private Thread _errThread;

	private int _exitedFlag;
    private Timer _heartbeat;
    private int _checkingHeartbeat;

    public void EnableHeartbeat()
    {
        _heartbeat?.Dispose();
        _heartbeat = new Timer(_ => {
            if (!Running || Interlocked.Exchange(ref _checkingHeartbeat, 1) != 0) return;
            try { Peer.Request("host.ping", new PyDict(), TimeSpan.FromSeconds(5)); }
            catch
            {
                try { OnStderr?.Invoke("host", "宿主心跳超时，正在终止无响应进程"); } catch { }
                Kill();
            }
            finally { Interlocked.Exchange(ref _checkingHeartbeat, 0); }
        }, null, 10000, 10000);
    }


	public JsonRpcPeer Peer { get; private set; }

	public string NodePath { get; }

	public string HostScript { get; }

	public string Token { get; }

	/// <summary>是否给 node 传 <c>--enable-source-maps</c>（测试用 sh 假宿主时关掉）。</summary>
	public bool EnableSourceMaps { get; }

	public int Pid { get; private set; }

	/// <summary>宿主 Web 服务器端口（host.hello 里报上来）。</summary>
	public int WebPort { get; set; }

	public string HostVersion { get; set; } = "";

	public DateTime StartedAt { get; private set; }

	/// <summary>stderr 一行：(扩展 id 或 null, 文本)。</summary>
	public Action<string, string> OnStderr;

	/// <summary>进程退出（只触发一次）：退出码（拿不到时 -1）。</summary>
	public Action<int> OnExit;

    // A closed RPC channel, even after Kill(), is not proof that OS timers stopped.
    private volatile bool _confirmedStopped;
    internal bool ConfirmedStopped => _confirmedStopped || _proc == null;

	public bool Running
	{
		get
		{
			try
			{
				return _proc != null && !_proc.HasExited && Volatile.Read(ref _exitedFlag) == 0;
			}
			catch (Exception)
			{
				return false;
			}
		}
	}

	public NodeHostProcess(string nodePath, string hostScript, string token, bool enableSourceMaps = true)
	{
		NodePath = nodePath;
		HostScript = hostScript;
		Token = token;
		EnableSourceMaps = enableSourceMaps;
	}

	/// <summary>
	/// 启动进程并开始读协议。env 会加到当前环境上。<paramref name="onRequest"/> / <paramref name="onNotify"/> 处理 Node 发来的消息。
	/// </summary>
	public void Start(IDictionary<string, string> env, Func<string, PyDict, object> onRequest, Action<string, PyDict> onNotify, string cwd = null)
	{
		ProcessStartInfo psi = new ProcessStartInfo(NodePath)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = new UTF8Encoding(false),
			StandardErrorEncoding = new UTF8Encoding(false),
			StandardInputEncoding = new UTF8Encoding(false),
			WorkingDirectory = cwd ?? Path.GetDirectoryName(HostScript)
		};
		// Never pass launcher-only credentials, runtime preloads or package
		// manager configuration through to a community code process.
		var inherited = new Dictionary<string, string>();
		foreach (string name in new[] { "PATH", "HOME", "USERPROFILE", "SystemRoot", "TEMP", "TMP", "TMPDIR",
			"APPDATA", "LOCALAPPDATA", "LANG", "LC_ALL", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
			if (psi.Environment.TryGetValue(name, out var value)) inherited[name] = value;
		psi.Environment.Clear();
		foreach (var pair in inherited) psi.Environment[pair.Key] = pair.Value;
		if (EnableSourceMaps)
		{
			psi.ArgumentList.Add("--enable-source-maps");
		}
		psi.ArgumentList.Add(HostScript);
		if (env != null)
		{
			foreach (KeyValuePair<string, string> kv in env)
			{
				psi.Environment[kv.Key] = kv.Value;
			}
		}
		_proc = new Process
		{
			StartInfo = psi,
			EnableRaisingEvents = true
		};
		_proc.Exited += delegate
		{
			FireExit();
		};
		_proc.Start();
		StartedAt = DateTime.UtcNow;
		Pid = _proc.Id;
		Peer = new JsonRpcPeer(_proc.StandardOutput.BaseStream, _proc.StandardInput.BaseStream)
		{
			OnRequest = onRequest,
			OnNotification = onNotify,
			OnGarbage = delegate(string line)
			{
				OnStderr?.Invoke(null, "[stdout] " + line);
			},
			OnClosed = delegate
			{
				// stdout 关了基本就是进程退出；稍等进程真正退出再报
				ThreadPool.QueueUserWorkItem(delegate
				{
					try
					{
						if (!_proc.WaitForExit(3000))
						{
							// 宿主关了 stdout 却没退出：当它坏了
							Kill();
						}
					}
					catch (Exception)
					{
					}
					FireExit();
				});
			}
		};
		Peer.Start();
		_errThread = new Thread(ErrLoop)
		{
			IsBackground = true,
			Name = "plugin-host-stderr"
		};
		_errThread.Start();
	}

	private void ErrLoop()
	{
		try
		{
			StreamReader r = _proc.StandardError;
			string line;
			while ((line = r.ReadLine()) != null)
			{
				var (plugin, text) = SplitPrefix(line);
				try
				{
					OnStderr?.Invoke(plugin, text);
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

	/// <summary>"[dsh-game] xxx" → ("dsh-game", "xxx")；没有前缀 → (null, 原文)。</summary>
	public static (string plugin, string text) SplitPrefix(string line)
	{
		Match m = PrefixRe.Match(line ?? "");
		if (m.Success)
		{
			return (m.Groups[1].Value, line.Substring(m.Length));
		}
		return (null, line ?? "");
	}

	private void FireExit()
	{
        _heartbeat?.Dispose();
		if (Interlocked.Exchange(ref _exitedFlag, 1) != 0)
		{
			return;
		}
		int code = -1;
		try
		{
			if (_proc.HasExited)
			{
                _confirmedStopped = true;
				code = _proc.ExitCode;
			}
		}
		catch (Exception)
		{
		}
		try
		{
			Peer?.Dispose();
		}
		catch (Exception)
		{
		}
		try
		{
			OnExit?.Invoke(code);
		}
		catch (Exception)
		{
		}
	}

	/// <summary>优雅退出：发 host.shutdown（宿主卸载全部扩展后退出），超时就杀。</summary>
	public void Shutdown(TimeSpan timeout)
	{
        _heartbeat?.Dispose();
		if (!Running)
		{
			return;
		}
		// 先把 OnExit 摘掉：主动关闭不算崩溃
		OnExit = null;
		try
		{
			Peer.Request("host.shutdown", new PyDict(), timeout);
		}
		catch (Exception)
		{
		}
		try
		{
			if (!_proc.WaitForExit((int)Math.Max(500.0, timeout.TotalMilliseconds / 2)))
			{
				Kill();
			}
            if (_proc.HasExited) _confirmedStopped = true;
		}
		catch (Exception)
		{
		}
		FireExit();
	}

	public void Kill()
	{
		try
		{
			if (_proc != null && !_proc.HasExited)
			{
				_proc.Kill(entireProcessTree: true);
                if (_proc.WaitForExit(2500)) _confirmedStopped = true;
			}
		}
		catch (Exception)
		{
		}
	}

	public void Dispose()
	{
		OnExit = null;
		Kill();
		FireExit();
		try
		{
			_proc?.Dispose();
		}
		catch (Exception)
		{
		}
	}
}

/// <summary>崩溃重启策略：<see cref="Window"/> 内超过 <see cref="MaxCrashes"/> 次就不再重启（DESIGN §3.1：30 秒内超过 3 次）。</summary>
public sealed class RestartPolicy
{
	public int MaxCrashes = 3;

	public TimeSpan Window = TimeSpan.FromSeconds(30.0);

	private readonly List<DateTime> _crashes = new List<DateTime>();

	public Func<DateTime> Now = () => DateTime.UtcNow;

	/// <summary>当前窗口里记了几次崩溃（诊断/测试用）。</summary>
	public int Crashes
	{
		get
		{
			lock (_crashes)
			{
				return _crashes.Count;
			}
		}
	}

	/// <summary>记录一次崩溃，返回是否还应该重启。</summary>
	public bool RecordCrash()
	{
		lock (_crashes)
		{
			DateTime now = Now();
			_crashes.Add(now);
			_crashes.RemoveAll((DateTime t) => now - t > Window);
			return _crashes.Count <= MaxCrashes;
		}
	}

	public void Reset()
	{
		lock (_crashes)
		{
			_crashes.Clear();
		}
	}
}
