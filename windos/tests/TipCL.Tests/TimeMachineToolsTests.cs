using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// AI-timemachine(WPF):时光机 5 个 AI 工具的注册、确认口径与参数校验。
/// 移植自 src/TipCL.Core/Launcher/Ai/{TimeMachineTools.cs,ToolRunner.TimeMachine.cs,TimeMachinePreview.cs},
/// 这里钉三件事:
/// <list type="number">
/// <item>三个读工具不弹确认(只读 + 不进确认通道),两个写工具必须走确认;</item>
/// <item>写工具在游戏运行中一律 needs_game_closed,读工具不受影响;</item>
/// <item>参数校验:缺 operations / 没有这个存档 / 没有这个会话 / 没有可撤销的回滚,都给可读的错误码。</item>
/// </list>
/// 全部用 TestHome 隔离 TIPCL_HOME,不碰真实用户的实例目录。
/// </summary>
public class TimeMachineToolsTests : IDisposable
{
	private const string InstName = "tmtest";

	private readonly TestHome _home = new TestHome();

	private readonly BackendApi _api;

	private readonly Func<bool> _oldProbe;

	private global::System.IDisposable? _pack;

	public TimeMachineToolsTests()
	{
		_pack = global::TipCL.Tests.ExtensionScope.Use(typeof(global::TipCL.Core.Launcher.Rollback.RollbackService).Assembly);
		_api = new BackendApi(new EventBus());
		Instances.CreateUniqueInstance(InstName);
		_oldProbe = TimeMachineTools.GameRunningProbe;
	}

	public void Dispose()
	{
		_pack?.Dispose();
		TimeMachineTools.GameRunningProbe = _oldProbe;
		_home.Dispose();
	}

	private static PyDict Call(string name, PyDict args)
	{
		return (PyDict)TimeMachineTools.Run(name, args, InstName);
	}

	// ───────────────────── 注册/确认口径 ─────────────────────

	[Fact]
	public void SchemasCarryAllFiveTools()
	{
		List<string> names = Tools.TOOL_SCHEMAS.Select(Tools.SchemaName).ToList();
		foreach (string name in TimeMachineTools.Names)
		{
			Assert.Contains(name, names);
			Assert.True(ExtraTools.Handles(name), name + " 不在 ExtraTools.Names 里");
			Assert.NotNull(ToolMeta.Get(name));
		}
	}

	[Fact]
	public void ReadToolsAreNotWriteToolsAndNeverAsk()
	{
		foreach (string name in new string[3] { "list_world_sessions", "list_operations", "preview_rollback" })
		{
			ToolMetaInfo meta = ToolMeta.Get(name);
			Assert.True(meta.@readonly, name + " 必须是只读");
			Assert.Equal("read", meta.side_effect);
			Assert.False(Tools.IsWriteTool(name));
			Assert.False(TimeMachineTools.IsWriteTool(name));
			Assert.False(TimeMachineTools.NeverAlwaysAllow(name));
		}
	}

	[Fact]
	public void WriteToolsRequireConfirmation()
	{
		foreach (string name in new string[2] { "rollback_operations", "undo_rollback" })
		{
			ToolMetaInfo meta = ToolMeta.Get(name);
			Assert.False(meta.@readonly, name + " 不能标成只读");
			Assert.Equal("write_local", meta.side_effect);
			Assert.Equal("high", meta.risk);
			Assert.True(Tools.IsWriteTool(name));
			Assert.True(TimeMachineTools.IsWriteTool(name));
			// 写工具永不「本对话都允许」:每次回滚都要看清预览再点
			Assert.True(TimeMachineTools.NeverAlwaysAllow(name));
		}
	}

	[Fact]
	public void WriteToolsHaveConfirmCardPreview()
	{
		Assert.True(Preview.HasBuiltinPreview("rollback_operations"));
		Assert.True(Preview.HasBuiltinPreview("undo_rollback"));
		// 没有可撤销的回滚时,卡上要说清「这一步现在不会执行」,而不是给一张空卡
		PyDict preview = Preview.ChangePreview(_api, "undo_rollback", PyDict.Of("instance", InstName));
		Assert.NotNull(preview);
		Assert.Equal("info", Py.S(preview.Get("kind")));
		List<string> lines = Py.ListOr(preview.Get("lines")).Select(Py.S).ToList();
		Assert.Contains(lines, (string l) => l.Length > 0);
	}

	[Fact]
	public void WriteToolsStayOutOfTheDialogCheckpoint()
	{
		// 时光机自己整档备份 + 登记撤销会话:整档快照会撞 512 MB 上限,所以不进对话检查点
		foreach (string name in new string[2] { "rollback_operations", "undo_rollback" })
		{
			Assert.Equal("exempt", Tools.SnapshotCoverage(name));
			// 但不许在卡上写「这一步无法回退」—— 时光机回滚本来就能撤销
			Assert.Equal("", Tools.NoRollbackMessage(name));
			Assert.Empty(Tools.AffectedPaths(_api, name, PyDict.Of("instance", InstName, "operations", Py.L("s-1#op-1"))));
		}
	}

	[Fact]
	public void LabelsComeFromTheGlossary()
	{
		Assert.Equal("查时光机会话", Tools.ConfirmLabel("list_world_sessions", new PyDict()));
		Assert.Equal("查可回滚操作", Tools.ConfirmLabel("list_operations", new PyDict()));
		Assert.Equal("预览回滚", Tools.ConfirmLabel("preview_rollback", new PyDict()));
		Assert.Equal("回滚方块操作", Tools.ConfirmLabel("rollback_operations", new PyDict()));
		Assert.Equal("撤销上次回滚", Tools.ConfirmLabel("undo_rollback", new PyDict()));
		// 英文词表也得有:否则切到 en 会原样显示中文 key
		Assert.NotEqual("回滚方块操作", I18nCore.Tr("回滚方块操作", "en"));
		Assert.NotEqual("写回 {n} 块；已是目标状态 {done} 块；冲突 {conflicts} 处", I18nCore.Tr("写回 {n} 块；已是目标状态 {done} 块；冲突 {conflicts} 处", "en"));
	}

	// ───────────────────── 游戏运行中 ─────────────────────

	[Fact]
	public void WriteToolsAreRejectedWhileGameIsRunning()
	{
		TimeMachineTools.GameRunningProbe = () => true;
		try
		{
			foreach (string name in new string[2] { "rollback_operations", "undo_rollback" })
			{
				PyDict result = (PyDict)ExtraTools.Run(_api, name, PyDict.Of("instance", InstName, "operations", Py.L("s-1#op-1")));
				Assert.False(Py.Truthy(result.Get("ok")));
				Assert.Equal(TimeMachineTools.NeedsGameClosed, Py.S(result.Get("error")));
				Assert.Contains("退出游戏", Py.S(result.Get("message")));
			}
		}
		finally
		{
			TimeMachineTools.GameRunningProbe = _oldProbe;
		}
	}

	[Fact]
	public void ReadToolsStillWorkWhileGameIsRunning()
	{
		TimeMachineTools.GameRunningProbe = () => true;
		try
		{
			PyDict sessions = Call("list_world_sessions", PyDict.Of("instance", InstName));
			Assert.True(Py.Truthy(sessions.Get("ok")));
			// 空实例:会话列表为空,但给的是「还没有存档」的说明,不是 needs_game_closed
			Assert.Equal("这个实例还没有存档（saves 下没有 level.dat）", Py.S(sessions.Get("message")));
			Assert.Empty(Py.ListOr(sessions.Get("sessions")));

			// 预览也不拦(只读 Head,游戏在跑时看到的就是当前状态)
			PyDict preview = Call("preview_rollback", PyDict.Of("instance", InstName, "operations", Py.L("s-1#op-1")));
			Assert.False(Py.Truthy(preview.Get("ok")));
			Assert.Equal("operations_not_found", Py.S(preview.Get("error")));
		}
		finally
		{
			TimeMachineTools.GameRunningProbe = _oldProbe;
		}
	}

	// ───────────────────── 参数校验 ─────────────────────

	[Fact]
	public void MissingOperationsIsBadArguments()
	{
		TimeMachineTools.GameRunningProbe = () => false;
		foreach (string name in new string[2] { "rollback_operations", "preview_rollback" })
		{
			PyDict result = Call(name, PyDict.Of("instance", InstName));
			Assert.False(Py.Truthy(result.Get("ok")));
			Assert.Equal("bad_arguments", Py.S(result.Get("error")));
		}
		// 传了字符串也认(模型偶尔不给数组)
		PyDict single = Call("preview_rollback", PyDict.Of("instance", InstName, "operations", "s-1#op-1"));
		Assert.Equal("operations_not_found", Py.S(single.Get("error")));
	}

	[Fact]
	public void UnknownWorldListsTheAvailableOnes()
	{
		PyDict result = Call("list_world_sessions", PyDict.Of("instance", InstName, "world", "no-such-world"));
		Assert.False(Py.Truthy(result.Get("ok")));
		Assert.Equal("world_not_found", Py.S(result.Get("error")));
		Assert.Contains("no-such-world", Py.S(result.Get("message")));
	}

	[Fact]
	public void UnknownSessionIsReportedWithTheId()
	{
		PyDict result = Call("list_operations", PyDict.Of("instance", InstName, "session", "s-nope"));
		Assert.False(Py.Truthy(result.Get("ok")));
		Assert.Equal("session_not_found", Py.S(result.Get("error")));
		Assert.Contains("s-nope", Py.S(result.Get("message")));
	}

	[Fact]
	public void UndoWithoutAnyRollbackSaysSo()
	{
		PyDict result = Call("undo_rollback", PyDict.Of("instance", InstName));
		Assert.False(Py.Truthy(result.Get("ok")));
		Assert.Equal("no_rollback_session", Py.S(result.Get("error")));
	}

	[Fact]
	public void UnknownToolIsReported()
	{
		PyDict result = Call("rollback_everything", new PyDict());
		Assert.Equal("unknown_tool", Py.S(result.Get("error")));
	}

	[Fact]
	public void UnknownInstanceIsRejectedInsteadOfFallingBackToRoot()
	{
		ValueError error = Assert.Throws<ValueError>(() => Call("list_world_sessions", PyDict.Of("instance", "no-such-instance")));
		Assert.Contains("no-such-instance", error.Message);
	}
}
