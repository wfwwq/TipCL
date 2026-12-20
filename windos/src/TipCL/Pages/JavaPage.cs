using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

public sealed class JavaPage : PageBase
{
	private static readonly (string Major, string Note)[] Majors = new(string, string)[5]
	{
		("8", I18n.L("1.16 及以下旧版本")),
		("11", I18n.L("部分旧模组环境")),
		("17", I18n.L("1.18 – 1.20.4 推荐")),
		("21", I18n.L("1.20.5 – 1.21.11")),
		("25", I18n.L("26.1+ 新版本"))
	};

	private readonly SPanel _list = Ui.V(8.0);

	private readonly TextBlock _count = Ui.Muted("");

	private readonly ComboBox _inst = Ui.Combo(null, null, 170.0);

	private readonly ComboBox _java = Ui.Combo();

	private readonly ComboBox _vendor = Ui.Combo(null, null, 170.0);

	private readonly TextBlock _instJava = Ui.Small("");

	private readonly TextBlock _runtimeHint = Ui.Small("");
	private IDisposable? _runtimeHintWatch;

	private readonly TextBox _manual = Ui.Input(I18n.L("手动填 java.exe 路径（可空）"));

	private List<InstanceInfo> _instances = new List<InstanceInfo>();

	private List<JavaOption> _javaOpts = new List<JavaOption>();

	private List<string> _vendors = new List<string>();

	private bool _sync;

	public override string Title => "Java";

	internal ComboBox DefaultJavaEditor => _java;
	internal ComboBox JavaVendorEditor => _vendor;
	internal TextBox JavaPathEditor => _manual;

	public JavaPage()
	{
		Button button = Ui.Btn(I18n.L("扫描系统 Java"), BtnKind.Soft, null, "\ue721");
		button.Click += delegate
		{
			PageBase.Run(() => ReloadListAsync(scan: true), I18n.L("扫描失败"));
		};
		Button button2 = Ui.IconBtn("\ue72c", I18n.L("刷新"), delegate
		{
			PageBase.Run(LoadAsync);
		});
		// R34（§5.5）：「说明」默认隐藏了 —— 计数 / 刷新 / 扫描系统 Java 挪到「已检测的 Java」块顶上（同效果图），
		// 版本对应关系挪进「实例默认」的提示文字；说明块只留标题和这句话，在「添加」里可以找回来。
		string versionMap = I18n.L("游戏按版本挑 Java：26.1+ 要 25，1.20.5+ 要 21，1.18+ 要 17，老版本用 8");
		Grid grid = Ui.Section("Java", versionMap);
		Grid listBar = Ui.G(null, "*,Auto");
		listBar.Add(_count.VCenter(), 0);
		listBar.Add(Ui.H(8.0, button2, button), 0, 1);
		SPanel listBlock = Ui.V(10.0, listBar, _list);
		WrapPanel wrapPanel = new WrapPanel();
		(string, string)[] majors = Majors;
		for (int num = 0; num < majors.Length; num++)
		{
			(string, string) tuple = majors[num];
			string item = tuple.Item1;
			string item2 = tuple.Item2;
			string i = item;
			Button btn = Ui.Btn(I18n.L("下载"), BtnKind.Chip, null, "\ue896");
			btn.Click += delegate
			{
				PageBase.Run(() => DownloadAsync(i, btn), I18n.L("下载失败"));
			};
			Border border = Ui.Card(Ui.V(6.0, Ui.Txt("Java " + item, 15.0, bold: true), Ui.Small(item2).Wrap(), btn.Stretch()), 13.0);
			border.Width = 158.0;
			border.Margin = new Thickness(0.0, 0.0, 10.0, 10.0);
			Motion.HoverLift(border, 1.01, 2.0, 18.0);
			wrapPanel.Children.Add(border);
		}
		Grid grid2 = Ui.G(null, "*,Auto,Auto");
		grid2.Add(Ui.Txt(I18n.L("下载新运行时"), 13.0, bold: true).VCenter(), 0);
		grid2.Add(Ui.Txt(I18n.L("发行版"), 12.0, bold: false, "B.InkMuted").M(0.0, 0.0, 8.0).VCenter(), 0, 1);
		grid2.Add(_vendor.VCenter(), 0, 2);
		Border border2 = Ui.Card(Ui.V(10.0, grid2, wrapPanel), 13.0);
		_inst.SelectionChanged += delegate
		{
			if (!_sync)
			{
				PageBase.Run(ReloadJavaOptionsAsync);
			}
		};
		_java.SelectionChanged += delegate
		{
			if (!_sync)
			{
				PageBase.Run(SaveJavaAsync, I18n.L("保存失败"));
			}
		};
		Button el = Ui.Btn(I18n.L("用这个路径"), BtnKind.Chip, delegate
		{
			PageBase.Run(ApplyManualAsync, I18n.L("保存失败"));
		}, "\ue73e");
		Grid grid3 = Ui.G(null, "*,Auto");
		grid3.Add(_manual, 0);
		grid3.Add(el.M(8.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Border border3 = Ui.Card(Ui.V(4.0, Ui.Small(versionMap).Wrap(), Ui.Field(I18n.L("实例"), _inst), Ui.Field(I18n.L("默认 Java"), _java), _runtimeHint.Wrap(), Ui.Field(I18n.L("自定义路径"), grid3, I18n.L("填绝对路径后点右边按钮，会先做一次规范化")), Ui.Field("", _instJava)), 13.0);
		// 页面布局自定义（WP-U3）：区块 = 说明 / 安装方式 / 实例默认 / 已检测的 Java（R34 改名，id 不变）。
		// 文档里还没有这一页时默认 = 12 列网格：安装方式 + 实例默认各半 / 已检测的 Java 整行；说明默认隐藏。
		// 已经存过这一页的用户完全照文档，不受影响。
		var host = new BlockHost("java", new List<BlockSpec>
		{
			new BlockSpec { Id = "intro", Title = I18n.L("说明"), Content = grid, DefaultVisible = false },
			new BlockSpec { Id = "install", Title = I18n.L("安装方式"), Content = border2 },
			new BlockSpec { Id = "defaults", Title = I18n.L("实例默认"), Content = border3 },
			new BlockSpec { Id = "list", Title = I18n.L("已检测的 Java"), Content = listBlock }
		}, null, PageDefaultLayouts.Java());
		base.Content = host.Root;
		TipCL.Presentation.SimpleLayoutHost.Bind(host, "settings.java", border2);

		Loaded += (_, _) =>
		{
			_runtimeHintWatch ??= TipCL.Core.Launcher.Java.WatchAutomaticSelectionHint(action =>
			{
				if (Dispatcher.CheckAccess()) action();
				else Dispatcher.BeginInvoke(action);
			}, text => _runtimeHint.Text = text);
		};
		Unloaded += (_, _) =>
		{
			_runtimeHintWatch?.Dispose();
			_runtimeHintWatch = null;
		};
	}

	protected override async Task LoadAsync()
	{
		_runtimeHint.Text = TipCL.Core.Launcher.Java.AutomaticSelectionHint();
		_instances = (await PageBase.Api.TryCallAsync("get_instances", null, new List<InstanceInfo>())) ?? new List<InstanceInfo>();
		_sync = true;
		_inst.Fill(_instances.Select((InstanceInfo i) => i.Name));
		_sync = false;
		Task task = ReloadVendorsAsync();
		Task list = ReloadListAsync(scan: false);
		await task;
		await ReloadJavaOptionsAsync();
		await list;
	}

	private async Task ReloadVendorsAsync()
	{
		_vendors = (await PageBase.Api.TryCallAsync("java_vendor_list", null, new List<string>())) ?? new List<string>();
		if (_vendors.Count == 0)
		{
			_vendors = new List<string> { "adoptium" };
		}
		List<string> list = (await Task.WhenAll(_vendors.Select((string v) => PageBase.Api.TryCallAsync("java_vendor_label", new
		{
			vendor = v
		}, v)))).ToList();
		for (int num = 0; num < list.Count; num++)
		{
			if (string.IsNullOrEmpty(list[num]))
			{
				list[num] = _vendors[num];
			}
		}
		_sync = true;
		_vendor.Items.Clear();
		foreach (string item in list)
		{
			_vendor.Items.Add(item);
		}
		int num2 = _vendors.IndexOf("adoptium");
		_vendor.SelectedIndex = ((num2 >= 0) ? num2 : 0);
		_sync = false;
	}

	private string SelectedVendor()
	{
		int selectedIndex = _vendor.SelectedIndex;
		if (selectedIndex < 0 || selectedIndex >= _vendors.Count)
		{
			return "adoptium";
		}
		return _vendors[selectedIndex];
	}

	private async Task ReloadJavaOptionsAsync()
	{
		string inst = _inst.Str();
		if (string.IsNullOrEmpty(inst))
		{
			return;
		}
		List<JavaOption> opts = (await PageBase.Api.TryCallAsync("java_combo_options", new
		{
			instance = inst,
			scan_system = false
		}, new List<JavaOption>())) ?? new List<JavaOption>();
		if (opts.Count != 0)
		{
			string keep = await PageBase.Api.TryCallAsync("java_combo_label_for", new
			{
				instance = inst,
				options = opts
			}, "自动选择");
			_sync = true;
			_javaOpts = opts;
			_java.Fill(opts.Select((JavaOption o) => o.Label), keep);
			_sync = false;
			await ShowInstanceJavaAsync(inst);
		}
	}

	private async Task ShowInstanceJavaAsync(string inst)
	{
		string stored = (await PageBase.Api.TryCallAsync("get_instance_java", new
		{
			name = inst
		}, "")) ?? "";
		string text = (await PageBase.Api.TryCallAsync("instance_java_label", new
		{
			name = inst
		}, "")) ?? "";
		_instJava.Text = (string.IsNullOrEmpty(stored) ? "" : (I18n.L("当前记录：{0}", text) + ((stored == text) ? "" : I18n.L("（{0}）", stored))));
	}

	private async Task SaveJavaAsync()
	{
		string inst = _inst.Str();
		if (!string.IsNullOrEmpty(inst))
		{
			string label = _java.Str();
			string java = _javaOpts.FirstOrDefault((JavaOption o) => o.Label == label)?.Value ?? (string.IsNullOrEmpty(label) ? "自动选择" : label);
			await PageBase.Api.CallAsync<object>("set_instance_java", new
			{
				name = inst,
				java = java
			});
			await ShowInstanceJavaAsync(inst);
			PageBase.Toast(I18n.L("已保存"), I18n.L("「{0}」默认 Java：{1}", inst, label), ToastKind.Success);
		}
	}

	private async Task ApplyManualAsync()
	{
		string inst = _inst.Str();
		string raw = _manual.Text?.Trim() ?? "";
		if (string.IsNullOrEmpty(inst) || raw.Length == 0)
		{
			PageBase.Toast(I18n.L("先填路径"), I18n.L("填一个 java.exe 的绝对路径"), ToastKind.Warning);
			Motion.Shake(_manual);
			return;
		}
		string normalized = (await PageBase.Api.CallAsync<string>("normalize_java_pref", new
		{
			java = raw
		})) ?? raw;
		if (normalized != raw)
		{
			PageBase.Toast(I18n.L("已规范化"), raw + "\n→ " + normalized);
		}
		await PageBase.Api.CallAsync<object>("set_instance_java", new
		{
			name = inst,
			java = normalized
		});
		_manual.Clear();
		await ReloadJavaOptionsAsync();
		PageBase.Toast(I18n.L("已保存"), I18n.L("「{0}」默认 Java：{1}", inst, normalized), ToastKind.Success);
	}

	private async Task ReloadListAsync(bool scan)
	{
		_list.Children.Clear();
		_list.Children.Add(Ui.Skeleton(52.0));
		_list.Children.Add(Ui.Skeleton(52.0));
		List<JavaInfo> list;
		if (scan)
		{
			using (Dlg.Busy(I18n.L("正在扫描系统 Java…")))
			{
				list = (await PageBase.Api.TryCallAsync("get_java_list", new
				{
					scan_system = true
				}, new List<JavaInfo>())) ?? new List<JavaInfo>();
			}
		}
		else
		{
			list = (await PageBase.Api.TryCallAsync("get_java_list", new
			{
				scan_system = false
			}, new List<JavaInfo>())) ?? new List<JavaInfo>();
		}
		_list.Children.Clear();
		_count.Text = I18n.L("共 {0} 个", list.Count);
		if (list.Count == 0)
		{
			_list.Children.Add(Ui.Empty("\uec32", I18n.L("没有找到 Java"), I18n.L("点上面「下载」装一个，或扫描系统已有安装")));
			return;
		}
		foreach (JavaInfo item in list)
		{
			_list.Children.Add(Row(item));
		}
		Motion.Stagger(_list, 18.0, 190.0, 8.0);
	}

	private UIElement Row(JavaInfo j)
	{
		Border border = new Border
		{
			Width = 42.0,
			Height = 42.0,
			CornerRadius = new CornerRadius(8.0),
			Child = Ui.Txt(j.Major, 14.0, bold: true, "B.AccentText").Center()
		};
		border.SetResourceReference(Border.BackgroundProperty, "B.AccentSoft");
		border.VCenter();
		Button button = Ui.Btn(I18n.L("设为默认"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				await PageBase.Api.CallAsync<object>("save_settings", new
				{
					data = new
					{
						default_java = j.Path
					}
				});
				PageBase.Toast(I18n.L("已设为默认"), j.Name, ToastKind.Success);
				await ReloadListAsync(scan: false);
			}, I18n.L("保存失败"));
		});
		Button button2 = Ui.Btn(I18n.L("给本实例"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				string inst = _inst.Str();
				if (!string.IsNullOrEmpty(inst))
				{
					await PageBase.Api.CallAsync<object>("set_instance_java", new
					{
						name = inst,
						java = j.Path
					});
					await ReloadJavaOptionsAsync();
					PageBase.Toast(I18n.L("已保存"), I18n.L("「{0}」默认 Java：{1}", inst, j.Name), ToastKind.Success);
				}
			}, I18n.L("保存失败"));
		});
		Button button3 = Ui.IconBtn("\ue8b7", I18n.L("打开所在目录"), delegate
		{
			PageBase.Run(() => OpenFolderAsync(j.Path), I18n.L("打开失败"));
		});
		Grid grid = Ui.G(null, "Auto,*,Auto");
		grid.Add(border.M(0.0, 0.0, 12.0), 0);
		grid.Add(Ui.V(2.0, Ui.H(6.0, Ui.Txt(j.Name, 13.0, bold: true).Trim(), j.IsDefault ? Ui.Tag(I18n.L("默认"), "B.OnAccentStrong", "B.AccentStrong") : null), Ui.Mono(j.Path).Trim()).VCenter(), 0, 1);
		grid.Add(Ui.H(6.0, button, button2, button3).VCenter().M(12.0, 0.0, 0.0, 0.0), 0, 2);
		return Ui.RowCard(grid, null, 11.0);
	}

	private async Task OpenFolderAsync(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		string path2 = (File.Exists(path) ? (Path.GetDirectoryName(path) ?? path) : path);
		if (await PageBase.Api.TryCallAsync("open_media", new
		{
			path = path2
		}, fallback: false))
		{
			return;
		}
		try
		{
			if (File.Exists(path))
			{
				Process.Start("explorer.exe", "/select,\"" + path + "\"");
			}
			else if (Directory.Exists(path))
			{
				Process.Start("explorer.exe", "\"" + path + "\"");
			}
		}
		catch (Exception ex)
		{
			PageBase.Toast(I18n.L("打开失败"), ex.Message, ToastKind.Warning);
		}
	}

	private async Task DownloadAsync(string major, FrameworkElement anchor)
	{
		string vendor = SelectedVendor();
		if (!(vendor == "adoptium"))
		{
			await PageBase.Api.StartTaskAsync("install_java", new
			{
				major = int.Parse(major),
				vendor = vendor
			});
		}
		else
		{
			await PageBase.Api.StartTaskAsync("download_java", new { major, vendor });
		}
		if (SettingsPage.FlyEnabled)
		{
			PageBase.Win?.FlyToTasks(anchor, "Java " + major);
		}
		PageBase.Toast(I18n.L("已加入队列"), I18n.L("正在下载 {0} Java {1}，进度看下载任务", vendor, major));
	}

	public override void OnEvent(BridgeEvent ev)
	{
		if (!(ev.Event == "finished") || !ev.Success)
		{
			return;
		}
		TaskRow taskRow = TaskStore.Get(ev.TaskId);
		if (taskRow != null && taskRow.Title.Contains("Java", StringComparison.OrdinalIgnoreCase))
		{
			PageBase.Run(async delegate
			{
				await ReloadListAsync(scan: false);
				await ReloadJavaOptionsAsync();
			});
		}
	}
}
