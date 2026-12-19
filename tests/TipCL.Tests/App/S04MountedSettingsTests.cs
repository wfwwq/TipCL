using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Settings;
using TipCL.App.Pages.Version;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class S04MountedSettingsTests
{
    private const string InstanceName = "Fixture Settings";
    private const string Version = "settings-1.21";

    [Fact]
    public Task UnrelatedVersionMemoryEditKeepsExplicitGcAndInheritedIsolation() => Exercise(async (win, game) =>
    {
        string stored = VersionSettings._file(game, Version);
        Utils.WriteJson(stored, PyDict.Of("gc", "g1_tuned"));
        var library = await Library(win);
        Window dialog = await OpenVersion(win, library);
        var memory = Assert.Single(dialog.GetLogicalDescendants().OfType<TextBox>(),
            box => Equals(box.Tag, VersionSetupDialog.MemoryPlaceholder));
        Assert.True(memory.Focus());
        dialog.KeyTextInput("6144");
        Assert.Equal("6144", memory.Text);
        Assert.Equal("g1_tuned", Py.D(Utils.ReadJson(stored)).Get("gc"));
        Save(dialog);
        await Until(() => !win.OwnedWindows.Any() && Py.IntOr(Py.D(Utils.ReadJson(stored)).Get("memory_mb"), 0) == 6144,
            "version dialog saved edited memory");
        var saved = Py.D(Utils.ReadJson(stored));
        Assert.Equal("g1_tuned", saved.Get("gc"));
        Assert.False(saved.ContainsKey("isolation"));
        Assert.Equal(EffectiveJvm.SourceVersion, EffectiveJvm.Resolve(game, Version).Get("gc_source"));

        dialog = await OpenVersion(win, library);
        var gc = Assert.Single(dialog.GetLogicalDescendants().OfType<ComboBox>(),
            box => box.Items.Contains(I18nCore.Tr("跟随实例 / 全局")));
        Assert.Equal(I18nCore.Tr("调优 G1"), gc.SelectedItem);
        gc.SelectedItem = I18nCore.Tr("跟随实例 / 全局");
        Save(dialog);
        await Until(() => !win.OwnedWindows.Any() && !Py.Truthy(Py.D(Utils.ReadJson(stored)).Get("gc")),
            "explicit Follow choice removes the version override");
        Assert.Equal(EffectiveJvm.SourceGlobal, EffectiveJvm.Resolve(game, Version).Get("gc_source"));
        Assert.Equal(6144L, Py.Int(EffectiveJvm.Resolve(game, Version).Get("memory_mb")));
    });

    [Fact]
    public Task GlobalDebounceAndInstanceEditorPreserveMemoryPrecedenceOnReopen() => Exercise(async (win, game) =>
    {
        win.Navigate("settings", instant: true);
        var settings = Assert.IsType<SettingsPage>(win.CurrentPage);
        await Until(() => settings.IsEnabled && Field<bool>(settings, "_loaded"), "global settings loaded");
        var memory = Field<Slider>(settings, "_mem");
        Assert.Equal(4096, memory.Value);
        Assert.True(memory.Focus());
        Key(win, PhysicalKey.ArrowRight);
        Key(win, PhysicalKey.ArrowRight);
        int wanted = (int)memory.Value;
        Assert.True(wanted > 4096);
        Assert.Equal(4096L, Py.Int(new LauncherConfig().Get("default_memory_mb")));
        await Until(() => Py.Int(new LauncherConfig().Get("default_memory_mb")) == wanted,
            "debounced global memory reached persistent config");
        Assert.Equal(EffectiveJvm.SourceGlobal, EffectiveJvm.Resolve(game, Version).Get("memory_source"));

        var library = await Library(win);
        Press(Assert.Single(library.GetVisualDescendants().OfType<Button>(), b => Name(b) == I18nCore.Tr("实例详情")));
        var detail = Assert.IsType<InstanceDetailPage>(library.Content);
        Press(Assert.Single(detail.GetVisualDescendants().OfType<ToggleButton>(), b => Equals(b.Content, I18nCore.Tr("设置"))));
        async Task<Window> OpenInstance()
        {
            await Until(() => detail.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "InstanceJvmEditButton"),
                "instance settings action loaded");
            Press(Assert.Single(detail.GetVisualDescendants().OfType<Button>(), b => b.Name == "InstanceJvmEditButton"));
            return await Panel(win);
        }
        Window dialog = await OpenInstance();
        var edit = Assert.Single(dialog.GetLogicalDescendants().OfType<TextBox>(), b => b.Name == "InstanceJvmMemory");
        Assert.True(string.IsNullOrEmpty(edit.Text));
        Assert.True(edit.Focus());
        dialog.KeyTextInput("7168");
        Save(dialog);
        await Until(() => !win.OwnedWindows.Any() && InstanceJvmSettings.Read(game).MemoryMb == 7168,
            "instance memory override persisted");
        Assert.Equal(7168L, Py.Int(EffectiveJvm.Resolve(game, Version).Get("memory_mb")));
        Assert.Equal(EffectiveJvm.SourceInstance, EffectiveJvm.Resolve(game, Version).Get("memory_source"));
        Assert.False(File.Exists(VersionSettings._file(game, Version)));

        dialog = await OpenInstance();
        edit = Assert.Single(dialog.GetLogicalDescendants().OfType<TextBox>(), b => b.Name == "InstanceJvmMemory");
        Assert.Equal("7168", edit.Text);
        Assert.True(edit.Focus());
        Key(dialog, PhysicalKey.A, RawInputModifiers.Control);
        Key(dialog, PhysicalKey.Backspace);
        Assert.True(string.IsNullOrEmpty(edit.Text));
        Save(dialog);
        await Until(() => !win.OwnedWindows.Any() && InstanceJvmSettings.Read(game).MemoryMb == null,
            "blank edit cleared the instance override");
        Assert.Equal(wanted, Py.Int(EffectiveJvm.Resolve(game, Version).Get("memory_mb")));
        Assert.Equal(EffectiveJvm.SourceGlobal, EffectiveJvm.Resolve(game, Version).Get("memory_source"));
        win.Navigate("settings", instant: true);
        Assert.Equal(wanted, Field<Slider>(Assert.IsType<SettingsPage>(win.CurrentPage), "_mem").Value);
    });

    private static Task Exercise(Func<MainWindow, Instance, Task> check) => TestApp.RunAsync(async () =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var packs = ExtensionScope.Use();
        using var scope = CompositionHost.UseForTests(new CompositionHost());
        string home = Directory.CreateTempSubdirectory("tipcl-settings-ingress-").FullName;
        string previous = Utils.ROOT;
        var owner = Dlg.Owner;
        bool motion = Motion.Enabled;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        MainWindow? win = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", "game");
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Config.CONFIG.Set("auto_check_update", false);
            Config.CONFIG.Set("default_instance", InstanceName);
            Config.CONFIG.Set("default_memory_mb", 4096L);
            Config.CONFIG.Save();
            var game = new Instance(InstanceName);
            game.Create();
            string dir = Directory.CreateDirectory(Path.Combine(game.VersionsDir(), Version)).FullName;
            File.WriteAllText(Path.Combine(dir, Version + ".json"), "{\"id\":\"settings-1.21\",\"type\":\"release\",\"libraries\":[]}");
            Motion.Enabled = false;
            win = new MainWindow { Width = 1120, Height = 780 };
            Dlg.Owner = win;
            win.Show();
            Tick();
            await check(win, game);
        }
        finally
        {
            if (win != null)
            {
                foreach (var child in win.OwnedWindows.ToArray()) child.Close();
                win.Close();
            }
            Tick();
            DesktopPages.Shutdown();
            Dlg.Owner = owner;
            Motion.Enabled = motion;
            Utils.SetRoot(previous);
            Config.Reset();
            TipCL.App.Ui.Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
            Directory.Delete(home, recursive: true);
        }
    });

    private static async Task<LibraryPage> Library(MainWindow win)
    {
        win.Navigate("library", instant: true);
        var page = Assert.IsType<LibraryPage>(win.CurrentPage);
        await Until(() => Field<string>(page, "_folder") == InstanceName, "named fixture selected in the real library");
        return page;
    }

    private static async Task<Window> OpenVersion(MainWindow win, LibraryPage page)
    {
        await Until(() => page.GetVisualDescendants().OfType<Button>().Any(b => Name(b) == I18nCore.Tr("版本设置")), "version settings gear available");
        Press(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => Name(b) == I18nCore.Tr("版本设置")));
        return await Panel(win);
    }

    private static async Task<Window> Panel(MainWindow win)
    {
        await Until(() => win.OwnedWindows.Any(), "real settings dialog opened");
        return Assert.Single(win.OwnedWindows);
    }

    private static T Field<T>(object root, string name) => (T)root.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(root)!;
    private static string? Name(Button b) => AutomationProperties.GetName(b);
    private static void Press(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Tick(); }
    private static void Save(Window dialog) => Press(Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Content, I18nCore.Tr("保存"))));

    private static void Key(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Tick();
    }

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task Until(Func<bool> ready, string label)
    {
        for (int i = 0; i < 220 && !ready(); i++)
        {
            Tick();
            await Task.Delay(15);
        }
        Assert.True(ready(), label);
    }
}
