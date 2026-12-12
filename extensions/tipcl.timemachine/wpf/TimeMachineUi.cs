using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Models;
using TipCL.Pages.Version.TimeMachine;
using TipCL.Services;

using TipCL.Pages;

namespace TipCL.Extensions;

internal sealed class TimeMachineUi : ITimeMachineUi
{
    public Task ShowAsync(string instance, string version, string name)
        => TimeMachineDialog.ShowAsync(instance, version, name);

	private readonly SPanel _tmModeRail = Ui.H(0.0);

	private readonly TextBlock _tmNote = Ui.Small("");

	// ————— 时光机设置条：开关 / 记录模式 / AI 识别与命名 —————

	private static readonly SourcePreference[] TmModes = new SourcePreference[3]
	{
		SourcePreference.Auto,
		SourcePreference.Snapshot,
		SourcePreference.Companion
	};

	public UIElement Bar(Func<Task> ShowDetailAsync)
	{
		RollbackOptions opts = RollbackOptions.FromConfig();
		CheckBox on = Ui.Switch(opts.Enabled);
		on.ToolTip = I18n.L("开启后，每次启动游戏前给世界拍基线快照，退出后生成可按操作回滚的时间线");
		on.Click += delegate
		{
			SaveTimeMachineKey("timemachine.enabled", on.IsChecked == true);
			UpdateTmBar(on.IsChecked == true);
			PageBase.Run(ShowDetailAsync, I18n.L("读取失败"));
		};
		SourcePreference current = TimeMachineSource.Read();
		foreach (SourcePreference mode in TmModes)
		{
			ToggleButton b = new ToggleButton
			{
				Style = Ui.S("Seg.Item"),
				Content = Ui.Txt(TimeMachineSource.Label(mode), 12.5),
				IsChecked = mode == current,
				ToolTip = TmModeTip(mode)
			};
			if (mode == SourcePreference.Companion)
			{
				// WPF 版启动时不注入伴生模组，「精确记录」拿不到日志：先置灰（ToolTip 说明原因）
				b.IsEnabled = false;
				ToolTipService.SetShowOnDisabled(b, true);
			}
			SourcePreference m = mode;
			b.Click += delegate
			{
				try
				{
					TimeMachineSource.Write(m);
				}
				catch (Exception ex)
				{
					AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
				}
				foreach (ToggleButton x in _tmModeRail.Children.OfType<ToggleButton>())
				{
					x.IsChecked = x == b;
				}
			};
			_tmModeRail.Children.Add(b);
		}
		Border rail = new Border
		{
			Style = Ui.S("Seg.Rail"),
			Child = _tmModeRail,
			VerticalAlignment = VerticalAlignment.Center
		};
		CheckBox ai = Ui.Switch(opts.AiNaming);
		ai.ToolTip = I18n.L("退出游戏后，把每个操作的方块统计（不含坐标和存档文件）发给你在「设置 → AI 助手」里配置的接口，识别结构类型并起名；不会覆盖本地名称，关掉立即恢复");
		ai.Click += delegate
		{
			SaveTimeMachineKey("timemachine.ai_naming", ai.IsChecked == true);
			PageBase.Run(ShowDetailAsync, I18n.L("读取失败"));
		};
		WrapPanel row = new WrapPanel
		{
			VerticalAlignment = VerticalAlignment.Center
		};
		row.Children.Add(Ui.H(8.0, Ui.Glyph("", 15.0, "B.Accent").VCenter(), Ui.Txt(I18n.L("时光机"), 13.5, bold: true).VCenter(), on).M(0.0, 2.0, 22.0, 2.0));
		row.Children.Add(Ui.H(8.0, Ui.Txt(I18n.L("记录模式"), 12.5).VCenter(), rail).M(0.0, 2.0, 22.0, 2.0));
		row.Children.Add(Ui.H(8.0, Ui.Txt(I18n.L("AI 识别与命名"), 12.5).VCenter(), ai).M(0.0, 2.0, 0.0, 2.0));
		_tmNote.TextWrapping = TextWrapping.Wrap;
		UpdateTmBar(opts.Enabled);
		return Ui.Card(Ui.V(4.0, row, _tmNote), 10.0);
	}

	private void UpdateTmBar(bool enabled)
	{
		_tmModeRail.IsEnabled = enabled;
		_tmModeRail.Opacity = enabled ? 1.0 : 0.5;
		_tmNote.Text = enabled
			? I18n.L("已开启：启动游戏前自动拍快照，退出后在世界详情的「时光机」里按操作回滚。")
			: I18n.L("已关闭：新的游玩不会被记录，已有的时间线仍可查看和回滚。");
	}

	private static string TmModeTip(SourcePreference mode)
	{
		return mode switch
		{
			SourcePreference.Snapshot => I18n.L("自动识别：退出后对比快照，自动把改动聚类成「操作」"),
			SourcePreference.Companion => I18n.L("精确记录：需要 Fabric 伴生模组逐条记录改动；Windows 版暂未支持"),
			_ => I18n.L("自动：有伴生模组日志时用精确记录，否则用自动识别（推荐）"),
		};
	}

	private static void SaveTimeMachineKey(string key, bool value)
	{
		try
		{
			Config.CONFIG.Set(key, value);
			Config.CONFIG.Save();
		}
		catch (Exception ex)
		{
			AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
		}
	}

	public UIElement Card(SaveGroup g, WorldSummary s, Func<Task> ShowDetailAsync)
	{
		CheckBox sw = Ui.Switch(s.TimeMachineWorld);
		sw.Click += delegate
		{
			bool on = sw.IsChecked == true;
			PageBase.Run(async delegate
			{
				await Task.Run(() => SaveManager.SetTimeMachineEnabled(s.Path, on));
				AppServices.Toast(on ? I18n.L("已开启这个世界的时光机") : I18n.L("已关闭这个世界的时光机"), s.DisplayName, ToastKind.Success);
				await ShowDetailAsync();
			}, I18n.L("保存失败"));
		};
		Grid title = Ui.G(null, "*,Auto");
		title.Add(Ui.Txt(I18n.L("时光机"), 13.0, bold: true).VCenter(), 0);
		title.Add(Ui.H(6.0, Ui.Small(I18n.L("记录这个世界")).VCenter(), sw.VCenter()), 0, 1);

		string support = s.Format.Support switch
		{
			TimeMachineSupport.Full => I18n.L("完整支持"),
			TimeMachineSupport.Blocks => I18n.L("仅方块"),
			_ => I18n.L("仅整档快照"),
		};
		SPanel lines = Ui.V(4.0);
		if (!s.TimeMachineGlobal)
		{
			lines.Children.Add(Ui.Small(I18n.L("时光机总开关已关闭（存档管理顶部「时光机」），这里的开关在总开关开启后生效")).Wrap());
		}
		lines.Children.Add(Ui.H(6.0, Ui.Tag(support), Ui.Small((s.SnapshotCount > 0)
			? I18n.L("{0} 份快照 · 最近 {1}", s.SnapshotCount, SaveManagerDialog.FormatTime(s.LatestSnapshotAt * 1000))
			: I18n.L("还没有快照；开着时光机启动一次游戏，或点「立即快照」")).VCenter()));
		if (s.Format.Note.Length > 0)
		{
			lines.Children.Add(Ui.Small(s.Format.Note).Wrap());
		}

		Button open = Ui.Btn(I18n.L("打开时间线"), BtnKind.Primary, delegate
		{
			PageBase.Run(() => TimeMachineDialog.ShowAsync(g.Instance, g.VersionId, s.Folder));
		});
		open.IsEnabled = s.Format.Support != TimeMachineSupport.Snapshot || s.SnapshotCount > 0;
		Button snap = Ui.Btn(I18n.L("立即快照"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				string id;
				using (Dlg.Busy(I18n.L("正在拍快照…")))
				{
					id = await Task.Run(() => SaveManager.SnapshotNow(g.GameDir, s.Folder));
				}
				AppServices.Toast(I18n.L("快照已保存"), id, ToastKind.Success);
				await ShowDetailAsync();
			}, I18n.L("快照失败"));
		}, "\ue722");
		snap.IsEnabled = !s.Locked;
		return Ui.V(8.0, title, lines, Ui.H(8.0, open, snap));
	}

    public Func<string> ShowDemo(bool running)
    {
        var dialog = TimeMachineDialog.ShowDevShot(TimeMachineShot.DemoSessions(), running);
        return dialog.DescribeShotState;
    }
}
