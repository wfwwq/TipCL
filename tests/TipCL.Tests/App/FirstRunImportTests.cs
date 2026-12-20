using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FirstRunImportTests
{
    [Fact]
    public Task StartupAndSettingsShareOneWizardAndCanReopenAfterItCloses() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-single-wizard-").FullName;
        string originalHome = Utils.ROOT;
        var oldOwner = Dlg.Owner;
        var owner = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("first_run", true);
            Dlg.Owner = owner;
            var view = new FeedbackView();
            owner.Content = view;
            owner.Show();
            var startup = FirstRunWizard.MaybeShowAsync();
            var original = Assert.Single(owner.OwnedWindows);
            static Button Find(Control parent, string name) => Assert.Single(parent.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(name));
            Find(view, "重新运行向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(original, Assert.Single(owner.OwnedWindows));
            Find(original, "跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await startup.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
            var again = FirstRunWizard.ShowAsync();
            var fresh = Assert.Single(owner.OwnedWindows);
            Assert.NotSame(original, fresh);
            Find(fresh, "跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await again.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task ReopenedWizardTranslatesSourceAndIsolationChoicesAndKeepsTheirValues() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-wizard-labels-").FullName;
        string oldHome = Utils.ROOT, oldLanguage = I18nCore.CurrentLang;
        var oldOwner = Dlg.Owner;
        var owner = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Dlg.Owner = owner;
            owner.Show();
            async Task Visit(string language, bool finish)
            {
                I18nCore.SetLanguage(language);
                var wizard = FirstRunWizard.ShowAsync();
                var panel = Assert.Single(owner.OwnedWindows);
                Button Find(string name) => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                    b => AutomationProperties.GetName(b) == I18nCore.Tr(name));
                var next = Find("下一步");
                void Advance() => next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ComboBox CurrentCombo() => Assert.Single(panel.GetLogicalDescendants().OfType<ComboBox>(),
                    c => c.IsEffectivelyVisible);
                Advance();
                var source = CurrentCombo();
                if (language == "en")
                {
                    Assert.Equal(new[] { "Auto (BMCLAPI when official is slow)", "Official only", "BMCLAPI only" },
                        source.Items.Cast<string>().ToArray());
                    source.SelectedIndex = 2;
                }
                else Assert.Contains("仅官方", source.Items.Cast<string>());
                Advance();
                var isolation = CurrentCombo();
                if (language == "en")
                {
                    Assert.Equal(new[] { "Fully isolated (recommended)", "Isolate mods and config", "Isolate worlds", "Not isolated" },
                        isolation.Items.Cast<string>().ToArray());
                    isolation.SelectedIndex = 1;
                }
                else Assert.Contains("隔离存档", isolation.Items.Cast<string>());
                if (finish)
                {
                    Advance(); Advance(); Advance(); Advance();
                }
                else Find("跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await wizard.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(owner.OwnedWindows);
            }

            await Visit("zh_CN", false);
            await Visit("en", true);
            var saved = new LauncherConfig();
            Assert.Equal("bmclapi", Py.S(saved.Get("download_source")));
            Assert.Equal("mods", Py.S(saved.Get("default_isolation")));
            await Visit("zh_CN", false);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(oldHome);
            Config.Reset();
            I18nCore.CurrentLang = oldLanguage;
            Directory.Delete(home, recursive: true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedWizardCommitKeepsDraftForSameButtonRetry(bool finish) => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-wizard-retry-").FullName;
        string originalHome = Utils.ROOT;
        var oldOwner = Dlg.Owner;
        var owner = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("default_memory_mb", 2048);
            Config.CONFIG.Save();
            Dlg.Owner = owner;
            owner.Show();
            var wizard = FirstRunWizard.MaybeShowAsync();
            var panel = Assert.Single(owner.OwnedWindows);
            Button Find(string key) => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(key));
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var advance = Find("下一步");
            Click(advance);
            Click(advance);
            var memory = Assert.Single(panel.GetLogicalDescendants().OfType<Slider>());
            memory.Value = 6144;
            if (finish) { Click(advance); Click(advance); Click(advance); }
            var commit = finish ? advance : Find("跳过向导");
            File.Delete(Config.CONFIG_FILE);
            Directory.CreateDirectory(Config.CONFIG_FILE);
            Click(commit);
            bool HasError() => panel.GetLogicalDescendants().OfType<TextBlock>()
                .Any(t => t.IsEffectivelyVisible && t.Text?.StartsWith(I18nCore.Tr("保存失败"), StringComparison.Ordinal) == true);
            for (int i = 0; i < 100 && !wizard.IsCompleted && !HasError(); i++) await Task.Delay(20);
            Assert.Same(panel, Assert.Single(owner.OwnedWindows));
            Assert.False(wizard.IsCompleted);
            Assert.True(HasError());
            Assert.True(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.Equal(2048, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Assert.Equal(6144d, memory.Value);

            Directory.Delete(Config.CONFIG_FILE);
            Click(commit);
            await wizard.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
            Config.Reset();
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.Equal(finish ? 6144 : 2048, Py.Int(Config.CONFIG.Get("default_memory_mb")));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task InvalidWizardDirectoryRetainsOtherChoicesUntilCorrected(bool useOriginal) => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-wizard-dir-").FullName;
        string originalHome = Utils.ROOT;
        var (oldOwner, oldToast) = (Dlg.Owner, ToastHost.Owner);
        var owner = new Window { Content = new Grid(), Width = 900, Height = 650 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string original = Path.Combine(home, "original");
            string blocked = Path.Combine(home, "existing-file");
            string corrected = useOriginal ? original : Path.Combine(home, "new-game");
            File.WriteAllText(blocked, "ordinary file");
            Config.CONFIG.Set("instances_dir", original);
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("default_memory_mb", 2048);
            Config.CONFIG.Save();
            Dlg.Owner = owner;
            ToastHost.Owner = owner;
            owner.Show();
            var wizard = FirstRunWizard.MaybeShowAsync();
            var panel = Assert.Single(owner.OwnedWindows);
            var advance = Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr("下一步"));
            void Click() => advance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool ShowsSuccess() => Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(owner)?
                .GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == I18nCore.Tr("向导已完成")) == true;
            Click();
            var path = Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>(), x => x.IsEffectivelyVisible);
            path.Text = blocked;
            Click();
            var memory = Assert.Single(panel.GetLogicalDescendants().OfType<Slider>());
            memory.Value = 6144;
            Click(); Click(); Click(); Click();
            for (int i = 0; i < 100 && !path.IsEffectivelyVisible && !wizard.IsCompleted; i++)
            {
                // Older behavior displayed a separate warning; acknowledging it must not mean the bad path was saved.
                owner.OwnedWindows.FirstOrDefault(w => w != panel)?.Close();
                await Task.Delay(20);
            }
            Assert.False(ShowsSuccess());
            Assert.Same(panel, Assert.Single(owner.OwnedWindows));
            Assert.True(path.IsEffectivelyVisible);
            Assert.Equal(blocked, path.Text);
            Assert.Equal(6144d, memory.Value);
            Assert.Equal(original, Config.CONFIG.instances_dir);
            Assert.True(Py.Truthy(Config.CONFIG.Get("first_run")));

            path.Text = corrected;
            Click(); Click(); Click(); Click(); Click();
            await wizard.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && !ShowsSuccess(); i++) await Task.Delay(20);
            Assert.True(ShowsSuccess());
            Assert.Empty(owner.OwnedWindows);
            Config.Reset();
            Assert.Equal(corrected, Config.CONFIG.instances_dir);
            Assert.Equal(6144, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            ToastHost.Owner = oldToast;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task ImportStepIsVisibleAndCanBeSkippedWithoutImporting() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-first-run-").FullName;
        string originalHome = Utils.ROOT;
        Window? previousOwner = Dlg.Owner;
        var owner = new Window { Width = 900, Height = 650 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string game = Path.Combine(home, "custom-game");
            Config.CONFIG.Set("instances_dir", game);
            Config.CONFIG.Set("first_run", true);
            Dlg.Owner = owner;
            owner.Show();
            var wizard = FirstRunWizard.ShowAsync();
            var panel = Assert.Single(owner.OwnedWindows);
            Button Find(string key) => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(key));
            void Advance() => Find("下一步").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Advance();
            Assert.Contains(panel.GetLogicalDescendants().OfType<TextBox>(),
                box => box.IsEffectivelyVisible && box.Text == game);
            Advance();
            Advance();
            Assert.True(Find("查找已有游戏").IsEffectivelyVisible);
            Find("跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await wizard.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(owner.OwnedWindows);
            Assert.Equal(game, Config.CONFIG.instances_dir);
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.False(Directory.Exists(game));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previousOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
