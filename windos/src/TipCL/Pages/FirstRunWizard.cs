using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;
using TipCL.Core.Plugins;

namespace TipCL.Pages;

public static class FirstRunWizard
{
	private static readonly (string Title, string Body)[] Highlights = new(string, string)[5]
	{
		(I18n.L("把文件直接拖进窗口"), I18n.L("整合包、模组、资源包、光影、存档、皮肤、壁纸都认；认不准会问你一句，不用先找对页面。")),
		(I18n.L("全部入口都在标题栏上"), I18n.L("标题栏上有启动、实例库、下载、扩展和设置。打开「扩展」就能浏览扩展市场、安装和管理扩展。")),
		(I18n.L("换个背景"), I18n.L("设置页能设静态壁纸、mp4 动态壁纸，或者指一个文件夹轮播；模糊和遮罩也在那儿调。")),
		(I18n.L("AI 助手在标题栏右上角"), I18n.L("崩溃日志看不懂、模组冲突理不清，可以直接问它。")),
		(I18n.L("这个向导随时能再看"), I18n.L("「设置 → 启动向导」点「重新运行」，目录、下载源、内存、隔离会再问一遍。"))
	};

	private static readonly (string Key, string Label)[] SrcOpts = new(string, string)[3]
	{
		("auto", I18n.L("自动（官方慢则 BMCLAPI）")),
		("official", I18n.L("仅官方")),
		("bmclapi", I18n.L("仅 BMCLAPI"))
	};

	private static readonly (string Key, string Label)[] IsoOpts = new(string, string)[4]
	{
		("all", I18n.L("完全独立（推荐）")),
		("mods", I18n.L("隔离 Mod 与配置")),
		("saves", I18n.L("隔离存档")),
		("none", I18n.L("不隔离"))
	};

	// Both callers run on the UI dispatcher; share the session through its final save.
	private static Task? _active;

	public static async Task MaybeShowAsync()
	{
		if (CompositionHost.Current.Pending.Contains(FirstRunPlan.Capability))
			await (PluginManager.Instance?.InitialProviders ?? Task.CompletedTask);
		await ShowAsync(initial: true);
	}

	public static Task ShowAsync() => ShowAsync(initial: false);

	private static Task ShowAsync(bool initial) => _active is { IsCompleted: false } current
		? current : (_active = ShowCoreAsync(initial));

	private static async Task ShowCoreAsync(bool initial)
	{
		var registry = CompositionHost.Current;
		var plan = FirstRunPlan.Current(registry);
		if (!plan.Available)
		{
			if (!initial) AppServices.Toast(I18n.L("向导没能打开"), I18n.L("区块不可用"), ToastKind.Warning);
			return;
		}
		var steps = plan.Steps(initial, supportsImport: false);
		bool Active() => ReferenceEquals(plan, FirstRunPlan.Current(registry));
		BridgeClient api = AppServices.Client;
		var settings = await api.TryCallAsync<Dictionary<string, JsonElement>>("get_settings");
		if (!Active()) return;
		if (settings == null)
		{
			if (!initial) AppServices.Toast(I18n.L("向导没能打开"), I18n.L("区块不可用"), ToastKind.Warning);
			return;
		}
		if (initial && (!settings.TryGetValue("first_run", out var firstRun) || firstRun.ValueKind != JsonValueKind.True)) return;
		TextBox gameDir = Ui.Input(I18n.L("游戏目录"), (Str("game_dir").Length > 0) ? Str("game_dir") : Str("root"));
		Button el = Ui.Btn(I18n.L("浏览…"), BtnKind.Chip, delegate
		{
			if (!Active()) return;
			string text4 = Dlg.PickFolder(I18n.L("选择游戏目录"));
			if (text4 != null)
			{
				gameDir.Text = text4;
			}
		}, "\ue8b7");
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(gameDir, 0);
		grid.Add(el.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		ComboBox src = Ui.Combo(SrcOpts.Select(((string Key, string Label) o) => o.Label));
		src.SelectedIndex = Math.Max(0, Array.FindIndex(SrcOpts, delegate((string Key, string Label) o)
		{
			string item = o.Key;
			string text4 = Str("download_source");
			return item == ((text4 != null && text4.Length > 0) ? text4 : "auto");
		}));
		Slider mem = Ui.Sld(512.0, 32768.0, Clamp.Of(Int("default_memory_mb", 4096), 512, 32768), 256.0);
		TextBlock memLbl = Ui.Txt($"{(int)mem.Value} MB", 12.0, bold: true);
		mem.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			memLbl.Text = $"{(int)e.NewValue} MB";
		};
		Grid grid2 = Ui.G(null, "*,Auto");
		grid2.Add(mem.VCenter(), 0);
		grid2.Add(memLbl.M(10.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		ComboBox iso = Ui.Combo(IsoOpts.Select(((string Key, string Label) o) => o.Label));
		iso.SelectedIndex = Math.Max(0, Array.FindIndex(IsoOpts, delegate((string Key, string Label) o)
		{
			string item = o.Key;
			string text4 = Str("default_isolation");
			return item == ((text4 != null && text4.Length > 0) ? text4 : "all");
		}));
		var overview = Ui.V(6.0, Ui.Txt(I18n.L("启动向导"), 14.0, bold: true));
		SPanel sPanel2 = Ui.V(8.0, Ui.Txt(I18n.L("游戏目录（版本都装在这里）")), grid, Ui.Txt(I18n.L("文件下载源")), src, Ui.Small(I18n.L("国内网络建议保持「自动」：官方慢的时候会自己切到 BMCLAPI 镜像。")).Wrap());
		SPanel sPanel3 = Ui.V(8.0, Ui.Txt(I18n.L("默认内存")), grid2, Ui.Txt(I18n.L("新版本默认隔离")), iso, Ui.Small(I18n.L("「完全独立」= 每个版本有自己的 mods / 配置 / 存档，换版本不会把上一个版本的模组拖进去。")).Wrap());
		foreach (var preset in plan.Presets)
		{
			int option = Array.FindIndex(IsoOpts, item => item.Key == preset.Isolation);
			sPanel3.Children.Add(Ui.Btn($"{preset.Memory} MB · {IsoOpts[option].Label}", BtnKind.Chip, delegate
			{
				mem.Value = preset.Memory;
				iso.SelectedIndex = option;
			}));
		}
		string previousModel = steps.Contains("ai") ? Str("ai_model") : "";
		TextBox aiModel = Ui.Input("deepseek-v4-flash / gpt-4o-mini", previousModel);
		PasswordBox aiKey = Ui.Pw();
		Button aiTest = Ui.Btn(I18n.L("测试连接"), BtnKind.Chip, null, "\ue99a");
		SPanel sPanelAi = Ui.V(8.0, Ui.Txt(I18n.L("AI 模型与 API Key（可以先留空）"), 14.0, bold: true), Ui.Txt(I18n.L("模型名")), aiModel, Ui.Small(I18n.L("常用的有 deepseek-v4-flash / gpt-4o-mini / qwen-plus；也可以填端点支持的任意模型名。")).Wrap(), Ui.Txt("API Key"), aiKey, Ui.Small(I18n.L("留空就不改；以后随时能在「设置 → AI 助手」里填。")).Wrap(), Ui.H(8.0, aiTest.Left()), Ui.Small(I18n.L("内置 AI 不用填这两项；想换成自己的网关，还要在「设置 → AI 助手」里把接入方式切成「自定义」并填端点地址。")).Wrap());
		SPanel sPanel4 = Ui.V(9.0);
		(string, string)[] highlights = Highlights;
		for (int num = 0; num < highlights.Length; num++)
		{
			var (text, text2) = highlights[num];
			sPanel4.Children.Add(Ui.Txt(text, 13.0, bold: true));
			sPanel4.Children.Add(Ui.Small(text2).Wrap());
		}
		var pages = new UIElement[steps.Length + 1];
		pages[0] = overview;
		for (int i = 0; i < steps.Length; ++i)
		{
			overview.Children.Add(Ui.Muted($"{i + 1}. {FirstRunPlan.Label(steps[i])}"));
			pages[i + 1] = steps[i] switch
			{
				"directory" => sPanel2,
				"runtime" => sPanel3,
				"ai" => sPanelAi,
				"tips" => sPanel4,
				_ => throw new InvalidOperationException(steps[i])
			};
		}
		TextBlock hint = Ui.Muted("");
		hint.TextWrapping = TextWrapping.Wrap;
		TextBlock step = Ui.Small("");
		Grid grid3 = new Grid
		{
			MinWidth = 470.0,
			MinHeight = 250.0
		};
		UIElement[] array = pages;
		foreach (UIElement uIElement in array)
		{
			uIElement.Visibility = Visibility.Collapsed;
			grid3.Children.Add(uIElement);
		}
		Button back = Ui.Btn(I18n.L("上一步"));
		Button next = Ui.Btn(I18n.L("下一步"), BtnKind.Primary);
		Button button = Ui.Btn(I18n.L("跳过向导"), BtnKind.Ghost);
		int index = 0;
		TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
		SPanel body = Ui.V(12.0, hint, grid3, Ui.Sep(), Ui.G(null, "Auto,*,Auto,Auto").Add(step.VCenter(), 0).Add(button.Right().VCenter(), 0, 1)
			.Add(back.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 2)
			.Add(next.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 3));
		Dlg.Layer layer = null;
		layer = Dlg.Panel(I18n.L("欢迎使用 TipCL"), body, 560.0, delegate
		{
			tcs.TrySetResult(result: false);
		});
		back.Click += delegate
		{
			Show(index - 1);
		};
		next.Click += delegate
		{
			if (index < pages.Length - 1)
			{
				Show(index + 1);
			}
			else
			{
				tcs.TrySetResult(result: true);
				layer.Close();
			}
		};
		button.Click += delegate
		{
			tcs.TrySetResult(result: false);
			layer.Close();
		};
		aiTest.Click += async (object sender, RoutedEventArgs args) =>
		{
			if (!Active()) return;
			aiTest.IsEnabled = false;
			try
			{
				// 只把这次填的模型 / Key 发过去:test_ai_connection 会用已存的模式、地址和令牌补齐(BackendApi._with_stored_secrets)
				Dictionary<string, object> probe = new Dictionary<string, object>();
				if (AiModelTyped().Length > 0)
				{
					probe["ai_model"] = AiModelTyped();
				}
				if (AiKeyTyped().Length > 0)
				{
					probe["ai_api_key"] = AiKeyTyped();
				}
				string result = await api.CallAsync<string>("test_ai_connection", new
				{
					settings = probe
				});
				AppServices.Toast(I18n.L("AI 连接成功"), result ?? "", ToastKind.Success);
			}
			catch (Exception ex)
			{
				// 只提示,不阻断:AI 没配好也能继续走完向导
				AppServices.Toast(I18n.L("AI 连接失败"), I18n.L("没连上，可继续；以后在「设置 → AI 助手」里再试。") + "\n" + ex.Message, ToastKind.Warning);
			}
			finally
			{
				aiTest.IsEnabled = true;
			}
		};
		Show(0);
		bool? finished = await plan.DecisionAsync(registry, tcs.Task);
		using var lease = registry.Acquire(FirstRunPlan.Capability);
		if (finished == null || !Active())
		{
			layer.Close();
			return;
		}
		if (finished == false)
		{
			// 向导"跳过"要记住别再问:写失败必须提示,否则下次开还会弹(用户会以为按钮没生效)
			await api.MutateAsync("save_settings", new
			{
				data = new { first_run = false },
				first_run_commit = true
			}, I18n.L("保存失败"));
			return;
		}
		string typed = gameDir.Text?.Trim() ?? "";
		string text3 = ((Str("game_dir").Length > 0) ? Str("game_dir") : Str("root"));
		if (steps.Contains("directory") && typed.Length > 0 && typed != text3)
		{
			try
			{
				if (await TipCL.ExtensionUi.GameLocationDialog.ConfirmAsync(typed, text3,
					settings.TryGetValue("share_libraries", out var libs) && libs.ValueKind == JsonValueKind.True,
					settings.TryGetValue("share_assets", out var assets) && assets.ValueKind == JsonValueKind.True, Active) == null)
					return;
			}
			catch (Exception ex)
			{
				await Dlg.Alert(I18n.L("游戏目录没能设置"), I18n.L("{0}\n\n{1}\n\n已保留原来的目录，可到「设置」里重新选择。", typed, ex.Message));
			}
		}
		if (!Active()) return;
		var data = plan.Settings(initial, SrcOpts[Math.Max(0, src.SelectedIndex)].Key,
			(int)mem.Value, IsoOpts[Math.Max(0, iso.SelectedIndex)].Key);
		if (steps.Contains("ai"))
		{
			string model = AiModelTyped(), key = AiKeyTyped();
			if (model.Length > 0 && model != previousModel) data["ai_model"] = model;
			if (key.Length > 0) data["ai_api_key"] = key;
		}
		if (!await api.MutateAsync("save_settings", new { data, first_run_commit = true }, I18n.L("保存失败"))) return;
		AppServices.Toast(I18n.L("向导已完成"), "", ToastKind.Success);
		if (AppServices.Window?.GetPage("settings") is SettingsPage settingsPage)
		{
			await settingsPage.RefreshAsync();
		}
		int Int(string k, int def)
		{
			if (!settings.TryGetValue(k, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2))
			{
				return def;
			}
			return value2;
		}
		void Show(int i)
		{
			index = Clamp.Of(i, 0, pages.Length - 1);
			for (int j = 0; j < pages.Length; j++)
			{
				pages[j].Visibility = ((j != index) ? Visibility.Collapsed : Visibility.Visible);
			}
			hint.Text = FirstRunPlan.Hint(index == 0 ? "overview" : steps[index - 1]);
			step.Text = index == 0 ? "" : I18n.L("第 {0} / {1} 步", index, steps.Length);
			back.IsEnabled = index > 0;
			string action = index == pages.Length - 1 ? I18n.L("开始使用") : I18n.L("下一步");
			next.Content = action;
			System.Windows.Automation.AutomationProperties.SetName(next, action);
			Motion.FadeIn(pages[index], 200.0, 8.0);
		}
		string Str(string k)
		{
			if (!settings.TryGetValue(k, out var value) || value.ValueKind != JsonValueKind.String)
			{
				return "";
			}
			return value.GetString() ?? "";
		}
		string AiModelTyped()
		{
			return aiModel.Text?.Trim() ?? "";
		}
		string AiKeyTyped()
		{
			return (aiKey.Password ?? "").Trim();
		}
	}
}
