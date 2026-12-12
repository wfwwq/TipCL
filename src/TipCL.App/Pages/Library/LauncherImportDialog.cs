#nullable enable annotations
#nullable disable warnings
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using TipCL.App.Common;
using TipCL.App.Ui;
using Element = Avalonia.Controls.Control;
using UiKit = TipCL.App.Ui.Ui;
using ButtonKind = TipCL.App.Ui.BtnKind;
namespace TipCL.App.Pages.Library;

/// <summary>引导和实例库复用同一导入面板；界面只管理选择和状态，不改变来源目录规则。</summary>
public static class LauncherImportDialog
{
    public static Element Intro()
    {
        var button = Button(I18nCore.Tr("查找已有游戏"), ButtonKind.Primary);
        var status = Text(I18nCore.Tr("可以跳过，之后也能在实例库中打开。"), 12, false, "B.InkMuted");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await ShowAsync(); status.Text = I18nCore.Tr("可以继续向导；已接入的游戏会保留在实例库中。"); }
            catch (Exception ex) { status.Text = I18nCore.Tr("打开失败：") + ex.Message; }
            finally { button.IsEnabled = true; }
        };
        return UiKit.Card(Column(
            Wrap(UiKit.Tag("PCL"), UiKit.Tag("HMCL"), UiKit.Tag(I18nCore.Tr("已有 Minecraft 目录"))),
            Text(I18nCore.Tr("不用重新开始"), 20, true),
            Text(I18nCore.Tr("找到旧启动器里的游戏，保留熟悉的模组和世界。"), 13, false, "B.InkMuted"),
            Text(I18nCore.Tr("直接接入完整实例，或只复制需要的内容。"), 13),
            button, status), 18);
    }

    public static async Task ShowAsync(Func<Task> changed = null)
    {
        var view = new ImportView(changed);
        double width = 960;
        var owner = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner != null && owner.ClientSize.Width > 0)
        {
            width = Math.Max(360, Math.Min(width, owner.ClientSize.Width - 64));
            view.Body.Height = Math.Max(260, Math.Min(540, owner.ClientSize.Height - 160));
        }
        var handle = Dlg.OpenPanel(I18nCore.Tr("从其他启动器导入"), view.Body, width);
        view.Start();
        await handle.Closed;
        view.Close();
        await view.Pending;
    }

    private sealed class Target
    {
        public string Instance = "";
        public string Version = "";
        public override string ToString() => Instance + " / " + Version;
    }

    private sealed class SourceRow
    {
        public LauncherCandidate Candidate { get; }
        public string Title => Candidate.Version;
        public string Subtitle => Candidate.Launcher + " · " + Candidate.Loader;
        public string Counts => Candidate.Mods.Count + I18nCore.Tr(" 模组 · ") + Candidate.Worlds.Count + I18nCore.Tr(" 世界");
        public string Path => Candidate.Root;
        public SourceRow(LauncherCandidate candidate) { Candidate = candidate; }
        public override string ToString() => Title + " — " + Path;
    }

    private sealed class ContentChoice : INotifyPropertyChanged
    {
        public string Name { get; }
        public bool IsMod { get; }
        public string Label => Name + (IsMod && Name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) ? I18nCore.Tr("（已停用）") : "");
        private bool _selected;
        private readonly Action<ContentChoice> _changed;
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                _changed(this);
            }
        }
        public ContentChoice(string name, bool mod, bool selected, Action<ContentChoice> changed)
        { Name = name; IsMod = mod; _selected = selected; _changed = changed; }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    private sealed class Selection
    {
        public readonly HashSet<string> Mods = new HashSet<string>(LauncherDiscovery.PathComparer);
        public readonly HashSet<string> Worlds = new HashSet<string>(LauncherDiscovery.PathComparer);
        public bool Confirmed;
    }

    private sealed class ImportView
    {
        public readonly Grid Body;
        private readonly Func<Task> _changed;
        private readonly Grid _workspace = MakeGrid(" * ", "250,14,*");
        private readonly ListBox _sources = List();
        private readonly ListBox _contentList = List();
        private readonly ComboBox _targets = UiKit.Combo(placeholder: I18nCore.Tr("选择目标实例 / 版本"));
        private readonly TextBox _sourceSearch = Input(I18nCore.Tr("搜索名称、启动器或路径"));
        private readonly TextBox _contentSearch = Input(I18nCore.Tr("筛选文件名"));
        private readonly TextBlock _sourceCount = Text(I18nCore.Tr("准备发现已有游戏"), 12, false, "B.InkMuted");
        private readonly TextBlock _sourceEmpty = Text(I18nCore.Tr("正在查找常见目录…"), 13, false, "B.InkMuted");
        private readonly TextBlock _title = Text("", 19, true);
        private readonly WrapPanel _tags = Wrap();
        private readonly TextBlock _rootPath = Text("", 12, false, "B.InkMuted");
        private readonly TextBlock _gamePath = Text("", 12, false, "B.InkMuted");
        private readonly TextBlock _evidence = Text("", 12, false, "B.InkMuted");
        private readonly TextBlock _directoryWarning = Text("", 12, false, "B.WarnInk");
        private readonly TextBlock _selectionCount = Text(I18nCore.Tr("尚未选择内容"), 12, false, "B.InkMuted");
        private readonly TextBlock _contentEmpty = Text("", 12, false, "B.InkMuted");
        private readonly TextBlock _compatibility = Text("", 12, false, "B.InkMuted");
        private readonly TextBlock _status = Text(I18nCore.Tr("准备就绪"), 13, true);
        private readonly TextBlock _actionHint = Text(I18nCore.Tr("先选择一个来源实例"), 12, false, "B.InkMuted");
        private readonly TextBlock _taskDetailText = Text("", 12, false, "B.InkMuted");
        private readonly Border _statusMark = new Border { Width = 3, CornerRadius = new CornerRadius(2) };
        private readonly ProgressBar _progress = UiKit.Prog();
        private readonly Button _quick = Button(I18nCore.Tr("重新扫描"), ButtonKind.Ghost);
        private readonly Button _manual = Button(I18nCore.Tr("手动选择"), ButtonKind.Soft);
        private readonly Button _deep = Button(I18nCore.Tr("选择扫描范围…"), ButtonKind.Chip);
        private readonly Button _cancel = Button(I18nCore.Tr("取消"), ButtonKind.Ghost);
        private readonly Button _primary = Button(I18nCore.Tr("接入此实例"), ButtonKind.Primary);
        private readonly Button _directory = Button(I18nCore.Tr("更改运行目录…"), ButtonKind.Ghost);
        private readonly Button _modeAttach = Button(I18nCore.Tr("完整实例接入"), ButtonKind.Soft);
        private readonly Button _modeCopy = Button(I18nCore.Tr("仅复制内容"), ButtonKind.Ghost);
        private readonly Button _modsTab = Button(I18nCore.Tr("模组"), ButtonKind.Soft);
        private readonly Button _worldsTab = Button(I18nCore.Tr("世界 / 存档"), ButtonKind.Ghost);
        private readonly Button _selectAll = Button(I18nCore.Tr("全选当前结果"), ButtonKind.Ghost);
        private readonly Button _clear = Button(I18nCore.Tr("清空当前结果"), ButtonKind.Ghost);
        private readonly CheckBox _confirm = UiKit.Check(I18nCore.Tr("目录正确，继续使用此目录"));
        private readonly CheckBox _trust = UiKit.Check(I18nCore.Tr("我信任此来源，了解客户端和模组可在启动时运行代码。"));
        private readonly CheckBox _compat = UiKit.Check(I18nCore.Tr("我已核对版本、加载器及模组依赖"));
        private readonly Fold _paths;
        private readonly Fold _advanced;
        private readonly Fold _taskDetails;
        private readonly Border _sourcePane;
        private readonly Border _detailPane;
        private readonly Border _directoryNotice;
        private readonly Element _details;
        private readonly Element _attachPanel;
        private readonly Element _copyPanel;
        private readonly Element _noSource;
        private readonly Dictionary<string, Selection> _selections = new Dictionary<string, Selection>(StringComparer.Ordinal);
        private readonly HashSet<string> _attached = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<LauncherCandidate> _candidates = new List<LauncherCandidate>();
        private List<ContentChoice> _choices = new List<ContentChoice>();
        private List<ContentChoice> _filteredContent = new List<ContentChoice>();
        private LauncherCandidate _current;
        private CancellationTokenSource _cts;
        private bool _busy, _closed, _updating, _copyMode, _worldsMode, _batch;
        private bool? _narrow;
        public Task Pending { get; private set; } = Task.CompletedTask;

        public ImportView(Func<Task> changed)
        {
            _changed = changed;
            _sources.Name = "LauncherSources";
            _primary.Name = "LauncherImport";
            _trust.Name = "LauncherTrust";
            _confirm.Name = "LauncherFolderConfirm";
            _compat.Name = "LauncherCompatibility";
            _modeCopy.Name = "LauncherCopy";
            _targets.Name = "LauncherDestination";
            _selectAll.Name = "LauncherSelectAll";
            _sourceSearch.Name = "LauncherFilter";
            _status.Name = "LauncherStatus";
            _sources.ItemTemplate = SourceTemplate();
            _contentList.ItemTemplate = ContentTemplate();
            _contentList.Height = 180;
            _progress.Height = 3;
            _progress.IsIndeterminate = true;

            _advanced = Expand(I18nCore.Tr("更多扫描选项"), Column(
                Text(I18nCore.Tr("自动检查常见 .minecraft、桌面、下载和游戏目录，并读取启动器配置。"), 12, false, "B.InkMuted"),
                Text(I18nCore.Tr("没找到？可以指定文件夹或磁盘深入扫描，随时取消。"), 12, false, "B.InkMuted"), _deep));
            var heading = MakeGrid("Auto", "*,Auto");
            var intro = Text(I18nCore.Tr("把已有的游戏带过来"), 17, true);
            Put(heading, Column(intro, _sourceCount), 0, 0);
            var bedrock = Button(I18nCore.Tr("基岩版存档"), ButtonKind.Soft);
            bedrock.Click += async (_, _) =>
            {
                if (_busy) return;
                bedrock.IsEnabled = false;
                try { await BedrockImportDialog.ShowAsync(); }
                catch (Exception ex) { Status(I18nCore.Tr("基岩导入未完成"), ex.Message, "B.Danger", true); }
                finally { bedrock.IsEnabled = true; }
            };
            Put(heading, Wrap(_quick, _manual, bedrock), 0, 1);

            var sourcesBody = MakeGrid("Auto,Auto,*", "*");
            Put(sourcesBody, Margin(Text(I18nCore.Tr("来源实例"), 13, true), 0, 0, 0, 8), 0, 0);
            Put(sourcesBody, Margin(_sourceSearch, 0, 0, 0, 10), 1, 0);
            var sourceHost = MakeGrid("*", "*");
            Put(sourceHost, _sources, 0, 0);
            Put(sourceHost, Margin(_sourceEmpty, 6, 12, 6, 0), 0, 0);
            Put(sourcesBody, sourceHost, 2, 0);
            _sourcePane = UiKit.Card(sourcesBody, 12);

            _paths = Expand(I18nCore.Tr("目录与识别详情"), Column(
                Text(I18nCore.Tr("游戏资源目录"), 12, true), _rootPath,
                Text(I18nCore.Tr("实际运行目录 · 模组 / 世界所在位置"), 12, true), _gamePath, _evidence, _directory));
            _directoryNotice = UiKit.Card(Column(_directoryWarning, _confirm), 10);
            Surface(_directoryNotice, "B.WarnSoft", "B.Line");
            var modes = MakeGrid("Auto", "*,8,*");
            Put(modes, _modeAttach, 0, 0);
            Put(modes, _modeCopy, 0, 2);
            _attachPanel = UiKit.Card(Column(
                Text(I18nCore.Tr("保留原来的模组和世界"), 14, true),
                Text(I18nCore.Tr("直接使用原目录，无需再复制一份游戏文件。"), 13, false, "B.InkMuted"),
                Text(I18nCore.Tr("两边使用同一份数据；在 TipCL 中移除关联，不会删除原文件。"), 12, false, "B.InkMuted")), 14);
            Surface((Border)_attachPanel, "B.Paper2", "B.LineSoft");

            var selectionBar = MakeGrid("Auto", "*,Auto,Auto");
            Put(selectionBar, _selectionCount, 0, 0);
            Put(selectionBar, _selectAll, 0, 1);
            Put(selectionBar, _clear, 0, 2);
            Label(_selectAll, I18nCore.Tr("全选结果"));
            Label(_clear, I18nCore.Tr("清空结果"));
            var targetRow = MakeGrid("Auto", "Auto,*");
            Put(targetRow, Margin(Text(I18nCore.Tr("复制到"), 13, true), 0, 8, 12, 0), 0, 0);
            Put(targetRow, _targets, 0, 1);
            var contentToolbar = MakeGrid("Auto", "Auto,*");
            Put(contentToolbar, Wrap(_modsTab, _worldsTab), 0, 0);
            Put(contentToolbar, _contentSearch, 0, 1);
            _copyPanel = Column(contentToolbar,
                selectionBar, _contentList, _contentEmpty,
                targetRow, _compatibility, _compat,
                Text(I18nCore.Tr("同名模组跳过，同名世界另存；不覆盖已有内容。"), 12, false, "B.InkMuted"));
            _details = Column(_title, _tags, _directoryNotice, modes, _attachPanel, _copyPanel, _trust, _paths);
            _noSource = Column(Text(I18nCore.Tr("选择一个来源实例"), 18, true),
                Text(I18nCore.Tr("在左侧选择后，这里会显示游戏版本、模组与世界数量。"), 13, false, "B.InkMuted"),
                Text(I18nCore.Tr("没有找到游戏？试试上方的“手动选择”或“更多扫描选项”。"), 12, false, "B.InkMuted"));
            var detailHost = MakeGrid("*", "*");
            Put(detailHost, _details, 0, 0);
            Put(detailHost, _noSource, 0, 0);
            _detailPane = UiKit.Card(new ScrollViewer { Content = detailHost }, 16);
            Put(_workspace, _sourcePane, 0, 0);
            Put(_workspace, _detailPane, 0, 2);

            _taskDetails = Expand(I18nCore.Tr("查看详细信息"), new ScrollViewer { Content = _taskDetailText, MaxHeight = 90 });
            var actionRow = MakeGrid("Auto", "*,Auto,Auto");
            var statusRow = MakeGrid("Auto", "Auto,*");
            Surface(_statusMark, "B.Accent", "B.Accent");
            Put(statusRow, Margin(_statusMark, 0, 2, 8, 8), 0, 0);
            Put(statusRow, Column(_status, _actionHint), 0, 1);
            Put(actionRow, Margin(statusRow, 0, 0, 12, 0), 0, 0);
            Put(actionRow, Margin(_cancel, 0, 0, 8, 0), 0, 1);
            Put(actionRow, _primary, 0, 2);
            _primary.MinWidth = 110;
            var footer = UiKit.Card(Column(_progress, actionRow, _taskDetails), 12);
            Surface(footer, "B.Paper2", "B.LineSoft");
            Body = MakeGrid("Auto,*,Auto", "*");
            Body.Height = 540;
            Put(Body, Margin(Column(heading, _advanced), 0, 0, 0, 12), 0, 0);
            Put(Body, _workspace, 1, 0);
            Put(Body, Margin(footer, 0, 12, 0, 0), 2, 0);
            TipCL.Presentation.SimpleLayoutHost.Bind(Body, "aux.launcher-import", intro, _sourcePane, _detailPane, footer);
            Body.SizeChanged += (_, _) => Reflow(Body.Bounds.Width);
            _quick.Click += (_, _) => Start();
            _manual.Click += (_, _) => Begin(async () =>
            {
                string path = await PickFolder(I18nCore.Tr("选择启动器目录、.minecraft 或版本目录"));
                if (path != null) await ScanAsync(new[] { path }, false, false);
            });
            _deep.Click += (_, _) => Begin(async () =>
            {
                string path = await PickFolder(I18nCore.Tr("选择要深度扫描的文件夹或磁盘"));
                if (path != null) await ScanAsync(new[] { path }, true, false);
            });
            _cancel.Click += (_, _) =>
            {
                _cts?.Cancel();
                Status(I18nCore.Tr("正在取消…"), I18nCore.Tr("等待当前任务清理完成。"), "B.Warn");
                _cancel.IsEnabled = false;
            };
            _primary.Click += (_, _) => Begin(_copyMode ? (Func<Task>)CopyAsync : AttachAsync);
            _modeAttach.Click += (_, _) => SetMode(false);
            _modeCopy.Click += (_, _) => SetMode(true);
            _modsTab.Click += (_, _) => SetContentKind(false);
            _worldsTab.Click += (_, _) => SetContentKind(true);
            _sourceSearch.TextChanged += (_, _) => { if (!_updating) FilterSources(); };
            _contentSearch.TextChanged += (_, _) => FilterContents();
            _sources.SelectionChanged += (_, _) =>
            {
                if (_updating) return;
                _current = (_sources.SelectedItem as SourceRow)?.Candidate;
                Render();
            };
            _targets.SelectionChanged += (_, _) => UpdateCompatibility();
            OnCheck(_confirm, () =>
            {
                if (_updating) return;
                if (Current != null) SelectionFor(Current).Confirmed = _confirm.IsChecked == true;
                UpdateActions();
            });
            OnCheck(_trust, () => { if (!_updating) UpdateActions(); });
            OnCheck(_compat, () => { if (!_updating) UpdateActions(); });
            _selectAll.Click += (_, _) => SelectFiltered(true);
            _clear.Click += (_, _) => SelectFiltered(false);
            _directory.Click += (_, _) => Begin(ChangeDirectoryAsync);
            RefreshTargets();
            Render();
            SetBusy(false);
            Show(_taskDetails, false);
        }

        public void Start() => Begin(async () =>
        {
            Status(I18nCore.Tr("正在自动发现…"), "", "B.AccentText");
            var roots = await Task.Run(LauncherDiscovery.DefaultPaths, _cts.Token);
            await ScanAsync(roots, false, true);
        });

        public void Close() { _closed = true; _cts?.Cancel(); }
        private LauncherCandidate Current => _current;
        private static string Key(LauncherCandidate c) => c.Root + "\n" + c.Version + "\n" + c.GameDirectory;
        private Selection SelectionFor(LauncherCandidate c)
        {
            string key = Key(c);
            if (!_selections.TryGetValue(key, out var selection))
                _selections[key] = selection = new Selection { Confirmed = !c.NeedsConfirmation };
            return selection;
        }

        private void Begin(Func<Task> action)
        {
            if (_busy || _closed) return;
            Pending = RunAsync(action);
        }

        private async Task RunAsync(Func<Task> action)
        {
            _cts = new CancellationTokenSource();
            SetBusy(true);
            try { await action(); }
            catch (OperationCanceledException) { Status(I18nCore.Tr("已取消"), I18nCore.Tr("未完成的复制已清理，可以重新操作。"), "B.Warn"); }
            catch (Exception ex) { Status(I18nCore.Tr("操作未完成"), ex.Message, "B.Danger", true); }
            finally
            {
                _cts.Dispose();
                _cts = null;
                SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (var button in new[] { _quick, _manual, _deep, _directory, _modeAttach, _modeCopy, _modsTab, _worldsTab })
                button.IsEnabled = !busy;
            _sources.IsEnabled = _sourceSearch.IsEnabled = _contentSearch.IsEnabled =
                _targets.IsEnabled = _contentList.IsEnabled = _confirm.IsEnabled = _trust.IsEnabled = _compat.IsEnabled = !busy;
            _cancel.IsEnabled = busy;
            Show(_cancel, busy);
            Show(_progress, busy);
            UpdateActions();
        }

        private void Status(string title, string details = "", string color = "B.Ink", bool expand = false)
        {
            _status.Text = title;
            // 状态色用于标记条；标题保留高对比正文色，浅色主题下不使用浅绿/琥珀小字。
            string markerColor = color == "B.Ink" ? "B.Accent" : color;
            Surface(_statusMark, markerColor, markerColor);
            _taskDetailText.Text = details;
            Show(_taskDetails, details.Length > 0);
            _taskDetails.IsExpanded = expand && details.Length > 0;
        }

        private IProgress<string> Progress()
        {
            var operation = _cts;
            return new Progress<string>(s =>
            {
                if (_closed || !_busy || !ReferenceEquals(operation, _cts)) return;
                _taskDetailText.Text = s;
                Show(_taskDetails, true);
            });
        }

        private async Task ScanAsync(IEnumerable<string> roots, bool deep, bool replace)
        {
            Status(deep ? I18nCore.Tr("正在深入扫描…") : I18nCore.Tr("正在识别实例…"), "", "B.AccentText");
            var progress = Progress();
            var found = await Task.Run(() => LauncherDiscovery.Scan(roots, deep, _cts.Token, progress), _cts.Token);
            if (_closed) return;
            string selected = Current == null ? "" : Key(Current);
            if (replace) _candidates.Clear();
            foreach (var c in found.Candidates)
            {
                int index = _candidates.FindIndex(old => LauncherDiscovery.SamePath(old.Root, c.Root) && old.Version == c.Version);
                if (index < 0) _candidates.Add(c);
                else _candidates[index] = c;
            }
            if (!replace && found.Candidates.Count > 0)
            {
                _updating = true;
                _sourceSearch.Text = "";
                _updating = false;
                selected = Key(found.Candidates[0]);
            }
            FilterSources(selected);
            string summary = _candidates.Count == 0 ? I18nCore.Tr("暂未找到游戏") : I18nCore.Tr("已发现 ") + _candidates.Count + I18nCore.Tr(" 个实例");
            string details = found.Limited || found.Warnings.Count > 0
                ? I18nCore.Tr("已检查 ") + found.Visited + I18nCore.Tr(" 个目录。")
                    + (found.Limited ? I18nCore.Tr("\n已达到扫描上限，请缩小范围后继续扫描。") : "")
                    + (found.Warnings.Count > 0 ? I18nCore.Tr("\n部分位置未能读取：\n") + string.Join("\n", found.Warnings) : "")
                : "";
            if (_candidates.Count == 0) details += I18nCore.Tr("\n可手动选择启动器所在文件夹，或使用深度扫描。");
            Status(summary, details, found.Limited || found.Warnings.Count > 0 ? "B.Warn" : "B.Ink");
        }

        private void FilterSources(string preferred = null)
        {
            string query = (_sourceSearch.Text ?? "").Trim();
            string key = preferred ?? (Current == null ? "" : Key(Current));
            var rows = _candidates.Where(c => Matches(c.Version + " " + c.Launcher + " " + c.Root, query))
                .Select(c => new SourceRow(c)).ToList();
            _updating = true;
            _sources.ItemsSource = rows;
            _sources.SelectedItem = rows.FirstOrDefault(r => Key(r.Candidate) == key) ?? rows.FirstOrDefault();
            _current = (_sources.SelectedItem as SourceRow)?.Candidate;
            _updating = false;
            _sourceCount.Text = query.Length == 0 ? I18nCore.Tr("发现 ") + _candidates.Count + I18nCore.Tr(" 个实例 · PCL / HMCL")
                : I18nCore.Tr("匹配 ") + rows.Count + " / " + _candidates.Count + I18nCore.Tr(" 个实例");
            _sourceEmpty.Text = _candidates.Count == 0
                ? I18nCore.Tr("暂未找到游戏\n\n可手动选择目录，或展开更多扫描选项。")
                : I18nCore.Tr("没有匹配的实例\n\n换个关键词试试。");
            Show(_sourceEmpty, rows.Count == 0);
            Show(_sources, rows.Count > 0);
            Render();
        }

        private void Render()
        {
            var c = Current;
            Show(_details, c != null);
            Show(_noSource, c == null);
            _choices = new List<ContentChoice>();
            if (c == null) { FilterContents(); UpdateActions(); return; }
            _trust.IsChecked = false;
            _title.Text = c.Version;
            _tags.Children.Clear();
            foreach (var tag in new[] { c.Launcher, "Minecraft " + (c.MinecraftVersion.Length == 0 ? I18nCore.Tr("未知版本") : c.MinecraftVersion),
                c.Loader, c.Mods.Count + I18nCore.Tr(" 模组"), c.Worlds.Count + I18nCore.Tr(" 世界") })
                if (!string.IsNullOrWhiteSpace(tag)) _tags.Children.Add(Margin(UiKit.Tag(tag), 0, 0, 6, 6));
            _rootPath.Text = c.Root;
            _gamePath.Text = c.GameDirectory;
            _evidence.Text = c.Explanation;
            _paths.IsExpanded = c.NeedsConfirmation || c.Warning.Length > 0;
            var sections = ((StackPanel)_details).Children;
            sections.Remove(_paths);
            sections.Insert(_paths.IsExpanded ? 2 : sections.Count, _paths);
            _directoryWarning.Text = c.Warning.Length > 0 ? c.Warning : I18nCore.Tr("这个目录需要核对。请展开详情，确认模组与世界所在位置。");
            Show(_directoryNotice, c.NeedsConfirmation || c.Warning.Length > 0);
            var saved = SelectionFor(c);
            _updating = true;
            _confirm.IsChecked = saved.Confirmed;
            _updating = false;
            _choices.AddRange(c.Mods.Select(n => new ContentChoice(n, true, saved.Mods.Contains(n), SelectionChanged)));
            _choices.AddRange(c.Worlds.Select(n => new ContentChoice(n, false, saved.Worlds.Contains(n), SelectionChanged)));
            Label(_modsTab, I18nCore.Tr("模组 (") + c.Mods.Count + ")");
            Label(_worldsTab, I18nCore.Tr("世界 (") + c.Worlds.Count + ")");
            FilterContents();
            UpdateCompatibility();
            SetMode(_copyMode);
        }

        private void SetMode(bool copy)
        {
            _copyMode = copy;
            Show(_copyPanel, copy);
            Show(_attachPanel, !copy);
            Kind(_modeAttach, copy ? ButtonKind.Ghost : ButtonKind.Soft);
            Kind(_modeCopy, copy ? ButtonKind.Soft : ButtonKind.Ghost);
            UpdateActions();
        }

        private void SetContentKind(bool worlds)
        {
            _worldsMode = worlds;
            Kind(_modsTab, worlds ? ButtonKind.Ghost : ButtonKind.Soft);
            Kind(_worldsTab, worlds ? ButtonKind.Soft : ButtonKind.Ghost);
            FilterContents();
        }

        private void FilterContents()
        {
            string query = (_contentSearch.Text ?? "").Trim();
            _filteredContent = _choices.Where(c => c.IsMod != _worldsMode && Matches(c.Name, query)).ToList();
            _contentList.ItemsSource = _filteredContent;
            bool hasCategory = _choices.Any(c => c.IsMod != _worldsMode);
            _contentEmpty.Text = hasCategory ? I18nCore.Tr("没有匹配的内容，已勾选项目不会因此清空。") : (_worldsMode ? I18nCore.Tr("这个实例没有发现世界存档。") : I18nCore.Tr("这个实例没有发现模组。"));
            Show(_contentList, _filteredContent.Count > 0);
            Show(_contentEmpty, _filteredContent.Count == 0);
            UpdateSelectionSummary();
        }

        private void SelectionChanged(ContentChoice item)
        {
            if (Current == null) return;
            var saved = SelectionFor(Current);
            var set = item.IsMod ? saved.Mods : saved.Worlds;
            if (item.Selected) set.Add(item.Name); else set.Remove(item.Name);
            if (_batch) return;
            UpdateSelectionSummary();
            if (item.IsMod) UpdateCompatibility();
        }

        private void SelectFiltered(bool selected)
        {
            _batch = true;
            try { foreach (var item in _filteredContent) item.Selected = selected; }
            finally { _batch = false; }
            UpdateSelectionSummary();
            UpdateCompatibility();
        }

        private void UpdateSelectionSummary()
        {
            int mods = _choices.Count(c => c.IsMod && c.Selected);
            int worlds = _choices.Count(c => !c.IsMod && c.Selected);
            _selectionCount.Text = I18nCore.Tr("已选 ") + mods + I18nCore.Tr(" 个模组 · ") + worlds + I18nCore.Tr(" 个世界")
                + I18nCore.Tr("  /  当前显示 ") + _filteredContent.Count + I18nCore.Tr(" 项");
            UpdateActions();
        }

        private void RefreshTargets()
        {
            var previous = _targets.SelectedItem as Target;
            var rows = new List<Target>();
            foreach (string name in Instances.ListInstances())
            {
                var instance = new Instance(name);
                if (instance.IsExternal) continue; // A copy never writes into a linked installation.
                foreach (string version in instance.InstalledIds())
                    rows.Add(new Target { Instance = name, Version = version });
            }
            _targets.ItemsSource = rows;
            _targets.SelectedItem = rows.FirstOrDefault(r => r.Instance == previous?.Instance && r.Version == previous?.Version)
                ?? rows.FirstOrDefault();
        }

        private void UpdateCompatibility()
        {
            _updating = true;
            _compat.IsChecked = false;
            _updating = false;
            var source = Current;
            var target = _targets.SelectedItem as Target;
            bool needsCheck = true;
            if (source == null || target == null)
                _compatibility.Text = I18nCore.Tr("暂无目标版本。可以先接入完整实例，或在实例库创建游戏。");
            else
            {
                try
                {
                    string warning = LauncherDataImport.Compatibility(source, LauncherDataImport.ResolveTarget(target.Instance), target.Version,
                        _choices.Any(c => c.IsMod && c.Selected));
                    needsCheck = warning.Length > 0;
                    _compatibility.Text = needsCheck ? warning : I18nCore.Tr("游戏版本匹配。所选模组的依赖也需要保持完整。");
                    _updating = true;
                    _compat.IsChecked = !needsCheck;
                    _updating = false;
                }
                catch (Exception ex) { _compatibility.Text = I18nCore.Tr("兼容性检查未完成：") + ex.Message; }
            }
            Ink(_compatibility, needsCheck && target != null ? "B.WarnInk" : "B.InkMuted");
            Show(_compat, needsCheck && target != null);
            UpdateActions();
        }

        private void UpdateActions()
        {
            string reason = "";
            string label = _copyMode ? I18nCore.Tr("复制所选内容") : I18nCore.Tr("接入此实例");
            if (_busy) reason = I18nCore.Tr("任务进行中，请稍候；可以随时取消。");
            else if (Current == null) reason = I18nCore.Tr("先在来源列表中选择一个实例。");
            else if (_trust.IsChecked != true) reason = I18nCore.Tr("请先确认来源可信。");
            else if (_confirm.IsChecked != true) reason = I18nCore.Tr("请先核对实际运行目录。");
            else if (!_copyMode && _attached.Contains(Key(Current))) { reason = I18nCore.Tr("此实例已在本次操作中接入。"); label = I18nCore.Tr("已接入"); }
            else if (_copyMode)
            {
                if (_targets.SelectedItem is not Target target) reason = I18nCore.Tr("先选择一个已安装的目标版本。");
                else if (!_choices.Any(c => c.Selected)) reason = I18nCore.Tr("至少勾选一个模组或世界。");
                else if (_compat.IsChecked != true) reason = I18nCore.Tr("请确认版本与加载器兼容性。");
                else
                {
                    try
                    {
                        if (LauncherDiscovery.SamePath(Current.GameDirectory, VersionSettings.GameDir(LauncherDataImport.ResolveTarget(target.Instance), target.Version)))
                            reason = I18nCore.Tr("来源与目标相同，请选择其他目标版本。");
                    }
                    catch (Exception ex) { reason = ex.Message; }
                }
            }
            Label(_primary, label);
            _primary.IsEnabled = reason.Length == 0 && !_closed;
            _actionHint.Text = reason.Length > 0 ? reason : (_copyMode ? I18nCore.Tr("复制到所选版本，不覆盖已有内容。") : I18nCore.Tr("直接使用原目录，不搬动原文件。"));
            _selectAll.IsEnabled = _clear.IsEnabled = !_busy && _filteredContent.Count > 0;
            _directory.IsEnabled = !_busy && Current != null;
        }

        private async Task ChangeDirectoryAsync()
        {
            var c = Current;
            if (c == null) return;
            string path = await PickFolder(I18nCore.Tr("选择实际包含 mods / saves 的运行目录"));
            if (path == null) return;
            c.GameDirectory = LauncherDiscovery.FullPath(path);
            c.Warning = "";
            await Task.Run(() => LauncherDiscovery.RefreshContents(c, _cts.Token), _cts.Token);
            c.NeedsConfirmation = true;
            c.Explanation = I18nCore.Tr("用户指定的运行目录");
            SelectionFor(c).Confirmed = false;
            Render();
            Status(I18nCore.Tr("已更新目录"), I18nCore.Tr("核对模组和世界数量后，再继续接入。"));
        }

        private LauncherCandidate CheckedSource()
        {
            var source = Current ?? throw new IOException(I18nCore.Tr("请选择来源实例"));
            if (_trust.IsChecked != true) throw new IOException(I18nCore.Tr("请先确认来源可信。"));
            if (_confirm.IsChecked != true) throw new IOException(I18nCore.Tr("请先核对实际游戏目录并勾选确认"));
            return source;
        }

        private async Task AttachAsync()
        {
            var source = CheckedSource();
            Status(I18nCore.Tr("正在接入实例…"), "", "B.AccentText");
            _cts.Token.ThrowIfCancellationRequested();
            string name = await Task.Run(() => ExternalInstances.Attach(source, _cts.Token), _cts.Token);
            _attached.Add(Key(source));
            Status(I18nCore.Tr("已接入：") + name, I18nCore.Tr("原文件没有搬动，可从实例库启动。\n") + source.GameDirectory, "B.Ok");
            RefreshTargets();
            await ChangedAsync();
        }

        private async Task CopyAsync()
        {
            var source = CheckedSource();
            var target = _targets.SelectedItem as Target ?? throw new IOException(I18nCore.Tr("请选择目标版本"));
            if (_compat.IsChecked != true) throw new IOException(I18nCore.Tr("请先核对版本与加载器兼容性"));
            var mods = _choices.Where(c => c.IsMod && c.Selected).Select(c => c.Name).ToList();
            var worlds = _choices.Where(c => !c.IsMod && c.Selected).Select(c => c.Name).ToList();
            Status(I18nCore.Tr("正在复制所选内容…"), "", "B.AccentText");
            var progress = Progress();
            bool mismatchConfirmed = _compat.IsVisible && _compat.IsChecked == true;
            var result = await Task.Run(() => LauncherDataImport.Copy(source, LauncherDataImport.ResolveTarget(target.Instance), target.Version,
                mods, worlds, mismatchConfirmed, _cts.Token, progress), _cts.Token);
            Status(I18nCore.Tr("已复制 ") + result.Imported.Count + I18nCore.Tr(" 项 · 跳过 ") + result.Skipped.Count + I18nCore.Tr(" 项"),
                I18nCore.Tr("目标：") + VersionSettings.GameDir(LauncherDataImport.ResolveTarget(target.Instance), target.Version)
                + (result.Skipped.Count > 0 ? I18nCore.Tr("\n未覆盖同名模组：\n") + string.Join("\n", result.Skipped) : ""),
                result.Imported.Count > 0 ? "B.Ok" : "B.Warn");
            await ChangedAsync();
        }

        private async Task ChangedAsync()
        {
            try
            {
                if (_changed != null && !_closed) await _changed();
                await InProcessApi.Instance.CallAsync<object>("refresh_external_instances");
            }
            catch (Exception ex)
            {
                Status(I18nCore.Tr("操作已完成，列表刷新失败"), I18nCore.Tr("可关闭面板后手动刷新实例库。\n") + ex.Message, "B.Warn", true);
            }
        }

        private void Reflow(double width)
        {
            if (width <= 0) return;
            bool narrow = width < 720;
            if (_narrow == narrow) return;
            _narrow = narrow;
            _workspace.RowDefinitions.Clear();
            _workspace.ColumnDefinitions.Clear();
            if (narrow)
            {
                Columns(_workspace, "*");
                Rows(_workspace, "170,12,*");
                Grid.SetRow(_sourcePane, 0); Grid.SetColumn(_sourcePane, 0);
                Grid.SetRow(_detailPane, 2); Grid.SetColumn(_detailPane, 0);
            }
            else
            {
                Columns(_workspace, "250,14,*");
                Rows(_workspace, "*");
                Grid.SetRow(_sourcePane, 0); Grid.SetColumn(_sourcePane, 0);
                Grid.SetRow(_detailPane, 0); Grid.SetColumn(_detailPane, 2);
            }
        }
    }

    private static bool Matches(string text, string query) => query.Length == 0 || text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    private static IDataTemplate SourceTemplate() => new FuncDataTemplate<SourceRow>((row, _) =>
    {
        // 容器回收会暂时清空 Content；筛选或重扫时不能解引用空行。
        if (row == null) return null;
        var name = Text(row.Title, 14, true);
        name.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        name.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var path = Text(row.Path, 11, false, "B.InkSoft");
        path.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        path.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var panel = Column(name, Text(row.Subtitle, 12, false, "B.InkSoft"), Text(row.Counts, 12, false, "B.InkSoft"), path);
        panel.Spacing = 0;
        ToolTip.SetTip(panel, row.Path);
        return panel;
    }, supportsRecycling: false);

    private static IDataTemplate ContentTemplate() => new FuncDataTemplate<ContentChoice>((choice, _) =>
    {
        if (choice == null) return null;
        var box = UiKit.Check(choice.Label);
        box.Content = Text(choice.Label);
        box.Margin = new Thickness(4, 5, 4, 5);
        box.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(ContentChoice.Selected)) { Source = choice, Mode = BindingMode.TwoWay });
        return box;
    }, supportsRecycling: false);

    // 仅作用于导入列表；不继承系统蓝色选中态，随启动器主色和明暗主题一起更新。
    private static ControlTheme ImportRowTheme()
    {
        var theme = new ControlTheme(typeof(ListBoxItem));
        theme.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, new DynamicResourceExtension("B.Paper")));
        theme.Setters.Add(new Setter(ListBoxItem.ForegroundProperty, new DynamicResourceExtension("B.Ink")));
        theme.Setters.Add(new Setter(ListBoxItem.BorderBrushProperty, new DynamicResourceExtension("B.LineSoft")));
        theme.Setters.Add(new Setter(ListBoxItem.BorderThicknessProperty, new Thickness(1)));
        theme.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(6, 4, 6, 4)));
        theme.Setters.Add(new Setter(ListBoxItem.MarginProperty, new Thickness(0, 2, 0, 2)));
        theme.Setters.Add(new Setter(ListBoxItem.HorizontalContentAlignmentProperty, Avalonia.Layout.HorizontalAlignment.Stretch));
        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<ListBoxItem>((item, scope) =>
            {
                var presenter = new ContentPresenter { Name = "PART_ContentPresenter" };
                scope.Register(presenter.Name, presenter);
                presenter.Bind(ContentPresenter.ContentProperty, new TemplateBinding(ContentControl.ContentProperty), BindingPriority.Template);
                presenter.Bind(ContentPresenter.ContentTemplateProperty, new TemplateBinding(ContentControl.ContentTemplateProperty), BindingPriority.Template);
                presenter.Bind(ContentPresenter.MarginProperty, new TemplateBinding(TemplatedControl.PaddingProperty), BindingPriority.Template);
                presenter.Bind(ContentPresenter.HorizontalContentAlignmentProperty,
                    new TemplateBinding(ContentControl.HorizontalContentAlignmentProperty), BindingPriority.Template);
                var border = new Border { Name = "ImportRowSurface", CornerRadius = new CornerRadius(8), Child = presenter };
                scope.Register(border.Name, border);
                border.Bind(Border.BackgroundProperty, new TemplateBinding(TemplatedControl.BackgroundProperty), BindingPriority.Template);
                border.Bind(Border.BorderBrushProperty, new TemplateBinding(TemplatedControl.BorderBrushProperty), BindingPriority.Template);
                border.Bind(Border.BorderThicknessProperty, new TemplateBinding(TemplatedControl.BorderThicknessProperty), BindingPriority.Template);
                return border;
            })));
        var hover = new Style(s => s.Nesting().Class(":pointerover"));
        hover.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, new DynamicResourceExtension("B.Hover")));
        theme.Children.Add(hover);
        var selected = new Style(s => s.Nesting().Class(":selected"));
        selected.Setters.Add(new Setter(ListBoxItem.BackgroundProperty, new DynamicResourceExtension("B.AccentSoft")));
        selected.Setters.Add(new Setter(ListBoxItem.BorderBrushProperty, new DynamicResourceExtension("B.AccentBorder")));
        theme.Children.Add(selected);
        var focus = new Style(s => s.Nesting().Class(":focus-visible"));
        focus.Setters.Add(new Setter(ListBoxItem.BorderBrushProperty, new DynamicResourceExtension("B.Accent")));
        theme.Children.Add(focus);
        var disabled = new Style(s => s.Nesting().Class(":disabled"));
        disabled.Setters.Add(new Setter(ListBoxItem.OpacityProperty, 0.5));
        theme.Children.Add(disabled);
        return theme;
    }

    private static ListBox List()
    {
        var list = new ListBox { BorderThickness = new Thickness(0), MinWidth = 0 };
        list.ItemContainerTheme = ImportRowTheme();
        list[!ListBox.BackgroundProperty] = Res.Bind("B.Paper");
        list[!ListBox.ForegroundProperty] = Res.Bind("B.Ink");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        return list;
    }

    private static TextBlock Text(string value, double size = 13, bool bold = false, string color = "B.Ink")
    {
        // 前景绑定统一由 Ink 持有，避免旧色订阅在换主题时覆盖新的警告状态色。
        var text = UiKit.Txt(value, size, bold);
        Ink(text, color);
        text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        return text;
    }

    private static void Ink(TextBlock text, string color)
    {
        text[!TextBlock.ForegroundProperty] = Res.Bind(color);
    }

    private static void Surface(Border border, string background, string line)
    {
        border[!Border.BackgroundProperty] = Res.Bind(background);
        border[!Border.BorderBrushProperty] = Res.Bind(line);
    }

    private static Button Button(string value, ButtonKind kind)
    {
        var button = UiKit.Btn(value, kind);
        Label(button, value);
        return button;
    }

    private static void Label(Button button, string text)
    {
        button.Content = text;
        Avalonia.Automation.AutomationProperties.SetName(button, text);
    }

    private static void Kind(Button button, ButtonKind kind)
    {
        button.Theme = UiKit.Btn("", kind).Theme;
    }

    private static TextBox Input(string label)
    {
        var box = UiKit.Input(label);
        box.Watermark = label;
        Avalonia.Automation.AutomationProperties.SetName(box, label);
        return box;
    }

    // 使用轻量折叠按钮，避免两套框架默认 Expander 的大标题栏挤占列表高度。
    private sealed class Fold : StackPanel
    {
        private readonly string _title;
        private readonly Button _toggle;
        private readonly Element _content;
        private bool _expanded;
        public bool IsExpanded
        {
            get => _expanded;
            set
            {
                _expanded = value;
                Label(_toggle, (value ? "▾ " : "▸ ") + _title);
                Show(_content, value);
            }
        }
        public Fold(string title, Element content)
        {
            _title = title;
            _content = content;
            _toggle = Button(title, ButtonKind.Ghost);
            _toggle.Padding = new Thickness(6, 2, 6, 2);
            _toggle.MinHeight = 24;
            _toggle.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            _toggle.Click += (_, _) => IsExpanded = !IsExpanded;
            Children.Add(_toggle);
            Children.Add(Margin(content, 6, 8, 0, 0));
            IsExpanded = false;
        }
    }

    private static Fold Expand(string title, Element content) => new Fold(title, content);

    private static void OnCheck(CheckBox box, Action changed)
    {
        box.IsCheckedChanged += (_, _) => changed();
    }

    private static void Show(Element element, bool visible)
    {
        element.IsVisible = visible;
    }

    private static Element Margin(Element element, double left, double top, double right, double bottom)
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    private static StackPanel Column(params Element[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children)
        {
            Margin(child, 0, 0, 0, 8);
            panel.Children.Add(child);
        }
        return panel;
    }

    private static WrapPanel Wrap(params Element[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children)
        {
            Margin(child, 0, 0, 6, 6);
            panel.Children.Add(child);
        }
        return panel;
    }

    private static Grid MakeGrid(string rows, string columns)
    {
        var grid = new Grid();
        Rows(grid, rows);
        Columns(grid, columns);
        return grid;
    }

    private static GridLength Length(string value)
    {
        value = value.Trim();
        if (value == "*") return new GridLength(1, GridUnitType.Star);
        if (value == "Auto") return GridLength.Auto;
        return new GridLength(double.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Rows(Grid grid, string rows)
    {
        foreach (var row in rows.Split(',')) grid.RowDefinitions.Add(new RowDefinition { Height = Length(row) });
    }

    private static void Columns(Grid grid, string columns)
    {
        foreach (var col in columns.Split(',')) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Length(col) });
    }

    private static void Put(Grid grid, Element child, int row, int col)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, col);
        grid.Children.Add(child);
    }

    private static async Task<string> PickFolder(string title)
    {
        return await Dlg.PickFolder(title);
    }
}
