using System;
using TipCL.Core.Plugins;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TipCL.Models;
using TipCL.Pages.Layout;
using TipCL.Services;

using TipCL.Core.Launcher.Layout;

namespace TipCL.Pages;

public sealed partial class SettingsPage : PageBase
{
	internal const int LayoutView = 7;
	internal const string LayoutViewPageId = "settings:layout";
	private ILayoutSettings? _layoutSettings;
	public void OpenLayoutView() => Select(LayoutView);
	public void OpenLayoutAdvanced() => _layoutSettings?.OpenLayoutAdvanced();
	public bool OpenPageForLayoutEdit(string pageId) => _layoutSettings?.OpenPageForLayoutEdit(pageId) == true;

	internal sealed class AiModelList
	{
		public bool Ok { get; set; }

		public List<string> Models { get; set; } = new List<string>();

		public string Error { get; set; } = "";
	}

	internal sealed class ThemeExtras
	{
		public string ThemeColor { get; set; } = "#2E9B6B";

		public string Background { get; set; } = "default";

		public bool FlyAnimation { get; set; } = true;

		public int FlyDurationMs { get; set; } = 620;
	}

	private sealed class Opt
	{
		public required string Key { get; init; }

		public required string Label { get; init; }

		public override string ToString()
		{
			return Label;
		}
	}

	private const string DefaultColor = "#2E9B6B";

	// 必须排在 _visualColor 前面：静态字段按书写顺序初始化
	internal static ThemeExtras Extras { get; } = LoadExtras();

	private static string _visualColor = NormalizeColor(Extras.ThemeColor) ?? "#2E9B6B";

	private static string _visualBackground = NormalizeBackground(Extras.Background);

	private static readonly (string Key, string Label)[] IsoOpts = new(string, string)[4]
	{
		("none", I18n.L("关闭（共用实例目录）")),
		("saves", I18n.L("隔离存档")),
		("mods", I18n.L("隔离 Mod 与配置")),
		("all", I18n.L("隔离全部"))
	};

	private static readonly (string Key, string Label)[] GcOpts = new(string, string)[5]
	{
		("auto", I18n.L("G1（推荐）")),
		("g1", "G1"),
		("g1_tuned", I18n.L("调优 G1")),
		("zgc", "ZGC"),
		("none", I18n.L("不指定"))
	};

	private static readonly (string Key, string Label)[] VisOpts = new(string, string)[5]
	{
		("keep", I18n.L("保持显示")),
		("minimize", I18n.L("最小化")),
		("hide", I18n.L("隐藏")),
		("hide_reopen", I18n.L("隐藏，退出后重开")),
		("close", I18n.L("关闭启动器"))
	};

	private static readonly (string Key, string Label)[] HomeOpts = new(string, string)[3]
	{
		("news", I18n.L("Minecraft 新闻")),
		("custom", I18n.L("本地 HTML")),
		("blank", I18n.L("空白"))
	};

	private static readonly (string Key, string Label)[] WinOpts = new(string, string)[2]
	{
		("window", I18n.L("窗口")),
		("maximize", I18n.L("全屏"))
	};

	private static readonly (string Key, string Label)[] SrcOpts = new(string, string)[3]
	{
		("auto", I18n.L("自动（官方慢则走 BMCLAPI）")),
		("official", I18n.L("仅官方")),
		("bmclapi", I18n.L("仅 BMCLAPI"))
	};

	private static readonly (string Key, string Label)[] CommOpts = new(string, string)[3]
	{
		("auto", I18n.L("自动")),
		("official", I18n.L("仅官方")),
		("mcim", I18n.L("仅 MCIM"))
	};

	private static readonly (string Key, string Label)[] BgOpts = new(string, string)[4]
	{
		("default", I18n.L("默认")),
		("eye", I18n.L("护眼绿")),
		("warm", I18n.L("暖米")),
		("mist", I18n.L("雾蓝"))
	};

	private static readonly (string Key, string Label)[] AiModeOpts = new(string, string)[2]
	{
		("builtin", I18n.L("内置网关（免配置）")),
		("custom", I18n.L("自定义 OpenAI 兼容端点"))
	};

	private static readonly (string Name, string Hex)[] Palette = new(string, string)[6]
	{
		(I18n.L("松绿"), "#2E9B6B"),
		(I18n.L("湛蓝"), "#2F72C4"),
		(I18n.L("紫罗兰"), "#7C5CFC"),
		(I18n.L("暖橙"), "#D68A17"),
		(I18n.L("绯红"), "#D64545"),
		(I18n.L("青碧"), "#149B9B")
	};

	private readonly CheckBox _dark = Ui.Switch();

	private readonly CheckBox _motion = Ui.Switch(value: true);

	private readonly CheckBox _fly = Ui.Switch(value: true);

	private readonly Slider _flyDur = Ui.Sld(200.0, 1200.0, 620.0, 20.0);

	private readonly TextBlock _flyDurLbl = Ui.Txt("620 ms", 12.0, bold: true);

	private readonly SPanel _swatches = Ui.H(8.0);

	private readonly ComboBox _bg = KeyCombo(BgOpts);

	private readonly Slider _threads = Ui.Sld(1.0, 64.0, 8.0);

	private readonly TextBlock _threadsLbl = Ui.Txt("8", 12.0, bold: true);

	private readonly Slider _segs = Ui.Sld(1.0, 16.0, 4.0);

	private readonly TextBlock _segsLbl = Ui.Txt("4", 12.0, bold: true);

	private readonly ComboBox _src = KeyCombo(SrcOpts);

	private readonly ComboBox _comm = KeyCombo(CommOpts);

	private readonly CheckBox _proxy = Ui.Switch(value: true);

	private readonly TextBox _limit = Ui.Input("0", "0", 110.0);

	private readonly Slider _mem = Ui.Sld(512.0, 32768.0, 4096.0, 256.0);

	private readonly TextBlock _memLbl = Ui.Txt("4096 MB", 12.0, bold: true);

	private readonly TextBox _w = Ui.Input("854", "854", 80.0);

	private readonly TextBox _h = Ui.Input("480", "480", 80.0);

	private readonly ComboBox _inst = Ui.Combo(null, null, 200.0);

	private readonly ComboBox _iso = KeyCombo(IsoOpts);

	private readonly ComboBox _gc = KeyCombo(GcOpts);

	private readonly ComboBox _win = KeyCombo(WinOpts);

	private readonly TextBox _jvm = Ui.Input(I18n.L("例如 -XX:+UseG1GC（可空）"));

	private readonly CheckBox _shareLib = Ui.Switch();

	private readonly CheckBox _shareAssets = Ui.Switch();

	private readonly CheckBox _multi = Ui.Switch();

	private readonly ComboBox _vis = KeyCombo(VisOpts);

	private readonly ComboBox _home = KeyCombo(HomeOpts);

	private readonly TextBox _homePath = Ui.Input(I18n.L("本地 .html 文件路径（主页选「本地 HTML」时生效）"));

	private readonly CheckBox _autoUpdate = Ui.Switch(value: true);


	private readonly ComboBox _lang = KeyCombo(Array.Empty<(string, string)>());

	private readonly TextBlock _langPreview = Ui.Small("");

	private readonly TextBox _gameDir = Ui.Input(I18n.L("游戏目录（.minecraft 的落脚处）"));

	private readonly TextBlock _cleanInfo = Ui.Small(I18n.L("还没扫描"));

	private readonly ComboBox _themePack = Ui.Combo(null, null, 200.0);

	private readonly TextBlock _themeInfo = Ui.Small("");

	private readonly ComboBox _aiMode = KeyCombo(AiModeOpts);

	private readonly TextBox _aiBase = Ui.Input("https://api.openai.com/v1");

	private readonly TextBox _aiKey = Ui.Input("sk-…");

	private readonly ComboBox _aiModel = Ui.Combo(null, null, 220.0, I18n.L("模型名"), editable: true);

	private readonly Button _aiModelFetch;

	/// <summary>只在自定义模式下显示的行：地址、令牌、模型、上下文窗口、备用模型。</summary>
	private readonly List<UIElement> _aiCustomRows = new List<UIElement>();

	/// <summary>只在**内置网关**下显示的行:当前走哪条线路(CF / 直连)+ 探到的出口 IP,只读。</summary>
	private readonly TextBlock _aiLine = Ui.Small("");

	private readonly List<UIElement> _aiBuiltinRows = new List<UIElement>();

	/// <summary>上次自动拉模型用的「地址 + 令牌」，没变就不重复拉。</summary>
	private string _aiFetchedFor = "";

	private readonly TextBox _aiCtx = Ui.Input("204800");

	private readonly TextBlock _aiCtxNote = Ui.Muted("");

	/// <summary>自定义模式时填的窗口值(内置模式那行显示只读的固定值,切回来还要用用户原来填的)。</summary>
	private string _aiCtxCustom = "";

	/// <summary>输出上限(token):只在自定义模式暴露,内置网关固定 8192 + 接口拒绝时自动降级。</summary>
	private readonly TextBox _aiMaxTok = Ui.Input("8192");

	private readonly TextBox _aiFallback = Ui.Input(I18n.L("留空不启用"));

	private readonly CheckBox _aiConfirm = Ui.Switch(value: true);


	private readonly TextBox _cfKey = Ui.Input(I18n.L("CurseForge API Key（留空用内置）"));

	private bool _cfSet;

	private bool _aiKeySet;

	private bool _cfClear;

	private bool _aiKeyClear;

	private string _cfHint = "";

	private string _aiKeyHint = "";

	private readonly Button _cfReset;

	private readonly Button _aiKeyReset;

	private readonly TextBox _bgPath = Ui.Input(I18n.L("图片或视频路径，留空则不用壁纸"));

	private readonly TextBox _bgFolder = Ui.Input(I18n.L("壁纸文件夹（设了就轮播，优先于上面那张）"));

	private readonly CheckBox _bgShuffle = Ui.Switch();

	private readonly Slider _bgInterval = Ui.Sld(1.0, 120.0, 10.0);

	private readonly TextBlock _bgIntervalLbl = Ui.Txt(I18n.L("10 分钟"), 12.0, bold: true);

	private readonly Slider _bgBlur = Ui.Sld(0.0, 40.0, 0.0);

	private readonly TextBlock _bgBlurLbl = Ui.Txt("0 px", 12.0, bold: true);

	private readonly Slider _bgDim = Ui.Sld(0.0, 80.0, 0.0);

	private readonly TextBlock _bgDimLbl = Ui.Txt("0 %", 12.0, bold: true);

	private readonly TextBlock _bgInfo = Ui.Small("");

	private readonly Button _bgUndo;

	private readonly Button _clean;

	// R36-F5:清理应用数据(缓存/日志/临时;不动游戏目录与存档)的入口与状态
	private readonly Button _cleanApp;

	private readonly TextBlock _cleanAppInfo = Ui.Small(I18n.L(""));

	private readonly Button _testAi;

	private readonly Button _rec;

	private string _lang0 = "";

	private string _gameDir0 = "";

	private string _color = "#2E9B6B";

	private bool _sync;

	private CleanerPreview? _cleanPreview;

	private static readonly string[] AccentKeys = new string[25]
	{
		"C.Accent", "C.AccentStrong", "C.AccentText", "C.AccentDeep", "C.AccentLite", "B.Accent", "B.AccentStrong", "B.OnAccentStrong", "B.AccentText", "B.AccentTint",
		"B.AccentDeep", "B.AccentLite", "B.AccentSoft", "B.AccentSoft2", "B.OnAccent", "B.Glass", "B.GlassStrong", "B.GlassBorder", "B.Ok", "B.OnOk",
		"B.BannerFill", "B.OnBanner", "B.LogoFill", "B.OnLogo", "B.EditDropFill"
	};

	private static readonly string[] BackgroundKeys = new string[3] { "C.Canvas", "B.Canvas", "B.PageWash" };

	public override string Title => I18n.L("设置");

	internal static bool FlyEnabled
	{
		get
		{
			if (Extras.FlyAnimation)
			{
				return Motion.Enabled;
			}
			return false;
		}
	}

	internal static string VisualThemeColor => _visualColor;

	private static string ExtrasPath
	{
		get
		{
			string path;
			try
			{
				path = BridgeHost.FindRoot();
			}
			catch
			{
				path = AppContext.BaseDirectory;
			}
			return Path.Combine(path, "wpf-theme.json");
		}
	}

	private bool IsBuiltinAi => KeyOf(_aiMode) == "builtin";

	internal static bool SyncPersistedThemeColor(string? color)
	{
		string text = NormalizeColor(color);
		if (text == null)
		{
			return false;
		}
		bool result = !string.Equals(_visualColor, text, StringComparison.OrdinalIgnoreCase);
		_visualColor = text;
		if (!string.Equals(Extras.ThemeColor, text, StringComparison.OrdinalIgnoreCase))
		{
			Extras.ThemeColor = text;
			SaveExtras();
		}
		return result;
	}

	internal static bool SyncPersistedBackground(string? preset)
	{
		if (string.IsNullOrWhiteSpace(preset))
		{
			return false;
		}
		string text = NormalizeBackground(preset.Trim());
		bool result = text != _visualBackground;
		_visualBackground = text;
		if (Extras.Background != text)
		{
			Extras.Background = text;
			SaveExtras();
		}
		return result;
	}

	private static ThemeExtras LoadExtras()
	{
		try
		{
			if (File.Exists(ExtrasPath))
			{
				return JsonSerializer.Deserialize<ThemeExtras>(File.ReadAllText(ExtrasPath)) ?? new ThemeExtras();
			}
		}
		catch
		{
		}
		return new ThemeExtras();
	}

	private static void SaveExtras()
	{
		try
		{
			File.WriteAllText(ExtrasPath, JsonSerializer.Serialize(Extras, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
	}

	private static ComboBox KeyCombo(IEnumerable<(string Key, string Label)> items, double width = 200.0)
	{
		ComboBox comboBox = new ComboBox
		{
			Style = Ui.S("Combo"),
			Width = width
		};
		foreach (var (key, label) in items)
		{
			comboBox.Items.Add(new Opt
			{
				Key = key,
				Label = label
			});
		}
		if (comboBox.Items.Count > 0)
		{
			comboBox.SelectedIndex = 0;
		}
		return comboBox;
	}

	private static void SelectKey(ComboBox c, string key)
	{
		foreach (object item in (IEnumerable)c.Items)
		{
			if (item is Opt opt && opt.Key == key)
			{
				c.SelectedItem = item;
				return;
			}
		}
		if (c.Items.Count > 0)
		{
			c.SelectedIndex = 0;
		}
	}

	private static string KeyOf(ComboBox c)
	{
		return (c.SelectedItem as Opt)?.Key ?? "";
	}

	public SettingsPage()
	{
		_dark.Checked += delegate
		{
			if (!_sync)
			{
				ApplyDark(_dark.IsChecked == true);
			}
		};
		_dark.Unchecked += delegate
		{
			if (!_sync)
			{
				ApplyDark(dark: false);
			}
		};
		_bg.SelectionChanged += delegate
		{
			if (!_sync)
			{
				ApplyVisuals(_color, KeyOf(_bg));
			}
		};
		_flyDur.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_flyDurLbl.Text = $"{(int)e.NewValue} ms";
		};
		_threads.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_threadsLbl.Text = ((int)e.NewValue).ToString();
		};
		_segs.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			int num = (int)e.NewValue;
			_segsLbl.Text = ((num <= 1) ? I18n.L("关") : num.ToString());
		};
		_mem.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_memLbl.Text = $"{(int)e.NewValue} MB";
		};
		_lang.SelectionChanged += delegate
		{
			if (!_sync)
			{
				PageBase.Run(PreviewLanguageAsync);
			}
		};
		_aiMode.SelectionChanged += delegate
		{
			SyncAiRows();
		};
		_aiKey.Tag = "sk-…";
		_aiBase.Tag = "https://api.openai.com/v1";
		_cfReset = Ui.Btn(I18n.L("恢复内置"), BtnKind.Chip, delegate
		{
			_cfClear = true;
			_cfKey.Text = "";
			SyncSecretBoxes();
			QueueSave();
		});
		_aiKeyReset = Ui.Btn(I18n.L("清除"), BtnKind.Chip, delegate
		{
			_aiKeyClear = true;
			_aiKey.Text = "";
			SyncSecretBoxes();
			QueueSave();
		});
		_cfKey.TextChanged += delegate
		{
			if (!string.IsNullOrWhiteSpace(_cfKey.Text))
			{
				_cfClear = false;
			}
		};
		_aiKey.TextChanged += delegate
		{
			if (!string.IsNullOrWhiteSpace(_aiKey.Text))
			{
				_aiKeyClear = false;
			}
		};
		App.ThemeVisualsChanged += SyncAppearanceControls;
		BuildSwatches();
		Button el = Ui.Btn(I18n.L("浏览…"), BtnKind.Chip, delegate
		{
			string text = Dlg.PickFile(I18n.L("网页 (*.html;*.htm)|*.html;*.htm|全部文件|*.*"), I18n.L("选择自定义主页"));
			if (text != null)
			{
				_homePath.Text = text;
			}
		});
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(_homePath, 0);
		grid.Add(el.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Button el2 = Ui.Btn(I18n.L("浏览…"), BtnKind.Chip, delegate
		{
			PageBase.Run(BrowseGameDirAsync, I18n.L("切换失败"));
		}, "\ue8b7");
		Grid grid2 = Ui.G(null, "*,Auto");
		grid2.Add(_gameDir, 0);
		grid2.Add(el2.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Button button = Ui.Btn(I18n.L("检查更新"), BtnKind.Chip, delegate
		{
			PageBase.Run(CheckUpdateAsync, I18n.L("检查更新失败"));
		}, "\ue72c");
		_clean = Ui.Btn(I18n.L("扫描并清理"), BtnKind.Chip, delegate
		{
			PageBase.Run(CleanAsync, I18n.L("清理失败"));
		}, "\uea99");
		_cleanApp = Ui.Btn(I18n.L("清理应用数据"), BtnKind.Chip, delegate
		{
			PageBase.Run(CleanAppDataAsync, I18n.L("清理失败"));
		}, "\uea99");
		_testAi = Ui.Btn(I18n.L("测试 AI 连接"), BtnKind.Chip, delegate
		{
			PageBase.Run(TestAiAsync, I18n.L("AI 连接失败"));
		}, "\ue99a");
		_aiModelFetch = Ui.Btn(I18n.L("刷新模型"), BtnKind.Chip, delegate
		{
			PageBase.Run(FetchAiModelsAsync, I18n.L("拉取模型列表失败"));
		}, "\ue72c");
		_rec = Ui.Btn(I18n.L("查看推荐"), BtnKind.Chip, delegate
		{
			PageBase.Run(RecommendAsync, I18n.L("检测失败"));
		}, "\ue945");
		Border border = Ui.Card(Rows(SearchField(SearchLabel.Tr("深色模式", "dark mode night 深色主题 暗色 夜间 黑色"), _dark, I18n.L("立即生效")), SearchField(SearchLabel.Tr("主题色", "accent color colour 配色"), _swatches, I18n.L("点一下就换")), SearchField(SearchLabel.Tr("界面背景"), _bg, I18n.L("预设色调，立即生效")), SearchField(SearchLabel.Tr("界面动画", "motion animations 动效"), _motion, I18n.L("换页、进度条、悬浮动效")), SearchField(SearchLabel.Tr("下载飞入动画"), _fly, I18n.L("安装时飞入底部任务条")), SearchField(SearchLabel.Tr("飞入动画时长"), SliderRow(_flyDur, _flyDurLbl), I18n.L("毫秒，建议 400–800"))));
		_bgInterval.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_bgIntervalLbl.Text = I18n.L("{0} 分钟", (int)e.NewValue);
		};
		_bgBlur.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_bgBlurLbl.Text = $"{(int)e.NewValue} px";
			if (!_sync)
			{
				Wallpaper.SetEffects((int)_bgBlur.Value, (int)_bgDim.Value);
			}
		};
		_bgDim.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_bgDimLbl.Text = $"{(int)e.NewValue} %";
			if (!_sync)
			{
				Wallpaper.SetEffects((int)_bgBlur.Value, (int)_bgDim.Value);
			}
		};
		Button el3 = Ui.Btn(I18n.L("选图片 / 视频…"), BtnKind.Chip, delegate
		{
			string text = Dlg.PickFile(I18n.L("壁纸 (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4;*.mkv;*.webm;*.mov)") + I18n.L("|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4;*.mkv;*.webm;*.mov|全部文件|*.*"), I18n.L("选择壁纸"));
			if (text != null)
			{
				_bgPath.Text = text;
				_bgFolder.Clear();
				PageBase.Run(ApplyWallpaperAsync, I18n.L("壁纸没能应用"));
			}
		}, "\ueb9f");
		Button el4 = Ui.Btn(I18n.L("选文件夹…"), BtnKind.Chip, delegate
		{
			string text = Dlg.PickFolder(I18n.L("选择壁纸文件夹"));
			if (text != null)
			{
				_bgFolder.Text = text;
				PageBase.Run(ApplyWallpaperAsync, I18n.L("壁纸没能应用"));
			}
		}, "\ue8b7");
		Button button3 = Ui.Btn(I18n.L("关闭壁纸"), BtnKind.Ghost, delegate
		{
			_bgPath.Clear();
			_bgFolder.Clear();
			PageBase.Run(ApplyWallpaperAsync, I18n.L("壁纸没能关闭"));
		}, "\ue711");
		_bgUndo = Ui.Btn(I18n.L("撤销上一次"), BtnKind.Chip, delegate
		{
			PageBase.Run(UndoWallpaperAsync, I18n.L("撤销失败"));
		}, "\ue72c");
		Button button4 = Ui.Btn(I18n.L("恢复出厂"), BtnKind.Chip, delegate
		{
			PageBase.Run(ResetWallpaperAsync, I18n.L("恢复失败"));
		}, "\uea99");
		Grid grid3 = Ui.G(null, "*,Auto");
		grid3.Add(_bgPath, 0);
		grid3.Add(el3.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Grid grid4 = Ui.G(null, "*,Auto");
		grid4.Add(_bgFolder, 0);
		grid4.Add(el4.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		// 内置默认背景（Resources/wallpapers）：点缩略图释放到数据目录 wallpapers/ 再走既有 ui_background 管线，
		// 因此撤销 / 恢复出厂 / 轮播等行为与手动选文件完全一致
		SPanel bgThumbs = Ui.H(8.0);
		foreach ((string bgFile, string bgLabel) in new (string, string)[4]
		{
			("preset-morning", "晨雾"),
			("preset-dusk", "暮色"),
			("preset-night", "星夜"),
			("preset-sakura", "樱粉")
		})
		{
			string packUri = "pack://application:,,,/TipCL;component/Resources/wallpapers/" + bgFile + ".jpg";
			Image thumbImg = new Image
			{
				Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(packUri)),
				Width = 64.0,
				Height = 40.0,
				Stretch = Stretch.UniformToFill,
				Cursor = Cursors.Hand
			};
			Border thumb = new Border
			{
				CornerRadius = new CornerRadius(6.0),
				Child = thumbImg,
				ToolTip = I18n.L(bgLabel),
				Tag = packUri,
				Margin = new Thickness(0.0, 0.0, 2.0, 0.0)
			};
			thumb.MouseLeftButtonUp += delegate
			{
				try
				{
					string dst = System.IO.Path.Combine(BridgeHost.FindRoot(), "wallpapers", bgFile + ".jpg");
					Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)!);
					if (!File.Exists(dst))
					{
						System.IO.Stream src = Application.GetResourceStream(new Uri((string)thumb.Tag)).Stream;
						using (System.IO.Stream dstFs = File.Create(dst))
						{
							src.CopyTo(dstFs);
						}
						src.Dispose();
					}
					_bgPath.Text = dst;
					_bgFolder.Clear();
					PageBase.Run(ApplyWallpaperAsync, I18n.L("壁纸没能应用"));
				}
				catch (Exception ex)
				{
					_bgInfo.Text = I18n.L("预设背景应用失败：") + ex.Message;
				}
			};
			bgThumbs.Children.Add(thumb);
		}
		Border border2 = Ui.Card(Ui.V(4.0, Ui.Small(I18n.L("图片或 mp4 动态壁纸；也可以直接把文件拖进窗口")).Wrap(), TrackSearchPanel(SearchLabel.Tr("分时壁纸", "timed wallpaper"), TimedWallpaper.Settings()), Rows(Wallpaper.Dynamic?.Settings(_bgInfo) ?? new Grid { Visibility = Visibility.Collapsed }, SearchField(SearchLabel.Tr("预设背景"), bgThumbs, I18n.L("点一下就换，可再叠加模糊与遮罩")), SearchField(SearchLabel.Tr("壁纸文件", "图片 视频 background image wallpaper"), grid3, I18n.L("留空就不用壁纸。视频会静音循环播放")), SearchField(SearchLabel.Tr("轮播文件夹", "slideshow directory 壁纸目录"), grid4, I18n.L("设了文件夹就按间隔换图，优先于上面那张单图")), SearchField(SearchLabel.Tr("随机顺序"), _bgShuffle, I18n.L("关掉则按文件名顺序轮")), SearchField(SearchLabel.Tr("轮播间隔"), SliderRow(_bgInterval, _bgIntervalLbl), I18n.L("分钟")), SearchField(SearchLabel.Tr("模糊"), SliderRow(_bgBlur, _bgBlurLbl), I18n.L("把壁纸推远一点，文字更好读；随拖随看")), SearchField(SearchLabel.Tr("遮罩浓度"), SliderRow(_bgDim, _bgDimLbl), I18n.L("按当前主题压淡 / 压暗壁纸；随拖随看")), Ui.Field("", Ui.H(8.0, button3, _bgUndo, button4, _bgInfo.VCenter())))));
		Border border3 = Ui.Card(Ui.V(4.0, Ui.Small(I18n.L("把当前配色、背景、窗口与主页设置整包存下来，随时切回")).Wrap(), Rows(SearchField(SearchLabel.Tr("已保存", "保存为主题包 导入 导出 load import export"), _themePack, I18n.L("从这里挑一个加载或删除")), Ui.Field("", Ui.H(7.0, Ui.Btn(I18n.L("保存为主题包"), BtnKind.Soft, delegate
		{
			PageBase.Run(SaveThemeAsync, I18n.L("保存失败"));
		}, "\ue74e"), Ui.Btn(I18n.L("加载"), BtnKind.Chip, delegate
		{
			PageBase.Run(LoadThemeAsync, I18n.L("加载失败"));
		}, "\ue790"), Ui.Btn(I18n.L("删除"), BtnKind.Ghost, delegate
		{
			PageBase.Run(DeleteThemeAsync, I18n.L("删除失败"));
		}, "\ue74d"), Ui.Btn(I18n.L("导入"), BtnKind.Chip, delegate
		{
			PageBase.Run(ImportThemeAsync, I18n.L("导入失败"));
		}, "\ue8b5"), Ui.Btn(I18n.L("导出"), BtnKind.Chip, delegate
		{
			PageBase.Run(ExportThemeAsync, I18n.L("导出失败"));
		}, "\uede1")))), _themeInfo));
		Border border4 = Ui.Card(Rows(SearchField(SearchLabel.Tr("下载并发线程数", "threads parallel concurrent downloads 并行 并发数"), SliderRow(_threads, _threadsLbl), I18n.L("同时下载的文件数量")), SearchField(SearchLabel.Tr("单文件分片数", "segments chunks 分段"), SliderRow(_segs, _segsLbl), I18n.L("8MB 以上的大文件拆成几段同时下；1 为关闭")), SearchField(SearchLabel.Tr("文件下载源", "source mirror BMCLAPI 镜像"), _src, I18n.L("自动测速，官方慢于 4 秒改走 BMCLAPI")), SearchField(SearchLabel.Tr("社区资源源", "community MCIM mods 模组 整合包 资源镜像"), _comm, I18n.L("模组 / 整合包：MCIM 国内镜像，挂了可改官方")), SearchField(SearchLabel.Tr("跟随系统代理", "network proxy http 系统代理"), _proxy, I18n.L("默认开。关掉才强制直连")), SearchField(SearchLabel.Tr("下载限速 (KB/s)", "speed limit bandwidth 下载速度 带宽"), _limit.Left(), I18n.L("0 表示不限制")), SearchField(SearchLabel.Tr("CurseForge Key", "curseforge api key cf key 密钥"), SecretRow(_cfKey, _cfReset), I18n.L("留空不修改；不填用内置 Key"))));
		// 需求 3：启动的游戏默认中文（GameLang，键 game_default_lang_auto，默认开）
		CheckBox gameLangSw = Ui.Switch(TipCL.Core.Launcher.GameLang.Enabled);
		gameLangSw.Click += delegate
		{
			SaveLocalBool(TipCL.Core.Launcher.GameLang.ConfigKey, gameLangSw.IsChecked == true);
		};
		Grid gameLangRow = SearchField(SearchLabel.Tr("游戏默认中文"), gameLangSw, I18n.L("启动时游戏还没选过语言就自动设为简体中文，不用再进游戏设置；已选过的语言不会被改"));
		// 需求 9：时光机 AI 识别与命名的镜像开关（与存档管理顶部那颗读写同一个键 timemachine.ai_naming）
		var timeline = TipCL.Core.Launcher.PlayerPack.Timeline;
		CheckBox tmAiSw = Ui.Switch(timeline?.AiNaming == true);
		tmAiSw.Click += delegate
		{
			SaveLocalBool("timemachine.ai_naming", tmAiSw.IsChecked == true);
		};
		Grid tmAiRow = SearchField(SearchLabel.Tr("时光机 AI 命名"), tmAiSw, I18n.L("退出游戏后把操作的方块统计（不含坐标和存档文件）发给上面配置的 AI 接口，识别结构并起名；用内置网关时消耗内置额度"));
		if (timeline == null) tmAiRow.Visibility = Visibility.Collapsed;
		Border border5 = Ui.Card(Rows(gameLangRow, SearchField(SearchLabel.Tr("游戏目录", "game directory minecraft folder 路径 实例目录"), grid2, I18n.L("所有实例的落脚处；切换会校验可写性")), SearchField(SearchLabel.Tr("默认内存", "ram memory heap xmx 分配内存 JVM"), SliderRow(_mem, _memLbl), I18n.L("新实例的默认 JVM 内存")), Ui.Field("", Ui.H(8.0, _rec, Ui.Small(I18n.L("按本机内存 / CPU 给一组推荐值")).VCenter())), SearchField(SearchLabel.Tr("默认分辨率", "screen resolution width height 宽度 高度"), Ui.H(6.0, _w, Ui.Txt("×").VCenter(), _h), I18n.L("游戏窗口的默认宽高")), SearchField(SearchLabel.Tr("默认实例", "default instance"), _inst, I18n.L("安装与启动缺省使用的实例")), SearchField(SearchLabel.Tr("新版本默认隔离", "isolation 版本隔离 存档隔离"), _iso, I18n.L("安装新版本时写入，可在版本设置里改")), SearchField(SearchLabel.Tr("内存回收器", "gc g1 zgc garbage collector 垃圾回收"), _gc, I18n.L("启动时写入 JVM，版本设置可覆盖")), SearchField(SearchLabel.Tr("默认游戏窗口", "window fullscreen 全屏"), _win, I18n.L("可被版本设置覆盖")), SearchField(SearchLabel.Tr("默认 JVM 参数", "jvm args arguments java 虚拟机参数"), _jvm, I18n.L("所有版本都会带上，版本设置可再追加")), SearchField(SearchLabel.Tr("允许多开", "multi instance multiple games 多窗口"), _multi, I18n.L("关掉则游戏已在运行时不再启动第二个"))));
		// The legacy application-data row was accidentally passed to I18n.L as a
		// formatting argument. Keep it available for the compact Storage surface.
		var appData = SearchField(SearchLabel.Tr("应用数据", "cache logs temporary 缓存 日志 临时文件"),
			Ui.H(8.0, _cleanApp, _cleanAppInfo.VCenter()), I18n.L("清理缓存 / 日志 / 临时文件;不动游戏目录与存档"));
		appData.Visibility = Visibility.Collapsed;
		Border border6 = Ui.Card(Ui.V(0, Rows(
			SearchField(SearchLabel.Tr("共享 libraries", "libraries shared 依赖库"), _shareLib, I18n.L("所有实例共享依赖库（节省空间，降低隔离性）")),
			SearchField(SearchLabel.Tr("共享 assets 资源", "assets shared 资源文件"), _shareAssets, I18n.L("所有实例共享资源文件（节省空间，降低隔离性）")),
			SearchField(SearchLabel.Tr("空间清理", "disk cleanup disk space 扫描"), Ui.H(8.0, _clean, _cleanInfo.VCenter()), I18n.L("扫描未引用的依赖库、残留 .part 与更新缓存，确认后再删"))), appData));
		Grid aiBaseRow = SearchField(SearchLabel.Tr("端点地址", "api endpoint base url OpenAI 接口地址"), _aiBase, I18n.L("OpenAI 兼容的 base_url，到 /v1 为止"));
		Grid aiKeyRow = SearchField(SearchLabel.Tr("API Key", "token api key 密钥 令牌"), SecretRow(_aiKey, _aiKeyReset), I18n.L("留空不修改；本地端点不需要可不填"));
		Grid aiModelRow = SearchField(SearchLabel.Tr("模型", "model"), Ui.H(8.0, _aiModel, _aiModelFetch.VCenter()), I18n.L("填好地址和令牌后自动拉取；拉不到可直接手填"));
		Grid aiCtxRow = SearchField(SearchLabel.Tr("上下文窗口(token)"), Ui.H(8.0, _aiCtx, _aiCtxNote.VCenter()), I18n.L("窗口设大了会在超限时报错或被自动压小;内置网关固定 258K(264,192 tokens),不能改"));
		Grid aiFallbackRow = SearchField(SearchLabel.Tr("备用模型（可选）"), _aiFallback, I18n.L("主模型连续 429/5xx 时本回合自动切到它；留空不启用"));
		Grid aiMaxTokRow = SearchField(SearchLabel.Tr("输出上限(token)"), _aiMaxTok, I18n.L("默认 8192,夹在 512–32768;接口不支持时会自动降到 4096 / 2048"));
		// 窗口行两种模式都显示(内置模式只读),输出上限行只在自定义模式暴露
		_aiCustomRows.AddRange(new UIElement[5] { aiBaseRow, aiKeyRow, aiModelRow, aiMaxTokRow, aiFallbackRow });
		// 内置线路只读状态行:两条内置线(国际出口走 CF、大陆出口走直连)按出口 IP 自动择优,
		// 这里显示当前选择 + 探到的出口 IP,省得用户遇到"今天特别慢"时无从判断。
		Grid aiLineRow = SearchField(SearchLabel.Tr("内置网关"), _aiLine, I18n.L("自动"));
		_aiBuiltinRows.Add(aiLineRow);
		Border border7 = Ui.Card(Ui.V(4.0, Ui.Small(I18n.L("对话里下游戏、装模组、读崩溃日志")).Wrap(), Rows(SearchField(SearchLabel.Tr("接入方式", "AI provider custom OpenAI 自定义 模式"), _aiMode), aiLineRow, aiBaseRow, aiKeyRow, aiModelRow, aiCtxRow, aiMaxTokRow, aiFallbackRow, tmAiRow, SearchField(SearchLabel.Tr("权限"), Ui.Muted(I18n.L("在 AI 对话界面的输入框上方设置"))), BuildVisionField(), Ui.Field("", _testAi.Left()))));
		Border border8 = Ui.Card(Rows(SearchField(SearchLabel.Tr("启动器可见性", "hide minimize 隐藏 最小化 启动后"), _vis, I18n.L("游戏启动后启动器窗口怎么处理")),
			SearchField(SearchLabel.Tr("组合方案", "composition profile bundle 轻量 替换 恢复默认"), new TipCL.ExtensionUi.BundlePicker()),
			SearchField(SearchLabel.Tr("启动页主页", "home page homepage 新闻"), _home, I18n.L("新闻、自定义 HTML 或留空")), SearchField(SearchLabel.Tr("自定义主页", "html 本地路径"), grid, I18n.L("本地 .html 文件路径")), SearchField(SearchLabel.Tr("自动检查更新", "auto update 检查更新"), _autoUpdate, I18n.L("启动时检查启动器更新")), SearchField(SearchLabel.Tr("语言", "language locale english 中文 英文"), _lang, I18n.L("切换界面语言，重启后完全生效")), Ui.Field("", _langPreview), SearchField(SearchLabel.Tr("启动向导"), Ui.Btn(I18n.L("重新运行"), BtnKind.Chip, delegate
		{
			PageBase.Run(FirstRunWizard.ShowAsync, I18n.L("向导没能打开"));
		}, "\ue7c1").Left(), I18n.L("目录、下载源、内存、隔离会再问一遍，最后一步还会指一遍容易错过的功能"))));
		WireAutoSave();
		// 布局自定义：每个「分组小标题 + 卡片」包成一个区块（标题留在块内，重排/显隐时跟着走），
		// 块内间距对齐原 ScrollBody 的 10，默认顺序与可见性和旧版完全一致
		var generalBlocks = new List<BlockSpec>
		{
			new BlockSpec { Id = "appearance", Title = I18n.L("外观"), Content = Ui.V(10.0, PTitle(I18n.L("通用")), Gt(I18n.L("外观")), border) },
			new BlockSpec { Id = "wallpaper", Title = I18n.L("壁纸"), Content = Ui.V(10.0, Gt(I18n.L("壁纸")), border2) },
			new BlockSpec { Id = "themePack", Title = I18n.L("主题包"), Content = Ui.V(10.0, Gt(I18n.L("主题包")), border3) },
			new BlockSpec { Id = "launcher", Title = I18n.L("启动器"), Content = Ui.V(10.0, Gt(I18n.L("启动器")), border8) },
			new BlockSpec { Id = "game", Title = I18n.L("游戏"), Content = Ui.V(10.0, Gt(I18n.L("游戏")), border5) },
			new BlockSpec { Id = "storage", Title = I18n.L("存储"), Content = Ui.V(10.0, Gt(I18n.L("存储")), border6) },
			new BlockSpec { Id = "ai", Title = I18n.L("AI 助手"), Content = Ui.V(10.0, Gt(I18n.L("AI 助手")), border7) },
			new BlockSpec { Id = "memory", Title = I18n.L("记忆"), Content = Ui.V(10.0, Gt(I18n.L("记忆")), BuildMemoryCard()) },
		};
		generalBlocks.Add(new BlockSpec
		{
		    Id = "mcp", Title = "MCP Server",
		    Content = TrackSearchPanel(SearchLabel.Tr("MCP Server", "mcp https loopback"),
		        new TipCL.ExtensionUi.ServiceSlot(ExtensionPacks.Mcp, () =>
		            AdvancedExtensions.Create<FrameworkElement>(ExtensionPacks.Mcp, "TipCL.Pages.McpSettings") is { } view
		                ? Ui.V(10.0, Gt("MCP Server"), view) : null))
		});
		generalBlocks.Add(new BlockSpec
		{
		    Id = "phoneSync", Title = I18n.L("手机同步"),
		    Content = TrackSearchPanel(SearchLabel.Tr("手机同步", "phone sync usb adb"),
		        new TipCL.ExtensionUi.ServiceSlot(ExtensionPacks.PhoneSync, () =>
		            AdvancedExtensions.Create<FrameworkElement>(ExtensionPacks.PhoneSync, "TipCL.Pages.PhoneSyncSettings") is { } view
		                ? Ui.V(10.0, Gt(I18n.L("手机同步")), view) : null))
		});
		_views[0] = new BlockHost("settings:general", generalBlocks).Root;
		var networkBlocks = new List<BlockSpec>
		{
			new BlockSpec { Id = "network", Title = I18n.L("下载与网络"), Content = Ui.V(10.0, PTitle(I18n.L("下载与网络")), Gt(I18n.L("下载")), border4) }
		};
		_views[3] = new BlockHost("settings:network", networkBlocks).Root;
		// 保留两个独立的布局文档；纵向流让它们按内容测量，只有外层视口滚动。
		var about = new BlockHost("settings:about", new List<BlockSpec>
		{
			new BlockSpec { Id = "about", Title = I18n.L("反馈与关于"), Content = Ui.V(10.0, PTitle(I18n.L("反馈与关于")), BuildAboutCard(), button.Right()).M(18.0, 14.0, 18.0, 0.0) }
		}, new Thickness(0.0)).Root;
		_views[6] = Ui.Scroll(Ui.V(0, about, _feedback));
		// L5:「布局」是第 8 个视图(自带 18px 左留白,见 SettingsLayoutPage.cs 的 BuildLayoutView)
		_layoutSettings = LayoutExtension.Open()?.Settings(this);
		_views[LayoutView] = _layoutSettings?.BuildLayoutView();
		// PLUGIN-UI-EXT：「插件设置」导航（有运行中插件用 ctx.settings.section 注册了分组才出现）+ 设置页挂载点 settings.toolbar
		var pluginNav = NavBtn(PluginSettingsView, I18n.L("扩展设置"));
		void SyncPluginNav()
		{
			bool has = TipCL.Pages.Plugins.PluginSettingsForm.HasSections();
			pluginNav.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
			if (!has && pluginNav.IsChecked == true)
			{
				Select(0);
			}
		}
		SyncPluginNav();
		TipCL.Pages.Plugins.PluginUi.Changed += delegate
		{
			base.Dispatcher.BeginInvoke((Action)SyncPluginNav);
		};
		TipCL.Pages.Plugins.PluginSlotHost settingsSlot = new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.SettingsToolbar, () => new Dictionary<string, object?> { ["section"] = CurrentViewName() });
		var layoutNav = NavBtn(LayoutView, I18n.L("布局"));
		if (_layoutSettings == null) layoutNav.Visibility = Visibility.Collapsed;
		SPanel nav = Ui.V(2.0, NavBtn(0, I18n.L("通用")), NavBtn(1, I18n.L("账号")), NavBtn(2, "Java"), NavBtn(3, I18n.L("下载与网络")), NavBtn(4, I18n.L("服务器")), NavBtn(5, I18n.L("游戏时长")), NavBtn(6, I18n.L("反馈与关于")), layoutNav, pluginNav, settingsSlot.M(12.0, 10.0, 0.0, 0.0), _saveState.M(12.0, 10.0, 0.0, 0.0));
		// 壁纸下可读性（需求 1.2，图 1.2 就是这里）：未选中项透明底 + B.InkSoft 字直接压在壁纸上。
		// 有壁纸时整列导航套玻璃底板；没壁纸时底板透明、外边距不变，首屏逐像素不变。
		nav.VerticalAlignment = VerticalAlignment.Top;
		Border navPlate = WallSafe.Plate(nav, 6.0, 12.0, new Thickness(12.0, 16.0, 0.0, 12.0));
		// L4 分栏(设计 §4.E 第 2 处):左导航 168px(现状值)+ 18px 分隔条 + 视图;
		// 分隔条占住视图本来就有的 18px 左留白(_view 左移 18px 回到原位),所以首屏逐像素不变。
		// 比例存 v2 splits["settings"]["nav"];双击分隔条复位。L5 新增的「布局」视图同样需要自带 18px 左留白。
		PageLayoutHost root = new PageLayoutHost("settings", "nav", new GridLength(168.0), new GridLength(1.0, GridUnitType.Star));
		_view.Margin = new Thickness(-18.0, 0.0, 0.0, 0.0);
		var navigation = Ui.Scroll(navPlate);
		navigation.Name = "SettingsNavigation";
		root.SetLeft(navigation);
		TipCL.Presentation.SimpleLayoutHost.Bind(nav, "settings.nav", _saveState, this);
		root.SetRight(WithSettingsSearch(_view, generalBlocks, networkBlocks));
		base.Content = root;
		Select(0);
		// dev-only:设置页导航只认 "settings",--shot 拍不到第 8 个视图「布局」;
		// 环境变量恰好等于视图号时才生效,正常启动零影响(与 L1 的 TIPCL_DEV_LAYOUT_EDIT 同一套路)
		if (int.TryParse(Environment.GetEnvironmentVariable("TIPCL_DEV_SETTINGS_VIEW"), out int devView) && devView >= 0 && devView < _views.Length)
		{
			Select(devView);
		}
	}

	// 左导航:0 通用 / 1 账号 / 2 Java / 3 下载与网络 / 4 服务器 / 5 游戏时长 / 6 反馈与关于 / 7 布局(L5)。子页面是本页自持的实例(不与 MainWindow 共享,避免同一控件两个父级)
	// PLUGIN-UI-EXT：第 9 个视图「插件设置」（导航项按需显示）
	private const int PluginSettingsView = 8;

	private readonly System.Windows.Controls. Primitives.ToggleButton[] _nav = new System.Windows.Controls.Primitives.ToggleButton[9];

	internal readonly UIElement?[] _views = new UIElement?[9];

	private static readonly string[] ViewNames = { "general", "account", "java", "network", "servers", "playtime", "about", "layout", "plugins" };

	private int _current;

	/// <summary>settings.toolbar 按钮的 context.section。</summary>
	private string CurrentViewName()
	{
		return (_current >= 0 && _current < ViewNames.Length) ? ViewNames[_current] : "";
	}

	internal readonly ContentControl _view = new ContentControl
	{
		Focusable = false
	};

	private readonly FeedbackPage _feedback = new FeedbackPage();

	private PageBase? _sub;

	private System.Windows.Controls.Primitives.ToggleButton NavBtn(int i, string label)
	{
		var b = new System.Windows.Controls.Primitives.ToggleButton
		{
			Style = Ui.S("Seg.Item"),
			Content = new TextBlock
			{
				Text = label,
				Width = 120.0
			},
			Padding = new Thickness(12.0, 8.0, 12.0, 8.0),
			Margin = new Thickness(0.0)
		};
		b.Click += delegate
		{
			Select(i);
		};
		_nav[i] = b;
		return b;
	}

	internal void Select(int i)
	{
		if (i == LayoutView && _layoutSettings == null) return;
		ResetSearch(false);
		_current = i;
		for (int k = 0; k < _nav.Length; k++)
		{
			if (_nav[k] != null)
			{
				_nav[k].IsChecked = k == i;
			}
		}
		// PLUGIN-UI-EXT：插件设置每次切进来都重新拉（插件可能刚注册 / 改了 schema）
		if (i == PluginSettingsView)
		{
			_views[PluginSettingsView] = TipCL.Pages.Plugins.PluginSettingsForm.BuildSettingsView();
		}
		PageBase? sub = i switch
		{
			1 => (PageBase)(_views[1] ?? (_views[1] = new AccountPage())),
			2 => (PageBase)(_views[2] ?? (_views[2] = new JavaPage())),
			4 => (PageBase)(_views[4] ?? (_views[4] = new ServersPage())),
			5 => (PageBase)(_views[5] ?? (_views[5] = new PlaytimePage())),
			6 => _feedback,
			_ => null,
		};
		if (sub != _sub)
		{
			_sub?.OnHidden();
			_sub = sub;
			ShowSub();
		}
		// L5:每次切到「布局」都重建一次,保证读到的方案 / 分栏比例是最新的
		if (i == LayoutView)
		{
			_views[LayoutView] = _layoutSettings?.BuildLayoutView();
		}
		_view.Content = _views[i];
		SectionSelected?.Invoke(i, _sectionTarget);
	}

	private void ShowSub()
	{
		PageBase? sub = _sub;
		if (sub != null && AppServices.Ready)
		{
			PageBase.Run(async delegate
			{
				await sub.EnsureLoadedAsync();
				sub.OnShown();
			});
		}
	}

	public override void OnShown()
	{
		ShowSub();
	}

	public override void OnHidden()
	{
		_sub?.OnHidden();
	}

	public override void OnEvent(BridgeEvent ev)
	{
		_sub?.OnEvent(ev);
	}

	internal static FrameworkElement PTitle(string t)
	{
		TextBlock tb = new TextBlock
		{
			Text = t,
			Style = Ui.S("T.PageTitle"),
			HorizontalAlignment = HorizontalAlignment.Left
		};
		return WallSafe.Plate(tb, 6.0, 8.0, new Thickness(0.0, 0.0, 0.0, 2.0));
	}

	/// <summary>直接写本进程 config.json 的布尔键（时光机 / 游戏语言这类不走 save_settings 白名单的键）。</summary>
	private static void SaveLocalBool(string key, bool value)
	{
		try
		{
			TipCL.Core.Launcher.Config.CONFIG.Set(key, value);
			TipCL.Core.Launcher.Config.CONFIG.Save();
		}
		catch (Exception ex)
		{
			AppServices.Toast(I18n.L("保存失败"), ex.Message, ToastKind.Error);
		}
	}

	internal static FrameworkElement Gt(string t)
	{
		// 组标题写在卡片外面：有壁纸时套玻璃底板（需求 1.2 审计第 2 项）
		TextBlock tb = new TextBlock
		{
			Text = t,
			Style = Ui.S("T.GroupTitle"),
			HorizontalAlignment = HorizontalAlignment.Left
		};
		return WallSafe.Plate(tb, 4.0, 6.0);
	}

	// settings2 贴图：设置行 = 48px 高、上下行之间一条通到卡片两端的分隔线
	internal static SPanel Rows(params FrameworkElement[] rows)
	{
		SPanel panel = Ui.V(0.0);
		for (int i = 0; i < rows.Length; i++)
		{
			if (i > 0)
			{
				Border sep = new Border
				{
					Height = 1.0,
					Margin = new Thickness(-12.0, 1.0, -12.0, 1.0)
				};
				sep.SetResourceReference(Border.BackgroundProperty, "B.SegRail");
				panel.Children.Add(sep);
			}
			rows[i].MinHeight = 40.0;
			panel.Children.Add(rows[i]);
		}
		return panel;
	}

	private static UIElement SliderRow(Slider s, TextBlock label)
	{
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(s.VCenter(), 0);
		grid.Add(label.M(10.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		return grid;
	}

	private static UIElement SecretRow(TextBox box, Button reset)
	{
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(box, 0);
		reset.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		reset.VerticalAlignment = VerticalAlignment.Center;
		grid.Add(reset, 0, 1);
		return grid;
	}

	private void ApplySecretState(Dictionary<string, JsonElement> s)
	{
		_cfSet = GetBool(s, "curseforge_api_key_set");
		_cfHint = GetStr(s, "curseforge_api_key_hint");
		_aiKeySet = GetBool(s, "ai_api_key_set");
		_aiKeyHint = GetStr(s, "ai_api_key_hint");
		_cfClear = (_aiKeyClear = false);
		_cfKey.Text = "";
		_aiKey.Text = "";
		SyncSecretBoxes();
	}

	private void SyncSecretBoxes()
	{
		_cfKey.Tag = (_cfClear ? I18n.L("已恢复为内置 Key") : (_cfSet ? string.Format(I18n.L("已保存自己的 Key（{0}），留空不修改"), _cfHint) : I18n.L("CurseForge API Key（留空用内置）")));
		_aiKey.Tag = (_aiKeyClear ? I18n.L("令牌已清除") : (_aiKeySet ? string.Format(I18n.L("已保存自己的令牌（{0}），留空不修改"), _aiKeyHint) : "sk-…"));
		_cfReset.Visibility = ((!_cfSet || _cfClear) ? Visibility.Collapsed : Visibility.Visible);
		_aiKeyReset.Visibility = ((!_aiKeySet || _aiKeyClear) ? Visibility.Collapsed : Visibility.Visible);
	}

	private Grid BuildVisionField()
	{
		TextBlock status = Ui.Muted(I18n.L("检测中…"));
		ComboBox mode = KeyCombo(new(string, string)[3]
		{
			("auto", I18n.L("自动检测")),
			("on", I18n.L("支持")),
			("off", I18n.L("不支持"))
		}, 120.0);
		bool syncing = true;
		async Task RefreshAsync(bool force)
		{
			status.Text = force ? I18n.L("检测中…") : status.Text;
			try
			{
				Dictionary<string, object> dictionary = ((await PageBase.Api.TryCallAsync("get_settings", null, new Dictionary<string, JsonElement>())) ?? new Dictionary<string, JsonElement>()).ToDictionary<KeyValuePair<string, JsonElement>, string, object>((KeyValuePair<string, JsonElement> kv) => kv.Key, (KeyValuePair<string, JsonElement> kv) => kv.Value);
				FillAiSettings(dictionary);
				JsonElement r = await PageBase.Api.CallAsync<JsonElement>("ai_vision_status", new
				{
					settings = dictionary,
					force = force
				});
				if (r.TryGetProperty("mode", out var m))
				{
					syncing = true;
					SelectKey(mode, m.GetString() ?? "auto");
					syncing = false;
				}
				status.Text = r.TryGetProperty("text", out var t) ? (t.GetString() ?? "") : "";
			}
			catch (Exception ex)
			{
				status.Text = I18n.L("检测失败：") + ex.Message;
			}
		}
		SelectKey(mode, "auto");
		mode.SelectionChanged += async delegate
		{
			if (syncing)
			{
				return;
			}
			await PageBase.Api.TryCallAsync<JsonElement>("ai_vision_set_mode", new
			{
				mode = KeyOf(mode)
			});
			await RefreshAsync(force: false);
		};
		Button detect = Ui.Btn(I18n.L("重新检测"), BtnKind.Chip, delegate
		{
			PageBase.Run(() => RefreshAsync(force: true), I18n.L("检测失败"));
		});
		syncing = false;
		base.Loaded += delegate
		{
			PageBase.Run(() => RefreshAsync(force: false));
		};
		return SearchField(SearchLabel.Tr("识图"), Ui.H(8.0, mode, detect.VCenter(), status.VCenter()), I18n.L("自动检测：先查公开模型能力库，查不到就发张小图实测；也可以手动指定"));
	}

	/// <summary>设置 → AI 助手 → 记忆：列出 ai_memory.md 的全部条目，可编辑、删除、清空。</summary>
	private Border BuildMemoryCard()
	{
		SPanel list = Ui.V(4.0);
		TextBlock count = Ui.Muted("");
		Button clear = null;
		void Render()
		{
			list.Children.Clear();
			List<string> entries = TipCL.Core.Launcher.Ai.FileMemory.Entries();
			count.Text = (entries.Count == 0) ? I18n.L("还没有记忆。对话里说出偏好或修好问题后，助手会自己记下") : I18n.L("共 {0} 条，新对话开始时会带给助手", entries.Count);
			clear.IsEnabled = entries.Count > 0;
			for (int i = 0; i < entries.Count; i++)
			{
				int index = i;
				string entry = entries[i];
				string body = TipCL.Core.Launcher.Ai.FileMemory.TextOf(entry);
				string date = (entry.Length > body.Length) ? entry.Substring(0, entry.Length - body.Length).Trim() : "";
				TextBlock text = Ui.Txt(body, 12.5, bold: false, "B.Ink").Wrap();
				Grid row = Ui.G(null, "Auto,*,Auto,Auto");
				row.Add(Ui.Txt(date, 11.5, bold: false, "B.InkFaint").M(0.0, 0.0, 10.0, 0.0).VCenter(), 0);
				row.Add(text.VCenter(), 0, 1);
				row.Add(Ui.Btn(I18n.L("编辑"), BtnKind.Chip, async delegate
				{
					string edited = await Dlg.Prompt(I18n.L("编辑记忆"), I18n.L("内容"), body);
					if (edited != null && Same(index, entry))
					{
						TipCL.Core.Launcher.Ai.FileMemory.Update(index, edited);
					}
					Render();
				}).M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 2);
				row.Add(Ui.Btn(I18n.L("删除"), BtnKind.Ghost, delegate
				{
					if (Same(index, entry))
					{
						TipCL.Core.Launcher.Ai.FileMemory.RemoveAt(index);
					}
					Render();
				}).M(4.0, 0.0, 0.0, 0.0).VCenter(), 0, 3);
				list.Children.Add(Ui.Pane(row, "B.Paper2", 8.0, 8.0));
			}
		}
		static bool Same(int index, string entry)
		{
			List<string> now = TipCL.Core.Launcher.Ai.FileMemory.Entries();
			if (index < now.Count && now[index] == entry)
			{
				return true;
			}
			AppServices.Toast(I18n.L("记忆已变化"), I18n.L("文件刚被改过，已刷新列表"), ToastKind.Warning);
			return false;
		}
		clear = Ui.Btn(I18n.L("清空全部"), BtnKind.Danger, async delegate
		{
			if (await Dlg.Confirm(I18n.L("清空全部记忆？"), I18n.L("助手记下的偏好、配置和修好过的问题都会删除，无法恢复。"), I18n.L("清空"), null, danger: true))
			{
				int n = TipCL.Core.Launcher.Ai.FileMemory.Clear();
				AppServices.Toast(I18n.L("已清空记忆"), I18n.L("删除了 {0} 条", n), ToastKind.Success);
			}
			Render();
		});
		Button refresh = Ui.Btn(I18n.L("刷新"), BtnKind.Chip, delegate
		{
			Render();
		}, "\ue72c");
		Render();
		base.Loaded += delegate
		{
			Render();
		};
		return Ui.Card(Rows(Ui.Field(I18n.L("记忆"), Ui.H(8.0, refresh, clear), I18n.L("AI 助手跨对话记住的偏好和配置（数据目录 ai_memory.md，一行一条）")), count, list));
	}

	private void BuildSwatches()
	{
		_swatches.Children.Clear();
		(string, string)[] palette = Palette;
		for (int i = 0; i < palette.Length; i++)
		{
			(string, string) tuple = palette[i];
			string item = tuple.Item1;
			string item2 = tuple.Item2;
			bool flag = string.Equals(_color, item2, StringComparison.OrdinalIgnoreCase);
			Border border = new Border
			{
				Width = 26.0,
				Height = 26.0,
				CornerRadius = new CornerRadius(10.0),
				Padding = new Thickness(3.0),
				BorderThickness = new Thickness(flag ? 2 : 0),
				Cursor = Cursors.Hand,
				ToolTip = item
			};
			border.SetResourceReference(Border.BorderBrushProperty, "B.AccentDeep");
			border.Child = new Border
			{
				CornerRadius = new CornerRadius(8.0),
				Background = new SolidColorBrush(Parse(item2))
			};
			string pick = item2;
			border.MouseLeftButtonUp += delegate
			{
				_color = pick;
				BuildSwatches();
				ApplyVisuals(_color, KeyOf(_bg));
				QueueSave();
			};
			_swatches.Children.Add(border);
		}
	}

	private void SyncAppearanceControls()
	{
		bool sync = _sync;
		_sync = true;
		try
		{
			if (_dark.IsChecked != App.IsDark)
			{
				_dark.IsChecked = App.IsDark;
			}
			if (!string.Equals(_color, _visualColor, StringComparison.OrdinalIgnoreCase))
			{
				_color = _visualColor;
				BuildSwatches();
			}
			if (KeyOf(_bg) != _visualBackground)
			{
				SelectKey(_bg, _visualBackground);
			}
		}
		finally
		{
			_sync = sync;
		}
	}

	/// <summary>
	/// 内置线路状态行:当前走 CF 还是直连 + 探到的出口 IP(结还没探出来就先显示缓存值,探完再刷一次)。
	/// 内置网关有两条线(国际出口走 CF、大陆出口走直连),按出口 IP 自动择优。
	/// </summary>
	private void RefreshAiLine()
	{
		_aiLine.Text = TipCL.Core.Launcher.Ai.Route.Summary(TipCL.Core.Launcher.Config.CONFIG.data);
		Task probe = TipCL.Core.Launcher.Ai.Route.Warmup();
		if (probe.IsCompleted)
		{
			return;
		}
		probe.ContinueWith(delegate
		{
			Dispatcher.BeginInvoke((Action)delegate
			{
				_aiLine.Text = TipCL.Core.Launcher.Ai.Route.Summary(TipCL.Core.Launcher.Config.CONFIG.data);
			});
		});
	}

	private void SyncAiRows()
	{
		Visibility visibility = (IsBuiltinAi ? Visibility.Collapsed : Visibility.Visible);
		foreach (UIElement aiCustomRow in _aiCustomRows)
		{
			aiCustomRow.Visibility = visibility;
		}
		Visibility builtinVisibility = (IsBuiltinAi ? Visibility.Visible : Visibility.Collapsed);
		foreach (UIElement aiBuiltinRow in _aiBuiltinRows)
		{
			aiBuiltinRow.Visibility = builtinVisibility;
		}
		RefreshAiLine();
		// 上下文窗口行两种模式都显示:内置模式只读展示内置网关的固定值(用户填什么都不作数),
		// 自定义模式可编辑。切换模式时把用户填的值记住,切回来还在。
		if (IsBuiltinAi)
		{
			string current = _aiCtx.Text?.Trim() ?? "";
			long builtin = TipCL.Core.Launcher.Ai.ContextWindow.BuiltinGatewayTokens;
			if (current.Length > 0 && current != builtin.ToString())
			{
				_aiCtxCustom = current;
			}
			_aiCtx.Text = builtin.ToString();
			_aiCtx.IsReadOnly = true;
			_aiCtxNote.Text = I18n.L("内置网关固定 258K(264,192 tokens),不能改");
			_aiMaxTok.Text = "8192";
			_aiMaxTok.IsReadOnly = true;
		}
		else
		{
			_aiCtx.IsReadOnly = false;
			if (_aiCtxCustom.Length > 0)
			{
				_aiCtx.Text = _aiCtxCustom;
			}
			_aiCtxNote.Text = "";
			_aiMaxTok.IsReadOnly = false;
		}
		if (!_sync)
		{
			AutoFetchAiModels();
		}
	}

	private string AiModeWire()
	{
		if (!IsBuiltinAi)
		{
			return "custom";
		}
		return "builtin";
	}

	/// <summary>把界面上的 AI 接入设置写进要发给后端的设置字典（测试连接、拉模型、视觉检测共用）。</summary>
	private void FillAiSettings(Dictionary<string, object> dictionary)
	{
		dictionary["ai_mode"] = AiModeWire();
		dictionary["ai_base_url"] = _aiBase.Text?.Trim() ?? "";
		dictionary["ai_api_key"] = _aiKey.Text?.Trim() ?? "";
		dictionary["ai_model"] = AiModelValue();
	}

	private static string AiModeFromBackend(Dictionary<string, JsonElement> s)
	{
		if (!(GetStr(s, "ai_mode", "builtin").Trim().ToLowerInvariant() == "custom"))
		{
			return "builtin";
		}
		return "custom";
	}

	/// <summary>自定义模式下地址或令牌变了就自动拉一次模型列表；内置模式模型固定，不拉。</summary>
	private void AutoFetchAiModels()
	{
		if (IsBuiltinAi)
		{
			return;
		}
		string text = _aiBase.Text?.Trim() ?? "";
		if (text.Length == 0)
		{
			return;
		}
		string text2 = text + "\n" + (_aiKey.Text?.Trim() ?? "");
		if (!(text2 == _aiFetchedFor))
		{
			_aiFetchedFor = text2;
			PageBase.Run(() => FetchAiModelsAsync(manual: false));
		}
	}

	private string AiModelValue()
	{
		string text = _aiModel.Text?.Trim();
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		return (_aiModel.SelectedItem as string) ?? "";
	}

	private void SetAiModel(string? name)
	{
		string text = name?.Trim() ?? "";
		if (text.Length != 0)
		{
			if (!_aiModel.Items.Contains(text))
			{
				_aiModel.Items.Add(text);
			}
			_aiModel.SelectedItem = text;
			_aiModel.Text = text;
		}
	}

	private async Task FetchAiModelsAsync()
	{
		await FetchAiModelsAsync(manual: true);
	}

	private async Task FetchAiModelsAsync(bool manual)
	{
		if (IsBuiltinAi)
		{
			return;
		}
		Dictionary<string, JsonElement> obj = (await PageBase.Api.TryCallAsync("get_settings", null, new Dictionary<string, JsonElement>())) ?? new Dictionary<string, JsonElement>();
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		foreach (KeyValuePair<string, JsonElement> item in obj)
		{
			dictionary[item.Key] = item.Value;
		}
		FillAiSettings(dictionary);
		AiModelList aiModelList;
		using (manual ? Dlg.Busy(I18n.L("正在拉取模型列表…")) : null)
		{
			aiModelList = await PageBase.Api.TryCallAsync<AiModelList>("ai_list_models", new
			{
				settings = dictionary
			});
		}
		if (aiModelList == null)
		{
			PageBase.Toast(I18n.L("拉取失败"), I18n.L("没能从网关取到模型列表，可直接手填模型名"), ToastKind.Warning);
			return;
		}
		string text = AiModelValue();
		_aiModel.Items.Clear();
		foreach (string model in aiModelList.Models)
		{
			if (!string.IsNullOrWhiteSpace(model))
			{
				_aiModel.Items.Add(model);
			}
		}
		if (text.Length > 0)
		{
			SetAiModel(text);
		}
		else if (_aiModel.Items.Count > 0)
		{
			_aiModel.SelectedIndex = 0;
		}
		if (aiModelList.Ok && aiModelList.Models.Count > 0)
		{
			if (!manual)
			{
				return;
			}
			PageBase.Toast(I18n.L("模型列表已刷新"), I18n.L("共 {0} 个可用模型", aiModelList.Models.Count), ToastKind.Success);
		}
		else
		{
			PageBase.Toast(I18n.L("没取到模型"), string.IsNullOrEmpty(aiModelList.Error) ? I18n.L("网关没返回模型列表，可直接手填模型名") : aiModelList.Error, ToastKind.Warning);
		}
	}

	protected override async Task LoadAsync()
	{
		_sync = true;
		try
		{
			Dictionary<string, JsonElement> dictionary = await PageBase.Api.TryCallAsync<Dictionary<string, JsonElement>>("get_settings");
			bool backendDark = App.IsDark;
			if (dictionary != null)
			{
				JsonElement value;
				bool flag = dictionary.TryGetValue("ui_dark", out value);
				if (flag)
				{
					flag = (int)(value.ValueKind - 5) <= 1;
				}
				if (flag)
				{
					backendDark = value.GetBoolean();
				}
				_dark.IsChecked = backendDark;
				_threads.Value = Clamp.Of(GetInt(dictionary, "download_threads", 8), 1, 64);
				_segs.Value = Clamp.Of(GetInt(dictionary, "download_segments", 4), 1, 16);
				_mem.Value = Clamp.Of(GetInt(dictionary, "default_memory_mb", 4096), 512, 32768);
				if (dictionary.TryGetValue("default_resolution", out var value2) && value2.ValueKind == JsonValueKind.Array && value2.GetArrayLength() >= 2)
				{
					_w.Text = value2[0].ToString();
					_h.Text = value2[1].ToString();
				}
				_limit.Text = GetInt(dictionary, "download_limit_kbps", 0).ToString();
				SelectKey(_src, GetStr(dictionary, "download_source", "auto"));
				SelectKey(_comm, GetStr(dictionary, "community_source", "auto"));
				_proxy.IsChecked = GetBool(dictionary, "use_system_proxy", def: true);
				SelectKey(_iso, GetStr(dictionary, "default_isolation", "none"));
				SelectKey(_gc, GetStr(dictionary, "gc_preset", "auto"));
				SelectKey(_vis, GetStr(dictionary, "launcher_visibility", "keep"));
				SelectKey(_home, GetStr(dictionary, "homepage_mode", "news"));
				SelectKey(_win, GetStr(dictionary, "window_mode", "window"));
				_homePath.Text = GetStr(dictionary, "custom_homepage");
				_jvm.Text = GetStr(dictionary, "default_jvm_args");
				_shareLib.IsChecked = GetBool(dictionary, "share_libraries");
				_shareAssets.IsChecked = GetBool(dictionary, "share_assets");
				_autoUpdate.IsChecked = GetBool(dictionary, "auto_check_update", def: true);
				ApplySecretState(dictionary);
				SelectKey(_aiMode, AiModeFromBackend(dictionary));
				_aiBase.Text = GetStr(dictionary, "ai_base_url");
				SetAiModel(GetStr(dictionary, "ai_model"));
				_aiCtx.Text = GetStr(dictionary, "ai_context_window", "204800");
				// 记住自定义模式填的窗口值:内置模式那行展示只读的固定值,切回自定义时要还原
				_aiCtxCustom = (_aiCtx.Text?.Trim() ?? "");
				_aiMaxTok.Text = GetStr(dictionary, "ai_max_tokens", "8192");
				_aiFallback.Text = GetStr(dictionary, "ai_fallback_model");
				_aiConfirm.IsChecked = GetBool(dictionary, "ai_confirm_writes", def: true);
				_gameDir0 = GetStr(dictionary, "game_dir");
				if (string.IsNullOrEmpty(_gameDir0))
				{
					_gameDir0 = GetStr(dictionary, "root");
				}
				_gameDir.Text = _gameDir0;
				_bgPath.Text = GetStr(dictionary, "ui_background");
				_bgFolder.Text = GetStr(dictionary, "ui_background_folder");
				_bgShuffle.IsChecked = GetBool(dictionary, "ui_background_shuffle");
				_bgInterval.Value = Clamp.Of(GetInt(dictionary, "ui_background_interval", 10), 1, 120);
				_bgBlur.Value = Clamp.Of(GetInt(dictionary, "ui_background_blur", 0), 0, 40);
				_bgDim.Value = Clamp.Of(GetInt(dictionary, "ui_background_dim", 0), 0, 80);
				_bgIntervalLbl.Text = I18n.L("{0} 分钟", (int)_bgInterval.Value);
				_bgBlurLbl.Text = $"{(int)_bgBlur.Value} px";
				_bgDimLbl.Text = $"{(int)_bgDim.Value} %";
				SyncPersistedThemeColor(GetStr(dictionary, "theme_color"));
				SyncPersistedBackground(GetStr(dictionary, "ui_bg_preset"));
			}
			else
			{
				_dark.IsChecked = App.IsDark;
			}
			SyncWallpaperInfo();
			SyncAiRows();
			AutoFetchAiModels();
			List<InstanceInfo> source = (await PageBase.Api.TryCallAsync("get_instances", null, new List<InstanceInfo>())) ?? new List<InstanceInfo>();
			_inst.Fill(source.Select((InstanceInfo i) => i.Name));
			string text = await PageBase.Api.TryCallAsync("get_setting", new Dictionary<string, object>
			{
				["key"] = "default_instance",
				["default"] = ""
			}, "");
			if (!string.IsNullOrEmpty(text) && _inst.Items.Contains(text))
			{
				_inst.SelectedItem = text;
			}
			CheckBox multi = _multi;
			CheckBox checkBox = multi;
			checkBox.IsChecked = await PageBase.Api.TryCallAsync("allow_multi_instance", null, fallback: false);
			Dictionary<string, string> dictionary2 = await PageBase.Api.TryCallAsync<Dictionary<string, string>>("available_languages");
			if (dictionary2 != null && dictionary2.Count > 0)
			{
				_lang.Items.Clear();
				foreach (KeyValuePair<string, string> item in dictionary2)
				{
					_lang.Items.Add(new Opt
					{
						Key = item.Key,
						Label = item.Value
					});
				}
			}
			_lang0 = (await PageBase.Api.TryCallAsync("get_language", null, "")) ?? "";
			SelectKey(_lang, _lang0);
			_motion.IsChecked = Motion.UserEnabled;
			_fly.IsChecked = Extras.FlyAnimation;
			_flyDur.Value = Clamp.Of(Extras.FlyDurationMs, 200, 1200);
			_flyDurLbl.Text = $"{(int)_flyDur.Value} ms";
			_color = (IsValidColor(_visualColor) ? _visualColor : "#2E9B6B");
			BuildSwatches();
			_visualBackground = NormalizeBackground(Extras.Background);
			SelectKey(_bg, _visualBackground);
			if (backendDark != App.IsDark)
			{
				MainWindow win = PageBase.Win;
				if (win != null)
				{
					win.SetDark(backendDark, persistBackend: false);
				}
				else
				{
					App.ApplyTheme(backendDark);
				}
			}
			else
			{
				ApplyVisuals();
				PageBase.Win?.SyncThemeIndicator();
			}
		}
		finally
		{
			_sync = false;
		}
		_loaded = true;
		_wallpaperSig = WallpaperSig();
		await ReloadThemesAsync();
	}

	// ── 自动保存：控件一改就排一次保存（500ms 防抖，拖滑块不会狂写），保存即生效 ──

	private readonly TextBlock _saveState = Ui.Small("");

	private System.Windows.Threading.DispatcherTimer? _saveTimer;

	private bool _loaded;

	private bool _saving;

	private bool _savePending;

	private string _wallpaperSig = "";

	private void WireAutoSave()
	{
		foreach (CheckBox item in new CheckBox[10] { _dark, _motion, _fly, _proxy, _shareLib, _shareAssets, _multi, _autoUpdate, _aiConfirm, _bgShuffle })
		{
			item.Checked += delegate { QueueSave(); };
			item.Unchecked += delegate { QueueSave(); };
		}
		foreach (ComboBox item2 in new ComboBox[12] { _bg, _src, _comm, _inst, _iso, _gc, _win, _vis, _home, _lang, _aiMode, _aiModel })
		{
			item2.SelectionChanged += delegate { QueueSave(); };
		}
		// Focusing a search result must not submit the model or trigger a network request.
		bool modelEdited = false;
		_aiModel.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
			new TextChangedEventHandler((_, _) => { if (!_sync && _aiModel.IsKeyboardFocusWithin) modelEdited = true; }));
		_aiModel.LostFocus += delegate
		{
			if (!modelEdited) return;
			modelEdited = false;
			QueueSave();
		};
		foreach (Slider item3 in new Slider[7] { _flyDur, _threads, _segs, _mem, _bgInterval, _bgBlur, _bgDim })
		{
			item3.ValueChanged += delegate { QueueSave(); };
		}
		// 文本框打字时不存，离开输入框（或回车）再存，免得存进半截路径
		foreach (TextBox item4 in new TextBox[14] { _limit, _w, _h, _jvm, _homePath, _gameDir, _aiBase, _aiKey, _aiCtx, _aiMaxTok, _aiFallback, _cfKey, _bgPath, _bgFolder })
		{
			bool edited = false;
			item4.TextChanged += delegate { if (!_sync && item4.IsKeyboardFocusWithin) edited = true; };
			item4.LostFocus += delegate
			{
				if (!edited) return;
				edited = false;
				if (item4 == _aiBase || item4 == _aiKey) AutoFetchAiModels();
				QueueSave();
			};
			item4.KeyDown += delegate(object _, System.Windows.Input.KeyEventArgs e)
			{
				if (e.Key == System.Windows.Input.Key.Return)
				{
					QueueSave();
				}
			};
		}
		base.Unloaded += delegate
		{
			// 离开设置页时把还没落盘的改动立刻存掉
			if (_saveTimer != null && _saveTimer.IsEnabled)
			{
				_saveTimer.Stop();
				PageBase.Run(AutoSaveAsync, I18n.L("保存失败"));
			}
		};
	}

	/// <summary>界面有改动时调用：防抖后自动保存。加载中（_sync）或页面还没加载完不触发。</summary>
	private void QueueSave()
	{
		if (_sync || !_loaded)
		{
			return;
		}
		if (_saveTimer == null)
		{
			_saveTimer = new System.Windows.Threading.DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(500.0)
			};
			_saveTimer.Tick += delegate
			{
				_saveTimer.Stop();
				PageBase.Run(AutoSaveAsync, I18n.L("保存失败"));
			};
		}
		_saveTimer.Stop();
		_saveTimer.Start();
		_saveState.Text = I18n.L("保存中…");
	}

	private async Task AutoSaveAsync()
	{
		if (_saving)
		{
			_savePending = true;
			return;
		}
		_saving = true;
		try
		{
			do
			{
				_savePending = false;
				await SaveAsync(auto: true);
			}
			while (_savePending);
			_saveState.Text = I18n.L("已自动保存");
		}
		catch
		{
			_saveState.Text = I18n.L("保存失败");
			throw;
		}
		finally
		{
			_saving = false;
		}
	}

	private string WallpaperSig()
	{
		return string.Join("|", _bgPath.Text?.Trim() ?? "", _bgFolder.Text?.Trim() ?? "", _bgShuffle.IsChecked == true, (int)_bgInterval.Value);
	}

	private Task SaveAsync()
	{
		return SaveAsync(auto: false);
	}

	private async Task SaveAsync(bool auto)
	{
		string typed = _gameDir.Text?.Trim() ?? "";
		if (typed.Length > 0 && typed != _gameDir0)
		{
			try
			{
				_gameDir0 = (await PageBase.Api.CallAsync<string>("set_game_dir", new
				{
					path = typed
				})) ?? typed;
				_gameDir.Text = _gameDir0;
			}
			catch (Exception ex)
			{
				_gameDir.Text = _gameDir0;
				PageBase.Toast(I18n.L("游戏目录无效"), ex.Message, ToastKind.Error);
				Motion.Shake(_gameDir);
				return;
			}
		}
		bool dark = _dark.IsChecked == true;
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["ui_dark"] = dark;
		dictionary["download_threads"] = (int)_threads.Value;
		dictionary["download_segments"] = (int)_segs.Value;
		dictionary["default_memory_mb"] = (int)_mem.Value;
		dictionary["default_resolution"] = new int[2]
		{
			Int(_w.Text, 854),
			Int(_h.Text, 480)
		};
		dictionary["download_source"] = KeyOf(_src);
		dictionary["community_source"] = KeyOf(_comm);
		dictionary["use_system_proxy"] = _proxy.IsChecked == true;
		dictionary["download_limit_kbps"] = Int(_limit.Text, 0);
		dictionary["default_isolation"] = KeyOf(_iso);
		dictionary["default_jvm_args"] = _jvm.Text?.Trim() ?? "";
		dictionary["gc_preset"] = KeyOf(_gc);
		dictionary["launcher_visibility"] = KeyOf(_vis);
		dictionary["homepage_mode"] = KeyOf(_home);
		dictionary["custom_homepage"] = _homePath.Text?.Trim() ?? "";
		dictionary["window_mode"] = KeyOf(_win);
		dictionary["auto_check_update"] = _autoUpdate.IsChecked == true;
		dictionary["share_libraries"] = _shareLib.IsChecked == true;
		dictionary["share_assets"] = _shareAssets.IsChecked == true;
		dictionary["default_instance"] = _inst.Str();
		dictionary["ai_mode"] = AiModeWire();
		dictionary["ai_base_url"] = _aiBase.Text?.Trim() ?? "";
		dictionary["ai_model"] = AiModelValue();
		// 内置模式下「上下文窗口」那行是只读展示(264,192),不写回设置:切回自定义时用户原来的值还在
		if (!IsBuiltinAi)
		{
			dictionary["ai_context_window"] = (int.TryParse(_aiCtx.Text?.Trim(), out var result) ? Clamp.Of(result, 8192, 2000000) : 204800);
		}
		// 输出上限默认 8192,夹在 512–32768(界面只在自定义模式暴露,内置网关也用这个字段)
		dictionary["ai_max_tokens"] = (int.TryParse(_aiMaxTok.Text?.Trim(), out var maxTok) ? Clamp.Of(maxTok, 512, 32768) : 8192);
		dictionary["ai_fallback_model"] = _aiFallback.Text?.Trim() ?? "";
		dictionary["ui_background"] = _bgPath.Text?.Trim() ?? "";
		dictionary["ui_background_folder"] = _bgFolder.Text?.Trim() ?? "";
		dictionary["ui_background_shuffle"] = _bgShuffle.IsChecked == true;
		dictionary["ui_background_interval"] = (int)_bgInterval.Value;
		dictionary["ui_background_blur"] = (int)_bgBlur.Value;
		dictionary["ui_background_dim"] = (int)_bgDim.Value;
		dictionary["theme_color"] = _color;
		dictionary["ui_bg_preset"] = KeyOf(_bg);
		dictionary["ui_motion"] = _motion.IsChecked == true;
		dictionary["ui_fly_animation"] = _fly.IsChecked == true;
		dictionary["ui_fly_duration_ms"] = (int)_flyDur.Value;
		Dictionary<string, object> dictionary2 = dictionary;
		string text = _cfKey.Text?.Trim() ?? "";
		if (text.Length > 0)
		{
			dictionary2["curseforge_api_key"] = text;
		}
		else if (_cfClear)
		{
			dictionary2["curseforge_api_key_clear"] = true;
		}
		// 切回内置网关时保留自定义地址和令牌，下次切回来不用重填
		string text2 = _aiKey.Text?.Trim() ?? "";
		if (text2.Length > 0)
		{
			dictionary2["ai_api_key"] = text2;
		}
		else if (_aiKeyClear)
		{
			dictionary2["ai_api_key_clear"] = true;
		}
		await PageBase.Api.CallAsync<object>("save_settings", new
		{
			data = dictionary2
		});
		Dictionary<string, JsonElement> dictionary3 = await PageBase.Api.TryCallAsync<Dictionary<string, JsonElement>>("get_settings");
		if (dictionary3 != null)
		{
			ApplySecretState(dictionary3);
		}
		await PageBase.Api.CallAsync<object>("set_multi_instance", new
		{
			allow = (_multi.IsChecked == true)
		});
		string lang = KeyOf(_lang);
		bool langChanged = !string.IsNullOrEmpty(lang) && lang != _lang0;
		if (langChanged)
		{
			// 语言是写操作:失败要告诉用户(原来 TryCallAsync 吞掉 = 选了语言没反应)
			await PageBase.Api.MutateAsync("set_language", new { lang }, I18n.L("切换语言失败"));
			_lang0 = lang;
		}
		Extras.ThemeColor = _color;
		Extras.Background = KeyOf(_bg);
		Extras.FlyAnimation = _fly.IsChecked == true;
		Extras.FlyDurationMs = (int)_flyDur.Value;
		SaveExtras();
		MainWindow win = PageBase.Win;
		if (win != null)
		{
			win.SetDark(dark, persistBackend: false);
		}
		else if (dark != App.IsDark)
		{
			App.ApplyTheme(dark);
		}
		Motion.Enabled = _motion.IsChecked == true;
		ApplyVisuals();
		// 只有壁纸文件 / 文件夹 / 轮播参数变了才重载，免得每次自动保存都让视频壁纸闪一下
		string sig = WallpaperSig();
		if (!auto || sig != _wallpaperSig)
		{
			_wallpaperSig = sig;
			await Wallpaper.ReloadAsync();
			SyncWallpaperInfo();
		}
		PageBase.Win?.SaveUiPrefs();
		if (!auto)
		{
			AppServices.Window?.Toast(I18n.L("设置已保存"), I18n.L("外观与动效已立即生效"), ToastKind.Success);
		}
		if (langChanged)
		{
			await OfferLanguageRestartAsync();
		}
	}

	private async Task OfferLanguageRestartAsync()
	{
		if (!(await Dlg.Confirm(I18n.L("语言已切换"), I18n.L("界面文字要重启启动器才会全部变成新语言。是否现在重启？"), I18n.L("立即重启"), I18n.L("稍后"))))
		{
			PageBase.Toast(I18n.L("语言已切换"), I18n.L("下次启动启动器后界面才会变成新语言"));
			return;
		}
		try
		{
			string text = Assembly.GetEntryAssembly()?.Location;
			if (string.IsNullOrEmpty(text))
			{
				text = Process.GetCurrentProcess().MainModule?.FileName ?? "";
			}
			Process.Start(new ProcessStartInfo(text)
			{
				UseShellExecute = true,
				WorkingDirectory = Environment.CurrentDirectory
			});
			Application.Current.Shutdown();
		}
		catch (Exception ex)
		{
			PageBase.Toast(I18n.L("重启失败"), I18n.L("无法拉起新进程，请手动关闭后重新打开") + "\n" + ex.Message, ToastKind.Error);
		}
	}

	private async Task ApplyWallpaperAsync()
	{
		await PageBase.Api.CallAsync<object>("save_settings", new
		{
			data = Wallpaper.StaticSelection(new Dictionary<string, object>
			{
				["ui_background"] = _bgPath.Text?.Trim() ?? "",
				["ui_background_folder"] = _bgFolder.Text?.Trim() ?? "",
				["ui_background_shuffle"] = _bgShuffle.IsChecked == true,
				["ui_background_interval"] = (int)_bgInterval.Value,
				["ui_background_blur"] = (int)_bgBlur.Value,
				["ui_background_dim"] = (int)_bgDim.Value,
			})
		});
		await Wallpaper.ReloadAsync();
		SyncWallpaperInfo();
	}

	private void SyncWallpaperInfo()
	{
		PageBase.Run(SyncWallpaperInfoAsync);
	}

	private async Task SyncWallpaperInfoAsync()
	{
		List<string> history = (await PageBase.Api.TryCallAsync("background_history", null, new List<string>())) ?? new List<string>();
		bool isEnabled = await PageBase.Api.TryCallAsync("can_undo_background", null, fallback: false);
		_bgUndo.IsEnabled = isEnabled;
		_bgUndo.ToolTip = ((history.Count == 0) ? null : I18n.L("上一张：{0}", history[history.Count - 1]));
		if (!string.IsNullOrEmpty(Wallpaper.Error))
		{
			_bgInfo.Text = Wallpaper.Error;
			return;
		}
		string text = _bgFolder.Text?.Trim() ?? "";
		string text2 = _bgPath.Text?.Trim() ?? "";
		string text3 = ((text.Length > 0) ? I18n.L("正在轮播文件夹里的图片") : ((text2.Length == 0) ? I18n.L("当前没有壁纸，界面走主题底色") : (FileKinds.IsVideo(text2) ? I18n.L("当前是动态壁纸（静音循环）") : I18n.L("当前是静态背景图"))));
		_bgInfo.Text = ((history.Count == 0) ? text3 : I18n.L("{0} · 历史 {1} 张可退", text3, history.Count));
	}

	private async Task UndoWallpaperAsync()
	{
		BackgroundState prev = await PageBase.Api.CallAsync<BackgroundState>("undo_background");
		if (prev != null)
		{
			_sync = true;
			_bgPath.Text = prev.Image;
			_bgFolder.Text = prev.Folder;
			_sync = false;
			await Wallpaper.ReloadAsync();
			await SyncWallpaperInfoAsync();
			PageBase.Toast(I18n.L("已撤销"), (string.IsNullOrEmpty(prev.Image) && string.IsNullOrEmpty(prev.Folder)) ? I18n.L("退回到没有壁纸") : ((prev.Image.Length > 0) ? prev.Image : prev.Folder), ToastKind.Success);
		}
	}

	private async Task ResetWallpaperAsync()
	{
		if (await Dlg.Confirm(I18n.L("恢复出厂壁纸"), I18n.L("会清掉当前壁纸与轮播文件夹；这一组仍会进历史，可以撤销回来。"), I18n.L("恢复"), I18n.L("取消")))
		{
			BackgroundState backgroundState = await PageBase.Api.CallAsync<BackgroundState>("reset_background");
			_sync = true;
			_bgPath.Text = backgroundState?.Image ?? "";
			_bgFolder.Text = backgroundState?.Folder ?? "";
			_sync = false;
			await Wallpaper.ReloadAsync();
			await SyncWallpaperInfoAsync();
			PageBase.Toast(I18n.L("已恢复出厂壁纸"), I18n.L("想退回去点「撤销上一次」"), ToastKind.Success);
		}
	}

	private void ApplyDark(bool dark)
	{
		MainWindow win = PageBase.Win;
		if (win != null)
		{
			win.SetDark(dark);
		}
		else if (dark != App.IsDark)
		{
			App.ApplyTheme(dark);
		}
	}

	private async Task BrowseGameDirAsync()
	{
		string path = Dlg.PickFolder(I18n.L("选择游戏目录"));
		if (path != null)
		{
			_gameDir0 = (await PageBase.Api.CallAsync<string>("set_game_dir", new { path })) ?? path;
			_gameDir.Text = _gameDir0;
			PageBase.Toast(I18n.L("已切换目录"), _gameDir0, ToastKind.Success);
			await LoadAsync();
		}
	}

	private async Task CheckUpdateAsync()
	{
		UpdateInfo updateInfo;
		using (Dlg.Busy(I18n.L("正在检查更新…")))
		{
			updateInfo = await PageBase.Api.TryCallAsync<UpdateInfo>("check_update");
		}
		if (updateInfo == null)
		{
			PageBase.Toast(I18n.L("检查失败"), I18n.L("更新源没有响应"), ToastKind.Warning);
			return;
		}
		if (!updateInfo.HasUpdate)
		{
			PageBase.Toast(I18n.L("已是最新"), string.IsNullOrEmpty(updateInfo.Message) ? I18n.L("当前就是最新版本") : updateInfo.Message, ToastKind.Success);
			return;
		}
		string text = (updateInfo.Version + "\n" + updateInfo.Notes).Trim();
		if (await Dlg.Confirm(I18n.L("发现新版本"), text + I18n.L("\n\n现在下载更新？"), I18n.L("下载更新"), I18n.L("以后再说")))
		{
			await PageBase.Api.StartTaskAsync("start_self_update");
			PageBase.Toast(I18n.L("正在下载更新"), I18n.L("下载完会提示你重启完成更新"), ToastKind.Success);
		}
	}

	private async Task CleanAsync()
	{
		_clean.IsEnabled = false;
		_clean.Content = I18n.L("扫描中…");
		try
		{
			_cleanPreview = await PageBase.Api.CallAsync<CleanerPreview>("cleaner_preview");
		}
		finally
		{
			_clean.IsEnabled = true;
			_clean.Content = Ui.H(6.0, Ui.Glyph("\uea99", 12.5), Ui.Txt(I18n.L("扫描并清理")));
		}
		CleanerPreview cleanPreview = _cleanPreview;
		if (cleanPreview == null || cleanPreview.Count == 0)
		{
			_cleanInfo.Text = I18n.L("没有可清理的文件");
			PageBase.Toast(I18n.L("很干净"), I18n.L("没有找到可清理的文件"), ToastKind.Success);
			return;
		}
		_cleanInfo.Text = I18n.L("可清理 {0} 个文件 · {1}", cleanPreview.Count, Fmt.Size(cleanPreview.Bytes));
		CheckBox libs = Ui.Check(I18n.L("未引用依赖库（{0} 个 · {1}）", cleanPreview.UnusedLibraries.Count, Fmt.Size(cleanPreview.UnusedLibraries.Sum((CleanerEntry x) => x.Bytes))), value: true);
		CheckBox parts = Ui.Check(I18n.L("残留 .part（{0} 个 · {1}）", cleanPreview.Parts.Count, Fmt.Size(cleanPreview.Parts.Sum((CleanerEntry x) => x.Bytes))), value: true);
		CheckBox cache = Ui.Check(I18n.L("更新缓存（{0} 个 · {1}）", cleanPreview.Cache.Count, Fmt.Size(cleanPreview.Cache.Sum((CleanerEntry x) => x.Bytes))), value: true);
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("共 {0} 个文件，约 {1}。删掉的文件下次用到会自动重新下载。", cleanPreview.Count, Fmt.Size(cleanPreview.Bytes))), libs, parts, cache);
		if (!(await Dlg.Ask(I18n.L("清理文件"), body, I18n.L("开始清理"), I18n.L("取消"), danger: true)))
		{
			return;
		}
		List<string> list = new List<string>();
		if (libs.IsChecked == true)
		{
			list.Add("unused_libraries");
		}
		if (parts.IsChecked == true)
		{
			list.Add("parts");
		}
		if (cache.IsChecked == true)
		{
			list.Add("cache");
		}
		if (list.Count != 0)
		{
			CleanerResult cleanerResult;
			using (Dlg.Busy(I18n.L("正在清理…")))
			{
				cleanerResult = await PageBase.Api.CallAsync<CleanerResult>("cleaner_apply", new
				{
					kinds = list
				});
			}
			_cleanInfo.Text = I18n.L("已清理 {0} 个文件 · {1}", cleanerResult?.Removed ?? 0, Fmt.Size(cleanerResult?.Bytes ?? 0));
			PageBase.Toast(I18n.L("清理完成"), _cleanInfo.Text, ToastKind.Success);
		}
	}

	// R36-F5:清理应用数据 = 缓存 / 日志 / 临时文件;后端双红线保证不触碰游戏目录与存档。
	private async Task CleanAppDataAsync()
	{
		AppDataInfo info = await PageBase.Api.TryCallAsync("app_data_info", null, new AppDataInfo());
		long count = info?.Count ?? 0;
		long bytes = info?.Bytes ?? 0;
		SPanel body = Ui.V(8.0,
			Ui.Muted(I18n.L("将清理启动器应用数据目录下的缓存 / 日志 / 临时文件。")),
			Ui.Muted(I18n.L("游戏目录、存档、截图、模组等一概不动。")),
			Ui.Muted(I18n.L("共 {0} 个文件,约 {1}。", count, Fmt.Size(bytes))),
			Ui.Muted(I18n.L("目录:{0}", info?.Root ?? "")));
		if (!(await Dlg.Ask(I18n.L("清理应用数据"), body, I18n.L("开始清理"), I18n.L("取消"), danger: true)))
		{
			return;
		}
		CleanerResult res;
		using (Dlg.Busy(I18n.L("正在清理...")))
		{
			res = await PageBase.Api.CallAsync<CleanerResult>("clean_app_data", new
			{
				scope = "all_but_games"
			});
		}
		_cleanAppInfo.Text = I18n.L("已清理 {0} 个文件 · {1}", res?.Removed ?? 0, Fmt.Size(res?.Bytes ?? 0));
		PageBase.Toast(I18n.L("清理完成"), _cleanAppInfo.Text, ToastKind.Success);
	}

	private async Task RecommendAsync()
	{
		_rec.IsEnabled = false;
		SmartRecommendation rec;
		try
		{
			using (Dlg.Busy(I18n.L("正在读取硬件信息…")))
			{
				rec = await PageBase.Api.CallAsync<SmartRecommendation>("get_smart_recommendation");
			}
		}
		finally
		{
			_rec.IsEnabled = true;
		}
		if (rec == null)
		{
			return;
		}
		SPanel body = Ui.V(6.0, Ui.Muted(I18n.L("本机：{0} GB 内存 / {1} 核 CPU", rec.TotalRamGb, rec.CpuCount)), Ui.Txt(I18n.L("推荐内存 {0} MB", rec.MemoryMb), 14.0, bold: true), Ui.Small(I18n.L("推荐 Java {0} · 窗口 {1}×{2} · 回收器 {3}", rec.JavaMajor, rec.WindowWidth, rec.WindowHeight, rec.GcPreset)));
		if (await Dlg.Ask(I18n.L("智能推荐"), body, I18n.L("应用推荐")))
		{
			_mem.Value = Clamp.Of(rec.MemoryMb, 512, 32768);
			if (rec.WindowWidth > 0)
			{
				_w.Text = rec.WindowWidth.ToString();
			}
			if (rec.WindowHeight > 0)
			{
				_h.Text = rec.WindowHeight.ToString();
			}
			SelectKey(_gc, string.IsNullOrEmpty(rec.GcPreset) ? "auto" : rec.GcPreset);
			PageBase.Toast(I18n.L("已应用"), I18n.L("内存已设为 {0} MB，保存设置后生效", rec.MemoryMb), ToastKind.Success);
		}
	}

	private async Task TestAiAsync()
	{
		_testAi.IsEnabled = false;
		_testAi.Content = I18n.L("测试中…");
		try
		{
			Dictionary<string, object> dictionary = ((await PageBase.Api.TryCallAsync("get_settings", null, new Dictionary<string, JsonElement>())) ?? new Dictionary<string, JsonElement>()).ToDictionary<KeyValuePair<string, JsonElement>, string, object>((KeyValuePair<string, JsonElement> kv) => kv.Key, (KeyValuePair<string, JsonElement> kv) => kv.Value);
			FillAiSettings(dictionary);
			string text = await PageBase.Api.CallAsync<string>("test_ai_connection", new
			{
				settings = dictionary
			});
			PageBase.Toast(I18n.L("AI 连接成功"), text ?? "", ToastKind.Success);
		}
		finally
		{
			_testAi.IsEnabled = true;
			_testAi.Content = Ui.H(6.0, Ui.Glyph("\ue99a", 12.5), Ui.Txt(I18n.L("测试 AI 连接")));
		}
	}

	private async Task PreviewLanguageAsync()
	{
		string lang = KeyOf(_lang);
		if (string.IsNullOrEmpty(lang))
		{
			_langPreview.Text = "";
			return;
		}
		string[] value = await Task.WhenAll(new string[3] { "设置", "启动游戏", "下载任务" }.Select((string k) => PageBase.Api.TryCallAsync("translate", new
		{
			key = k,
			lang = lang
		}, I18n.L(k))));
		_langPreview.Text = ((lang == _lang0) ? (I18n.L("预览：") + string.Join(" · ", value)) : (I18n.L("切换后界面会变成：") + string.Join(" · ", value) + I18n.L("（重启后全量生效）")));
	}

	private static bool GetBool(Dictionary<string, JsonElement> s, string k, bool def = false)
	{
		JsonElement value;
		bool flag = s.TryGetValue(k, out value);
		if (flag)
		{
			flag = (int)(value.ValueKind - 5) <= 1;
		}
		if (!flag)
		{
			return def;
		}
		return value.GetBoolean();
	}

	private static int GetInt(Dictionary<string, JsonElement> s, string k, int def)
	{
		if (!s.TryGetValue(k, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2))
		{
			return def;
		}
		return value2;
	}

	private static string GetStr(Dictionary<string, JsonElement> s, string k, string def = "")
	{
		if (!s.TryGetValue(k, out var value) || value.ValueKind != JsonValueKind.String)
		{
			return def;
		}
		return value.GetString() ?? def;
	}

	private static int Int(string? s, int fallback)
	{
		if (!int.TryParse(s?.Trim(), out var result) || result < 0)
		{
			return fallback;
		}
		return result;
	}

	private static Border BuildAboutCard()
	{
		TextBlock thanks = Ui.Muted("@368****168 \u2014 " + I18n.L("帮忙测试了正版（微软）验证"));
		thanks.TextWrapping = TextWrapping.Wrap;
		return Ui.Card(Ui.V(2.0, Ui.Section(I18n.L("关于"), I18n.L("TipCL 启动器")), Ui.Field(I18n.L("版本"), Ui.Muted(TipCL.Core.Launcher.AppInfo.APP_VERSION)), Ui.Field(I18n.L("致谢"), thanks, I18n.L("感谢每一位帮忙测试的朋友"))));
	}
}
