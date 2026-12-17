// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/（M3-C0 搬运，仅改跨平台适配；Windows 专属 API 用 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static class LaunchFlow
{
	private static readonly HashSet<string> _CMD_BUILTINS = new HashSet<string>
	{
		"assoc", "break", "call", "cd", "chcp", "chdir", "cls", "color", "copy", "date",
		"del", "dir", "echo", "endlocal", "erase", "exit", "for", "ftype", "goto", "if",
		"md", "mkdir", "mklink", "move", "path", "pause", "popd", "prompt", "pushd", "rd",
		"rem", "ren", "rename", "rmdir", "set", "setlocal", "shift", "start", "time", "title",
		"type", "ver", "verify", "vol"
	};

	private const string _CMD_UNSAFE = "&|<>^()%!\r\n";

	public static PyDict Prepare(Instance instance, string version_id, IEnumerable<object> extra_game_args = null, object memory_mb = null)
	{
		return LaunchPreparation.Workspace(Plugins.LaunchWorkflow.Require(), instance, version_id,
			VersionSettings.Load(instance, version_id), extra_game_args, memory_mb);
	}

	public static object[] ResolveResolution(PyDict prep, object width = null, object height = null)
	{
		return Modules.LaunchView.Resolution(Py.Or(prep.Get("window_width"), width),
			Py.Or(prep.Get("window_height"), height), Py.Or(prep.Get("window_mode"), "window"));
	}

	private static List<string> ShlexNonPosix(string s)
	{
		List<string> list = new List<string>();
		StringBuilder stringBuilder = new StringBuilder();
		char c = ' ';
		int num = 0;
		while (true)
		{
			char? c2 = ((num < s.Length) ? new char?(s[num]) : ((char?)null));
			num++;
			switch (c)
			{
			case ' ':
			{
				if (!c2.HasValue)
				{
					break;
				}
				char value2 = c2.Value;
				if (" \t\r\n".IndexOf(value2) >= 0)
				{
					if (stringBuilder.Length > 0)
					{
						list.Add(stringBuilder.ToString());
						stringBuilder.Clear();
					}
				}
				else if (value2 == '\'' || value2 == '"')
				{
					stringBuilder.Append(value2);
					c = value2;
				}
				else
				{
					stringBuilder.Append(value2);
					c = 'a';
				}
				continue;
			}
			case '"':
			case '\'':
			{
				if (!c2.HasValue)
				{
					throw new ValueError("No closing quotation");
				}
				char value3 = c2.Value;
				stringBuilder.Append(value3);
				if (value3 == c)
				{
					list.Add(stringBuilder.ToString());
					stringBuilder.Clear();
					c = ' ';
				}
				continue;
			}
			default:
			{
				if (!c2.HasValue)
				{
					break;
				}
				char value = c2.Value;
				if (" \t\r\n".IndexOf(value) >= 0)
				{
					c = ' ';
					if (stringBuilder.Length > 0)
					{
						list.Add(stringBuilder.ToString());
						stringBuilder.Clear();
					}
				}
				else
				{
					stringBuilder.Append(value);
				}
				continue;
			}
			}
			break;
		}
		if (stringBuilder.Length > 0)
		{
			list.Add(stringBuilder.ToString());
		}
		return list;
	}

	private static List<string> _split_hook(string command)
	{
		if (!Utils.IS_WINDOWS)
		{
			return ArgSplit.SplitArgs(command);
		}
		List<string> list;
		try
		{
			list = ShlexNonPosix(command);
		}
		catch (ValueError)
		{
			return Py.SplitWs(command);
		}
		List<string> list2 = new List<string>();
		foreach (string item in list)
		{
			string text = item;
			if (text.Length >= 2 && text[0] == text[text.Length - 1] && (text[0] == '"' || text[0] == '\''))
			{
				text = text.Substring(1, text.Length - 2);
			}
			if (text.Length > 0)
			{
				list2.Add(text);
			}
		}
		return list2;
	}

	private static List<string> _cmd_builtin_argv(string command)
	{
		if (!Utils.IS_WINDOWS)
		{
			return null;
		}
		List<string> list = _split_hook(command);
		if (list.Count == 0 || !_CMD_BUILTINS.Contains(Py.Lower(list[0])))
		{
			return null;
		}
		if (command.IndexOfAny("&|<>^()%!\r\n".ToCharArray()) >= 0)
		{
			return null;
		}
		return new List<string> { "cmd", "/c", command };
	}

	private static string OsErrorText(Exception exc, string exe)
	{
		if (exc is Win32Exception ex)
		{
			if (ex.NativeErrorCode == 2)
			{
				return "[Errno 2] No such file or directory: " + Py.ReprStr(exe);
			}
			if (ex.NativeErrorCode == 13 || ex.NativeErrorCode == 5)
			{
				return "[Errno 13] Permission denied: " + Py.ReprStr(exe);
			}
		}
		return exc.Message;
	}

	public static long RunHook(string command, string cwd, Action<string> log = null, bool wait = true)
	{
		string text = Py.Strip(command ?? "");
		if (text.Length == 0)
		{
			return 0L;
		}
		List<string> list = _split_hook(text);
		if (list.Count == 0)
		{
			return 0L;
		}
		log?.Invoke("运行启动脚本: " + text);
		List<string> list2 = _cmd_builtin_argv(text);
		if (list2 == null && _CMD_BUILTINS.Contains(Py.Lower(list[0])))
		{
			log?.Invoke("启动脚本包含 shell 元字符，已拒绝执行（改用 .bat / .cmd 脚本）");
			return -1L;
		}
		if (list2 != null)
		{
			list = list2;
		}
		Process proc;
		try
		{
			ProcessStartInfo startInfo = Utils.MakeStartInfo(list, cwd);
			proc = Process.Start(startInfo);
		}
		catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is IOException)
		{
			log?.Invoke("启动脚本无法执行: " + OsErrorText(ex, list[0]));
			return -1L;
		}
		using (proc)
		{
			try
			{
				proc.StandardInput.Close();
			}
			catch (Exception)
			{
			}
			if (!wait)
			{
				Thread thread = new Thread((ThreadStart)delegate
				{
					try
					{
						proc.StandardOutput.ReadToEnd();
					}
					catch (Exception)
					{
					}
				});
				thread.IsBackground = true;
				thread.Start();
				Thread thread2 = new Thread((ThreadStart)delegate
				{
					try
					{
						proc.StandardError.ReadToEnd();
					}
					catch (Exception)
					{
					}
				});
				thread2.IsBackground = true;
				thread2.Start();
				return 0L;
			}
			string so = null;
			string se = null;
			Thread thread3 = new Thread((ThreadStart)delegate
			{
				try
				{
					so = proc.StandardOutput.ReadToEnd();
				}
				catch (Exception)
				{
					so = "";
				}
			})
			{
				IsBackground = true
			};
			Thread obj = new Thread((ThreadStart)delegate
			{
				try
				{
					se = proc.StandardError.ReadToEnd();
				}
				catch (Exception)
				{
					se = "";
				}
			})
			{
				IsBackground = true
			};
			thread3.Start();
			obj.Start();
			proc.WaitForExit();
			thread3.Join();
			obj.Join();
			long num = proc.ExitCode;
			if (log != null && !string.IsNullOrEmpty(so))
			{
				foreach (string item in Py.SplitLines(so).Take(40))
				{
					log(item);
				}
			}
			if (num != 0L)
			{
				log?.Invoke("脚本退出码 " + num + ": " + Py.Slice(se ?? "", null, 300));
			}
			return num;
		}
	}
}
