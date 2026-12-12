using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace TipCL.Extensions;

internal sealed partial class LayoutFeature
{
    /// <summary>
    /// 两条通道共用的实测体:注册表状态/工厂数 + 五类内置部件的 id 与中文标题 + 文档里每个部件的定义
    /// 与其生效尺寸 + 每个 custom:&lt;id&gt; 真造一次内容 + 屏幕可视树里核对标记文本与占位对照。
    /// </summary>
    public void WidgetDiagnostics(System.Collections.Generic.List<string> problems, TipCL.App.Shell.MainWindow? window, string pageId)
    {
        Console.WriteLine($"WIDGETS TIPCL_HOME={TipCL.Core.Launcher.Utils.ResolveRoot()}");
        Console.WriteLine($"WIDGETS Store.FilePath={TipCL.Core.Launcher.Layout.LayoutStoreV2.FilePath}");
        Console.WriteLine($"WIDGETS Store.LastLoadSource={TipCL.Core.Launcher.Layout.LayoutStoreV2.LastLoadSource}");
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime;
        var cfgLang = TipCL.Core.Launcher.Config.CONFIG.Get("language", "");
        Console.WriteLine($"WIDGETS App={Avalonia.Application.Current?.GetType().FullName} Lifetime={(lifetime == null ? "(null)" : lifetime.GetType().Name)} I18n.CurrentLang={TipCL.Core.Launcher.I18nCore.CurrentLang} Config.language=[{cfgLang}]");

        bool registered = TipCL.App.Pages.Layout.WidgetRegistry.Registered;
        int factories = TipCL.App.Pages.Layout.LayoutContentRegistry.Count;
        Console.WriteLine($"WIDGETS Registry.Registered={registered} ContentFactories={factories}");
        if (!registered)
        {
            Console.WriteLine("WIDGETS NOTE: 本进程里 WidgetRegistry 没插电 —— App.OnFrameworkInitializationCompleted() 一次都没被调用(Avalonia 的 SetupWithoutStarting 只装平台服务、不初始化应用;只有 SetupWithLifetime 那条路才会走进去)。");
            Console.WriteLine("WIDGETS NOTE: 因此本通道下 custom:<id> 一律造不出内容,Build 类断言不参与判定;部件真进得来的正面证据见通道 B。");
        }
        else if (factories < 1)
        {
            problems.Add("WidgetRegistry 注册了但 LayoutContentRegistry 里一个工厂都没有");
        }

        // 「选部件」列表该有的东西:五类内置部件的 id + 中文标题(Windows 由设置页列出来)。与注册表插没插电无关。
        Console.WriteLine($"WIDGETS SafeTypes={TipCL.App.Pages.Layout.WidgetRegistry.SafeTypes.Length}");
        foreach (var t in TipCL.App.Pages.Layout.WidgetRegistry.SafeTypes)
        {
            var label = TipCL.App.Pages.Layout.WidgetUI.TypeLabel(t);
            Console.WriteLine($"WIDGET-TYPE type={t} label={label}");
            if (string.IsNullOrEmpty(label) || label == t) problems.Add($"类型 {t} 没有中文标题");
        }

        var doc = TipCL.Core.Launcher.Layout.LayoutStoreV2.Load();
        var widgets = TipCL.App.Pages.Layout.WidgetRegistry.AllWidgets();
        Console.WriteLine($"WIDGETS WidgetDefs={widgets.Count}");
        foreach (var w in widgets)
        {
            var settings = (w.Settings == null) ? "" : string.Join(",", w.Settings.Select(kv => kv.Key + "=" + kv.Value));
            Console.WriteLine($"WIDGET id={w.Id} type={w.Type} title={w.Title} settings={{{settings}}}");
        }

        var marker = Environment.GetEnvironmentVariable("SMOKE_MARKER") ?? "";
        var ghostId = Environment.GetEnvironmentVariable("SMOKE_GHOST");
        if (string.IsNullOrEmpty(ghostId)) ghostId = "custom:r32lint-ghost";
        var ph = TipCL.Core.Launcher.I18nCore.Tr("自建区块不可用"); // 占位标题按当前语言取(en 语言下是 Custom block unavailable)

        if (!registered)
        {
            Console.WriteLine("WIDGET-BUILD 跳过(注册表没插电,见上面的 NOTE);本通道只作为「没有 lifetime 时部件层拿不到内容」的边界记录");
        }
        else
        {
            if (widgets.Count == 0) problems.Add("布局文档里一个部件定义都没有(种子没读进来?)");
            foreach (var w in widgets)
            {
                var blockId = "custom:" + w.Id;
                var built = TipCL.App.Pages.Layout.LayoutContentRegistry.Build(blockId, pageId);
                var kind = (built == null) ? "null" : built.GetType().Name;
                var texts = TextsOf(built);
                Console.WriteLine($"WIDGET-BUILD block={blockId} hasProvider={TipCL.App.Pages.Layout.LayoutContentRegistry.HasProvider(blockId)} built={kind} size={EffectiveSize(doc, blockId)} texts=[{texts}]");
                if (built == null) problems.Add($"{blockId} 造不出内容");
                else if (texts.Contains(ph)) problems.Add($"{blockId} 落了占位,部件没进来");
            }

            // 对照组:文档里没定义的 custom:<ghost> 必须只拿占位(证明上面那条不是「什么都占位」)
            var ghostBuilt = TipCL.App.Pages.Layout.LayoutContentRegistry.Build(ghostId, pageId);
            var ghostTexts = TextsOf(ghostBuilt);
            Console.WriteLine($"WIDGET-BUILD block={ghostId} defined=False hasProvider={TipCL.App.Pages.Layout.LayoutContentRegistry.HasProvider(ghostId)} built={(ghostBuilt == null ? "null" : ghostBuilt.GetType().Name)} size={EffectiveSize(doc, ghostId)} texts=[{ghostTexts}]");
            if (ghostBuilt == null || !ghostTexts.Contains(ph))
                problems.Add($"{ghostId} 没拿到「{ph}」占位 —— 对照组失效");
        }

        // 屏上实测:种子便签的标记文本必须出现在这一页的可视树里(部件真的画进来了)
        if (window == null)
        {
            Console.WriteLine("WIDGETS 没有窗口(App 没建 / 没给 MainWindow),跳过屏上核对");
            return;
        }
        var blocks = window.GetVisualDescendants().OfType<TextBlock>().ToList();
        if (marker.Length > 0)
        {
            var hits = blocks.Count(t => (t.Text ?? "").Contains(marker, StringComparison.Ordinal));
            var ghostHits = blocks.Count(t => (t.Text ?? "").Contains(ph, StringComparison.Ordinal));
            Console.WriteLine($"WIDGETS VisualTextBlocks={blocks.Count} MarkerHits={hits} GhostPlaceholderHits={ghostHits} page={window.CurrentPageId}");
            foreach (var t in blocks.Where(t => (t.Text ?? "").Contains(marker, StringComparison.Ordinal)))
                Console.WriteLine($"WIDGETS 屏上命中: \"{t.Text}\" Bounds={t.Bounds.Width:F0}x{t.Bounds.Height:F0}");
            if (hits == 0 && registered) problems.Add("可视树里找不到种子便签的标记文本 —— 部件没渲染进页面");
            else if (hits == 0) Console.WriteLine("WIDGETS NOTE: marker 没上屏 —— 本通道注册表没插电,属预期");
            else if (ghostHits == 0) problems.Add("对照组的「自建区块不可用」没上屏 —— 未定义块的占位通路失效");
        }
        else
        {
            Console.WriteLine($"WIDGETS 未给 SMOKE_MARKER,跳过屏上文本核对(当前页 {window.CurrentPageId},可视树 TextBlock {blocks.Count} 个)");
        }
    }

    private static string TextsOf(object? content)
    {
        if (content is not Control root) return "-";
        try
        {
            var texts = root.GetLogicalDescendants().OfType<TextBlock>()
                .Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList();
            return string.Join(" | ", texts);
        }
        catch (Exception)
        {
            return "-";
        }
    }

    /// <summary>该块在文档各页面里的生效尺寸(没写进任何页面时说明用的是 BlockLayout 默认 1.0 x 1.0)。</summary>
    private static string EffectiveSize(TipCL.Core.Launcher.Layout.LayoutV2? doc, string blockId)
    {
        var parts = new System.Collections.Generic.List<string>();
        if (doc?.Layout?.Pages != null)
        {
            foreach (var kv in doc.Layout.Pages)
            {
                if (kv.Value?.Blocks == null) continue;
                foreach (var b in kv.Value.Blocks)
                {
                    if (b != null && string.Equals(b.Id, blockId, StringComparison.Ordinal))
                        parts.Add($"{kv.Key}:{b.W:F2}x{b.H:F2}" + (b.Hidden ? "(hidden)" : ""));
                }
            }
        }
        if (parts.Count == 0) parts.Add("未入页面,默认 1.00x1.00");
        return string.Join(",", parts);
    }

}
