using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Services;

public static partial class DynamicWallpaper
{
	private static readonly DispatcherTimer _dynTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30.0) };


	private static string _dynLock = TipCL.Core.Launcher.DynamicWallpaperPack.AutoSlot;

	/// <summary>正在用的动态壁纸包(null = 没用动态壁纸)。</summary>
	public static TipCL.Core.Launcher.DynamicWallpaperPack? DynamicPack { get; private set; }

	/// <summary>当前显示的时段下标。</summary>
	public static int DynamicIndex { get; private set; } = -1;

	/// <summary>是否手动锁定了时段(false = 跟随本机时间)。</summary>
	public static bool DynamicLocked { get; private set; }

	/// <summary>动态壁纸状态变化(启用 / 关闭 / 换时段),启动页的切换钮据此刷新文字。</summary>
	public static event Action? DynamicChanged;

	static DynamicWallpaper()
	{
		_dynTimer.Tick += (_, _) => ApplyDynamic();
	}

	internal static async Task<bool> ReloadAsync()
	{
		var (id, slot) = await ReadAsync();
		var pack = id.Length == 0 ? null : await Task.Run(() => Find(id));
		if (pack == null)
		{
			StopDynamic();
			return false;
		}
		DynamicPack = pack;
		_dynLock = slot;
		DynamicIndex = -1;
		ApplyDynamic();
		_dynTimer.Start();
		return true;
	}

	/// <summary>按本机时间(或手动锁定的时段)摆好底图与渐变层。每 30 秒调一次。</summary>
	private static void ApplyDynamic()
	{
		TipCL.Core.Launcher.DynamicWallpaperPack? p = DynamicPack;
		if (p == null || p.Slots.Count == 0)
		{
			return;
		}
		int locked = p.IndexOfSlot(_dynLock);
		TipCL.Core.Launcher.DynamicWallpaperState st = (locked >= 0) ? new TipCL.Core.Launcher.DynamicWallpaperState(locked, locked, 0.0) : p.StateAt(DateTime.Now);
		bool changed = st.Current != DynamicIndex || DynamicLocked != (locked >= 0);
		DynamicIndex = st.Current;
		DynamicLocked = locked >= 0;
		Wallpaper.SetSource(p.Slots[st.Current].Path);
		Wallpaper.SetBlend((st.Blend > 0.002 && st.Next != st.Current) ? p.Slots[st.Next].Path : "", st.Blend);
		if (changed)
		{
			DynamicChanged?.Invoke();
		}
	}

	internal static void StopDynamic()
	{
		_dynTimer.Stop();
		bool was = DynamicPack != null;
		DynamicPack = null;
		DynamicIndex = -1;
		DynamicLocked = false;
		Wallpaper.SetBlend("", 0.0);
		if (was)
		{
			DynamicChanged?.Invoke();
		}
	}

	/// <summary>当前动态壁纸的一句话说明,如「樱花溪桥 · 黄昏（跟随时间）」;没用动态壁纸返回空串。</summary>
	public static string DynamicLabel()
	{
		TipCL.Core.Launcher.DynamicWallpaperPack? p = DynamicPack;
		if (p == null || DynamicIndex < 0 || DynamicIndex >= p.Slots.Count)
		{
			return "";
		}
		return p.DisplayName(DynamicWallpaper.English) + " · " + DynamicWallpaper.SlotLabel(p.Slots[DynamicIndex].Time) + (DynamicLocked ? I18n.L("（手动）") : I18n.L("（跟随时间）"));
	}
}
