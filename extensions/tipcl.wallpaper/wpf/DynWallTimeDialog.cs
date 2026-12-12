// 需求 4：按时间切换的壁纸可以改切换时间。
// 每个时段一行「清晨 [05:00]」，下面一个渐变时长；时间非法或两个时段同一时间时标红、不让保存。
// 入口：启动页右下角动态壁纸按钮的右键菜单、设置 → 通用 → 背景 的动态壁纸那一行。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Core.Launcher;
using TipCL.Services;

namespace TipCL.Pages;

public static class DynWallTimeDialog
{
	/// <summary>编辑当前正在用的动态壁纸（没在用时提示）。</summary>
	public static Task ShowCurrentAsync()
	{
		DynamicWallpaperPack? p = DynamicWallpaper.DynamicPack;
		if (p == null)
		{
			AppServices.Toast(I18n.L("没有在用动态壁纸"), I18n.L("先在「更改壁纸」里选一套动态壁纸"), ToastKind.Info);
			return Task.CompletedTask;
		}
		return ShowAsync(p.Id);
	}

	public static async Task ShowAsync(string packId)
	{
		DynamicWallpaperPack? pack = await Task.Run(() => DynamicWallpaper.Find(packId));
		if (pack == null || pack.Slots.Count == 0)
		{
			AppServices.Toast(I18n.L("找不到动态壁纸包"), packId, ToastKind.Warning);
			return;
		}
		List<(DynamicWallpaperSlot Slot, TextBox Box)> rows = new List<(DynamicWallpaperSlot, TextBox)>();
		SPanel list = Ui.V(8.0);
		foreach (DynamicWallpaperSlot s in pack.Slots.OrderBy((DynamicWallpaperSlot x) => x.Start))
		{
			TextBox box = Ui.Input("HH:mm", DynamicWallpaperPack.FormatClock(s.Start), 96.0);
			rows.Add((s, box));
			list.Children.Add(Ui.Field(DynamicWallpaper.SlotLabel(s.Time), box, I18n.L("从这个时间开始显示这一张"), 110.0));
		}
		TextBox trans = Ui.Input(I18n.L("分钟"), pack.TransitionMinutes.ToString(CultureInfo.InvariantCulture), 96.0);
		list.Children.Add(Ui.Field(I18n.L("渐变时长"), trans, I18n.L("下一时段开始前多少分钟开始渐变（0–240）"), 110.0));
		TextBlock err = Ui.Small("");
		err.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
		err.TextWrapping = TextWrapping.Wrap;

		void Validate()
		{
			string msg = "";
			HashSet<int> seen = new HashSet<int>();
			foreach ((DynamicWallpaperSlot slot, TextBox box) in rows)
			{
				int m = DynamicWallpaperPack.ParseClock(box.Text);
				bool bad = m < 0 || !seen.Add(m);
				box.SetResourceReference(Control.BorderBrushProperty, bad ? "B.Danger" : "B.Line");
				if (bad && msg.Length == 0)
				{
					msg = (m < 0) ? I18n.L("「{0}」的时间格式不对，应为 HH:mm（如 05:30）", DynamicWallpaper.SlotLabel(slot.Time)) : I18n.L("两个时段不能设成同一时间");
				}
			}
			if (!int.TryParse((trans.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) || t < 0 || t > 240)
			{
				trans.SetResourceReference(Control.BorderBrushProperty, "B.Danger");
				if (msg.Length == 0) msg = I18n.L("渐变时长应为 0–240 分钟");
			}
			else
			{
				trans.SetResourceReference(Control.BorderBrushProperty, "B.Line");
			}
			err.Text = msg;
		}
		foreach ((DynamicWallpaperSlot _, TextBox box) in rows)
		{
			box.TextChanged += delegate
			{
				Validate();
			};
		}
		trans.TextChanged += delegate
		{
			Validate();
		};
		Button reset = Ui.Btn(I18n.L("恢复默认时间"), BtnKind.Ghost, delegate
		{
			Dictionary<string, int> def = DynamicWallpaper.DefaultTimes(pack, out int tm);
			foreach ((DynamicWallpaperSlot slot, TextBox box) in rows)
			{
				if (def.TryGetValue(slot.Time, out int m))
				{
					box.Text = DynamicWallpaperPack.FormatClock(m);
				}
			}
			trans.Text = tm.ToString(CultureInfo.InvariantCulture);
		}, "\ue777");
		UIElement body = Ui.V(10.0, Ui.Small(I18n.L("「{0}」按本机时间自动切换。改完立即生效。", pack.DisplayName(DynamicWallpaper.English))).Wrap(), list, err, reset.Left());

		(Dictionary<string, int> Starts, int Trans)? result = null;
		object? ok = await Dlg.Form<object>(I18n.L("调整时段时间"), body, delegate
		{
			Validate();
			if (err.Text.Length > 0)
			{
				throw new InvalidOperationException(err.Text);
			}
			Dictionary<string, int> starts = rows.ToDictionary(((DynamicWallpaperSlot Slot, TextBox Box) r) => r.Slot.Time, ((DynamicWallpaperSlot Slot, TextBox Box) r) => DynamicWallpaperPack.ParseClock(r.Box.Text), StringComparer.Ordinal);
			result = (starts, int.Parse(trans.Text.Trim(), CultureInfo.InvariantCulture));
			return new object();
		}, I18n.L("保存"), 480.0);
		if (ok == null || !result.HasValue)
		{
			return;
		}
		await DynamicWallpaper.SaveTimesAsync(pack.Id, result.Value.Starts, result.Value.Trans);
		AppServices.Toast(I18n.L("已保存"), I18n.L("时段时间已更新"), ToastKind.Success);
	}
}
