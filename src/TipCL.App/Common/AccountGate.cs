using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Common;

/// <summary>账号选择交给当前启动规则。宿主独占用户确认、创建与凭据处理。</summary>
internal static class AccountGate
{
    /// <summary>哨兵名:空 / 离线模式 = 还没有具体账号(与参考版 IsSentinel、LaunchCore.IsOfflineAccount 同口径)。</summary>
    public static bool IsSentinel(string? name) => LaunchRoster.IsSentinel(name);

    /// <summary>名字合法:1–16 个字符、不含空白、不是哨兵(照参考版 ValidName)。</summary>
    public static bool ValidName(string? name)
    {
        string s = (name ?? "").Trim();
        return s.Length is >= 1 and <= 16 && !s.Any(char.IsWhiteSpace) && !IsSentinel(s);
    }

    /// <summary>
    /// 真实账号名列表(排除哨兵;当前账号排最前 —— 对齐参考版 `orderby Active descending`)。
    /// 读的是同一个 `get_account_rows`,所以与「账号」页看到的是同一份数据。
    /// </summary>
    internal static async Task<LaunchRoster> ReadAsync()
    {
        var rows = await InProcessApi.Instance.TryCallAsync<List<object>>("get_account_rows", new List<object>())
                   ?? new List<object>();
        return new LaunchRoster(rows.OfType<PyDict>().Select(row =>
            (Py.S(row.Get("name")), Py.Truthy(row.Get("active")))));
    }

    public static async Task<List<string>> ListAsync() => (await ReadAsync()).Names;

    public static async Task<string?> EnsureAsync(string? preferred = null) =>
        (await ReadAsync()).BeforeLaunch(preferred) ?? await CreateOfflineAsync();

    /// <summary>
    /// 「创建离线用户」对话框(forge 成可注入的一步:测试不该真弹窗)。
    /// 入参 = 预填名字(取自 `last_user`,哨兵或 "Player" 视作空,照参考版);
    /// 返回 null = 用户取消,否则给出 (名字, 皮肤键)。
    /// </summary>
    internal static Func<string, Task<(string Name, string Skin)?>> Prompt { get; set; } = DefaultPrompt;

    private static async Task<(string, string)?> DefaultPrompt(string typed)
    {
        while (true)
        {
            var name = UiClass.Input(I18nCore.Tr("例如 Steve"), typed);
            var skin = UiClass.Combo(new[] { I18nCore.Tr("默认"), "Steve", "Alex" });
            var body = UiClass.V(8,
                UiClass.Muted("启动游戏前需要先创建一个离线用户(无正版验证)。"),
                name,
                UiClass.Field(I18nCore.Tr("默认皮肤"), skin, null, 78));
            if (!await Dlg.Ask(I18nCore.Tr("创建离线用户"), body, I18nCore.Tr("创建并继续")))
                return null;
            string got = name.Text?.Trim() ?? "";
            if (ValidName(got))
            {
                string picked = skin.SelectedItem as string ?? I18nCore.Tr("默认");
                return (got, picked == "Steve" ? "steve" : picked == "Alex" ? "alex" : "default");
            }
            // 名字不合法就再问一次(照参考版:提示后重开同一个对话框,不吞掉用户输入)
            ToastHost.Show(I18nCore.Tr("用户名不可用"), "1–16 个字符,不能含空格", ToastKind.Warning);
            typed = got;
        }
    }

    /// <summary>建一个离线账号(名字已校验);返回落库后的名字,用户取消返回 null。</summary>
    public static async Task<string?> CreateOfflineAsync()
    {
        string typed = Py.S(Config.CONFIG.Get("last_user", "")).Trim();
        if (IsSentinel(typed) || typed == "Player")
            typed = "";

        var picked = await Prompt(typed);
        if (picked == null)
            return null;

        string name = picked.Value.Name;
        await InProcessApi.Instance.CallAsync<object>("add_offline_account",
            new PyDict { ["username"] = name, ["skin"] = picked.Value.Skin });
        ToastHost.Show(I18nCore.Tr("已创建离线用户"), name, ToastKind.Success);
        return name;
    }
}
