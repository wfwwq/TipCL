// i18n:ignore-file（启动链日志里的「[插件]」前缀；句子本身走 I18nCore.Tr）
// 启动流程里的插件钩子（DESIGN §4 launch.before / launch.after / game.exit）。
//
// 时机与 Windows 版 LaunchHooks.cs 逐点对齐：
//   · launch.before —— 启动命令组装完、进程拉起**之前**；可以改 javaPath / jvmArgs / gameArgs / env；
//   · launch.after  —— 进程起来拿到 pid 之后（不关心返回值，后台跑）；
//   · game.exit     —— 进程退出、崩溃分析完（带 crashed）。
//
// 启动命令是扁平列表 [java, jvm 参数..., 主类, 游戏参数...]，这里按主类拆成 jvmArgs / gameArgs
// 交给钩子，插件改完再拼回去；找不到主类时 jvmArgs = 除 java 外全部、gameArgs 为空（与 Windows 同样处理）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public static class LaunchHooks
{
	/// <summary>把命令按主类拆开。</summary>
	public static (string java, List<string> jvm, string main, List<string> game, int mainIndex) Split(IList<string> cmd, string mainClass)
	{
		if (cmd == null || cmd.Count == 0)
		{
			return ("", new List<string>(), mainClass ?? "", new List<string>(), -1);
		}
		int idx = -1;
		if (!string.IsNullOrEmpty(mainClass))
		{
			for (int i = 1; i < cmd.Count; i++)
			{
				// 主类前一个参数如果是 -cp 这类带值的开关，那它是值不是主类
				if (cmd[i] == mainClass && !(i > 1 && (cmd[i - 1] == "-cp" || cmd[i - 1] == "-classpath" || cmd[i - 1] == "-p")))
				{
					idx = i;
					break;
				}
			}
		}
		if (idx < 0)
		{
			return (cmd[0], cmd.Skip(1).ToList(), mainClass ?? "", new List<string>(), -1);
		}
		return (cmd[0], cmd.Skip(1).Take(idx - 1).ToList(), cmd[idx], cmd.Skip(idx + 1).ToList(), idx);
	}

	public static List<string> Join(string java, List<string> jvm, string main, List<string> game, bool hadMain)
	{
		List<string> r = new List<string> { java };
		r.AddRange(jvm);
		if (hadMain)
		{
			r.Add(main);
		}
		r.AddRange(game);
		return r;
	}

	/// <summary>
	/// 跑 launch.before。没有插件注册时原样返回 (cmd, null)。
	/// 返回的 env 为 null 表示不改环境；否则是一份「当前进程环境 + 插件覆盖」的完整环境，
	/// 可直接交给 GameProcess（值为 null 的键表示删除）。
	/// </summary>
	public static (List<string> cmd, PyDict env) Before(IList<string> cmd, string mainClass, string instance, string version, PyDict account, Action<string> log = null)
	{
		if (!PluginHooks.Any("launch.before"))
		{
			return (cmd?.ToList() ?? new List<string>(), null);
		}
		var (java, jvm, main, game, mainIndex) = Split(cmd, mainClass);
		PyDict data = PyDict.Of(
			"instance", instance ?? "",
			"version", version ?? "",
			"javaPath", java,
			"jvmArgs", jvm.Cast<object>().ToList(),
			"gameArgs", game.Cast<object>().ToList(),
			"env", new PyDict(),
			"account", account ?? new PyDict());
		PyDict r = PluginHooks.Invoke("launch.before", data);
		string java2 = Py.S(r.Get("javaPath"));
		if (java2.Length == 0)
		{
			java2 = java;
		}
		List<string> jvm2 = r.Get("jvmArgs") is List<object> jl ? jl.Select(Py.Str).ToList() : jvm;
		List<string> game2 = r.Get("gameArgs") is List<object> gl ? gl.Select(Py.Str).ToList() : game;
		List<string> cmd2 = Join(java2, jvm2, main, game2, mainIndex >= 0);
		PyDict env = null;
		if (r.Get("env") is PyDict over && over.Count > 0)
		{
			env = CurrentEnv();
			foreach (KeyValuePair<string, object> kv in over)
			{
				env.Remove(kv.Key);
				if (kv.Value != null)
				{
					env[kv.Key] = Py.Str(kv.Value);
				}
			}
			log?.Invoke("[插件] " + I18nCore.Tr("启动前钩子修改了环境变量：") + string.Join(", ", over.Keys));
		}
		if (!cmd2.SequenceEqual(cmd ?? new List<string>()))
		{
			log?.Invoke("[插件] " + I18nCore.Tr("启动前钩子修改了启动参数"));
		}
		return (cmd2, env);
	}

	/// <summary>当前进程环境。</summary>
	public static PyDict CurrentEnv()
	{
		PyDict d = new PyDict();
		foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
		{
			d[(string)e.Key] = (string)e.Value;
		}
		return d;
	}
}
