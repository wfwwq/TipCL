using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using TipCL.Tests.Core;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class CompactSettingsTests
{
    [Theory]
    [InlineData("zh_CN", 720, false)]
    [InlineData("en", 1080, true)]
    public void SectionSearchIsTemporaryAndKeepsExistingControls(string language, int width, bool withEditor) => TestApp.Run(() =>
    {
        using var store = new LayoutStoreDir("compact-settings");
        var packs = new List<Assembly> { typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly };
        if (withEditor) packs.Add(typeof(global::TipCL.Extensions.LayoutPack).Assembly);
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        var previous = SynchronizationContext.Current;
        var previousHook = PluginHooks.OnFailure;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        var state = (Utils.ROOT, I18nCore.CurrentLang, Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        var window = new Window { Width = width, Height = 560 };
        void Tick()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
        }
        void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, mods);
            window.KeyReleaseQwerty(key, mods);
            Tick();
        }
        try
        {
            Utils.SetRoot(store.Dir);
            Config.Reset();
            Config.CONFIG.Set("language", language);
            I18nCore.CurrentLang = language;
            var layout = LayoutStoreV2.Load();
            layout.Layout.Pages["settings:general"] = new PageLayoutV2
            {
                Blocks = { new BlockLayout { Id = "game", Hidden = true }, new BlockLayout { Id = "launcher" } }
            };
            Assert.True(LayoutStoreV2.Save(layout));
            var before = File.ReadAllText(LayoutStoreV2.FilePath);
            using var scope = ExtensionScope.Use(packs.ToArray());
            string profile = Path.Combine(store.Dir, "composition.json");
            var host = new CompositionHost(profile);
            using var composition = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(store.Dir));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            T Find<T>(string name) where T : Control =>
                page.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var query = Field<TextBox>("_settingsSearch");
            var results = Field<List<Button>>("_resultButtons");
            void Search(string text)
            {
                Key(PhysicalKey.F, RawInputModifiers.Control);
                Assert.True(query.IsKeyboardFocusWithin);
                window.KeyTextInput(text);
                Tick();
                Assert.Equal(text, query.Text);
            }
            SimpleLayoutHost.Connect(window);
            window.Content = page;
            window.Show();
            var clock = Stopwatch.StartNew();
            while ((!page.IsEnabled || !Field<bool>("_loaded")) && clock.Elapsed < TimeSpan.FromSeconds(6))
            {
                Tick();
                Thread.Sleep(10);
            }
            Tick();
            Assert.True(page.IsEnabled && Field<bool>("_loaded"));
            var rail = Find<Grid>("SimpleSettingsQuick");
            var mem = Field<Slider>("_mem");
            var value = mem.Value;
            var gc = Field<ComboBox>("_gc");
            var config = File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null;
            var secret = Field<TextBox>("_cfKey");
            Assert.True(Find<Button>("SimpleSettings_launcher").Focus());
            secret.Text = "never-index-this";
            Search("never-index-this");
            Assert.Empty(results);
            Key(PhysicalKey.Escape);
            Search("MCP");
            Assert.Empty(results);
            Key(PhysicalKey.Escape);
            Assert.False(Find<Expander>("SimpleAdvanced_launcher").IsExpanded);
            Search("html");
            Key(PhysicalKey.Enter);
            Assert.True(Find<Expander>("SimpleAdvanced_launcher").IsExpanded);
            Assert.True(Field<TextBox>("_homePath").IsKeyboardFocusWithin);
            Search("备用模型");
            Key(PhysicalKey.Enter);
            Assert.True(Field<ComboBox>("_aiMode").IsKeyboardFocusWithin);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), b =>
                b.Text == I18nCore.Tr("此项仅适用于自定义 AI 接口，请先查看接入方式。"));
            Search("Java");
            Key(PhysicalKey.Enter);
            Assert.True(Find<Expander>("SimpleSettingsTools").IsExpanded);
            Assert.False(Find<Expander>("SimpleJavaInstall").IsExpanded);
            var java = Assert.IsType<JavaView>(page._view.Content);
            Search("vendor");
            Key(PhysicalKey.Enter);
            Assert.True(Find<Expander>("SimpleJavaInstall").IsExpanded);
            Assert.True(java.JavaVendorEditor.IsKeyboardFocusWithin);
            Search("RAM");
            Assert.Contains(I18nCore.Tr("默认内存"), AutomationProperties.GetName(results.First()));
            Assert.DoesNotContain(mem, page.GetVisualDescendants());
            Key(PhysicalKey.Enter);
            Assert.True(mem.IsKeyboardFocusWithin);
            Assert.Equal(value, mem.Value);
            Assert.False(Find<Expander>("SimpleAdvanced_game").IsExpanded);
            Search("GC");
            Assert.Contains(results, b => AutomationProperties.GetName(b)!.Contains(I18nCore.Tr("内存回收器")));
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.Enter);
            Assert.True(Find<Expander>("SimpleAdvanced_game").IsExpanded);
            Assert.True(gc.IsKeyboardFocusWithin);
            Assert.True(Find<Button>("SimpleSettings_network").Focus());
            Key(PhysicalKey.Space);
            Assert.Same(page._views[3], page._view.Content);
            Assert.False(Find<Expander>("SimpleAdvanced_network").IsExpanded);
            Search("CurseForge Key");
            Key(PhysicalKey.Enter);
            Assert.True(secret.IsKeyboardFocusWithin);
            Assert.Equal("never-index-this", secret.Text);
            Assert.Same(rail, Find<Grid>("SimpleSettingsQuick"));
            Assert.Equal(before, File.ReadAllText(LayoutStoreV2.FilePath));
            Assert.False(Field<DispatcherTimer?>("_saveTimer")?.IsEnabled == true);
            Assert.Equal(config, File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null);

            SettingsProviderTests.Install(plugins, host);
            Tick();
            Search("hydrate");
            Assert.Single(results);
            var searchResults = Field<ScrollViewer>("_searchResults");
            var searchGrid = Assert.IsType<Grid>(searchResults.Parent);
            var form = Assert.Single(searchGrid.Children, child => Grid.GetRow(child) == 2);
            Assert.True(searchResults.IsEffectivelyVisible);
            Assert.False(form.IsHitTestVisible);
            plugins.SetEnabled(SettingsProviderTests.Id, false);
            string unresolved = File.ReadAllText(profile);
            var grants = File.ReadAllBytes(plugins.Dirs.StateFile);
            Tick();
            window.UpdateLayout();
            Assert.False(searchResults.IsEffectivelyVisible);
            Assert.True(form.IsHitTestVisible && form.Bounds.Height > 0);
            Assert.Equal("hydrate", query.Text);
            Assert.Equal("never-index-this", secret.Text);
            Assert.Contains(SettingsProviderTests.Cap, host.Pending);
            Assert.Equal(unresolved, File.ReadAllText(profile));
            Assert.Equal(grants, File.ReadAllBytes(plugins.Dirs.StateFile));
            Assert.Equal(config, File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null);

            using (ExtensionScope.Use(withEditor ? new[] { typeof(global::TipCL.Extensions.LayoutPack).Assembly } : Array.Empty<Assembly>()))
            {
                SimpleLayoutHost.Refresh(window);
                Tick();
                Assert.False(SimpleLayoutHost.IsCompact(page));
                Assert.Same(secret, Field<TextBox>("_cfKey"));
                Assert.Equal("never-index-this", secret.Text);
                page.SelectTab(0);
                Tick();
                Assert.Equal(!withEditor, page.GetVisualDescendants().Contains(mem));
                Assert.Equal(before, File.ReadAllText(LayoutStoreV2.FilePath));
            }
        }
        finally
        {
            PluginHooks.OnFailure = previousHook;
            window.Close();
            Tick();
            Utils.SetRoot(state.ROOT);
            Config.Reset();
            I18nCore.CurrentLang = state.CurrentLang;
            Ui.ApplyTheme(state.IsDark);
            ThemeService.Apply(state.CurrentColor, state.CurrentBackground);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    });
}
