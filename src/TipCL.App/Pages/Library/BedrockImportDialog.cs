#nullable enable annotations
#nullable disable warnings
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Avalonia;
using Avalonia.Controls;
using TipCL.App.Common;
using UiKit = TipCL.App.Ui.Ui;
using ButtonKind = TipCL.App.Ui.BtnKind;
namespace TipCL.App.Pages.Library;

/// <summary>基岩原格式迁入与基岩转 Java 分开呈现，不能把复制 LevelDB 描述成转换。</summary>
public static class BedrockImportDialog
{
    private sealed class JavaTarget
    {
        public string Instance;
        public string Version;
        public override string ToString() => Instance + " / " + Version;
    }
    public static async Task ShowAsync(string initialSource = null)
    {
        var view = new View();
        var panel = Dlg.OpenPanel(I18nCore.Tr("基岩版存档"), new ScrollViewer { Content = view.Body, MaxHeight = 520 }, 780);
        view.Start(initialSource);
        await panel.Closed;
        view.Cancel();
        await view.Pending;
    }

    private sealed class View
    {
        public readonly StackPanel Body = new StackPanel();
        private readonly ComboBox _worlds = UiKit.Combo();
        private readonly ComboBox _mode = UiKit.Combo(new[] { I18nCore.Tr("复制到基岩版（保留原格式）"), I18nCore.Tr("转换到 Java 版（创建新世界）") });
        private readonly ComboBox _java = UiKit.Combo();
        private readonly TextBox _nativeRoot = UiKit.Input(I18nCore.Tr("基岩版 minecraftWorlds 目录"));
        private readonly TextBlock _details = Text("");
        private readonly TextBlock _status = Text(I18nCore.Tr("正在准备…"));
        private readonly TextBlock _limits = Text("");
        private readonly CheckBox _confirm = UiKit.Check(I18nCore.Tr("已了解转换差异；原世界会保留，输出为新的 Java 世界"));
        private readonly Button _scan = UiKit.Btn(I18nCore.Tr("重新发现"), ButtonKind.Ghost);
        private readonly Button _folder = UiKit.Btn(I18nCore.Tr("选择世界目录"), ButtonKind.Soft);
        private readonly Button _file = UiKit.Btn(I18nCore.Tr("选择 .mcworld / .zip"), ButtonKind.Soft);
        private readonly Button _browse = UiKit.Btn(I18nCore.Tr("选择基岩目标目录"), ButtonKind.Ghost);
        private readonly Button _go = UiKit.Btn(I18nCore.Tr("复制基岩存档"), ButtonKind.Primary);
        private readonly Button _cancel = UiKit.Btn(I18nCore.Tr("取消任务"), ButtonKind.Ghost);
        private readonly StackPanel _native = new StackPanel();
        private readonly StackPanel _convert = new StackPanel();
        private CancellationTokenSource _cts;
        private bool _closed;
        private readonly List<BedrockWorldInfo> _items = new List<BedrockWorldInfo>();
        public Task Pending { get; private set; } = Task.CompletedTask;

        public View()
        {
            Add(Body, Text(I18nCore.Tr("基岩世界与 Java 世界格式不同，请明确选择复制或转换。")), Row(_scan, _folder, _file), Text(I18nCore.Tr("来源世界")), _worlds, _details, _mode);
            Add(_native, Text(I18nCore.Tr("迁入基岩版 minecraftWorlds，同名世界自动另存，不覆盖旧世界。")), _nativeRoot, _browse);
            Add(_convert, Text(I18nCore.Tr("目标 Java 实例（当前转换器验证版本：") + BedrockConversion.TargetVersion + I18nCore.Tr("）")), _java,
                _limits, _confirm);
            Add(Body, _native, _convert, Row(_go, _cancel), _status);
            TipCL.Presentation.SimpleLayoutHost.Bind(Body, "aux.bedrock", _mode);
            _mode.SelectedIndex = 0;
            _nativeRoot.Text = BedrockWorlds.DefaultRoots().FirstOrDefault(Directory.Exists) ?? "";
            _mode.Name = "BedrockMode";
            _java.Name = "BedrockJavaTarget";
            _confirm.Name = "BedrockConfirm";
            _worlds.Name = "BedrockSource";
            _go.Name = "BedrockImport";
            _nativeRoot.Name = "BedrockDestination";
            _status.Name = "BedrockStatus";
            _mode.SelectionChanged += (_, _) => Update();
            _worlds.SelectionChanged += (_, _) => { _confirm.IsChecked = false; Update(); };
            _java.SelectionChanged += (_, _) => { _confirm.IsChecked = false; Update(); };
            _confirm.IsCheckedChanged += (_, _) => Update();
            _nativeRoot.TextChanged += (_, _) => Update();
            _scan.Click += (_, _) => Start(null);
            _folder.Click += (_, _) => Begin(async () => { string path = await Folder(I18nCore.Tr("选择基岩世界、minecraftWorlds 或 com.mojang")); if (path != null) await Scan(new[] { path }); });
            _file.Click += (_, _) => Begin(async () => { string path = await FilePicker(); if (path != null) await Scan(new[] { path }); });
            _browse.Click += (_, _) => Begin(async () => { string path = await Folder(I18nCore.Tr("选择目标基岩 minecraftWorlds 目录")); if (path != null) _nativeRoot.Text = path; });
            _go.Click += (_, _) => Begin(Import);
            _cancel.Click += (_, _) => { _cts?.Cancel(); _status.Text = I18nCore.Tr("正在取消并清理暂存文件…"); };
            Update();
        }
        public void Cancel() { _closed = true; _cts?.Cancel(); }
        public void Start(string initial) => Begin(() => Scan(initial == null ? BedrockWorlds.DefaultRoots() : new[] { initial }));
        private void Begin(Func<Task> action)
        {
            if (_cts != null || _closed) return;
            Pending = Run(action);
        }
        private async Task Run(Func<Task> action)
        {
            _cts = new CancellationTokenSource(); Update();
            try { await action(); }
            catch (OperationCanceledException) { _status.Text = I18nCore.Tr("已取消，原档未修改，未完成的输出未发布。"); }
            catch (Exception ex) { _status.Text = I18nCore.Tr("未完成：") + ex.Message; }
            finally { _cts.Dispose(); _cts = null; Update(); }
        }
        private IProgress<string> Progress()
        {
            var operation = _cts;
            return new Progress<string>(message => { if (!_closed && ReferenceEquals(operation, _cts)) _status.Text = message; });
        }
        private async Task Scan(IEnumerable<string> roots)
        {
            _status.Text = I18nCore.Tr("正在识别基岩世界…");
            var progress = Progress();
            var found = await Task.Run(() => BedrockWorlds.Discover(roots, _cts.Token, progress), _cts.Token);
            _java.ItemsSource = await Task.Run(() =>
            {
                var targets = new List<JavaTarget>();
                foreach (string name in Instances.ListInstances())
                {
                    var inst = new Instance(name);
                    if (inst.IsExternal) continue;
                    foreach (string version in inst.InstalledIds())
                    {
                        _cts.Token.ThrowIfCancellationRequested();
                        try
                        {
                            if (LauncherDiscovery.Identity(inst.path, version).Item1 == BedrockConversion.TargetVersion)
                                targets.Add(new JavaTarget { Instance = name, Version = version });
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { } // Ignore a broken unrelated installation.
                    }
                }
                return targets;
            }, _cts.Token);
            _java.SelectedIndex = _java.Items.Count > 0 ? 0 : -1;
            _items.Clear();
            foreach (var world in found)
            {
                _items.RemoveAll(w => LauncherDiscovery.SamePath(w.Path, world.Path));
                _items.Add(world);
            }
            _worlds.ItemsSource = _items.ToArray();
            _worlds.SelectedIndex = _items.Count > 0 ? _items.Count - 1 : -1;
            _status.Text = I18nCore.Tr("已发现 ") + _items.Count + I18nCore.Tr(" 个基岩世界。") + (_items.Count == 0 ? I18nCore.Tr("可手动选择目录或 .mcworld。") : "");
        }
        private void Update()
        {
            bool convert = _mode.SelectedIndex == 1, busy = _cts != null;
            Show(_native, !convert); Show(_convert, convert); Show(_cancel, busy);
            foreach (var button in new[] { _scan, _folder, _file, _browse }) button.IsEnabled = !busy;
            _mode.IsEnabled = _worlds.IsEnabled = _java.IsEnabled = _nativeRoot.IsEnabled = _confirm.IsEnabled = !busy;
            _go.Content = convert ? I18nCore.Tr("转换并导入 Java") : I18nCore.Tr("复制基岩存档");
            var world = _worlds.SelectedItem as BedrockWorldInfo;
            _details.Text = world == null ? I18nCore.Tr("请选择世界") : world.Source + " · " + world.Version + "\n" + world.Path
                + (world.HasAddons ? I18nCore.Tr("\n该世界含附加包引用；原格式复制会保留引用，跨版本转换不会把附加包变成 Java 模组。") : "");
            string error = convert ? BedrockConversion.CheckEngine(verifyHash: false) : "";
            _go.IsEnabled = !busy && world != null && (convert
                ? _java.SelectedItem != null && _confirm.IsChecked == true && error.Length == 0
                : !string.IsNullOrWhiteSpace(_nativeRoot.Text));
            if (convert)
                _limits.Text = (error.Length > 0 ? error + "\n" : "") +
                    (_java.SelectedItem == null ? I18nCore.Tr("请先安装 Java 1.21.10 并选择该目标版本。") + "\n" : "") +
                    I18nCore.Tr("本地转换不上传世界，支持部分基岩版本，最高为 ") + BedrockConversion.MaximumSourceVersion + ".\n" +
                    BedrockConversion.Limitations;
        }
        private async Task Import()
        {
            var world = _worlds.SelectedItem as BedrockWorldInfo ?? throw new IOException(I18nCore.Tr("请选择世界"));
            var progress = Progress(); string output;
            if (_mode.SelectedIndex == 1)
            {
                var target = _java.SelectedItem as JavaTarget ?? throw new IOException(I18nCore.Tr("请选择支持的 Java 目标版本"));
                if (_confirm.IsChecked != true) throw new IOException(I18nCore.Tr("请先确认转换差异"));
                var result = await Task.Run(() => BedrockConversion.Convert(world, LauncherDataImport.ResolveTarget(target.Instance),
                    target.Version, _cts.Token, progress), _cts.Token);
                _status.Text = I18nCore.Tr("已转换到：") + result.Path + "\n" +
                    string.Format(I18nCore.Tr("校验 {0} 个区块，收到 {1} 条警告。详情见 tipcl-conversion-report.json。"), result.Chunks, result.Warnings);
                return;
            }
            else
            {
                string target = _nativeRoot.Text?.Trim() ?? "";
                output = await Task.Run(() => BedrockWorlds.Import(world, target, _cts.Token, progress), _cts.Token);
            }
            _status.Text = I18nCore.Tr("已完成：") + output + I18nCore.Tr("\n原存档保留。");
        }
    }
    private static TextBlock Text(string value)
    {
        var t = UiKit.Txt(value, 13, false, "B.Ink");
        t.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        return t;
    }
    private static void Add(StackPanel panel, params object[] items)
    {
        foreach (var item in items)
        {
            var c = (Control)item; c.Margin = new Thickness(0, 0, 0, 9); panel.Children.Add(c);
        }
    }
    private static WrapPanel Row(params Button[] buttons)
    {
        var row = new WrapPanel(); foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(b); } return row;
    }
    private static void Show(StackPanel panel, bool visible)
    {
        panel.IsVisible = visible;
    }
    private static void Show(Button button, bool visible)
    {
        button.IsVisible = visible;
    }
    private static async Task<string> Folder(string title)
    {
        return await Dlg.PickFolder(title);
    }
    private static async Task<string> FilePicker()
    {
        return await Dlg.PickFile(I18nCore.Tr("选择基岩世界"), "*.mcworld", "*.zip");
    }
}
