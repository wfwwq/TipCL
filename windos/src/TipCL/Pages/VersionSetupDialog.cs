using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

public static class VersionSetupDialog
{
	private static readonly string[] IsoLabels = new string[5]
	{
		I18n.L("跟随全局"),
		I18n.L("关闭（共用实例目录）"),
		I18n.L("隔离存档"),
		I18n.L("隔离全部"),
		I18n.L("隔离 Mod 与配置")
	};

	private static readonly string[] IsoValues = new string[5] { "", "none", "saves", "all", "mods" };

	private static readonly (string Key, string Label)[] GcOptions =
	{
		("", "跟随全局"), ("auto", "自动"), ("g1", "G1（通用）"), ("g1_tuned", "调优 G1"),
		("zgc", "ZGC（大内存）"), ("serial", "Serial（老电脑）"), ("none", "不指定")
	};

	internal static int GcIndex(string preset)
		=> Math.Max(0, Array.FindIndex(GcOptions, option => option.Key == preset));

	// Null means no edit; "" explicitly restores inheritance.
	internal static string? GcEdit(int initial, int selected)
		=> selected < 0 || selected == initial ? null : GcOptions[selected].Key;

	public static async Task ShowAsync(string instance, string version)
	{
		BridgeClient api = AppServices.Client;
		VersionSettingsDto data = (await api.TryCallAsync("get_version_settings", new { instance, version, for_edit = true }, new VersionSettingsDto())) ?? new VersionSettingsDto();
		List<string> list = (await api.TryCallAsync("get_accounts", null, new List<string>())) ?? new List<string>();
		list.Insert(0, I18n.L("（不绑定）"));
		int initialIsolation = Math.Max(0, Array.IndexOf(IsoValues, data.Isolation ?? ""));
		ComboBox iso = Ui.Combo(IsoLabels, IsoLabels[initialIsolation]);
		TextBox mem = Ui.Input(I18n.L("留空则用全局设置"), data.MemoryMb?.ToString() ?? "");
		TextBox jvm = Ui.Input("-XX:+UseG1GC …", data.JvmArgs ?? "");
		int initialGc = GcIndex(data.Gc);
		ComboBox gc = Ui.Combo(Array.ConvertAll(GcOptions, o => I18n.L(o.Label)));
		gc.SelectedIndex = initialGc;
		TextBox server = Ui.Input(I18n.L("进游戏直连的服务器"), data.Server ?? "");
		TextBox port = Ui.Input("25565", data.Port ?? "");
		TextBox pre = Ui.Input(I18n.L("启动前执行的命令"), data.PreLaunch ?? "");
		CheckBox preWait = Ui.Check(I18n.L("等待启动前命令结束"), data.PreLaunchWait);
		TextBox post = Ui.Input(I18n.L("退出后执行的命令"), data.PostLaunch ?? "");
		TextBox title = Ui.Input(I18n.L("自定义游戏窗口标题"), data.WindowTitle ?? "");
		ComboBox winMode = Ui.Combo(new string[3]
		{
			I18n.L("窗口"),
			I18n.L("全屏"),
			I18n.L("最大化")
		}, (data.WindowMode == "fullscreen") ? I18n.L("全屏") : ((data.WindowMode == "maximized") ? I18n.L("最大化") : I18n.L("窗口")));
		ComboBox acc = Ui.Combo(list, string.IsNullOrEmpty(data.LoginAccount) ? I18n.L("（不绑定）") : data.LoginAccount);
		TextBox nide8 = Ui.Input(I18n.L("统一通行证 ServerId（可空）"), data.Nide8Id ?? "");
		CheckBox hidden = Ui.Check(I18n.L("在版本列表中隐藏"), data.Hidden);
		var titleRow = Ui.Field(I18n.L("窗口标题"), title);
		var modeRow = Ui.Field(I18n.L("窗口模式"), winMode);
		var fields = Ui.V(4.0, Ui.Field(I18n.L("版本隔离"), iso, I18n.L("存档/配置是否与实例其它版本分开")), Ui.Field(I18n.L("独占内存"), mem, I18n.L("单位 MB")), Ui.Field(I18n.L("JVM 参数"), jvm), Ui.Field(I18n.L("垃圾回收器"), gc), Ui.Field(I18n.L("直连服务器"), server), Ui.Field(I18n.L("端口"), port), Ui.Field(I18n.L("启动前命令"), pre), Ui.Field("", preWait), Ui.Field(I18n.L("退出后命令"), post), titleRow, modeRow, Ui.Field(I18n.L("绑定账号"), acc, I18n.L("启动这个版本时强制用该账号")), Ui.Field(I18n.L("统一通行证"), nide8), Ui.Field("", hidden));
		SmoothScroll smoothScroll = Ui.Scroll(fields);
		smoothScroll.BindWindowMaxHeight(0.55, 260.0);
		smoothScroll.MinWidth = 560.0;
		TipCL.Presentation.SimpleLayoutHost.Bind(fields, "aux.version", smoothScroll, titleRow, modeRow);
		if (!(await Dlg.Ask(I18n.L("版本设置 · ") + version, smoothScroll, I18n.L("保存"))))
		{
			return;
		}
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		if (iso.SelectedIndex >= 0 && iso.SelectedIndex != initialIsolation)
			dictionary["isolation"] = IsoValues[iso.SelectedIndex];
		dictionary["jvm_args"] = jvm.Text ?? "";
		if (GcEdit(initialGc, gc.SelectedIndex) is string changedGc)
			dictionary["gc"] = changedGc;
		dictionary["server"] = server.Text ?? "";
		dictionary["port"] = port.Text ?? "";
		dictionary["pre_launch"] = pre.Text ?? "";
		dictionary["pre_launch_wait"] = preWait.IsChecked == true;
		dictionary["post_launch"] = post.Text ?? "";
		dictionary["window_title"] = title.Text ?? "";
		Dictionary<string, object> dictionary2 = dictionary;
		dictionary2["window_mode"] = winMode.SelectedIndex switch
		{
			1 => "fullscreen", 
			2 => "maximized", 
			_ => "window", 
		};
		dictionary["login_account"] = ((acc.SelectedIndex <= 0) ? "" : acc.Str());
		dictionary["nide8_id"] = nide8.Text ?? "";
		dictionary["hidden"] = hidden.IsChecked == true;
		Dictionary<string, object> dictionary3 = dictionary;
		if (int.TryParse(mem.Text?.Trim(), out var result) && result > 0)
		{
			dictionary3["memory_mb"] = result;
		}
		else
		{
			dictionary3["memory_mb"] = null;
		}
		try
		{
			await api.CallAsync("save_version_settings", new
			{
				instance = instance,
				version = version,
				data = dictionary3
			});
			AppServices.Toast(I18n.L("已保存"), I18n.L("版本设置已写入"), ToastKind.Success);
		}
		catch (Exception ex)
		{
			AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
		}
	}
}
