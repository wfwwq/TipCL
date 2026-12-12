using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Layout;
using static TipCL.Core.Launcher.Ai.LayoutTools;

namespace TipCL.Extensions;

internal sealed partial class LayoutPack
{
    /// <summary>布局摘要(AI 看的紧凑格式,不含整份方案快照)。</summary>
    public string Get() => PyJson.Dumps(Summary(LayoutStoreV2.Load()), 2, ensureAscii: false);

    /// <summary>摘要字典(与 Windows 版 Get 同形:version / active_profile / profiles / shell / pages / widgets / splits)。</summary>
    public PyDict Summary(LayoutV2 doc)
    {
        var summary = new PyDict
        {
            ["version"] = (long)LayoutSchema.CurrentVersion,
            ["active_profile"] = doc.ActiveProfile ?? "",
            ["profiles"] = doc.Profiles.Keys.Cast<object>().ToList(),
            ["shell"] = PyDict.Of(
                "tabs", doc.Layout.Shell.Tabs.Cast<object>().ToList(),
                "density", doc.Layout.Shell.Density),
        };
        var pages = new PyDict();
        foreach (KeyValuePair<string, PageLayoutV2> kv in doc.Layout.Pages.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var blocks = new List<object>();
            foreach (BlockLayout block in kv.Value.Blocks)
            {
                blocks.Add(block.Hidden ? block.Id + "(hidden)" : block.Id);
            }
            pages[kv.Key] = PyDict.Of("mode", kv.Value.Mode, "cols", (long)kv.Value.Cols, "gap", kv.Value.Gap, "blocks", blocks);
        }
        summary["pages"] = pages;
        if (doc.Layout.Widgets.Count > 0)
        {
            var widgets = new List<object>();
            foreach (WidgetDef widget in doc.Layout.Widgets)
            {
                var item = PyDict.Of("id", widget.Id, "type", widget.Type, "title", widget.Title, "block_id", "custom:" + widget.Id);
                if (LayoutSchema.IsDangerousWidgetType(widget.Type))
                {
                    item["enabled"] = WidgetEnabled(widget);
                }
                widgets.Add(item);
            }
            summary["widgets"] = widgets;
        }
        if (doc.Layout.Splits.Count > 0)
        {
            var splits = new PyDict();
            foreach (KeyValuePair<string, SplitState> kv in doc.Layout.Splits.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var ratios = new PyDict();
                foreach (KeyValuePair<string, double> ratio in kv.Value.Ratios)
                {
                    ratios[ratio.Key] = ratio.Value;
                }
                splits[kv.Key] = ratios;
            }
            summary["splits"] = splits;
        }
        return summary;
    }

    /// <summary>
    /// 只计算、不落盘:读当前布局 → 在副本上改 → D-30 门禁 → Sanitize。
    /// 预览(确认卡)与执行共用这一份,保证「看到的就是要做的」。
    /// </summary>
    public LayoutPlan Plan(PyDict? args)
    {
        PyDict input = args ?? new PyDict();
        var plan = new LayoutPlan { Current = LayoutStoreV2.Load() };
        plan.Next = plan.Current.Clone();
        plan.Error = ApplyOps(plan.Next, input, plan.Changes);
        if (plan.Error != null)
        {
            return plan;
        }
        if (plan.Changes.Count == 0)
        {
            plan.Error = "没有识别到要修改的内容:请给 page+blocks(改某一页)、profile(应用方案)、json(整份文档)、widgets 或 shell_tabs 中的一个。";
            return plan;
        }
        plan.Error = GuardDangerousWidgets(plan.Current, plan.Next, plan.Notes);
        if (plan.Error != null)
        {
            return plan;
        }
        LayoutSchema.Sanitize(plan.Next);
        return plan;
    }

    /// <summary>
    /// 应用布局改动:Plan → 把**改之前**的布局备份成方案 → Save(v2 + 写通 v1,触发 LayoutChanged)。
    /// 任何一步失败都返回中文原因,且不落盘(不会留下半成品)。
    /// </summary>
    public string Apply(PyDict? args)
    {
        LayoutPlan plan = Plan(args);
        if (plan.Error != null)
        {
            return plan.Error;
        }
        LayoutV2 next = plan.Next;
        PruneBackups(next, MaxBackups - 1);
        if (next.Profiles.Count >= LayoutSchema.MaxProfiles)
        {
            return "布局方案已经有 " + next.Profiles.Count + " 个(上限 " + LayoutSchema.MaxProfiles + "),放不下改动前的备份;请先在 设置 → 布局 → 布局方案 里删掉几个再试。";
        }
        string backup = BackupName(next);
        next.Profiles[backup] = plan.Current.Layout.Clone();
        bool saved = LayoutStoreV2.Save(next);
        // 写通 v1 后清掉老路径的缓存,让还走 v1 的读取立刻看到新值(与 Windows 版同一时点)
        LayoutStoreV2.RefreshV1Cache();
        string text = "已更新布局:" + string.Join(";", plan.Changes) + "。改动前的布局已备份为方案「" + backup + "」(可在设置 → 布局里切回)。";
        if (plan.Notes.Count > 0)
        {
            text += string.Join("", plan.Notes);
        }
        if (!saved)
        {
            text += "(注意:布局文件没能写进磁盘,本次改动只在这次运行里有效,重启后会丢。)";
        }
        return text;
    }

    /// <summary>备份方案名:「AI 备份 yyyy-MM-dd HH:mm:ss」,同一秒里重名就追加序号。</summary>
    private static string BackupName(LayoutV2 doc)
    {
        string name = BackupPrefix + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string candidate = name;
        for (int i = 2; doc.Profiles.ContainsKey(candidate); i++)
        {
            candidate = name + " #" + i;
        }
        return candidate;
    }

    // ————— 具体改动(每项都往 changes 里记一句中文说明) —————

    private static string? ApplyOps(LayoutV2 next, PyDict args, List<string> changes)
    {
        object? jsonValue = args.Get("json");
        if (Py.Truthy(jsonValue))
        {
            string text = jsonValue is string s ? s : PyJson.Dumps(jsonValue, 2, ensureAscii: false);
            LayoutV2 parsed;
            try
            {
                parsed = LayoutStoreV2.ParseImport(text);
            }
            catch (InvalidOperationException ex)
            {
                return "这份布局 JSON 用不了:" + ex.Message;
            }
            next.Layout = parsed.Layout;
            next.Profiles = parsed.Profiles;
            next.ActiveProfile = parsed.ActiveProfile;
            changes.Add("用整份 JSON 替换了布局");
        }
        string profile = Py.S(Py.Or(args.Get("profile"), "")).Trim();
        if (profile.Length > 0)
        {
            if (!next.Profiles.TryGetValue(profile, out LayoutBody? body) || body == null)
            {
                return "找不到名为「" + profile + "」的布局方案;先用 layout_get 看现有方案名。";
            }
            next.Layout = body.Clone();
            next.ActiveProfile = profile;
            changes.Add("应用方案「" + profile + "」");
        }
        string page = Py.S(Py.Or(args.Get("page"), "")).Trim();
        List<object> blocks = ListOrEmpty(args, "blocks");
        bool hasPageParams = args.Get("mode") != null || args.Get("cols") != null || args.Get("gap") != null;
        if (page.Length > 0 && (blocks.Count > 0 || hasPageParams))
        {
            PageLayoutV2 target = next.Layout.Pages.TryGetValue(page, out PageLayoutV2? found) && found != null
                ? found.Clone()
                : new PageLayoutV2();
            if (blocks.Count > 0)
            {
                if (blocks.Count > MaxBlocksPerPage)
                {
                    return "单个页面的区块不能超过 " + MaxBlocksPerPage + " 个。";
                }
                var ordered = new List<LayoutV1Block>();
                foreach (object item in blocks)
                {
                    if (item is not PyDict entry)
                    {
                        continue;
                    }
                    string id = Py.S(Py.Or(entry.Get("id"), "")).Trim();
                    if (id.Length == 0)
                    {
                        continue;
                    }
                    ordered.Add(new LayoutV1Block { Id = id, Hidden = Py.Truthy(entry.Get("hidden")) });
                }
                if (ordered.Count == 0)
                {
                    return "blocks 里没有有效的区块 id。";
                }
                // 顺序 / 显隐以 AI 给的为准;同一块的其它 v2 字段(span / style / settings)按 id 保留(Core 唯一实现)
                target = LayoutStoreV2.MergeV1Order(target, ordered);
            }
            if (args.Get("mode") != null)
            {
                string mode = Py.S(args.Get("mode")).Trim();
                if (!LayoutSchema.IsKnownMode(mode))
                {
                    return "mode 只能是 stack / grid / canvas,不认识「" + mode + "」。";
                }
                target.Mode = mode;
            }
            if (args.Get("cols") != null)
            {
                long cols;
                try
                {
                    cols = Py.Int(args.Get("cols"));
                }
                catch (Exception)
                {
                    return "cols 要写数字(2 / 3 / 4 / 6 / 12)。";
                }
                target.Cols = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, cols));
            }
            if (args.Get("gap") != null)
            {
                try
                {
                    target.Gap = Py.Float(args.Get("gap"));
                }
                catch (Exception)
                {
                    return "gap 要写数字(0..32)。";
                }
            }
            next.Layout.Pages[page] = target;
            changes.Add("页面 " + page + " 的区块顺序/显隐" + (hasPageParams ? "与页面参数" : ""));
        }
        List<object> widgets = ListOrEmpty(args, "widgets");
        if (widgets.Count > 0)
        {
            var touched = new List<string>();
            foreach (object item in widgets)
            {
                if (item is not PyDict entry)
                {
                    continue;
                }
                string id = Py.S(Py.Or(entry.Get("id"), "")).Trim();
                string type = Py.S(Py.Or(entry.Get("type"), "")).Trim();
                if (id.Length == 0)
                {
                    // 缺 id 时按时间戳生成(与 LayoutSchema.NewWidgetId 同规则;同毫秒重名由 Normalize 追加序号)
                    id = LayoutSchema.NewWidgetId();
                }
                if (type.Length == 0)
                {
                    return "自建区块 " + id + " 没写 type。";
                }
                if (!LayoutSchema.IsKnownWidgetType(type))
                {
                    return "不认识的区块类型「" + type + "」;首期只支持 note / shortcut / clock / divider / playtime(web / button 需显式开启)。";
                }
                WidgetDef? existing = next.Layout.Widgets.FirstOrDefault(w => w != null && string.Equals(w.Id, id, StringComparison.Ordinal));
                WidgetDef def = existing ?? new WidgetDef { Id = id };
                def.Id = id;
                def.Type = type;
                def.Title = Py.S(Py.Or(entry.Get("title"), "")).Trim();
                def.Settings = Plain(entry.Get("settings")) as Dictionary<string, object?> ?? LayoutJson.Map();
                if (existing == null)
                {
                    next.Layout.Widgets.Add(def);
                }
                touched.Add(type + ":" + id);
            }
            if (touched.Count > 0)
            {
                changes.Add("自建区块 " + string.Join("/", touched));
            }
        }
        List<object> tabs = ListOrEmpty(args, "shell_tabs");
        if (tabs.Count > 0)
        {
            var names = new List<string>();
            foreach (object item in tabs)
            {
                string name = Py.S(item).Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                if (!LayoutSchema.IsKnownTab(name))
                {
                    return "顶栏页签只支持 launch / library / download / plugins / settings,不认识「" + name + "」。";
                }
                if (!names.Contains(name))
                {
                    names.Add(name);
                }
            }
            if (names.Count == 0)
            {
                return "shell_tabs 里没有有效的页签名。";
            }
            next.Layout.Shell.Tabs = names;
            changes.Add("顶栏页签 → " + string.Join(" / ", names));
        }
        return null;
    }

    // ————— D-30 门禁 —————

    /// <summary>
    /// 对改后文档里的每个 web / button 定义(当前布局、各方案、各响应式变体都算)执行 D-30:
    /// 「新写入或改了网址/动作」的 → 先校验(不合法整次拒绝),再强制 enabled=false;
    /// 用户早已开启且这次目标没变的 → 原样保留。返回 null = 通过。
    /// </summary>
    public string? GuardDangerousWidgets(LayoutV2 current, LayoutV2 next, List<string>? notes = null)
    {
        Dictionary<string, WidgetDef> known = new Dictionary<string, WidgetDef>(StringComparer.Ordinal);
        foreach (WidgetDef w in AllWidgets(current))
        {
            if (LayoutSchema.IsDangerousWidgetType(w.Type) && !known.ContainsKey(w.Id))
            {
                known[w.Id] = w;
            }
        }
        var disarmed = new List<string>();
        foreach (WidgetDef w in AllWidgets(next))
        {
            if (!LayoutSchema.IsDangerousWidgetType(w.Type))
            {
                continue;
            }
            known.TryGetValue(w.Id, out WidgetDef? before);
            bool sameTarget = before != null && string.Equals(before.Type, w.Type, StringComparison.Ordinal)
                && string.Equals(Target(before), Target(w), StringComparison.Ordinal);
            if (!sameTarget)
            {
                string? reason = DangerousWidgetError(w);
                if (reason != null)
                {
                    return "自建区块 " + w.Id + "(" + w.Type + ")不能用:" + reason;
                }
            }
            bool keepEnabled = sameTarget && WidgetEnabled(before!);
            if (!keepEnabled && WidgetEnabled(w))
            {
                w.Settings ??= LayoutJson.Map();
                w.Settings["enabled"] = false;
                if (!disarmed.Contains(w.Id))
                {
                    disarmed.Add(w.Id);
                }
            }
        }
        if (disarmed.Count > 0 && notes != null)
        {
            notes.Add("网页/按钮区块 " + string.Join("、", disarmed) + " 按安全规定先保持关闭,要用的话请用户自己到 设置 → 布局 → 自建区块 里开启。");
        }
        return null;
    }

    private static string Target(WidgetDef w)
        => string.Equals(w.Type, LayoutSchema.WidgetWeb, StringComparison.Ordinal) ? Str(w.Settings, "url") : Str(w.Settings, "action");

    private static IEnumerable<WidgetDef> AllWidgets(LayoutV2 doc)
    {
        foreach (LayoutBody body in Bodies(doc))
        {
            if (body.Widgets == null)
            {
                continue;
            }
            foreach (WidgetDef w in body.Widgets)
            {
                if (w != null && !string.IsNullOrEmpty(w.Id))
                {
                    yield return w;
                }
            }
        }
    }

    private static IEnumerable<LayoutBody> Bodies(LayoutV2 doc)
    {
        var roots = new List<LayoutBody>();
        if (doc.Layout != null)
        {
            roots.Add(doc.Layout);
        }
        if (doc.Profiles != null)
        {
            roots.AddRange(doc.Profiles.Values.Where(b => b != null));
        }
        foreach (LayoutBody body in roots)
        {
            yield return body;
            if (body.Variants == null)
            {
                continue;
            }
            foreach (LayoutBody variant in body.Variants.Values)
            {
                if (variant != null)
                {
                    yield return variant;
                }
            }
        }
    }

    // AI 备份只留最近 keep 份(按名字里的时间倒序),避免 profiles 被撑爆
    private static void PruneBackups(LayoutV2 doc, int keep)
    {
        List<string> names = doc.Profiles.Keys
            .Where(key => key.StartsWith(BackupPrefix, StringComparison.Ordinal))
            .OrderByDescending(key => key, StringComparer.Ordinal)
            .ToList();
        for (int i = Math.Max(0, keep); i < names.Count; i++)
        {
            doc.Profiles.Remove(names[i]);
        }
    }

    private static bool WidgetEnabled(WidgetDef widget)
        => widget.Settings != null && widget.Settings.TryGetValue("enabled", out object? value) && value is bool flag && flag;

    // 可选数组参数:缺失 / 空 / 类型不对都当"没给"
    private static List<object> ListOrEmpty(PyDict args, string key)
    {
        object? value = args.Get(key);
        if (value == null || value is string)
        {
            return new List<object>();
        }
        if (value is List<object> list)
        {
            return list;
        }
        return Py.Truthy(value) ? Py.ListOr(value) : new List<object>();
    }

    // PyDict / List<object> → 契约用的朴素值(字符串 / long / double / bool / 字典 / 列表)
    private static object? Plain(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case PyDict dict:
            {
                Dictionary<string, object?> map = LayoutJson.Map();
                foreach (string key in dict.Keys.Select(k => Py.S(k)))
                {
                    map[key] = Plain(dict.Get(key));
                }
                return map;
            }
            case string text:
                return text;
            case bool flag:
                return flag;
            case int i:
                return (long)i;
            case long or double:
                return value;
            case System.Collections.IEnumerable list:
            {
                var items = new List<object?>();
                foreach (object? item in list)
                {
                    items.Add(Plain(item));
                }
                return items;
            }
            default:
                return value;
        }
    }
}
