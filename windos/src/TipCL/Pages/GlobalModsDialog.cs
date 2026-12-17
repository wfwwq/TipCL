using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using TipCL.Core.Plugins;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

public static class GlobalModsDialog
{
	public static async Task ShowAsync()
	{
		BridgeClient api = AppServices.Client;
		var host = CompositionHost.Current;
		SPanel list = Ui.V(6.0);
		bool active = true;
		int revision = 0;

		bool Current(int request, GlobalModPlan shown) => active && request == revision &&
			ReferenceEquals(shown, GlobalModPlan.Current(host));

		void PlanChanged(string capability)
		{
			if (capability == GlobalModPlan.Capability)
				list.Dispatcher.BeginInvoke(new Action(() => _ = Reload()));
		}

		void Close()
		{
			active = false;
			host.Changed -= PlanChanged;
		}
		SmoothScroll smoothScroll = Ui.Scroll(list);
		smoothScroll.MaxHeight = 380.0;
		smoothScroll.MinWidth = 520.0;
		Button button = Ui.Btn(I18n.L("打开目录"), BtnKind.Soft, delegate
		{
			PageBase.Run(() => api.CallAsync("open_global_mods"));
		}, "\ue8b7");
		Button button2 = Ui.Btn(I18n.L("刷新"), BtnKind.Chip, delegate
		{
			PageBase.Run(Reload, I18n.L("读取失败"));
		}, "\ue72c");
		var body = Ui.V(12.0, Ui.H(8.0, button, button2), smoothScroll);
		TipCL.Presentation.SimpleLayoutHost.Bind(body, "aux.stack");
		Dlg.Panel(I18n.L("全局模组"), body, 620.0, onClose: Close);
		body.Unloaded += (_, _) => Close();
		host.Changed += PlanChanged;
		await Reload();
		async Task Reload()
		{
			if (!active) return;
			var shown = GlobalModPlan.Current(host);
			int request = ++revision;
			list.Children.Clear();
			List<GlobalModRow> obj;
			try
			{
				obj = await api.CallAsync<List<GlobalModRow>>("list_global_mods") ?? new List<GlobalModRow>();
			}
			catch (Exception ex)
			{
				if (Current(request, shown)) list.Children.Add(Ui.Empty("\ue80a", I18n.L("读取失败"), ex.Message));
				return;
			}
			if (!Current(request, shown)) return;
			if (obj.Count == 0)
			{
				list.Children.Add(Ui.Empty("\ue80a", I18n.L("全局模组目录是空的"), I18n.L("启动时按全局模组规则加载已启用的 JAR")));
			}
			foreach (GlobalModRow item in obj)
			{
				string file = item.Filename;
				CheckBox checkBox = Ui.Switch(item.Enabled);
				checkBox.Checked += (_, _) => Toggle(true);
				checkBox.Unchecked += (_, _) => Toggle(false);
				void Toggle(bool enabled)
				{
					if (!checkBox.IsEnabled || !Current(request, shown)) return;
					checkBox.IsEnabled = false;
					PageBase.Run(async () =>
					{
						try
						{
							using var lease = host.Acquire(GlobalModPlan.Capability);
							if (!Current(request, shown)) return;
							await api.CallAsync<string>("set_global_mod_enabled", new { filename = file, enabled });
						}
						finally { await Reload(); }
					}, I18n.L("开关全局模组失败"));
				}
				Grid grid = Ui.G(null, "Auto,*,Auto");
				grid.Add(checkBox.M(0.0, 0.0, 12.0).VCenter(), 0);
				grid.Add(Ui.Txt(file, 12.5).Trim().VCenter(), 0, 1);
				grid.Add(Ui.Small(Fmt.Size(item.Bytes)).VCenter(), 0, 2);
				var modCard = Ui.RowCard(grid, null, 9.0);
				TipCL.Presentation.SimpleLayoutHost.Bind(modCard, "aux.mod-row");
				list.Children.Add(modCard);
			}
		}
	}
}
