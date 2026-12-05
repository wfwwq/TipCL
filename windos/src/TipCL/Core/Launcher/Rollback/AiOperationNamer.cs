// 时光机：AI 结构识别与命名（timemachine.ai_naming，默认关）。
// 调模型走内置 agent 同一个入口 Client.ChatOnce + BackendApi._settings_full()：
// 内置网关 / 自定义 OpenAI 兼容端点 / 模型选择 / 线路切换都和 AI 助手一致。
// 只发统计摘要（类别、主要方块、尺寸、放置/拆除数、维度），不发坐标明细、不发存档文件。
// 结果写进 WorldOperation.AiName / AiKind，不覆盖本地名；失败一律保留本地名，绝不挡住时间线落盘。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Launcher.Rollback;

public static class AiOperationNamer
{
	public const int MaxOps = 30;

	public const int TimeoutMs = 30000;

	public const string Prompt =
		"你是 Minecraft 存档时光机的命名助手。用户给你一次游戏会话里的若干「操作」统计（JSON 数组），" +
		"每个操作有 id、category（方块类别）、placed/removed（放置/拆除块数）、size（包围盒 宽x高x深）、" +
		"dim（维度）、top_blocks（出现最多的方块:块数）、local_name（本地规则起的名字）。\n" +
		"请根据方块组成和形状判断它是什么结构，并起一个简短、具体的中文名字。\n" +
		"kind 从这些里选一个：房屋、塔、桥、围墙、道路、农田、牧场、矿道、挖掘、红石机器、刷怪/农场机器、装饰、地形改造、拆除、其他。\n" +
		"只返回 JSON 数组，不要任何解释或代码块标记：[{\"id\":\"...\",\"name\":\"不超过16个字\",\"kind\":\"...\"}]";

	/// <summary>给会话命名并回写时间线；返回成功命名的操作数。</summary>
	public static int ApplyAndSave(string gameDir, SessionRecord session, PyDict? aiSettings, Action<string>? log)
	{
		int named = Apply(session, aiSettings, log);
		if (named > 0)
		{
			SnapshotStore store = RollbackService.StoreFor(gameDir, session.WorldName);
			// 只改索引里的名字：Upsert 不碰 changes/<id>.json 明细
			TimelineStore.Upsert(store, session);
		}
		return named;
	}

	/// <summary>只改内存里的 session；返回成功命名的操作数。</summary>
	public static int Apply(SessionRecord session, PyDict? aiSettings, Action<string>? log)
	{
		if (aiSettings == null) return 0;
		List<WorldOperation> ops = session.Operations
			.Where(o => o.Category != BlockCategory.PlayerData && o.BlockCount + o.EntityCount > 0)
			.OrderByDescending(o => o.ItemCount)
			.Take(MaxOps)
			.ToList();
		if (ops.Count == 0) return 0;
		List<object> payload = ops.Select(o => (object)PyDict.Of(
			"id", o.Id,
			"category", o.Category.ToString(),
			"placed", (long)o.Placed,
			"removed", (long)o.Removed,
			"size", (o.MaxX - o.MinX + 1) + "x" + (o.MaxY - o.MinY + 1) + "x" + (o.MaxZ - o.MinZ + 1),
			"dim", o.Dimension,
			"entities", (long)o.EntityCount,
			"top_blocks", o.TopBlocks.Select(kv => (object)(kv.Key + ":" + kv.Value)).ToList(),
			"local_name", o.Name)).ToList();
		List<object> messages = new List<object>
		{
			PyDict.Of("role", "system", "content", Prompt),
			PyDict.Of("role", "user", "content", PyJson.Dumps(payload, null, false)),
		};
		HttpCancel cancel = new HttpCancel();
		PyDict reply;
		using (new Timer(_ => cancel.Abort(), null, TimeoutMs, Timeout.Infinite))
		{
			reply = Client.ChatOnce(aiSettings, messages, null, 0.2, cancel);
		}
		int named = 0;
		foreach (PyDict item in ParseArray(Py.Str(Py.Or(reply.Get("content"), ""))))
		{
			string id = Py.Str(Py.Or(item.Get("id"), ""));
			string name = Clean(Py.Str(Py.Or(item.Get("name"), "")), 16);
			string kind = Clean(Py.Str(Py.Or(item.Get("kind"), "")), 8);
			WorldOperation? op = ops.FirstOrDefault(o => o.Id == id);
			if (op == null || name.Length == 0) continue;
			op.AiName = name;
			op.AiKind = kind.Length > 0 ? kind : null;
			named++;
		}
		return named;
	}

	private static string Clean(string s, int max)
	{
		s = Regex.Replace(s ?? "", "\\s+", " ").Trim().Trim('"', '“', '”', '「', '」');
		return s.Length > max ? s.Substring(0, max) : s;
	}

	/// <summary>容错解析：去掉 &lt;think&gt; 段和 ``` 代码块标记，取第一个 [ 到最后一个 ] 之间。</summary>
	public static List<PyDict> ParseArray(string content)
	{
		List<PyDict> result = new List<PyDict>();
		string text = Regex.Replace(content ?? "", "<think>[\\s\\S]*?</think>", "");
		int a = text.IndexOf('[');
		int b = text.LastIndexOf(']');
		if (a < 0 || b <= a) return result;
		object parsed;
		try
		{
			parsed = PyJson.Loads(text.Substring(a, b - a + 1));
		}
		catch (Exception)
		{
			return result;
		}
		if (parsed is IEnumerable<object> list)
		{
			foreach (object o in list)
			{
				if (o is PyDict d) result.Add(d);
			}
		}
		return result;
	}
}
