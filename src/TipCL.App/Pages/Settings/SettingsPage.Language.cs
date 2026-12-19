using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows.Threading;
namespace TipCL.Pages;
#else
using Avalonia.Threading;
namespace TipCL.App.Pages.Settings;
#endif

public sealed partial class SettingsPage
{
    private readonly CompositionHost _languageHost = CompositionHost.Current;
    // Captions are created before an edited preference is applied on restart.
    private readonly string _renderedLanguage =
#if NETFRAMEWORK
        TipCL.Services.I18n.Current;
#else
        I18nCore.CurrentLanguage();
#endif
    private LanguagePlan? _languagePlan;
    private bool _bindingLanguage;
    private int _languageRevision, _previewRevision;

    private void WireLanguage()
    {
        _lang.SelectionChanged += (_, _) =>
        {
            if (_sync || _bindingLanguage) return;
            Run(PreviewLanguageAsync);
            QueueSave();
        };
        Loaded += (_, _) =>
        {
            _languageHost.Changed += OnLanguagePlanChanged;
            if (_loaded && !ReferenceEquals(_languagePlan, LanguagePlan.Current(_languageHost))) Run(ReloadLanguagesAsync);
        };
        Unloaded += (_, _) =>
        {
            _languageHost.Changed -= OnLanguagePlanChanged;
            ++_languageRevision;
            ++_previewRevision;
        };
    }

    private void OnLanguagePlanChanged(string key)
    {
        if (key != LanguagePlan.Capability) return;
        void Refresh() { if (IsLoaded) Run(ReloadLanguagesAsync); }
#if NETFRAMEWORK
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Refresh);
#else
        Dispatcher.UIThread.Post(Refresh);
#endif
    }

    private bool LanguageChanged(string code) => !string.IsNullOrEmpty(code) && code != _lang0 &&
        _languagePlan?.Available == true && ReferenceEquals(_languagePlan, LanguagePlan.Current(_languageHost));

    // Preview chrome describes this page, not the language of the example.
    private string PreviewText(string key) =>
#if NETFRAMEWORK
        TipCL.Services.I18n.L(key);
#else
        I18nCore.Tr(key, _renderedLanguage);
#endif

    private async Task ReloadLanguagesAsync()
    {
        int revision = ++_languageRevision;
        var plan = LanguagePlan.Current(_languageHost);
        _languagePlan = null;
        _lang.IsEnabled = false;
        _langPreview.Text = "";
        ++_previewRevision;
        if (!plan.Available)
        {
            _languagePlan = plan;
            _langPreview.Text = PreviewText("区块不可用");
            return;
        }
        var choices = await Api.TryCallAsync<Dictionary<string, string>>("available_languages");
        var active = await Api.TryCallAsync<string>("get_language");
        if (revision != _languageRevision || !ReferenceEquals(plan, LanguagePlan.Current(_languageHost))) return;
        // A failed read must not turn the first option into an implicit write.
        if (choices == null || active == null || !choices.ContainsKey(active)) return;
        string draft = KeyOf(_lang);
        bool preserve = _loaded && draft != _lang0 && choices.ContainsKey(draft);
        _bindingLanguage = true;
        try
        {
            _lang.Items.Clear();
            foreach (var option in choices)
#if NETFRAMEWORK
                _lang.Items.Add(new Opt { Key = option.Key, Label = option.Value });
#else
                _lang.Items.Add(new Opt(option.Key, option.Value));
#endif
            _lang0 = active;
            SelectKey(_lang, preserve ? draft : active);
            _languagePlan = plan;
            _lang.IsEnabled = true;
        }
        finally { _bindingLanguage = false; }
        await PreviewLanguageAsync();
    }

    private async Task PreviewLanguageAsync()
    {
        int revision = ++_previewRevision;
        var plan = _languagePlan;
        string lang = KeyOf(_lang);
        if (plan == null || !plan.Available || lang.Length == 0) { _langPreview.Text = ""; return; }
        // Send canonical keys, not translated UI text. A late response must not replace a newer preview.
        var examples = await Task.WhenAll(plan.Preview.Select(key =>
            Api.TryCallAsync<string>("translate", args: new { key, lang }, fallback: key)));
        if (revision != _previewRevision || !ReferenceEquals(plan, LanguagePlan.Current(_languageHost))) return;
        string sample = string.Join(" · ", examples);
        _langPreview.Text = lang == _renderedLanguage ? PreviewText("预览：") + sample
            : PreviewText("切换后界面会变成：") + sample + PreviewText("（重启后全量生效）");
    }
}
