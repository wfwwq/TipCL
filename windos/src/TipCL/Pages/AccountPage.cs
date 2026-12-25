using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TipCL.Models;
using TipCL.Pages.Layout;
using TipCL.Services;

using TipCL.Core.Launcher.Layout;

namespace TipCL.Pages;

public sealed class AccountPage : PageBase
{
	private readonly SPanel _list = Ui.V(10.0);

	private readonly TextBlock _count = Ui.Muted("");

	private readonly ThumbTile _heroAvatar = new ThumbTile("?", 96.0, 14.0);

	private readonly Image _heroBody = new Image
	{
		Stretch = Stretch.Uniform,
		Height = 190.0
	};

	private readonly TextBlock _heroName = Ui.Txt(I18n.L("未登录"), 15.0, bold: true).Trim();

	private readonly TextBlock _heroKind = Ui.Small("");

	private string? _loginTask;

	private string? _authlibTask;

	private string? _nide8Task;

	private Dlg.Layer? _loginLayer;

	private TextBlock? _loginHint;

	private TextBlock? _loginCode;

	private string _loginUri = "";

	public override string Title => I18n.L("账号");

	public AccountPage()
	{
		Button button = Ui.Btn(I18n.L("添加离线账号"), BtnKind.Primary, delegate
		{
			PageBase.Run(AddOfflineAsync, I18n.L("添加失败"));
		}, "\ue710");
		Button button2 = Ui.Btn(I18n.L("微软登录"), BtnKind.Soft, delegate
		{
			PageBase.Run(MicrosoftLoginAsync, I18n.L("微软登录失败"));
		}, "\ue77b");
		Button button3 = Ui.Btn(I18n.L("皮肤站登录"), BtnKind.Chip, delegate
		{
			PageBase.Run(AuthlibLoginAsync, I18n.L("皮肤站登录失败"));
		}, "\uea18");
		Button button4 = Ui.Btn(I18n.L("统一通行证"), BtnKind.Chip, delegate
		{
			PageBase.Run(Nide8LoginAsync, I18n.L("统一通行证登录失败"));
		}, "\ue71b");
		Button button5 = Ui.IconBtn("\ue72c", I18n.L("刷新"), delegate
		{
			PageBase.Run(LoadAsync);
		});
		Grid grid = Ui.Section(I18n.L("账号"), I18n.L("启动游戏时使用标记为「当前」的账号"), Ui.H(8.0, _count.VCenter(), button5, button4, button3, button2, button));
		TipCL.Presentation.SimpleLayoutHost.Bind(grid, "account.methods", button4, button3);
		Grid grid2 = Ui.G(null, "Auto,*");
		grid2.Add(_heroAvatar, 0);
		grid2.Add(Ui.V(2.0, _heroName, _heroKind).VCenter().M(10.0, 0.0, 0.0, 0.0), 0, 1);
		Border border = Ui.Card(Ui.V(10.0, _heroBody, grid2));
		border.Width = 240.0;
		TipCL.Presentation.SimpleLayoutHost.Bind(border, "account.identity", _heroBody);
		_heroBody.Visibility = Visibility.Collapsed;
		RenderOptions.SetBitmapScalingMode(_heroBody, BitmapScalingMode.NearestNeighbor);
		// L4 分栏(设计 §4.E 第 9 处):左栏 = 头像卡(现状 Width=240),右栏 = 账号列表。
		// 现状那 14px 右外边距改成 14px 分隔条(卡片外边距去掉),两栏几何与改动前完全等价;
		// 比例存 v2 splits["account"]["hero"](比例模式下卡片改拉伸 + MinWidth 240,复位后回到 240 固定宽)
		PageLayoutHost grid3 = new PageLayoutHost("account", "hero", GridLength.Auto, new GridLength(1.0, GridUnitType.Star));
		grid3.SetLeft(border.VTop());
		grid3.SetRight(_list);
		// 布局自定义：账号操作与账号列表各成一个区块，默认顺序与可见性和旧版完全一致
		base.Content = new BlockHost("account", new List<BlockSpec>
		{
			new BlockSpec { Id = "header", Title = I18n.L("账号操作"), Content = grid },
			new BlockSpec { Id = "list", Title = I18n.L("账号列表"), Content = grid3 }
		}).Root;
	}

	protected override async Task LoadAsync()
	{
		List<AccountRow> list = (await PageBase.Api.TryCallAsync("get_account_rows", null, new List<AccountRow>())) ?? new List<AccountRow>();
		_ = AppServices.Window?.SyncAccountChipAsync();
		_list.Children.Clear();
		_count.Text = I18n.L("共 {0} 个", list.Count);
		if (list.Count == 0)
		{
			_list.Children.Add(Ui.Empty("\ue77b", I18n.L("还没有账号"), I18n.L("添加离线账号，或用微软 / 皮肤站 / 统一通行证登录")));
			await RenderHeroAsync(null);
			return;
		}
		foreach (AccountRow item in list)
		{
			_list.Children.Add(Row(item));
		}
		Motion.Stagger(_list, 22.0, 200.0, 10.0);
		await RenderHeroAsync(list.FirstOrDefault((AccountRow r) => r.Active) ?? list[0]);
	}

	private async Task RenderHeroAsync(AccountRow? acc)
	{
		_heroBody.Source = null;
		_heroBody.Visibility = Visibility.Collapsed;
		if (acc == null)
		{
			_heroName.Text = I18n.L("未登录");
			_heroKind.Text = I18n.L("先添加一个账号");
			_heroAvatar.SetUrl(null);
			return;
		}
		_heroName.Text = acc.Name;
		_heroKind.Text = TypeLabel(acc);
		if (!string.IsNullOrEmpty(acc.SkinFile))
		{
			AccountSkin accountSkin = await PageBase.Api.TryCallAsync<AccountSkin>("get_account_skin", new
			{
				name = acc.Name
			});
			byte[] array = SkinPng.Decode(accountSkin?.DataUrl);
			if (array != null)
			{
				_heroBody.Source = SkinPng.FrontView(array, accountSkin.Slim);
				_heroBody.Visibility = Visibility.Visible;
				_heroAvatar.SetUrl(null);
				return;
			}
		}
		SkinUrls skinUrls = await PageBase.Api.TryCallAsync<SkinUrls>("skin_urls", new
		{
			account_name = acc.Name
		});
		_heroAvatar.SetUrl(skinUrls?.Avatar ?? acc.Avatar);
		string text = skinUrls?.Body ?? acc.Body;
		if (!string.IsNullOrWhiteSpace(text))
		{
			BitmapSource bitmapSource = await Thumbs.LoadAsync(text, 190);
			if (bitmapSource != null)
			{
				_heroBody.Source = bitmapSource;
				_heroBody.Visibility = Visibility.Visible;
			}
		}
	}

	private static string TypeLabel(AccountRow acc)
	{
		return acc.Type switch
		{
			"microsoft" => I18n.L("微软"), 
			"offline" => I18n.L("离线"), 
			"authlib" => I18n.L("皮肤站"), 
			"nide8" => I18n.L("统一通行证"), 
			_ => (!string.IsNullOrEmpty(acc.Api)) ? I18n.L("皮肤站") : (string.IsNullOrEmpty(acc.Type) ? I18n.L("其他") : acc.Type), 
		};
	}

	private UIElement Row(AccountRow acc)
	{
		ThumbTile thumbTile = new ThumbTile(acc.Name, 40.0, 20.0);
		thumbTile.SetUrl(string.IsNullOrEmpty(acc.SkinFile) ? acc.Avatar : null);
		string text = TypeLabel(acc);
		SPanel sPanel = Ui.H(7.0, Ui.Txt(acc.Name, 13.5, bold: true).Trim().VCenter(), acc.Active ? Ui.Tag(I18n.L("当前"), "B.OnAccentStrong", "B.AccentStrong") : null, Ui.Tag(text), string.IsNullOrEmpty(acc.SkinFile) ? null : Ui.Tag(I18n.L("自定义皮肤"), "B.OnOk", "B.Ok"));
		string text2 = (string.IsNullOrEmpty(acc.Uuid) ? (text + I18n.L("账号")) : ("UUID " + acc.Uuid));
		if (text2.Length > 40)
		{
			text2 = text2.Substring(0, 40) + "…";
		}
		SPanel sPanel2 = Ui.H(6.0);
		if (acc.Type == "offline")
		{
			sPanel2.Children.Add(Ui.Btn(I18n.L("皮肤"), BtnKind.Chip, delegate
			{
				PageBase.Run(() => EditSkinAsync(acc), I18n.L("皮肤没能保存"));
			}, "\ueb9f"));
		}
		if (!acc.Active)
		{
			sPanel2.Children.Add(Ui.Btn(I18n.L("设为当前"), BtnKind.Soft, delegate
			{
				PageBase.Run(() => SetActiveAsync(acc.Name), I18n.L("切换失败"));
			}, "\ue73e"));
		}
		sPanel2.Children.Add(Ui.Btn(I18n.L("删除"), BtnKind.Ghost, delegate
		{
			PageBase.Run(() => DeleteAsync(acc), I18n.L("删除失败"));
		}));
		sPanel2.VCenter();
		Grid grid = Ui.G(null, "Auto,*,Auto");
		grid.Add(thumbTile.M(0.0, 0.0, 12.0), 0);
		grid.Add(Ui.V(3.0, sPanel, Ui.Small(text2)).VCenter(), 0, 1);
		grid.Add(sPanel2, 0, 2);
		TipCL.Presentation.SimpleLayoutHost.Bind(grid, "account.row", sPanel, sPanel2);
		Border border = Ui.RowCard(grid);
		Motion.HoverLift(border, 1.004, 1.0, 16.0);
		return border;
	}

	private async Task SetActiveAsync(string name)
	{
		await PageBase.Api.CallAsync<object>("set_active_account", new { name });
		PageBase.Toast(I18n.L("已切换"), I18n.L("当前账号：{0}", name), ToastKind.Success);
		await LoadAsync();
	}

	private async Task DeleteAsync(AccountRow acc)
	{
		if (await Dlg.Confirm(I18n.L("删除账号"), I18n.L("将删除「{0}」。微软账号的刷新令牌也会一并丢失，需要重新走设备码登录。", acc.Name), I18n.L("删除"), I18n.L("取消"), danger: true))
		{
			await PageBase.Api.CallAsync<object>("remove_account", new
			{
				name = acc.Name
			});
			PageBase.Toast(I18n.L("已删除"), acc.Name, ToastKind.Success);
			await LoadAsync();
		}
	}

	private async Task AddOfflineAsync()
	{
		TextBox name = Ui.Input(I18n.L("例如 Steve"));
		ComboBox skin = Ui.Combo(new string[3]
		{
			I18n.L("默认"),
			"Steve",
			"Alex"
		});
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("离线模式，无正版验证")), name, Ui.Field(I18n.L("默认皮肤"), skin, null, 78.0));
		if (await Dlg.Ask(I18n.L("添加离线账号"), body, I18n.L("添加")))
		{
			if (string.IsNullOrWhiteSpace(name.Text))
			{
				PageBase.Toast(I18n.L("缺少名字"), I18n.L("请填写离线角色名"), ToastKind.Warning);
				return;
			}
			BridgeClient api = PageBase.Api;
			string username = name.Text.Trim();
			string text = skin.Str();
			string skin2 = ((text == "Steve") ? "steve" : ((!(text == "Alex")) ? "default" : "alex"));
			Dictionary<string, System.Text.Json.JsonElement> added = await api.CallAsync<Dictionary<string, System.Text.Json.JsonElement>>("add_offline_account", new
			{
				username = username,
				skin = skin2
			});
			bool existed = added != null && added.TryGetValue("existed", out System.Text.Json.JsonElement flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
			if (existed)
			{
				PageBase.Toast(I18n.L("已合并到同名账号"), username, ToastKind.Warning);
			}
			else
			{
				PageBase.Toast(I18n.L("已添加"), username, ToastKind.Success);
			}
			await LoadAsync();
		}
	}

	private async Task EditSkinAsync(AccountRow acc)
	{
		string text = await EditSkinCoreAsync(acc, "");
		if (!string.IsNullOrEmpty(text))
		{
			PageBase.Toast(I18n.L("皮肤已更新"), text, ToastKind.Success);
		}
		await LoadAsync();
	}

	internal static async Task<string> EditSkinExternalAsync(AccountRow acc, string presetPath)
	{
		string message = await EditSkinCoreAsync(acc, presetPath);
		if (AppServices.Window?.GetPage("account") is AccountPage accountPage)
		{
			await accountPage.RefreshAsync();
		}
		return message;
	}

	private static async Task<string> EditSkinCoreAsync(AccountRow acc, string presetPath)
	{
		BridgeClient Api = AppServices.Client;
		AccountSkin current = (await Api.TryCallAsync<AccountSkin>("get_account_skin", new
		{
			name = acc.Name
		})) ?? new AccountSkin();
		string picked = presetPath ?? "";
		bool clear = false;
		Image preview = new Image
		{
			Height = 200.0,
			Stretch = Stretch.Uniform
		};
		RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.NearestNeighbor);
		TextBlock previewHint = Ui.Muted(I18n.L("还没设皮肤")).Center();
		TextBlock fileLabel = Ui.Small(string.IsNullOrEmpty(current.SkinFile) ? I18n.L("游戏默认皮肤") : current.SkinFile).Center();
		ComboBox model = Ui.Combo(new string[2]
		{
			I18n.L("宽臂（Steve）"),
			I18n.L("细臂（Alex）")
		}, current.Slim ? I18n.L("细臂（Alex）") : I18n.L("宽臂（Steve）"));
		Button clearBtn = Ui.Btn(I18n.L("清除，用游戏默认"), BtnKind.Chip, null, "\ue74d");
		clearBtn.IsEnabled = !string.IsNullOrEmpty(current.SkinFile) || picked.Length > 0;
		if (picked.Length > 0)
		{
			fileLabel.Text = picked;
		}
		Button button = Ui.Btn(I18n.L("选择 PNG"), BtnKind.Primary, delegate
		{
			string text2 = Dlg.PickFile(I18n.L("PNG 图片 (*.png)|*.png"), I18n.L("选择皮肤 PNG"));
			if (text2 != null)
			{
				picked = text2;
				clear = false;
				clearBtn.IsEnabled = true;
				fileLabel.Text = text2;
				Refresh();
			}
		}, "\ueb9f");
		clearBtn.Click += delegate
		{
			picked = "";
			clear = true;
			clearBtn.IsEnabled = false;
			fileLabel.Text = I18n.L("保存后清除，恢复游戏默认皮肤");
			Refresh();
		};
		model.SelectionChanged += delegate
		{
			Refresh();
		};
		Refresh();
		Border border = Ui.Pane(new Grid
		{
			Children = 
			{
				(UIElement)previewHint,
				(UIElement)preview
			}
		}, "B.Paper2", 10.0, 10.0);
		border.Width = 150.0;
		SPanel body = Ui.V(10.0, Ui.Muted(I18n.L("64x64 或 64x32 的 PNG。进游戏后由启动器自带的本地皮肤服务发给游戏，不需要联网。")).Wrap(), border.Center(), fileLabel, Ui.H(8.0, button, clearBtn), Ui.Field(I18n.L("手臂模型"), model, null, 78.0));
		if (!(await Dlg.Ask(I18n.L("「{0}」的皮肤", acc.Name), body, I18n.L("保存"), I18n.L("取消"), danger: false, 460.0)))
		{
			return "";
		}
		if (clear)
		{
			await Api.CallAsync<object>("set_account_skin", new
			{
				name = acc.Name
			});
			return I18n.L("已清除，回到游戏默认皮肤");
		}
		string text = picked;
		if (text.Length == 0 && current.SkinFile.Length == 0)
		{
			return "";
		}
		await Api.CallAsync<object>("set_account_skin", new
		{
			name = acc.Name,
			path = text,
			model = ((model.SelectedIndex == 1) ? "slim" : "classic"),
			data = ((text.Length == 0) ? current.DataUrl : "")
		});
		return I18n.L("下次启动游戏时生效");
		void Refresh()
		{
			if (clear)
			{
				preview.Source = null;
				previewHint.Text = I18n.L("保存后清除，恢复游戏默认皮肤");
				previewHint.Visibility = Visibility.Visible;
			}
			else
			{
				byte[] array = SourcePng();
				BitmapSource bitmapSource = ((array == null) ? null : SkinPng.FrontView(array, model.SelectedIndex == 1));
				preview.Source = bitmapSource;
				previewHint.Visibility = ((bitmapSource != null) ? Visibility.Collapsed : Visibility.Visible);
				previewHint.Text = ((array == null) ? I18n.L("还没设皮肤") : I18n.L("这张图读不出来"));
			}
		}
		byte[]? SourcePng()
		{
			if (picked.Length > 0)
			{
				try
				{
					return File.ReadAllBytes(picked);
				}
				catch
				{
					return null;
				}
			}
			return SkinPng.Decode(current.DataUrl);
		}
	}

	private async Task MicrosoftLoginAsync()
	{
		if (_loginLayer != null)
		{
			return;
		}
		TextBlock textBlock = Ui.Muted(I18n.L("正在获取登录代码…"));
		textBlock.TextWrapping = TextWrapping.Wrap;
		TextBlock textBlock2 = new TextBlock
		{
			FontSize = 26.0,
			FontWeight = FontWeights.Bold,
			Text = "------"
		};
		textBlock2.SetResourceReference(TextBlock.ForegroundProperty, "B.AccentText");
		_loginHint = textBlock;
		_loginCode = textBlock2;
		_loginUri = "";
		Button button = Ui.Btn(I18n.L("复制代码"), BtnKind.Chip, delegate
		{
			try
			{
				TextBlock loginCode = _loginCode;
				if (loginCode != null)
				{
					Clipboard.SetText(loginCode.Text);
				}
				PageBase.Toast(I18n.L("已复制"), I18n.L("代码已放进剪贴板"), ToastKind.Success);
			}
			catch
			{
			}
		}, "\ue8c8");
		Button button2 = Ui.Btn(I18n.L("打开浏览器"), BtnKind.Primary, delegate
		{
			if (!string.IsNullOrEmpty(_loginUri))
			{
				Ui.OpenUrl(_loginUri);
			}
		}, "\ue71b");
		SPanel body = Ui.V(10.0, textBlock, textBlock2, Ui.H(8.0, button, button2));
		_loginLayer = Dlg.Panel(I18n.L("微软账号登录"), body, 460.0, delegate
		{
			_loginLayer = null;
			if (_loginTask != null)
			{
				_ = PageBase.Api.MutateAsync("cancel_task", new
				{
					task_id = _loginTask
				}, I18n.L("取消登录失败"));
			}
		}, dismissable: false);
		_loginTask = await PageBase.Api.StartTaskAsync("start_microsoft_login");
	}

	private async Task AuthlibLoginAsync()
	{
		List<AuthlibPreset> presets = (await PageBase.Api.TryCallAsync("authlib_presets", null, new List<AuthlibPreset>())) ?? new List<AuthlibPreset>();
		TextBox api = Ui.Input("https://littleskin.cn/api/yggdrasil", presets.FirstOrDefault()?.Api ?? "");
		TextBox user = Ui.Input(I18n.L("邮箱 / 用户名"));
		PasswordBox pw = Ui.Pw();
		ComboBox pick = Ui.Combo(presets.Select((AuthlibPreset p) => p.Name));
		pick.SelectionChanged += delegate
		{
			AuthlibPreset authlibPreset = presets.FirstOrDefault((AuthlibPreset p) => p.Name == pick.Str());
			if (authlibPreset != null)
			{
				api.Text = authlibPreset.Api;
			}
		};
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("选择皮肤站，或直接填 Yggdrasil API 地址")), pick, api, user, pw);
		if (await Dlg.Ask(I18n.L("皮肤站登录"), body, I18n.L("登录")))
		{
			if (string.IsNullOrWhiteSpace(api.Text) || string.IsNullOrWhiteSpace(user.Text))
			{
				PageBase.Toast(I18n.L("填写不完整"), I18n.L("API 地址和用户名都不能为空"), ToastKind.Warning);
				return;
			}
			_authlibTask = await PageBase.Api.StartTaskAsync("start_authlib_login", new
			{
				api = api.Text.Trim(),
				username = user.Text.Trim(),
				password = (pw.Password ?? "")
			});
			PageBase.Toast(I18n.L("正在登录"), I18n.L("皮肤站验证中，结果看下载任务"));
		}
	}

	private async Task Nide8LoginAsync()
	{
		TextBox sid = Ui.Input(I18n.L("服务器 ID / 链接"));
		TextBox user = Ui.Input(I18n.L("用户名"));
		PasswordBox pw = Ui.Pw();
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("填 32 位服务器 ID，或把含该 ID 的链接贴进来")), sid, user, pw);
		if (await Dlg.Ask(I18n.L("统一通行证登录"), body, I18n.L("登录")))
		{
			if (string.IsNullOrWhiteSpace(sid.Text))
			{
				PageBase.Toast(I18n.L("缺少服务器 ID"), I18n.L("请填写统一通行证服务器 ID"), ToastKind.Warning);
				Motion.Shake(sid);
			}
			else
			{
				_nide8Task = await PageBase.Api.StartTaskAsync("start_nide8_login", new
				{
					server_id = sid.Text.Trim(),
					username = (user.Text?.Trim() ?? ""),
					password = (pw.Password ?? "")
				});
				PageBase.Toast(I18n.L("正在登录"), I18n.L("统一通行证验证中，结果看下载任务"));
			}
		}
	}

	public override void OnEvent(BridgeEvent ev)
	{
		switch (ev.Event)
		{
		case "login_code":
			if (_loginLayer != null)
			{
				_loginUri = ev.Uri;
				if (_loginCode != null)
				{
					_loginCode.Text = ev.Code;
				}
				if (_loginHint != null)
				{
					_loginHint.Text = I18n.L("在浏览器打开下面的地址并输入代码：\n") + ev.Uri;
				}
			}
			break;
		case "login_status":
			if (_loginHint != null)
			{
				_loginHint.Text = ev.Text;
			}
			break;
		case "finished":
			if (ev.TaskId == _loginTask)
			{
				_loginTask = null;
				if (ev.Success)
				{
					_loginLayer?.Close();
					_loginLayer = null;
					PageBase.Toast(I18n.L("登录成功"), I18n.L("微软账号已加入列表"), ToastKind.Success);
					PageBase.Run(LoadAsync);
				}
				else if (_loginHint != null)
				{
					_loginHint.Text = ev.Message;
				}
			}
			else if (ev.TaskId == _authlibTask)
			{
				_authlibTask = null;
				if (ev.Success)
				{
					PageBase.Toast(I18n.L("登录成功"), I18n.L("皮肤站账号已加入列表"), ToastKind.Success);
					PageBase.Run(LoadAsync);
				}
				else
				{
					PageBase.Toast(I18n.L("登录失败"), ev.Message, ToastKind.Error);
				}
			}
			else if (ev.TaskId == _nide8Task)
			{
				_nide8Task = null;
				if (ev.Success)
				{
					PageBase.Toast(I18n.L("登录成功"), I18n.L("统一通行证账号已加入列表"), ToastKind.Success);
					PageBase.Run(LoadAsync);
				}
				else
				{
					PageBase.Toast(I18n.L("登录失败"), ev.Message, ToastKind.Error);
				}
			}
			break;
		}
	}
}
