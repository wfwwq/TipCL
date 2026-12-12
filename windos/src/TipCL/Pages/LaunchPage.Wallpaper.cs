using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TipCL.Services;

namespace TipCL.Pages;

// 编辑启动页 →「更改壁纸」抽屉(_zMode == 3,与「添加组件」共用同一个左侧抽屉,只换内容):
//   列出壁纸库(<根目录>\wallpapers 里导入过的图片 / 视频 + 内置预设 + 当前正在用的那张),点一下就换;
//   底部「导入壁纸」可多选,复制进壁纸库后立即用最后一张。右键库里的壁纸可从库中删除。
public sealed partial class LaunchPage
{
	private static readonly (string File, string Label)[] WpPresets = new (string, string)[4]
	{
		("preset-morning", "晨雾"),
		("preset-dusk", "暮色"),
		("preset-night", "星夜"),
		("preset-sakura", "樱粉")
	};

	internal const string IcoImage = "M2 3 H14 V13 H2 Z M2 11 L6 7.5 L9 10 L11 8.5 L14 11 M10.2 5.6 A1 1 0 1 0 12.2 5.6 A1 1 0 1 0 10.2 5.6";

	private readonly WrapPanel _zWpList = new WrapPanel();

	private readonly TextBlock _zWpHint = new TextBlock();

	private FrameworkElement? _zLibDock;

	private FrameworkElement? _zWpDock;

	private string _zWpCurrent = "";

	private bool _zWpBusy;

	/// <summary>壁纸库目录:&lt;根目录&gt;\wallpapers(设置页的预设背景也复制到这里)。</summary>
	public static string WallpaperLibraryDir()
	{
		string root;
		try
		{
			root = BridgeHost.FindRoot();
		}
		catch
		{
			root = AppContext.BaseDirectory;
		}
		return System.IO.Path.Combine(root, "wallpapers");
	}

	/// <summary>把一个文件复制进壁纸库(已在库里就原样返回;重名自动加序号;内容相同的同名文件直接复用)。</summary>
	public static string ImportToWallpaperLibrary(string src)
	{
		string dir = WallpaperLibraryDir();
		Directory.CreateDirectory(dir);
		string full = System.IO.Path.GetFullPath(src);
		if (string.Equals(System.IO.Path.GetDirectoryName(full)?.TrimEnd('\\', '/'), System.IO.Path.GetFullPath(dir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
		{
			return full;
		}
		string name = System.IO.Path.GetFileNameWithoutExtension(full);
		string ext = System.IO.Path.GetExtension(full);
		string dst = System.IO.Path.Combine(dir, name + ext);
		int n = 2;
		while (File.Exists(dst))
		{
			try
			{
				if (new FileInfo(dst).Length == new FileInfo(full).Length)
				{
					return dst;
				}
			}
			catch
			{
			}
			dst = System.IO.Path.Combine(dir, name + " (" + n + ")" + ext);
			n++;
		}
		File.Copy(full, dst);
		return dst;
	}

	private FrameworkElement BuildWallpaperDock()
	{
		TextBlock h3 = ZText(I18n.L("更改壁纸"), 15.0, bold: true);
		h3.FontWeight = FontWeights.ExtraBold;
		TextBlock p = ZText(I18n.L("点一张就换上；右键可从壁纸库删除"), 12.0);
		p.Foreground = ZInk3;
		p.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
		p.TextWrapping = TextWrapping.Wrap;
		StackPanel titles = new StackPanel();
		titles.Children.Add(h3);
		titles.Children.Add(p);
		Border close = ZBarBtn(null, IcoClose, 3, delegate
		{
			ZoneSetMode(1);
		});
		close.ToolTip = I18n.L("关闭");
		close.VerticalAlignment = VerticalAlignment.Top;
		close.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		Grid head = new Grid { Margin = new Thickness(16.0, 16.0, 16.0, 12.0) };
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		head.Children.Add(titles);
		Grid.SetColumn(close, 1);
		head.Children.Add(close);
		_zWpList.Margin = new Thickness(12.0, 0.0, 12.0, 12.0);
		StackPanel lists = new StackPanel();
		if (Wallpaper.Dynamic is { } dynamicWallpaper) lists.Children.Add(dynamicWallpaper.Section(this));
		lists.Children.Add(_zWpList);
		ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = lists };
		Border import = ZBarBtn(I18n.L("导入壁纸"), IcoPlus, 1, ZoneImportWallpapers);
		import.HorizontalAlignment = HorizontalAlignment.Stretch;
		import.Height = 36.0;
		_zWpHint.FontSize = 11.5;
		_zWpHint.Foreground = ZInk3;
		_zWpHint.TextWrapping = TextWrapping.Wrap;
		_zWpHint.Margin = new Thickness(0.0, 8.0, 0.0, 0.0);
		_zWpHint.Text = I18n.L("支持图片和 mp4 / webm 等视频（静音循环播放）");
		StackPanel foot = new StackPanel { Margin = new Thickness(16.0, 10.0, 16.0, 16.0) };
		foot.Children.Add(import);
		foot.Children.Add(_zWpHint);
		Border footBox = new Border { BorderBrush = ZLine, BorderThickness = new Thickness(0.0, 1.0, 0.0, 0.0), Child = foot };
		DockPanel dock = new DockPanel();
		DockPanel.SetDock(head, Dock.Top);
		DockPanel.SetDock(footBox, Dock.Bottom);
		dock.Children.Add(head);
		dock.Children.Add(footBox);
		dock.Children.Add(sv);
		return dock;
	}

	private async Task<string> ZWpReadCurrentAsync()
	{
		try
		{
			string folder = ((await AppServices.Client.TryCallAsync("get_setting", new { key = "ui_background_folder", @default = "" }, "")) ?? "").Trim();
			// 用着动态壁纸时静态壁纸那栏不标「当前」
			if (folder.Length > 0 || Wallpaper.Dynamic?.Active == true)
			{
				return "";
			}
			return ((await AppServices.Client.TryCallAsync("get_setting", new { key = "ui_background", @default = "" }, "")) ?? "").Trim();
		}
		catch
		{
			return "";
		}
	}

	internal async void ZoneRenderWallpapers()
	{
		if (_zMode != 3)
		{
			return;
		}
		_zWpCurrent = await ZWpReadCurrentAsync();
		if (_zMode != 3)
		{
			return;
		}
		_zWpList.Children.Clear();
		Wallpaper.Dynamic?.Refresh(this);
		List<string> files = new List<string>();
		string dir = WallpaperLibraryDir();
		try
		{
			if (Directory.Exists(dir))
			{
				files = Directory.EnumerateFiles(dir).Where(FileKinds.IsWallpaper)
					.OrderByDescending((string f) => File.GetLastWriteTimeUtc(f))
					.ToList();
			}
		}
		catch
		{
		}
		HashSet<string> presetNames = new HashSet<string>(WpPresets.Select(((string File, string Label) x) => x.File + ".jpg"), StringComparer.OrdinalIgnoreCase);
		// 正在用但不在库里的(设置页填的路径 / 老版本拖进来的)也列在最前面
		if (_zWpCurrent.Length > 0 && File.Exists(_zWpCurrent) && !files.Any((string f) => string.Equals(f, _zWpCurrent, StringComparison.OrdinalIgnoreCase)))
		{
			_zWpList.Children.Add(ZWpTile(_zWpCurrent, System.IO.Path.GetFileNameWithoutExtension(_zWpCurrent), null, inLibrary: false));
		}
		foreach (string f in files.Where((string f) => !presetNames.Contains(System.IO.Path.GetFileName(f))))
		{
			_zWpList.Children.Add(ZWpTile(f, System.IO.Path.GetFileNameWithoutExtension(f), null, inLibrary: true));
		}
		foreach ((string File, string Label) pr in WpPresets)
		{
			string dst = System.IO.Path.Combine(dir, pr.File + ".jpg");
			_zWpList.Children.Add(ZWpTile(dst, I18n.L(pr.Label), "pack://application:,,,/TipCL;component/Resources/wallpapers/" + pr.File + ".jpg", inLibrary: false));
		}
		int imported = files.Count((string f) => !presetNames.Contains(System.IO.Path.GetFileName(f)));
		_zWpHint.Text = (imported == 0) ? I18n.L("还没导入过壁纸。支持图片和 mp4 / webm 等视频") : I18n.L("已导入 {0} 张 · 支持图片和 mp4 / webm 等视频", imported);
	}

	private FrameworkElement ZWpTile(string path, string label, string? packUri, bool inLibrary)
	{
		bool current = _zWpCurrent.Length > 0 && string.Equals(System.IO.Path.GetFullPath(_zWpCurrent), SafeFull(path), StringComparison.OrdinalIgnoreCase);
		Grid g = new Grid { Width = 148.0, Height = 84.0 };
		g.Children.Add(new Rectangle { Fill = ZSc(255, 0x1B, 0x22, 0x30) });
		bool video = packUri == null && FileKinds.IsVideo(path);
		ImageSource? src = video ? null : ZWpThumb(packUri ?? path);
		if (src != null)
		{
			g.Children.Add(new Image { Source = src, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
		}
		else
		{
			FrameworkElement ico = ZIcon(video ? IcoPlay : IcoImage, 22.0);
			ico.HorizontalAlignment = HorizontalAlignment.Center;
			ico.VerticalAlignment = VerticalAlignment.Center;
			ico.SetValue(TextElement.ForegroundProperty, White(200));
			g.Children.Add(ico);
		}
		if (video)
		{
			Border tag = new Border
			{
				CornerRadius = new CornerRadius(4.0),
				Padding = new Thickness(5.0, 1.0, 5.0, 1.0),
				Background = ZSc(170, 0, 0, 0),
				HorizontalAlignment = HorizontalAlignment.Left,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(6.0),
				Child = ZText(I18n.L("动态"), 10.5)
			};
			tag.SetValue(TextElement.ForegroundProperty, W100);
			g.Children.Add(tag);
		}
		if (current)
		{
			Border badge = new Border
			{
				CornerRadius = new CornerRadius(4.0),
				Padding = new Thickness(5.0, 1.0, 5.0, 1.0),
				Background = AccentA(255),
				HorizontalAlignment = HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(6.0),
				Child = ZText(I18n.L("当前"), 10.5, bold: true)
			};
			badge.SetValue(TextElement.ForegroundProperty, W100);
			g.Children.Add(badge);
		}
		Border frame = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			ClipToBounds = true,
			BorderThickness = new Thickness(2.0),
			BorderBrush = current ? AccentA(255) : Brushes.Transparent,
			Child = g
		};
		frame.Clip = null;
		Border clip = new Border { CornerRadius = new CornerRadius(7.0), Child = frame };
		TextBlock name = ZText(label, 12.0);
		name.Foreground = current ? ZInk : ZInk2;
		name.TextTrimming = TextTrimming.CharacterEllipsis;
		name.Margin = new Thickness(2.0, 4.0, 2.0, 0.0);
		name.MaxWidth = 148.0;
		StackPanel cell = new StackPanel { Width = 148.0, Margin = new Thickness(4.0, 0.0, 4.0, 10.0), Cursor = Cursors.Hand, ToolTip = path };
		cell.Children.Add(clip);
		cell.Children.Add(name);
		cell.Background = Brushes.Transparent;
		cell.MouseEnter += delegate
		{
			if (!current)
			{
				frame.BorderBrush = AccentA(120);
			}
		};
		cell.MouseLeave += delegate
		{
			frame.BorderBrush = current ? AccentA(255) : Brushes.Transparent;
		};
		cell.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			ZWpApply(path, packUri);
		};
		if (inLibrary)
		{
			ContextMenu cm = new ContextMenu();
			MenuItem del = new MenuItem { Header = I18n.L("从壁纸库删除") };
			del.Click += async delegate
			{
				if (!(await Dlg.Ask(I18n.L("删除这张壁纸？"), Ui.Small(System.IO.Path.GetFileName(path)).Wrap(), I18n.L("删除"), I18n.L("算了"), danger: true, 380.0)))
				{
					return;
				}
				try
				{
					if (current)
					{
						await ZWpSaveAsync("");
					}
					File.Delete(path);
					ZToast(I18n.L("已从壁纸库删除"));
				}
				catch (Exception ex)
				{
					ZToast(I18n.L("删除失败：") + ex.Message);
				}
				ZoneRenderWallpapers();
			};
			cm.Items.Add(del);
			cell.ContextMenu = cm;
		}
		return cell;
	}

	private static string SafeFull(string p)
	{
		try
		{
			return System.IO.Path.GetFullPath(p);
		}
		catch
		{
			return p;
		}
	}

	internal static ImageSource? ZWpThumb(string pathOrPack)
	{
		try
		{
			// 读成字节再解码:Win7 没有 WebP 解码器时转 PNG 重试(见 WebpFallback);读完即放开文件,之后还能删
			byte[] data;
			if (pathOrPack.StartsWith("pack:", StringComparison.OrdinalIgnoreCase))
			{
				using Stream rs = Application.GetResourceStream(new Uri(pathOrPack)).Stream;
				using MemoryStream ms = new MemoryStream();
				rs.CopyTo(ms);
				data = ms.ToArray();
			}
			else
			{
				data = File.ReadAllBytes(pathOrPack);
			}
			return WebpFallback.Decode(data, delegate(byte[] bytes)
			{
				BitmapImage bi = new BitmapImage();
				bi.BeginInit();
				bi.StreamSource = new MemoryStream(bytes);
				bi.DecodePixelWidth = 300;
				bi.CacheOption = BitmapCacheOption.OnLoad;
				bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
				bi.EndInit();
				bi.Freeze();
				return bi;
			});
		}
		catch
		{
			return null;
		}
	}

	private async void ZWpApply(string path, string? packUri)
	{
		if (_zWpBusy)
		{
			return;
		}
		_zWpBusy = true;
		try
		{
			if (packUri != null && !File.Exists(path))
			{
				Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
				using Stream src = Application.GetResourceStream(new Uri(packUri)).Stream;
				using Stream dst = File.Create(path);
				src.CopyTo(dst);
			}
			if (!File.Exists(path))
			{
				ZToast(I18n.L("文件不见了"));
				return;
			}
			await ZWpSaveAsync(path);
			ZToast(FileKinds.IsVideo(path) ? I18n.L("已换成动态壁纸") : I18n.L("已换壁纸"));
		}
		catch (Exception ex)
		{
			ZToast(I18n.L("壁纸没能应用：") + ex.Message);
		}
		finally
		{
			_zWpBusy = false;
		}
		ZoneRenderWallpapers();
	}

	private static async Task ZWpSaveAsync(string path)
	{
		// 单张壁纸:顺带关掉文件夹轮播(和拖文件进窗口的行为一致)
		await AppServices.Client.CallAsync<object>("save_settings", new
		{
			data = Wallpaper.StaticSelection(new Dictionary<string, object>
			{
				["ui_background"] = path,
				["ui_background_folder"] = ""
			})
		});
		await Wallpaper.ReloadAsync();
	}

	private async void ZoneImportWallpapers()
	{
		string[]? picks = Dlg.PickFiles(I18n.L("壁纸 (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4;*.mkv;*.webm;*.mov)") + I18n.L("|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4;*.mkv;*.webm;*.mov|全部文件|*.*"), I18n.L("导入壁纸"));
		if (picks == null || picks.Length == 0)
		{
			return;
		}
		string last = "";
		int ok = 0;
		List<string> bad = new List<string>();
		foreach (string f in picks)
		{
			if (!FileKinds.IsWallpaper(f))
			{
				bad.Add(System.IO.Path.GetFileName(f));
				continue;
			}
			try
			{
				string copy = await Task.Run(() => ImportToWallpaperLibrary(f));
				last = copy;
				ok++;
			}
			catch (Exception ex)
			{
				bad.Add(System.IO.Path.GetFileName(f) + "（" + ex.Message + "）");
			}
		}
		if (last.Length > 0)
		{
			try
			{
				await ZWpSaveAsync(last);
			}
			catch (Exception ex2)
			{
				bad.Add(ex2.Message);
			}
		}
		ZToast((bad.Count == 0) ? I18n.L("已导入 {0} 张并换上", ok) : I18n.L("导入 {0} 张，{1} 个没导进来", ok, bad.Count));
		ZoneRenderWallpapers();
	}
}
