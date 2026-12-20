using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TipCL.App.Common;
using TipCL.App.Controls;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;

namespace TipCL.App.Pages;

// 账号页(移植自 Windows 版 Pages/AccountPage.cs):
// 顶部操作区(添加离线 / 微软 / 皮肤站 / 统一通行证 / 刷新)+ 英雄卡(头像 + 皮肤正面图)
// + 账号行(首字母圆 + 名称 + 标签 + 皮肤/设为当前/删除)。
// 与 Windows 的差异:登录进度用本页自建模态窗(Windows 走 Dlg.Panel 的模型层,Linux Dlg 暂无该形态)。
public sealed class AccountPage : PageBase
{
    private sealed class AccountRow
    {
        public string Name = "";
        public string Type = "";
        public string Uuid = "";
        public string Api = "";
        public string Avatar = "";
        public string Body = "";
        public string SkinFile = "";
        public string SkinModel = "";
        public bool Active;
    }

    private readonly StackPanel _list = UiClass.V(10);

    private readonly TextBlock _count = UiClass.Muted("");

    private readonly AvatarTile _heroAvatar = new("?", 96, 48);

    private readonly Image _heroBody = new() { Stretch = Stretch.Uniform, Height = 190 };

    private readonly TextBlock _heroName = UiClass.Txt(I18nCore.Tr("未登录"), 15, bold: true).Trim();

    private readonly TextBlock _heroKind = UiClass.Small("");

    private Window? _loginWin;

    private TextBlock? _loginHint;

    private TextBlock? _loginCode;

    private string _loginUri = "";

    private string _loginTask = "";

    private string _authlibTask = "";

    private string _nide8Task = "";

    private bool _eventWired;

    public AccountPage() : base("account", I18nCore.Tr("账号"))
    {
        var addOffline = UiClass.Btn(I18nCore.Tr("添加离线账号"), BtnKind.Primary, (_, _) => RunSafe(AddOfflineAsync, I18nCore.Tr("添加失败")));
        var msLogin = UiClass.Btn(I18nCore.Tr("微软登录"), BtnKind.Soft, (_, _) => RunSafe(MicrosoftLoginAsync, I18nCore.Tr("微软登录失败")));
        var authlib = UiClass.Btn(I18nCore.Tr("皮肤站登录"), BtnKind.Chip, (_, _) => RunSafe(AuthlibLoginAsync, I18nCore.Tr("皮肤站登录失败")));
        var nide8 = UiClass.Btn(I18nCore.Tr("统一通行证"), BtnKind.Chip, (_, _) => RunSafe(Nide8LoginAsync, I18nCore.Tr("统一通行证登录失败")));
        var refresh = UiClass.IconBtn("Refresh", I18nCore.Tr("刷新"), (_, _) => RunSafe(LoadAccountsAsync, ""));

        var header = UiClass.Section(I18nCore.Tr("账号"), I18nCore.Tr("启动游戏时使用标记为「当前」的账号"),
            UiClass.H(8, _count.VCenter(), refresh, nide8, authlib, msLogin, addOffline));
        TipCL.Presentation.SimpleLayoutHost.Bind(header, "account.methods", nide8, authlib);

        _heroBody.IsVisible = false;
        var heroCard = UiClass.Card(UiClass.V(10, _heroBody,
            UiClass.G(null, "Auto,*")
                .Add(_heroAvatar, 0, 0)
                .Add(UiClass.V(2, _heroName, _heroKind).VCenter().Mk(10, 0, 0, 0), 0, 1)));
        heroCard.Width = 240;
        TipCL.Presentation.SimpleLayoutHost.Bind(heroCard, "account.identity", _heroBody);

        // R32-LINSPLIT:分栏(设计 §4.E 第 9 处)= 左栏头像卡(现状 Width=240)+ 14px 分隔条 + 账号列表。
        // 现状那 14px 右外边距改成 14px 分隔条(卡片外边距去掉)⇒ 两栏几何与改动前完全等价
        // (左栏仍 240,列表仍从 x=254 起);比例存 v2 splits["account"]["hero"]。
        // 声明列宽用 Auto:与 Windows 源一致(现状就是 Auto)—— 无存储比例时保持 Auto(逐像素不变),
        // 只有拖过之后才切成星号比例。
        var body = new PageLayoutHost("account", "hero", GridLength.Auto, new GridLength(1.0, GridUnitType.Star));
        body.SetLeft(heroCard.VTop());
        body.SetRight(_list);

        // [R35 lin-l5] §5.5:「账号卡」改名「账号列表」(id 不变,默认布局不变)
        Body = new BlockHost("account", new List<BlockSpec>
        {
            new() { Id = "header", Title = I18nCore.Tr("账号操作"), Content = header },
            new() { Id = "list", Title = I18nCore.Tr("账号列表"), Content = body },
        }).Root;
    }

    protected override void OnCreate()
    {
        if (!_eventWired)
        {
            _eventWired = true;
            // 登录进度/用户码靠事件流推进;订阅后统一回 UI 线程处理
            Api.BridgeEvent += ev => Avalonia.Threading.Dispatcher.UIThread.Post(() => OnEvent(ev));
        }
        _ = LoadAccountsAsync();
    }

    protected override void OnActivate() => _ = LoadAccountsAsync();

    // ————— 数据 —————

    private async Task LoadAccountsAsync()
    {
        var rows = await Api.TryCallAsync<List<object>>("get_account_rows", new List<object>());
        var accounts = (rows ?? new List<object>()).Select(r =>
        {
            var d = Py.D(r);
            return new AccountRow
            {
                Name = Py.S(d.Get("name")),
                Type = Py.S(d.Get("type")),
                Uuid = Py.S(d.Get("uuid")),
                Api = Py.S(d.Get("api")),
                Avatar = Py.S(d.Get("avatar")),
                Body = Py.S(d.Get("body")),
                SkinFile = Py.S(d.Get("skin_file")),
                SkinModel = Py.S(d.Get("skin_model")),
                Active = Py.Truthy(d.Get("active")),
            };
        }).ToList();

        _list.Children.Clear();
        _count.Text = $"共 {accounts.Count} 个";
        if (accounts.Count == 0)
        {
            _list.Children.Add(UiClass.Empty("User", I18nCore.Tr("还没有账号"), "添加离线账号,或用微软 / 皮肤站 / 统一通行证登录"));
            await RenderHeroAsync(null);
            return;
        }
        foreach (var acc in accounts)
            _list.Children.Add(Row(acc));
        Motion.Stagger(_list, 22);
        await RenderHeroAsync(accounts.FirstOrDefault(a => a.Active) ?? accounts[0]);
    }

    private async Task RenderHeroAsync(AccountRow? acc)
    {
        _heroBody.Source = null;
        _heroBody.IsVisible = false;
        if (acc == null)
        {
            _heroName.Text = I18nCore.Tr("未登录");
            _heroKind.Text = I18nCore.Tr("先添加一个账号");
            _heroAvatar.SetUrl(null);
            return;
        }
        _heroName.Text = acc.Name;
        _heroKind.Text = TypeLabel(acc);

        // 自定义皮肤优先用本地 PNG 渲染正面图(纯本地,不需联网)
        if (acc.SkinFile.Length > 0)
        {
            var skin = await Api.TryCallAsync<PyDict>("get_account_skin", null, new PyDict { ["name"] = acc.Name });
            byte[]? png = SkinPng.Decode(skin != null ? Py.S(skin.Get("data_url")) : null);
            var front = png != null ? SkinPng.FrontView(png, acc.SkinModel == "slim") : null;
            if (front != null)
            {
                _heroBody.Source = front;
                _heroBody.IsVisible = true;
                _heroAvatar.SetUrl(null);
                return;
            }
        }

        var urls = await Api.TryCallAsync<PyDict>("skin_urls", null, new PyDict { ["account_name"] = acc.Name });
        string avatar = urls != null ? Py.S(urls.Get("avatar")) : acc.Avatar;
        string bodyUrl = urls != null ? Py.S(urls.Get("body")) : acc.Body;
        _heroAvatar.SetUrl(avatar.Length > 0 ? avatar : acc.Avatar);
        if (bodyUrl.Length > 0)
        {
            Bitmap? bmp = await Thumbs.LoadAsync(bodyUrl, 190);
            if (bmp != null)
            {
                _heroBody.Source = bmp;
                _heroBody.IsVisible = true;
            }
        }
    }

    private static string TypeLabel(AccountRow acc) => acc.Type switch
    {
        "microsoft" => I18nCore.Tr("微软"),
        "offline" => I18nCore.Tr("离线"),
        "authlib" => I18nCore.Tr("皮肤站"),
        "nide8" => I18nCore.Tr("统一通行证"),
        _ => acc.Api.Length > 0 ? I18nCore.Tr("皮肤站") : (acc.Type.Length == 0 ? I18nCore.Tr("其他") : acc.Type),
    };

    private Control Row(AccountRow acc)
    {
        var tile = new AvatarTile(acc.Name, 40, 20);
        tile.SetUrl(acc.SkinFile.Length == 0 ? acc.Avatar : null);

        string label = TypeLabel(acc);
        var tags = UiClass.H(7,
            UiClass.Txt(acc.Name, 13.5, bold: true).Trim().VCenter(),
            acc.Active ? UiClass.Tag(I18nCore.Tr("当前"), "B.OnAccentStrong", "B.AccentStrong") : null,
            UiClass.Tag(label),
            acc.SkinFile.Length == 0 ? null : UiClass.Tag(I18nCore.Tr("自定义皮肤"), "B.OnOk", "B.Ok"));
        string sub = acc.Uuid.Length == 0 ? label + I18nCore.Tr("账号") : "UUID " + acc.Uuid;
        if (sub.Length > 40)
            sub = sub[..40] + "...";

        var ops = UiClass.H(6);
        if (acc.Type == "offline")
            ops.Children.Add(UiClass.Btn(I18nCore.Tr("皮肤"), BtnKind.Chip, (_, _) => RunSafe(() => EditSkinAsync(acc), I18nCore.Tr("皮肤没能保存"))));
        if (!acc.Active)
            ops.Children.Add(UiClass.Btn(I18nCore.Tr("设为当前"), BtnKind.Soft, (_, _) => RunSafe(() => SetActiveAsync(acc.Name), I18nCore.Tr("切换失败"))));
        ops.Children.Add(UiClass.Btn(I18nCore.Tr("删除"), BtnKind.Ghost, (_, _) => RunSafe(() => DeleteAsync(acc), I18nCore.Tr("删除失败"))));
        ops.VCenter();

        var grid = UiClass.G(null, "Auto,*,Auto");
        grid.Add(tile.Mk(0, 0, 12, 0), 0, 0);
        grid.Add(UiClass.V(3, tags, UiClass.Small(sub)).VCenter(), 0, 1);
        grid.Add(ops, 0, 2);
        TipCL.Presentation.SimpleLayoutHost.Bind(grid, "account.row", tags, ops);

        var card = UiClass.RowCard(grid);
        Motion.HoverLift(card, 1.004);
        return card;
    }

    // ————— 操作 —————

    private async Task SetActiveAsync(string name)
    {
        await Api.CallAsync<object>("set_active_account", new PyDict { ["name"] = name });
        Toast(I18nCore.Tr("已切换"), "当前账号:" + name, ToastKind.Success);
        await LoadAccountsAsync();
    }

    private async Task DeleteAsync(AccountRow acc)
    {
        if (!await Dlg.Confirm(I18nCore.Tr("删除账号"),
                $"将删除「{acc.Name}」。微软账号的刷新令牌也会一并丢失,需要重新走设备码登录。",
                I18nCore.Tr("删除"), I18nCore.Tr("取消"), danger: true))
            return;
        await Api.CallAsync<object>("remove_account", new PyDict { ["name"] = acc.Name });
        Toast(I18nCore.Tr("已删除"), acc.Name, ToastKind.Success);
        await LoadAccountsAsync();
    }

    private async Task AddOfflineAsync()
    {
        var name = UiClass.Input(I18nCore.Tr("例如 Steve"));
        var skin = UiClass.Combo(new[] { I18nCore.Tr("默认"), "Steve", "Alex" });
        var body = UiClass.V(8, UiClass.Muted("离线模式,无正版验证"), name, UiClass.Field(I18nCore.Tr("默认皮肤"), skin, null, 78));
        if (!await Dlg.Ask(I18nCore.Tr("添加离线账号"), body, I18nCore.Tr("添加")))
            return;
        string username = name.Text?.Trim() ?? "";
        if (username.Length == 0)
        {
            Toast(I18nCore.Tr("缺少名字"), I18nCore.Tr("请填写离线角色名"), ToastKind.Warning);
            return;
        }
        string picked = skin.SelectedItem as string ?? I18nCore.Tr("默认");
        string skinKey = picked == "Steve" ? "steve" : picked == "Alex" ? "alex" : "default";
        var added = await Api.CallAsync<PyDict>("add_offline_account", new PyDict { ["username"] = username, ["skin"] = skinKey });
        if (added != null && Py.Truthy(added.Get("existed")))
            Toast(I18nCore.Tr("已合并到同名账号"), username, ToastKind.Warning);
        else
            Toast(I18nCore.Tr("已添加"), username, ToastKind.Success);
        await LoadAccountsAsync();
    }

    private async Task EditSkinAsync(AccountRow acc)
    {
        var current = await Api.TryCallAsync<PyDict>("get_account_skin", null, new PyDict { ["name"] = acc.Name });
        string currentFile = current != null ? Py.S(current.Get("skin_file")) : "";
        bool currentSlim = current != null && Py.Truthy(current.Get("slim"));
        string picked = "";
        bool clear = false;

        var preview = new Image { Height = 200, Stretch = Stretch.Uniform, IsVisible = false };
        var previewHint = UiClass.Muted(I18nCore.Tr("还没设皮肤")).Center();
        var fileLabel = UiClass.Small(currentFile.Length == 0 ? I18nCore.Tr("游戏默认皮肤") : currentFile).Center();
        var model = UiClass.Combo(new[] { "宽臂(Steve)", "细臂(Alex)" }, currentSlim ? "细臂(Alex)" : "宽臂(Steve)");
        var clearBtn = UiClass.Btn("清除,用游戏默认", BtnKind.Chip, null);
        clearBtn.IsEnabled = currentFile.Length > 0;

        var pane = UiClass.Pane(new Panel { Children = { previewHint, preview } }, "B.Paper2", 10, 10);
        pane.Width = 150;

        var pick = UiClass.Btn(I18nCore.Tr("选择 PNG"), BtnKind.Primary, async (_, _) =>
        {
            string? p = await Dlg.PickFile(I18nCore.Tr("选择皮肤 PNG"), "*.png");
            if (string.IsNullOrEmpty(p)) return;
            picked = p;
            clear = false;
            clearBtn.IsEnabled = true;
            fileLabel.Text = p;
            Refresh();
        });
        clearBtn.Click += (_, _) =>
        {
            picked = "";
            clear = true;
            clearBtn.IsEnabled = false;
            fileLabel.Text = "保存后清除,恢复游戏默认皮肤";
            Refresh();
        };
        model.SelectionChanged += (_, _) => Refresh();

        void Refresh()
        {
            if (clear)
            {
                preview.Source = null;
                preview.IsVisible = false;
                previewHint.IsVisible = true;
                previewHint.Text = "保存后清除,恢复游戏默认皮肤";
                return;
            }
            byte[]? src = SourcePng();
            var bmp = src != null ? SkinPng.FrontView(src, model.SelectedItem as string == "细臂(Alex)") : null;
            preview.Source = bmp;
            preview.IsVisible = bmp != null;
            previewHint.IsVisible = bmp == null;
            previewHint.Text = src == null ? I18nCore.Tr("还没设皮肤") : I18nCore.Tr("这张图读不出来");
        }

        byte[]? SourcePng()
        {
            if (picked.Length > 0)
            {
                try { return System.IO.File.ReadAllBytes(picked); }
                catch { return null; }
            }
            return SkinPng.Decode(current != null ? Py.S(current.Get("data_url")) : null);
        }

        Refresh();

        var body = UiClass.V(10,
            UiClass.Muted("64x64 或 64x32 的 PNG。进游戏后由启动器自带的本地皮肤服务发给游戏,不需要联网。").Wrap(),
            pane.Center(), fileLabel,
            UiClass.H(8, pick, clearBtn),
            UiClass.Field(I18nCore.Tr("手臂模型"), model, null, 78));
        if (!await Dlg.Ask($"「{acc.Name}」的皮肤", body, I18nCore.Tr("保存"), I18nCore.Tr("取消"), width: 460))
            return;

        if (clear)
        {
            await Api.CallAsync<object>("set_account_skin", new PyDict { ["name"] = acc.Name });
            Toast(I18nCore.Tr("皮肤已更新"), "已清除,回到游戏默认皮肤", ToastKind.Success);
            await LoadAccountsAsync();
            return;
        }
        if (picked.Length == 0 && currentFile.Length == 0)
            return;
        await Api.CallAsync<object>("set_account_skin", new PyDict
        {
            ["name"] = acc.Name,
            ["path"] = picked,
            ["model"] = model.SelectedItem as string == "细臂(Alex)" ? "slim" : "classic",
        });
        Toast(I18nCore.Tr("皮肤已更新"), I18nCore.Tr("下次启动游戏时生效"), ToastKind.Success);
        await LoadAccountsAsync();
    }

    // ————— 登录 —————

    private async Task MicrosoftLoginAsync()
    {
        if (_loginWin != null)
            return;
        _loginHint = UiClass.Muted("正在获取登录代码...").Wrap();
        _loginCode = UiClass.Txt("------", 26, bold: true, "B.AccentText");
        _loginUri = "";
        var copy = UiClass.Btn(I18nCore.Tr("复制代码"), BtnKind.Chip, async (_, _) =>
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip != null && _loginCode != null)
                await clip.SetTextAsync(_loginCode.Text ?? "");
            Toast(I18nCore.Tr("已复制"), I18nCore.Tr("代码已放进剪贴板"), ToastKind.Success);
        });
        var openBtn = UiClass.Btn(I18nCore.Tr("打开浏览器"), BtnKind.Primary, (_, _) => OpenUrl(_loginUri));
        var body = UiClass.V(10, _loginHint, _loginCode, UiClass.H(8, copy, openBtn));
        _loginWin = BuildModal(I18nCore.Tr("微软账号登录"), body, 460, onClosed: () =>
        {
            _loginWin = null;
            if (_loginTask.Length > 0)
            {
                Api.CancelTask(_loginTask);
                _loginTask = "";
            }
        });
        var host = Dlg.Owner ?? TopLevel.GetTopLevel(this) as Window;
        if (host == null)
        {
            _loginWin = null;
            return;
        }
        _ = _loginWin.ShowDialog(host);
        _loginTask = await Api.CallAsync<string>("start_microsoft_login") ?? "";
    }

    private async Task AuthlibLoginAsync()
    {
        var presets = await Api.TryCallAsync<List<object>>("authlib_presets", new List<object>()) ?? new List<object>();
        var presetNames = presets.Select(p => Py.S(Py.D(p).Get("name"))).Where(n => n.Length > 0).ToList();
        var api = UiClass.Input("https://littleskin.cn/api/yggdrasil",
            presets.Count > 0 ? Py.S(Py.D(presets[0]).Get("api")) : "");
        var user = UiClass.Input(I18nCore.Tr("邮箱 / 用户名"));
        var pw = UiClass.Pw();
        var pick = UiClass.Combo(presetNames);
        pick.SelectionChanged += (_, _) =>
        {
            string name = pick.SelectedItem as string ?? "";
            var hit = presets.FirstOrDefault(p => Py.S(Py.D(p).Get("name")) == name);
            if (hit != null)
                api.Text = Py.S(Py.D(hit).Get("api"));
        };
        var body = UiClass.V(8, UiClass.Muted("选择皮肤站,或直接填 Yggdrasil API 地址"), pick, api, user, pw);
        if (!await Dlg.Ask(I18nCore.Tr("皮肤站登录"), body, I18nCore.Tr("登录")))
            return;
        if (api.Text?.Trim().Length is null or 0 || user.Text?.Trim().Length is null or 0)
        {
            Toast(I18nCore.Tr("填写不完整"), I18nCore.Tr("API 地址和用户名都不能为空"), ToastKind.Warning);
            return;
        }
        _authlibTask = await Api.CallAsync<string>("start_authlib_login", new PyDict
        {
            ["api"] = api.Text.Trim(),
            ["username"] = user.Text.Trim(),
            ["password"] = pw.Text ?? "",
        }) ?? "";
        Toast(I18nCore.Tr("正在登录"), "皮肤站验证中,结果看下载任务");
    }

    private async Task Nide8LoginAsync()
    {
        var sid = UiClass.Input(I18nCore.Tr("服务器 ID / 链接"));
        var user = UiClass.Input(I18nCore.Tr("用户名"));
        var pw = UiClass.Pw();
        var body = UiClass.V(8, UiClass.Muted("填 32 位服务器 ID,或把含该 ID 的链接贴进来"), sid, user, pw);
        if (!await Dlg.Ask(I18nCore.Tr("统一通行证登录"), body, I18nCore.Tr("登录")))
            return;
        if (sid.Text?.Trim().Length is null or 0)
        {
            Toast(I18nCore.Tr("缺少服务器 ID"), I18nCore.Tr("请填写统一通行证服务器 ID"), ToastKind.Warning);
            return;
        }
        _nide8Task = await Api.CallAsync<string>("start_nide8_login", new PyDict
        {
            ["server_id"] = sid.Text.Trim(),
            ["username"] = user.Text?.Trim() ?? "",
            ["password"] = pw.Text ?? "",
        }) ?? "";
        Toast(I18nCore.Tr("正在登录"), "统一通行证验证中,结果看下载任务");
    }

    protected override void OnEvent(ApiEvent ev)
    {
        switch (ev.Event)
        {
            case "login_code":
                if (_loginWin == null)
                    break;
                _loginUri = ev.Uri;
                if (_loginCode != null) _loginCode.Text = ev.Code;
                if (_loginHint != null) _loginHint.Text = "在浏览器打开下面的地址并输入代码:\n" + ev.Uri;
                break;
            case "login_status":
                if (_loginHint != null) _loginHint.Text = ev.Text;
                break;
            case "finished":
                if (ev.TaskId == _loginTask && _loginTask.Length > 0)
                {
                    _loginTask = "";
                    if (ev.Success)
                    {
                        CloseLoginWindow();
                        Toast(I18nCore.Tr("登录成功"), I18nCore.Tr("微软账号已加入列表"), ToastKind.Success);
                        _ = LoadAccountsAsync();
                    }
                    else if (_loginHint != null)
                    {
                        _loginHint.Text = ev.Message;
                    }
                }
                else if (ev.TaskId == _authlibTask && _authlibTask.Length > 0)
                {
                    _authlibTask = "";
                    Toast(ev.Success ? I18nCore.Tr("登录成功") : I18nCore.Tr("登录失败"), ev.Success ? I18nCore.Tr("皮肤站账号已加入列表") : ev.Message,
                        ev.Success ? ToastKind.Success : ToastKind.Error);
                    if (ev.Success) _ = LoadAccountsAsync();
                }
                else if (ev.TaskId == _nide8Task && _nide8Task.Length > 0)
                {
                    _nide8Task = "";
                    Toast(ev.Success ? I18nCore.Tr("登录成功") : I18nCore.Tr("登录失败"), ev.Success ? I18nCore.Tr("统一通行证账号已加入列表") : ev.Message,
                        ev.Success ? ToastKind.Success : ToastKind.Error);
                    if (ev.Success) _ = LoadAccountsAsync();
                }
                break;
        }
    }

    private void CloseLoginWindow()
    {
        _loginWin?.Close();
        _loginWin = null;
    }

    private Window BuildModal(string title, Control body, double width, Action onClosed)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            MinWidth = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var inner = UiClass.V(14,
            UiClass.Txt(title, 17, bold: true, "B.Ink"),
            body);
        var card = new Border
        {
            Padding = new Thickness(20),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = inner,
        };
        card.Dyn(Border.BackgroundProperty, "B.Paper");
        card.Dyn(Border.BorderBrushProperty, "B.Line");
        win.Content = card;
        win.Closed += (_, _) => onClosed();
        return win;
    }

    private static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        try
        {
            ShellOpen.Url(url); // AI2-integration:统一入口(测试进程里不真打开)
        }
        catch (Exception)
        {
            // 打不开浏览器不算致命:用户可手动复制地址
        }
    }

    /// <summary>跑一个异步操作,失败弹提示(对齐 Windows PageBase.Run(action, failToast))。</summary>
    private void RunSafe(Func<Task> action, string failTitle)
    {
        _ = RunSafeAsync(action, failTitle);
    }

    private async Task RunSafeAsync(Func<Task> action, string failTitle)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            if (failTitle.Length > 0)
                Toast(failTitle, ex.Message, ToastKind.Error);
        }
    }
}
