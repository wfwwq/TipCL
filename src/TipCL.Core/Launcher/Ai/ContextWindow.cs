// AI6-A1(上下文管理):上下文窗口的唯一真源(新增文件)。
//
// 来源与兼容口径:照 Windows 树 windos/src/TipCL/Core/Launcher/Ai/ContextWindow.cs 的同名同语义实现,
// 两棵树常量、夹取区间、模式判定逐条对齐(AI6 任务书 §2.1)。用户口令(2026-11-28):
// 「内置 AI 网关只允许用 258K」——内置模式下 ai_context_window 一律忽略;
// 「自定义提供商模型可以自己设定上下文长度」——custom 模式下按用户值夹取(8192–2,000,000)。
//
// 以后**只有这里**能写窗口默认值与夹取区间:Compact / 设置页 / 占用环一律走 Resolve,
// 不许再各写一份(历史缺口:Compact.DefaultContextWindow 与设置页的 131072/200000 各写各的)。
using System;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>上下文窗口的口径:内置网关固定 258K,自定义提供商按用户设置。</summary>
public static class ContextWindow
{
    /// <summary>内置网关唯一允许的窗口:258 × 1024 = 264,192(用户口令 2026-11-28 拍板)。</summary>
    public const long BuiltinGatewayTokens = 258 * 1024;

    /// <summary>自定义提供商没填 / 填坏时的保守默认窗口。</summary>
    public const long DefaultCustomTokens = 204800;

    public const long MinTokens = 8192;

    public const long MaxTokens = 2000000;

    /// <summary>压缩预留里的固定余量:reserve = ai_max_tokens + 这个值(AI6 任务书 §2.2)。</summary>
    public const long ReserveMargin = 1024;

    /// <summary>是不是内置网关(custom 之外的一切都按内置办)。</summary>
    public static bool IsBuiltin(PyDict? settings) => Client.Mode(settings) != "custom";

    /// <summary>解析窗口:builtin → 强制内置值;custom → 夹取用户设置。</summary>
    public static long Resolve(PyDict? settings)
        => IsBuiltin(settings) ? BuiltinGatewayTokens : Clamp(SettingValue(settings));

    /// <summary>把任意值夹进合法区间(非法输入按保守默认)。</summary>
    public static long Clamp(long v)
    {
        if (v <= 0)
        {
            v = DefaultCustomTokens;
        }
        return Math.Max(MinTokens, Math.Min(v, MaxTokens));
    }

    /// <summary>预留输出余量:压到「窗口 − reserve」就该压(照 §2.2)。</summary>
    public static long Reserve(PyDict? settings) => Client.MaxOutputTokens(settings ?? new PyDict()) + ReserveMargin;

    /// <summary>读 config 的 ai_context_window(缺省 / 非法一律回落到保守默认)。</summary>
    public static long SettingValue(PyDict? settings)
    {
        object? raw = (settings ?? new PyDict()).Get("ai_context_window");
        try
        {
            return Py.Int(raw);
        }
        catch (Exception ex) when (ex is TypeError || ex is ValueError)
        {
            return DefaultCustomTokens;
        }
    }
}
