// 设置页 · 数据装载 / 防抖自动保存 / 主题联动（M2-B5，对照 Windows 版 SettingsPage.cs
// LoadAsync / WireAutoSave / QueueSave / AutoSaveAsync / SaveAsync ~L1295-1685）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Shell;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core;
using TipCL.ExtensionUi;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Settings;

public sealed partial class SettingsPage
{
    // ───────────────────────────── 主题 Extras（ui-theme.json） ─────────────────────────────

    private sealed class ThemeExtras
    {
        public string ThemeColor { get; set; } = ThemeService.DefaultAccent;
        public string Background { get; set; } = "default";
        public bool FlyAnimation { get; set; } = true;
        public int FlyDurationMs { get; set; } = 620;
    }

    private static ThemeExtras _extras = LoadExtras();

    private static string ExtrasPath =>
        Path.Combine(Utils.ROOT, "ui-theme.json");

    private static ThemeExtras LoadExtras()
    {
        try
        {
            if (File.Exists(ExtrasPath))
                return JsonSerializer.Deserialize<ThemeExtras>(File.ReadAllText(ExtrasPath)) ?? new ThemeExtras();
        }
        catch (Exception) { }
        return new ThemeExtras();
    }

    private static void SaveExtras()
    {
        try
        {
            Directory.CreateDirectory(Utils.ROOT);
            File.WriteAllText(ExtrasPath, JsonSerializer.Serialize(_extras, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }
    }

    /// <summary>把持久化的主题色/背景同步进 ThemeService（启动后首次进设置页也会对齐）。</summary>
    private static void SyncPersistedVisuals(string? color, string? background)
    {
        _extras.ThemeColor = NormalizeColor(color) ?? _extras.ThemeColor;
        _extras.Background = NormalizeBackground(background) ?? _extras.Background;
        ThemeService.Apply(_extras.ThemeColor, _extras.Background);
    }

    private static string? NormalizeColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        hex = hex.Trim();
        if (!hex.StartsWith('#')) return null;
        return hex.Length is 7 or 9 ? hex : null;
    }

    private static string? NormalizeBackground(string? preset)
        => preset is "default" or "eye" or "warm" or "mist" ? preset : null;

    // ───────────────────────────── 装载 ─────────────────────────────

    private readonly Dictionary<string, string> _savedValues = new();

    public override Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        // 刷新不能吃掉待保存的编辑，也不能与另一轮回填交错。
        if (_sync || _saving || _saveTimer is { IsEnabled: true }) return;
        if (_loaded && (ReadSettingsValues().Any(p => !MatchesSaved(p.Key, p.Value))
            || (_gameDir.Text ?? "").Trim() != _gameDir0
            || _cfClear || _aiKeyClear || !string.IsNullOrWhiteSpace(_cfKey.Text)
            || !string.IsNullOrWhiteSpace(_aiKey.Text))) return;
        _sync = true;
        IsEnabled = false;
        try
        {
            var cfg = await Api.CallAsync<TipCL.Core.Launcher.LauncherConfig>("get_settings");
            bool backendDark = UiClass.IsDark;
            if (cfg != null)
            {
                string S(string k, string d = "") => Py.S(cfg.Get(k, d));
                bool B(string k, bool d = false) => Py.Truthy(cfg.Get(k, Py.Box(d)));
                int I(string k, int d) => (int)Py.IntOr(cfg.Get(k, Py.Box(d)), d);

                backendDark = cfg.data.ContainsKey("ui_dark") ? Py.Truthy(cfg.data.Get("ui_dark", Py.Box(backendDark))) : backendDark;
                _dark.IsChecked = backendDark;
                _threads.Value = Math.Clamp(I("download_threads", 8), 1, 64);
                _segs.Value = Math.Clamp(I("download_segments", 4), 1, 16);
                _mem.Value = Math.Clamp(I("default_memory_mb", 4096), 512, 32768);
                if (cfg.Get("default_resolution") is IEnumerable<object> res)
                {
                    var arr = res.ToList();
                    if (arr.Count >= 2)
                    {
                        _w.Text = Py.S(arr[0]);
                        _h.Text = Py.S(arr[1]);
                    }
                }
                _limit.Text = I("download_limit_kbps", 0).ToString();
                SelectKey(_src, S("download_source", "auto"));
                SelectKey(_comm, S("community_source", "auto"));
                _proxy.IsChecked = B("use_system_proxy", true);
                SelectKey(_iso, S("default_isolation", "none"));
                SelectKey(_gc, S("gc_preset", "auto"));
                SelectKey(_vis, S("launcher_visibility", "keep"));
                SelectKey(_home, S("homepage_mode", "news"));
                SelectKey(_win, S("window_mode", "window"));
                _homePath.Text = S("custom_homepage");
                _jvm.Text = S("default_jvm_args");
                _shareLib.IsChecked = B("share_libraries");
                _shareAssets.IsChecked = B("share_assets");
                _autoUpdate.IsChecked = B("auto_check_update", true);
                _cfSet = B("curseforge_api_key_set");
                _cfHint = S("curseforge_api_key_hint");
                _aiKeySet = B("ai_api_key_set");
                _aiKeyHint = S("ai_api_key_hint");
                SelectKey(_aiMode, S("ai_mode", "builtin").Trim().ToLowerInvariant() == "custom" ? "custom" : "builtin");
                _aiBase.Text = S("ai_base_url");
                SetAiModel(S("ai_model"));
                _aiCtxCustom = S("ai_context_window", "204800");
                _aiCtx.Text = _aiCtxCustom;
                _aiMaxTokens.Text = S("ai_max_tokens", "8192");
                _aiFallback.Text = S("ai_fallback_model");
                _gameDir0 = cfg.instances_dir;
                _gameDir.Text = _gameDir0;
                _bgPath.Text = S("ui_background");
                _bgFolder.Text = S("ui_background_folder");
                _bgShuffle.IsChecked = B("ui_background_shuffle");
                _bgInterval.Value = Math.Clamp(I("ui_background_interval", 10), 1, 120);
                _bgBlur.Value = Math.Clamp(I("ui_background_blur", 0), 0, 40);
                _bgDim.Value = Math.Clamp(I("ui_background_dim", 0), 0, 80);
                SyncPersistedVisuals(S("theme_color", _extras.ThemeColor), S("ui_bg_preset", _extras.Background));
            }
            else throw new InvalidOperationException(I18nCore.Tr("设置读取失败"));
            SyncSecretBoxes();
            SyncAiRows();
            SyncAppearanceControls();
            SyncWallpaperInfo();
            await ReloadInstancesAsync();
            _multi.IsChecked = await Api.TryCallAsync("allow_multi_instance", false);
            await ReloadLanguagesAsync();
            _motion.IsChecked = Py.Truthy(Config.CONFIG.Get("ui_motion", Motion.UserEnabled));
            // 帧率角标(默认关):回填开关 + 让角标按配置跟上(这里只改运行态不写盘)
            bool fpsOn = FpsOverlay.ReadConfig();
            _fps.IsChecked = fpsOn;
            FpsOverlay.Apply(fpsOn);
            _fly.IsChecked = _extras.FlyAnimation;
            _flyDur.Value = Math.Clamp(_extras.FlyDurationMs, 200, 1200);
            _flyDurLbl.Text = $"{(int)_flyDur.Value} ms";
            _color = _extras.ThemeColor;
            _themeInfo.Text = "";
            if (backendDark != UiClass.IsDark)
                ApplyDark(backendDark);
            else
                ApplyVisuals();
            _savedValues.Clear();
            RememberSaved(ReadSettingsValues());
        }
        finally
        {
            _sync = false;
            IsEnabled = true;
        }
        _loaded = true;
        await ReloadThemesAsync();
    }

    private async Task ReloadInstancesAsync()
    {
        var rows = await Api.TryCallAsync<List<object>>("get_instances", new List<object>());
        var names = rows?.Select(r => Py.S(Py.D(r).Get("name"))).Where(n => n.Length > 0).ToList() ?? new List<string>();
        var sel = KeyOf(_inst);
        _inst.Items.Clear();
        foreach (var n in names) _inst.Items.Add(n);
        if (!string.IsNullOrEmpty(sel) && _inst.Items.Contains(sel))
            _inst.SelectedItem = sel;
        else if (_inst.Items.Count > 0)
            _inst.SelectedIndex = 0;
        var dflt = await Api.TryCallAsync("get_setting", "", new { key = "default_instance", dflt = "" });
        if (!string.IsNullOrEmpty(dflt) && _inst.Items.Contains(dflt))
            _inst.SelectedItem = dflt;
    }

    private async Task ReloadThemesAsync()
    {
        var plan = AppearancePlan.Current(_appearanceHost);
        var packs = plan.Available ? await Api.TryCallAsync<List<object>>("list_themes") : null;
        if (!ReferenceEquals(plan, AppearancePlan.Current(_appearanceHost))) return;
        _listedAppearance = plan;
        string? selected = _themePack.SelectedItem as string;
        _themePack.Items.Clear();
        if (packs != null)
            foreach (var row in packs.Cast<PyDict>())
                if (row.Get("name") is string name && !string.IsNullOrWhiteSpace(name)) _themePack.Items.Add(name);
        if (selected != null && _themePack.Items.Contains(selected)) _themePack.SelectedItem = selected;
        else if (_themePack.Items.Count > 0) _themePack.SelectedIndex = 0;
        _themeInfo.Text = packs == null ? I18nCore.Tr("区块不可用")
            : _themePack.Items.Count == 0 ? I18nCore.Tr("还没有保存的主题包") : "";
    }

    // ───────────────────────────── 自动保存（500ms 防抖） ─────────────────────────────

    private void WireAutoSave()
    {
        WireLanguage();
        foreach (var c in new[] { _dark, _motion, _fly, _proxy, _shareLib, _shareAssets, _multi, _autoUpdate, _bgShuffle, _fps })
            c.IsCheckedChanged += (_, _) => QueueSave();
        foreach (var c in new[] { _bg, _src, _comm, _inst, _iso, _gc, _win, _vis, _home, _aiMode, _aiModel })
            c.SelectionChanged += (_, _) => QueueSave();
        foreach (var s in new[] { _flyDur, _threads, _segs, _mem, _bgInterval, _bgBlur, _bgDim })
            s.PropertyChanged += (_, e) => { if (e.Property.Name == nameof(Slider.Value)) QueueSave(); };
        // 文本框打字时不存，离开输入框（或回车）再存，免得存进半截路径
        foreach (var t in new[] { _limit, _w, _h, _jvm, _homePath, _gameDir, _aiBase, _aiKey, _aiCtx, _aiMaxTokens, _aiFallback, _cfKey, _bgPath, _bgFolder })
        {
            // Keyboard focus can come from search. Only a real edit should queue a save.
            bool edited = false;
            t.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty && !_sync && t.IsKeyboardFocusWithin) edited = true;
            };
            t.LostFocus += (_, _) =>
            {
                if (!edited) return;
                edited = false;
                QueueSave();
            };
            t.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) QueueSave(); };
        }
    }

    private void QueueSave()
    {
        if (_sync || !_loaded) return;
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                Run(AutoSaveAsync, I18nCore.Tr("保存失败"));
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
        _saveState.Text = I18nCore.Tr("保存中…");
    }

    /// <summary>离开设置页时把还没落盘的改动立刻存掉。</summary>
    private void FlushSave()
    {
        if (_saveTimer is { IsEnabled: true })
        {
            _saveTimer.Stop();
            Run(AutoSaveAsync, I18nCore.Tr("保存失败"));
        }
    }

    private async Task AutoSaveAsync()
    {
        if (_saving)
        {
            _savePending = true;
            return;
        }
        _saving = true;
        try
        {
            do
            {
                _savePending = false;
                await SaveAsync(auto: true);
            } while (_savePending);
            _saveState.Text = I18nCore.Tr("已自动保存");
        }
        catch (Exception)
        {
            _saveState.Text = I18nCore.Tr("保存失败");
            throw;
        }
        finally
        {
            _saving = false;
        }
    }

    // ───────────────────────────── 全量保存（键表照 Windows 版 SaveAsync） ─────────────────────────────

    private async Task SaveAsync(bool auto)
    {
        // 先预览再确认，取消时不提交旧输入，也不覆盖确认期间的新草稿。
        string typed = (_gameDir.Text ?? "").Trim();
        if (typed.Length > 0 && typed != _gameDir0)
        {
            try
            {
                // Reuse the launcher's canonical path validation and instances_dir update.
                string current = _gameDir0;
                string? accepted = await GameLocationDialog.ConfirmAsync(typed, current,
                    _shareLib.IsChecked == true, _shareAssets.IsChecked == true,
                    () => _gameDir0 == current && _gameDir.Text?.Trim() == typed);
                if (accepted != null) _gameDir0 = accepted;
                if (_gameDir.Text?.Trim() == typed) _gameDir.Text = _gameDir0;
                if (accepted == null) return;
            }
            catch (Exception ex)
            {
                if (_gameDir.Text?.Trim() == typed) _gameDir.Text = _gameDir0;
                Toast(I18nCore.Tr("游戏目录无效"), ex.Message, ToastKind.Error);
                return;
            }
        }

        var data = ReadSettingsValues();
        foreach (string key in data.Keys.ToList())
            if (MatchesSaved(key, data[key])) data.Remove(key);
        // 秘密行：非空才提交，否则按清除标记提交 *_clear
        bool clearCf = _cfClear, clearAi = _aiKeyClear;
        string cf = (_cfKey.Text ?? "").Trim();
        if (cf.Length > 0) data["curseforge_api_key"] = cf;
        else if (_cfClear) data["curseforge_api_key_clear"] = Py.Box(true);
        string aiKey = (_aiKey.Text ?? "").Trim();
        if (aiKey.Length > 0) data["ai_api_key"] = aiKey;
        else if (_aiKeyClear) data["ai_api_key_clear"] = Py.Box(true);

        if (data.Count > 0)
        {
            var receipt = await Api.CallAsync<PyDict>("save_settings", new { data, report_persistence = true });
            if (receipt?.Get("persisted") is not true) throw new IOException(I18nCore.Tr("保存失败"));
            // Never copy submitted credentials or one-shot clear flags into the comparison cache.
            data.Remove("curseforge_api_key");
            data.Remove("curseforge_api_key_clear");
            data.Remove("ai_api_key");
            data.Remove("ai_api_key_clear");
            RememberSaved(data);
            if (data.ContainsKey("ui_background") || data.ContainsKey("ui_background_folder")) SyncWallpaperInfo();
            if (cf.Length > 0 && (_cfKey.Text ?? "").Trim() == cf)
            {
                _cfKey.Text = "";
                _cfSet = true;
            }
            if (aiKey.Length > 0 && (_aiKey.Text ?? "").Trim() == aiKey)
            {
                _aiKey.Text = "";
                _aiKeySet = true;
            }
            if (clearCf && cf.Length == 0 && _cfClear) { _cfClear = false; _cfSet = false; }
            if (clearAi && aiKey.Length == 0 && _aiKeyClear) { _aiKeyClear = false; _aiKeySet = false; }
            SyncSecretBoxes();
        }

        string lang = KeyOf(_lang);
        bool langChanged = LanguageChanged(lang);
        if (langChanged)
        {
            await Api.CallAsync<object?>("set_language", new { lang });
            _lang0 = lang;
        }

        // 外观未编辑时不重放旧控件值（例如用户刚点过标题栏明暗按钮）。
        if (data.ContainsKey("ui_fly_animation") || data.ContainsKey("ui_fly_duration_ms"))
        {
            _extras.FlyAnimation = _fly.IsChecked == true;
            _extras.FlyDurationMs = (int)_flyDur.Value;
            SaveExtras();
        }
        if (data.ContainsKey("ui_motion")) Motion.Enabled = _motion.IsChecked == true;
        if (data.ContainsKey("theme_color") || data.ContainsKey("ui_bg_preset")) ApplyVisuals();

        if (langChanged)
            Toast(I18nCore.Tr("语言已切换"), I18nCore.Tr("下次启动启动器后界面才会变成新语言"), ToastKind.Info);
    }

    // 快照取 UI 的归一化值：只提交用户改过的键，不把其他页面的新配置覆盖成旧值。
    private PyDict ReadSettingsValues()
    {
        var data = new PyDict
        {
            ["ui_dark"] = Py.Box(_dark.IsChecked == true),
            ["download_threads"] = Py.Box((int)_threads.Value),
            ["download_segments"] = Py.Box((int)_segs.Value),
            ["default_memory_mb"] = Py.Box((int)_mem.Value),
            ["default_resolution"] = Py.L(IntOr(_w.Text, 854), IntOr(_h.Text, 480)),
            ["download_source"] = KeyOf(_src),
            ["community_source"] = KeyOf(_comm),
            ["use_system_proxy"] = Py.Box(_proxy.IsChecked == true),
            ["download_limit_kbps"] = Py.Box(IntOr(_limit.Text, 0)),
            ["default_isolation"] = KeyOf(_iso),
            ["default_jvm_args"] = (_jvm.Text ?? "").Trim(),
            ["gc_preset"] = KeyOf(_gc),
            ["launcher_visibility"] = KeyOf(_vis),
            ["homepage_mode"] = KeyOf(_home),
            ["custom_homepage"] = (_homePath.Text ?? "").Trim(),
            ["window_mode"] = KeyOf(_win),
            ["auto_check_update"] = Py.Box(_autoUpdate.IsChecked == true),
            ["share_libraries"] = Py.Box(_shareLib.IsChecked == true),
            ["share_assets"] = Py.Box(_shareAssets.IsChecked == true),
            ["default_instance"] = KeyOf(_inst),
            ["ai_mode"] = AiModeWire(),
            ["ai_base_url"] = (_aiBase.Text ?? "").Trim(),
            ["ai_model"] = AiModelValue(),
            // AI6-A1:窗口按 ContextWindow 的口径夹取(内置网关强制 264,192,不看这个键)
            ["ai_context_window"] = Py.Box(int.TryParse((_aiCtxCustom ?? "").Trim(), out var ctx) ? ContextWindow.Clamp(ctx) : ContextWindow.DefaultCustomTokens),
            // AI6-A1(§2.5):输出上限夹在 512-32768(端点不支持时运行时自动降级到 4096 / 2048)
            ["ai_max_tokens"] = Py.Box(int.TryParse((_aiMaxTokens.Text ?? "").Trim(), out var outTok) ? Math.Clamp(outTok, 512, 32768) : 8192),
            ["ai_fallback_model"] = (_aiFallback.Text ?? "").Trim(),
            ["ai_confirm_writes"] = Py.Box(true),
            ["ui_background"] = (_bgPath.Text ?? "").Trim(),
            ["ui_background_folder"] = (_bgFolder.Text ?? "").Trim(),
            ["ui_background_shuffle"] = Py.Box(_bgShuffle.IsChecked == true),
            ["ui_background_interval"] = Py.Box((int)_bgInterval.Value),
            ["ui_background_blur"] = Py.Box((int)_bgBlur.Value),
            ["ui_background_dim"] = Py.Box((int)_bgDim.Value),
            ["theme_color"] = _color,
            ["ui_bg_preset"] = KeyOf(_bg),
            ["ui_motion"] = Py.Box(_motion.IsChecked == true),
            ["ui_show_fps"] = Py.Box(_fps.IsChecked == true),
            ["ui_fly_animation"] = Py.Box(_fly.IsChecked == true),
            ["ui_fly_duration_ms"] = Py.Box((int)_flyDur.Value),
            ["allow_multi_instance"] = Py.Box(_multi.IsChecked == true),
        };
        return data;
    }

    // The titlebar updates the mounted checkbox before its external write completes.
    // A confirmed shell save is not a settings-page draft.
    internal void ConfirmShellDarkPreference(bool dark)
    {
        if (_loaded && _dark.IsChecked == dark)
            _savedValues["ui_dark"] = JsonSerializer.Serialize(dark);
    }

    private bool MatchesSaved(string key, object? value) =>
        _savedValues.TryGetValue(key, out string? saved) && saved == JsonSerializer.Serialize(value);

    private void RememberSaved(PyDict data)
    {
        foreach (var pair in data)
            _savedValues[pair.Key] = JsonSerializer.Serialize(pair.Value);
    }

    private static int IntOr(string? s, int fallback)
        => int.TryParse(s?.Trim(), out var v) && v >= 0 ? v : fallback;

    private string AiModeWire() => KeyOf(_aiMode) == "custom" ? "custom" : "builtin";

    private string AiModelValue()
    {
        string text = (_aiModel.SelectedItem as string ?? "").Trim();
        if (text.Length > 0) return text;
        return _aiModel.SelectedItem as string ?? "";
    }

    private void SetAiModel(string? name)
    {
        string text = name?.Trim() ?? "";
        if (text.Length == 0) return;
        if (!_aiModel.Items.Contains(text)) _aiModel.Items.Add(text);
        _aiModel.SelectedItem = text;
        _aiModel.SelectedItem = text;
    }

    // ───────────────────────────── 视觉应用 ─────────────────────────────

    private void ApplyDark(bool dark)
    {
        // Ui.ApplyTheme replays the custom palette exactly once when the theme changes.
        if (TopLevel.GetTopLevel(this) is MainWindow win)
            win.SetDark(dark);
        else
            UiClass.ApplyTheme(dark);
        _saveState.Text = _loaded ? I18nCore.Tr("已自动保存") : _saveState.Text;
    }

    private void ApplyVisuals()
    {
        _color = _color is null ? DefaultColor : _color;
        _extras.ThemeColor = _color;
        _extras.Background = KeyOf(_bg);
        ThemeService.Apply(_color, KeyOf(_bg));
        SaveExtras();
    }

    private void BuildSwatches()
    {
        _swatches.Children.Clear();
        foreach (var (name, hex) in Palette)
        {
            bool on = string.Equals(_color, hex, StringComparison.OrdinalIgnoreCase);
            var inner = new Border { CornerRadius = new CornerRadius(8), Width = 20, Height = 20, Background = new SolidColorBrush(Color.Parse(hex)) };
            var outer = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(3),
                BorderThickness = new Thickness(on ? 2 : 0),
                Child = inner,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Margin = new Thickness(0, 0, 2, 0),
            };
            ToolTip.SetTip(outer, name);
            outer[!Border.BorderBrushProperty] = outer.GetResourceObservable("B.AccentDeep").ToBinding();
            string pick = hex;
            outer.PointerReleased += (_, _) =>
            {
                _color = pick;
                BuildSwatches();
                ApplyVisuals();
                QueueSave();
            };
            _swatches.Children.Add(outer);
        }
    }

    private void SyncAppearanceControls()
    {
        bool sync = _sync;
        _sync = true;
        try
        {
            if (_dark.IsChecked != UiClass.IsDark)
                _dark.IsChecked = UiClass.IsDark;
            if (!string.Equals(_color, ThemeService.CurrentColor, StringComparison.OrdinalIgnoreCase))
            {
                _color = ThemeService.CurrentColor;
                BuildSwatches();
            }
            if (KeyOf(_bg) != ThemeService.CurrentBackground)
                SelectKey(_bg, ThemeService.CurrentBackground);
        }
        finally
        {
            _sync = sync;
        }
    }

private void SyncAiRows()
    {
        bool custom = KeyOf(_aiMode) == "custom";
        foreach (var row in _aiCustomRows)
            row.IsVisible = custom;
        foreach (var row in _aiBuiltinRows)
            row.IsVisible = !custom;
        // AI6-A1(任务书 §2.7):内置网关的窗口是**固定**的,显示成只读的 264,192;
        // 自定义模式可编辑,并且要提醒「窗口设大了会在超限时报错 / 被自动压小」。
        if (custom)
        {
            string cur = (_aiCtx.Text ?? "").Trim();
            if (cur.Length > 0 && cur != ContextWindow.BuiltinGatewayTokens.ToString())
                _aiCtxCustom = cur;
            _aiCtx.IsReadOnly = false;
            _aiCtx.Text = _aiCtxCustom;
        }
        else
        {
            _aiCtx.IsReadOnly = true;
            _aiCtx.Text = ContextWindow.BuiltinGatewayTokens.ToString();
        }
        _aiMaxTokens.IsReadOnly = false;
    }

    /// <summary>内置线路状态行:当前走 CF 还是直连 + 探到的出口 IP。
    /// 结还没探出来时先显示「自动」那行的缓存值,后台探完再刷一次(不阻塞界面)。</summary>
    private void RefreshAiLine()
    {
        _aiLine.Text = TipCL.Core.Launcher.Ai.Route.Summary(TipCL.Core.Launcher.Config.CONFIG.data);
        Task probe = TipCL.Core.Launcher.Ai.Route.Warmup();
        if (probe.IsCompleted)
            return;   // 已有结论(或刚探完):上面那行就是最新的
        _ = probe.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            _aiLine.Text = TipCL.Core.Launcher.Ai.Route.Summary(TipCL.Core.Launcher.Config.CONFIG.data);
        }), TaskScheduler.Default);
    }

    protected override void OnActivate()
    {
        base.OnActivate();
        _sub?.ShellAttach(null);
        RefreshAiLine();
    }

    private void SyncSecretBoxes()
    {
        _cfKey.Tag = _cfClear
            ? I18nCore.Tr("已恢复为内置 Key")
            : _cfSet ? $"已保存自己的 Key（{_cfHint}），留空不修改" : I18nCore.Tr("CurseForge API Key（留空用内置）");
        _aiKey.Tag = _aiKeyClear
            ? I18nCore.Tr("令牌已清除")
            : _aiKeySet ? $"已保存自己的令牌（{_aiKeyHint}），留空不修改" : "sk-…";
        _cfReset.IsVisible = _cfSet && !_cfClear;
        _aiKeyReset.IsVisible = _aiKeySet && !_aiKeyClear;
    }

    private void SyncWallpaperInfo()
    {
        string folder = (_bgFolder.Text ?? "").Trim();
        string path = (_bgPath.Text ?? "").Trim();
        _bgInfo.Text = folder.Length > 0 || path.Length > 0
            ? I18nCore.Tr("文件壁纸和轮播设置仅随主题包保存，不会更改当前界面。")
            : I18nCore.Tr("当前没有壁纸，界面走主题底色");
        _bgUndo.IsEnabled = Config.BackgroundHistory().images.Count > 0;
    }

    private void UndoSavedWallpaper()
    {
        string image = _bgPath.Text ?? "", folder = _bgFolder.Text ?? "";
        if (!_loaded || _sync || _saving || _saveTimer?.IsEnabled == true ||
            !MatchesSaved("ui_background", image.Trim()) || !MatchesSaved("ui_background_folder", folder.Trim()))
        {
            Toast(I18nCore.Tr("保存中…"), "", ToastKind.Info);
            return;
        }

        if (Config.UndoBackground(image, folder) is not { } previous)
        {
            Toast(I18nCore.Tr("撤销失败"), I18nCore.Tr("重新加载"), ToastKind.Warning);
            return;
        }
        _sync = true;
        try
        {
            _bgPath.Text = previous.image;
            _bgFolder.Text = previous.folder;
            RememberSaved(PyDict.Of("ui_background", previous.image.Trim(), "ui_background_folder", previous.folder.Trim()));
        }
        finally { _sync = false; }
        SyncWallpaperInfo();
        Toast(I18nCore.Tr("已撤销"), "", ToastKind.Success);
    }

    // ───────────────────────────── 动作 ─────────────────────────────

    private async Task BrowseGameDirAsync()
    {
        string current = _gameDir0;
        string? draft = _gameDir.Text;
        string? path = await Dlg.PickFolder(I18nCore.Tr("选择游戏目录"));
        if (string.IsNullOrEmpty(path) || path == current) return;
        string? accepted = await GameLocationDialog.ConfirmAsync(path, current,
            _shareLib.IsChecked == true, _shareAssets.IsChecked == true,
            () => _gameDir0 == current && _gameDir.Text == draft);
        if (accepted == null) return;
        _gameDir0 = accepted;
        if (_gameDir.Text == draft) _gameDir.Text = accepted;
        Toast(I18nCore.Tr("已切换目录"), accepted, ToastKind.Success);
    }

    private async Task TestAiAsync()
    {
        var settings = new PyDict
        {
            ["ai_mode"] = AiModeWire(),
            ["ai_base_url"] = (_aiBase.Text ?? "").Trim(),
            ["ai_api_key"] = (_aiKey.Text ?? "").Trim(),
            ["ai_model"] = AiModelValue(),
        };
        string? text = await Api.TryCallAsync<string>("test_ai_connection", null, new { settings });
        if (text == null)
            // [audit/B] test_ai_connection 是**已实现**的(Client.TestConnection):失败说明地址 / 密钥 /
            // 网络有问题,不是"后端还没接"。原来那句「后端 AI 网关 M3 接入」把可诊断的失败说成了不可用。
            Toast(I18nCore.Tr("AI 连接失败"), I18nCore.Tr("没有拿到回复:请检查接入地址 / 密钥 / 网络后重试"), ToastKind.Warning);
        else
            Toast(I18nCore.Tr("AI 连接成功"), text, ToastKind.Success);
    }

    private bool ThemeSettingsAreSaving()
    {
        if (!_saving && _saveTimer?.IsEnabled != true) return false;
        Toast(I18nCore.Tr("保存中…"), "", ToastKind.Info);
        return true;
    }

    private Func<Task> ThemeOpAsync(string op) => async () =>
    {
        var shown = ListedAppearance;
        string? name = _themePack.SelectedItem as string;
        if (op == "save_theme")
        {
            if (ThemeSettingsAreSaving()) return;
            name = await Dlg.Prompt(I18nCore.Tr("保存为主题包"), I18nCore.Tr("主题包名称"), $"我的主题 {_themePack.Items.Count + 1}");
            if (string.IsNullOrWhiteSpace(name) || ThemeSettingsAreSaving()) return;
            name = name.Trim();
            using var lease = BeginThemeAction(shown);
            // Snapshot the current settings without committing stale controls or unrelated drafts.
            await Api.CallAsync<object?>("save_theme", new { name });
            Toast(I18nCore.Tr("已保存"), name, ToastKind.Success);
        }
        else if (op == "import_theme")
        {
            string? path = await Dlg.PickFile(I18nCore.Tr("导入主题包"), "*.json");
            if (path == null) return;
            using var lease = BeginThemeAction(shown);
            name = await Api.CallAsync<string>("import_theme", new { path });
            Toast(I18nCore.Tr("已导入主题包"), name ?? "", ToastKind.Success);
        }
        else if (string.IsNullOrEmpty(name))
        {
            Toast(I18nCore.Tr("先选一个主题包"), I18nCore.Tr("从「已保存」下拉里挑一个"), ToastKind.Warning);
            return;
        }
        else if (op == "export_theme")
        {
            string? dest = await Dlg.SaveFile(I18nCore.Tr("导出主题包"), name + ".json");
            if (dest == null) return;
            using var lease = BeginThemeAction(shown);
            string? written = await Api.CallAsync<string>("export_theme", new { name, dest });
            Toast(I18nCore.Tr("已导出主题包"), written ?? dest, ToastKind.Success);
            return;
        }
        else if (op == "delete_theme")
        {
            if (!await Dlg.Confirm(I18nCore.Tr("删除主题包"), name, I18nCore.Tr("删除"), danger: true)) return;
            using var lease = BeginThemeAction(shown);
            await Api.CallAsync<object?>("delete_theme", new { name });
            Toast(I18nCore.Tr("已删除"), name, ToastKind.Success);
        }
        else if (op == "load_theme")
        {
            if (ThemeSettingsAreSaving()) return;
            using var lease = BeginThemeAction(shown);
            await Api.CallAsync<object?>("load_theme", new { name });
            await LoadAsync();
            Toast(I18nCore.Tr("已加载"), name, ToastKind.Success);
            return;
        }
        await ReloadThemesAsync();
        if (name != null && _themePack.Items.Contains(name)) _themePack.SelectedItem = name;
    };

    /// <summary>异步动作统一入口：异常转 Toast 不崩 UI（照 Windows 版 PageBase.Run）。</summary>
    internal static async void Run(Func<Task> work, string? failTitle = null)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            ToastHost.Show(failTitle ?? I18nCore.Tr("操作失败"), ex.Message, ToastKind.Error);
        }
    }
}
