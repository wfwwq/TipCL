// 来源: Windows 版参考仓库 src/TipCL/Pages/Plugins/PluginSettingsCard.cs（M2-B4 移植）。
// 差异：Windows 版市场索引 / 加速镜像 / 未审核开关经 save_settings 存后端；Linux 版 M2 无
// RPC 桥，直接落 Core 的 LauncherConfig（config.json）——Core 的 PluginMarket.EnabledMirrors/
// IndexUrls 本来就从同一份配置读取，语义闭环；M3 接桥后把 SaveAsync 换回 save_settings。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.App.Common;
using TipCL.App.Ui;
using TipCL.App.Pages.Layout;
using TipCL.Core.Launcher;
using System.Threading.Tasks;
using Avalonia.Controls;
using TipCL.Core;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Plugins;

/// <summary>
/// 设置页里的「扩展」卡片：市场索引地址（plugin_market_indexes）、加速镜像（plugin_mirrors）、
/// 允许未审核扩展（plugin_allow_unverified）、管理扩展 / 模型供应商入口。随改随存。
/// </summary>
public static class PluginSettingsCard
{
    public static List<string> ParseIndexes(object? v)
    {
        var list = new List<string>();
        foreach (string s in Py.ListOr(v!).Select(Py.S))
        {
            // 容忍一整行多个分隔符（对齐 Windows 版对字符串值的宽松解析）
            if (s.Contains('\n') || s.Contains('\r') || s.Contains(',') || s.Contains(';'))
            {
                list.AddRange(s.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries));
            }
            else if (s.Trim().Length > 0)
            {
                list.Add(s);
            }
        }
        return Clean(list);
    }

    public static List<string> Clean(IEnumerable<string> lines)
    {
        return (from s in lines
                select s.Trim() into s
                where s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                select s).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>写回 config.json（M3 换 save_settings RPC）。</summary>
    public static void Save(string key, object value)
    {
        Config.CONFIG.Set(key, value);
        Config.CONFIG.Save();
    }

    public static List<PluginMarket.GhMirror> LoadMirrors() =>
        PluginMarket.SettingsMirrors(Config.CONFIG.Get(PluginMarket.SettingMirrors));

    public static List<PluginMarket.GhMirror> ParseMirrors(object? v) =>
        PluginMarket.StoredMirrors(v);

    public static PyDict MirrorDict(PluginMarket.GhMirror m)
    {
        return PyDict.Of(
            "id", m.Id,
            "name", m.Label,
            "raw_prefix", m.RawPrefix,
            "download_prefix", m.DownloadPrefix,
            "enabled", m.Enabled,
            "priority", (long)m.Priority);
    }

    public static Border Build()
    {
        var summary = U.Small("");
        List<string> indexes = ParseIndexes(Config.CONFIG.Get(PluginMarket.SettingIndexes));
        var unverified = U.Switch(Py.Truthy(Config.CONFIG.Get(PluginMarket.SettingAllowUnverified)));
        // —— 加速镜像：每行 = 一个镜像（enabled + priority），↑↓ 交换 priority，整份落 config.json ——
        var mirrorHost = U.V(8);
        List<PluginMarket.GhMirror> mirrors = LoadMirrors();
        bool mirrorSyncing = false;

        void SaveMirrors()
        {
            Save(PluginMarket.SettingMirrors, mirrors.OrderBy(m => m.Priority).ThenBy(m => m.Id, StringComparer.Ordinal).Select(m => (object)MirrorDict(m)).ToList());
            ToastHost.Show(I18nCore.Tr("已保存"), I18nCore.Tr("镜像设置已更新"), ToastKind.Success);
        }

        void RenderMirrors()
        {
            mirrorHost.Children.Clear();
            mirrors = mirrors.OrderBy(m => m.Priority).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
            foreach (PluginMarket.GhMirror m in mirrors.ToList())
            {
                bool on = m.Enabled;
                var sw = U.Switch(on);
                var label = U.Txt(m.Label, 12.5, bold: true);
                var sub = U.Muted(m.Id switch
                {
                    "github" => I18nCore.Tr("主下载源"),
                    PluginMarket.PackGitHub => I18nCore.Tr("官方扩展备用源"),
                    PluginMarket.PackCnb => m.CnbProject.Length > 0 ? m.CnbProject : I18nCore.Tr("需要已同步的 CNB 公开仓库"),
                    _ => I18nCore.Tr("社区扩展 ZIP 镜像")
                }).Wrap();
                var up = U.IconBtn("↑", I18nCore.Tr("上移"));
                var down = U.IconBtn("↓", I18nCore.Tr("下移"));
                int index = mirrors.IndexOf(m);
                sw.IsEnabled = index > 0;
                up.IsEnabled = index > 1;
                down.IsEnabled = index > 0 && index < mirrors.Count - 1;
                sw.IsCheckedChanged += async delegate
                {
                    if (mirrorSyncing) return;
                    if (m.Id == PluginMarket.PackCnb && sw.IsChecked == true)
                    {
                        var box = U.Input("owner/repository", m.CnbProject);
                        var body = U.V(8, U.Muted(I18nCore.Tr("仅填写组织/仓库。请先把 TipCL-market 的 official 目录同步到该公开仓库的 main 分支。")).Wrap(), box);
                        if (!await Dlg.Ask(I18nCore.Tr("CNB 公开仓库"), body)) { RenderMirrors(); return; }
                        string project = box.Text?.Trim() ?? "";
                        if (!PluginMarket.IsCnbProject(project))
                        {
                            ToastHost.Show(I18nCore.Tr("填得不对"), I18nCore.Tr("请填写组织/仓库，不要输入网址或凭据。"), ToastKind.Warning);
                            RenderMirrors();
                            return;
                        }
                        m.RawPrefix = PluginMarket.CnbRoot + project;
                    }
                    m.Enabled = sw.IsChecked == true;
                    SaveMirrors();
                    RenderMirrors();
                };
                void MoveMirror(bool isUp)
                {
                    if (mirrorSyncing) return;
                    int cur = mirrors.IndexOf(m);
                    int other = isUp ? cur - 1 : cur + 1;
                    if (cur < 0 || other < 0 || other >= mirrors.Count) return;
                    (mirrors[cur].Priority, mirrors[other].Priority) = (mirrors[other].Priority, mirrors[cur].Priority);
                    SaveMirrors();
                    RenderMirrors();
                }
                up.Click += delegate { MoveMirror(true); };
                down.Click += delegate { MoveMirror(false); };
                var actions = U.H(4, up, down);
                if (m.Id.StartsWith(PluginMarket.CustomMirrorPrefix, StringComparison.Ordinal))
                {
                    var del = U.IconBtn("✕", I18nCore.Tr("删除"));
                    del.Click += delegate
                    {
                        mirrors.Remove(m);
                        SaveMirrors();
                        RenderMirrors();
                    };
                    actions.Children.Add(del);
                }
                var row = U.Card(U.G(null, "Auto,*,Auto")
                    .Add(sw.VCenter(), 0)
                    .Add(U.V(1, label, sub).Mk(10, 0, 6, 0), 0, 1)
                    .Add(actions, 0, 2), 12);
                row.Opacity = on ? 1.0 : 0.62;
                mirrorHost.Children.Add(row);
            }
        }

        var mirrorReset = U.Btn(I18nCore.Tr("恢复默认"), BtnKind.Ghost, delegate
        {
            mirrors = PluginMarket.DefaultMirrors();
            SaveMirrors();
            RenderMirrors();
        });
        var mirrorAdd = U.Btn(I18nCore.Tr("添加自定义镜像"), BtnKind.Soft, async delegate
        {
            var nameBox = U.Input(I18nCore.Tr("我的镜像"));
            var dlBox = U.Input("https://example.com/https://github.com");
            var body = U.V(8,
                U.Field(I18nCore.Tr("名称"), nameBox),
                U.Field(I18nCore.Tr("下载前缀"), dlBox, I18nCore.Tr("完整前缀，含 https://github.com")));
            if (!await Dlg.Ask(I18nCore.Tr("添加自定义镜像"), body)) return;
            string name = nameBox.Text!.Trim();
            string dlPrefix = dlBox.Text!.Trim().TrimEnd('/');
            if (name.Length == 0 || !PluginMarket.IsZipPrefix(dlPrefix))
            {
                ToastHost.Show(I18nCore.Tr("填得不对"), I18nCore.Tr("填写名称和公开 HTTPS 下载前缀，不要输入凭据。"), ToastKind.Warning);
                return;
            }
            int maxPriority = mirrors.Count > 0 ? mirrors.Max(m => m.Priority) : 0;
            mirrors.Add(new PluginMarket.GhMirror
            {
                Id = PluginMarket.CustomMirrorPrefix + Guid.NewGuid().ToString("N").Substring(0, 8),
                Label = name,
                RawPrefix = "https://raw.githubusercontent.com",
                DownloadPrefix = dlPrefix,
                Enabled = true,
                Priority = maxPriority + 1
            });
            SaveMirrors();
            RenderMirrors();
        }, "⬒");

        bool syncing = false;
        unverified.IsCheckedChanged += async delegate
        {
            if (syncing) return;
            bool on = unverified.IsChecked == true;
            if (on && !await Dlg.Confirm(I18nCore.Tr("允许安装未审核扩展？"), I18nCore.Tr("未审核的扩展没人检查过来源和代码。扩展拥有完整的电脑权限，只安装你信任的作者发布的扩展。")))
            {
                syncing = true;
                unverified.IsChecked = false;
                syncing = false;
                return;
            }
            Save(PluginMarket.SettingAllowUnverified, on);
        };

        var edit = U.Btn(I18nCore.Tr("编辑"), BtnKind.Soft, async delegate
        {
            var next = await EditIndexesDialogAsync(indexes);
            if (next != null)
            {
                indexes = next;
                Sync();
            }
        }, "✎");

        var manage = U.Btn(I18nCore.Tr("管理扩展"), BtnKind.Normal, delegate
        {
            LayoutFx.Navigate("plugins");
        }, "⬒");

        var card = U.Card(U.V(2,
            U.Section(I18nCore.Tr("扩展系统"), I18nCore.Tr("扩展市场、加速镜像、未审核扩展")),
            U.Field(I18nCore.Tr("扩展市场地址"), U.H(10, edit, summary.VCenter()), I18nCore.Tr("填写扩展市场的索引地址，可以填多个")),
            U.Field("", U.V(6,
                U.Txt(I18nCore.Tr("加速镜像"), 13, bold: true),
                U.Small(I18nCore.Tr("GitHub 官方源优先。备用源仅下载已锁定校验值的官方扩展；ZIP 镜像仅用于官方索引中的社区扩展。")).Wrap(),
                mirrorHost,
                U.H(6, mirrorAdd, mirrorReset))),
            U.Field(I18nCore.Tr("允许安装未审核扩展"), unverified, I18nCore.Tr("关着时，市场里未审核的扩展要先打开这里才能安装")),
            U.Field("", U.H(8, manage))));

        TipCL.Presentation.SimpleLayoutHost.Bind(card, "market.mirrors", mirrorHost, mirrorAdd);
        Sync();
        RenderMirrors();
        return card;

        void Sync()
        {
            summary.Text = (indexes.Count == 0) ? I18nCore.Tr("还没有填写") : ((indexes.Count == 1) ? indexes[0] : string.Format(I18nCore.Tr("{0} 个市场"), indexes.Count));
            if (indexes.Count > 0) ToolTip.SetTip(summary, string.Join("\n", indexes));
        }
    }

    /// <summary>编辑市场地址；确认返回清洗后的列表，取消返回 null（Windows 版 Dlg.Form 的等价）。</summary>
    public static async Task<List<string>?> EditIndexesDialogAsync(List<string> current)
    {
        var box = U.Multi("https://example.com/tipcl-plugins/index.json", string.Join("\n", current), 140);
        box.MinWidth = 480;
        var body = U.V(8, U.Muted(I18nCore.Tr("一行一个扩展市场索引地址（index.json）。多个市场按扩展 id 合并，排在前面的优先。")).Wrap(), box);
        if (!await Dlg.Ask(I18nCore.Tr("扩展市场地址"), body)) return null;
        var raw = box.Text!.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var clean = Clean(raw);
        if (clean.Count != raw.Count)
        {
            ToastHost.Show(I18nCore.Tr("填得不对"), I18nCore.Tr("地址要以 http:// 或 https:// 开头"), ToastKind.Warning);
            return null;
        }
        Save(PluginMarket.SettingIndexes, clean.Cast<object>().ToList());
        ToastHost.Show(I18nCore.Tr("已保存"), string.Format(I18nCore.Tr("{0} 个市场地址"), clean.Count), ToastKind.Success);
        return clean;
    }
}
