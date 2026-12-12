using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TipCL.Core.Launcher;

namespace TipCL.Services;

public static partial class DynamicWallpaper
{
	private static Task RefreshAsync() => Wallpaper.ReloadAsync();

	// ————— 设置读写 —————

	public static async Task<(string Pack, string Slot)> ReadAsync()
	{
		if (!AppServices.Ready)
		{
			return ("", DynamicWallpaperPack.AutoSlot);
		}
		string pack = ((await AppServices.Client.TryCallAsync("get_setting", new { key = KeyPack, @default = "" }, "")) ?? "").Trim();
		string slot = ((await AppServices.Client.TryCallAsync("get_setting", new { key = KeySlot, @default = DynamicWallpaperPack.AutoSlot }, DynamicWallpaperPack.AutoSlot)) ?? DynamicWallpaperPack.AutoSlot).Trim();
		return (pack, (slot.Length == 0) ? DynamicWallpaperPack.AutoSlot : slot);
	}

	private static async Task SaveAsync(Dictionary<string, object> data)
	{
		await AppServices.Client.CallAsync<object>("save_settings", new { data });
		await Wallpaper.ReloadAsync();
	}

	/// <summary>启用某套动态壁纸(跟随时间;顺带关掉文件夹轮播)。</summary>
	public static Task EnableAsync(string id)
	{
		return SaveAsync(new Dictionary<string, object>
		{
			[KeyPack] = id,
			[KeySlot] = DynamicWallpaperPack.AutoSlot,
			["ui_background_folder"] = ""
		});
	}

	public static Task DisableAsync()
	{
		return SaveAsync(new Dictionary<string, object> { [KeyPack] = "" });
	}

	/// <summary>手动切到下一时段(锁定,不再跟随时间,直到点「跟随时间」)。</summary>
	public static Task NextSlotAsync()
	{
		DynamicWallpaperPack? p = DynamicPack;
		if (p == null || p.Slots.Count == 0)
		{
			return Task.CompletedTask;
		}
		int cur = Math.Max(0, DynamicIndex);
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = p.Slots[(cur + 1) % p.Slots.Count].Time });
	}

	public static Task LockSlotAsync(string time)
	{
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = time });
	}

	public static Task FollowTimeAsync()
	{
		return SaveAsync(new Dictionary<string, object> { [KeySlot] = DynamicWallpaperPack.AutoSlot });
	}
}
