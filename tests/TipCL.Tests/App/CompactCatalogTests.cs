using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using TipCL.App.Common;
using TipCL.Tests.Core;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Library;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CompactCatalogTests
{
    private static T Field<T>(object owner, string name) => (T)owner.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static T Named<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), c => c.Name == name);

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.Focusable && button.Focus());
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Render(window);
    }

    // Mount native controls without activating a server request or opening
    // a game. The same small window and existing controls survive refresh.
    private static void Run(Action<Window> exercise) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ =>
            new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        using var pack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        using var registry = CompositionHost.UseForTests(new CompositionHost());
        var previous = Utils.ROOT;
        var root = Directory.CreateTempSubdirectory("tipcl-catalog-").FullName;
        Window? window = null;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            window = new Window { Width = 720, Height = 480 };
            SimpleLayoutHost.Connect(window);
            window.Show();
            exercise(window);
        }
        finally
        {
            window?.Close();
            DesktopPages.Shutdown();
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, true);
        }
    });

    [Theory]
    [InlineData("mod", "mods", ".jar")]
    [InlineData("shader", "shaderpacks", ".zip")]
    [InlineData("resourcepack", "resourcepacks", ".zip")]
    [InlineData("datapack", "datapacks", ".zip")]
    public void InstalledCatalogListsAndDeletesOnlyInChosenVersion(string key, string folder, string ext) => Run(window =>
    {
        using var fixture = new ImportFixture();
        string versionRoot = Path.Combine(fixture.Game, "versions", ImportFixture.Version);
        string same = "both" + ext;
        ImportFixture.Write(fixture.Game, $"{folder}/{same}", "shared original");
        ImportFixture.Write(fixture.Game, $"{folder}/root-only{ext}", "shared sentinel");
        ImportFixture.Write(versionRoot, $"{folder}/{same}", "isolated original");
        ImportFixture.Write(versionRoot, $"{folder}/scoped-only{ext}", "isolated sentinel");

        var oldOwner = Dlg.Owner;
        var oldContext = SynchronizationContext.Current;
        var page = new CatalogPage(CatalogKind.All.Single(k => k.Key == key));
        void Wait(Func<bool> ready)
        {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && wait.Elapsed.TotalSeconds < 8) { Render(window); Thread.Sleep(10); }
            Assert.True(ready());
        }
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Dlg.Owner = window;
            window.Content = page;
            page.ShellAttach(null);
            var inst = Field<ComboBox>(page, "_inst");
            Wait(() => inst.SelectedItem as string == Instances.RootName());
            Field<ToggleButton>(page, "_modeInstalled").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var target = Field<ComboBox>(page, "_installedVer");
            var rows = Field<StackPanel>(page, "_results");
            Wait(() => target.Items.Count == 2 && rows.Children.Count == 2);
            target.SelectedIndex = 1;
            bool HasRow(string text) => rows.GetLogicalDescendants().OfType<TextBlock>()
                .Any(x => x.Text?.Contains(text, StringComparison.Ordinal) == true);
            Wait(() => Field<ScrollViewer>(page, "_resultsScroll").IsVisible);
            Assert.True(HasRow("scoped-only"), "Expected the isolated file list, not the shared list.");
            Assert.False(HasRow("root-only"));
            var row = rows.Children.Single(r => r.GetLogicalDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.Contains(same, StringComparison.Ordinal) == true));
            var delete = row.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("删除"));
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => window.OwnedWindows.Count > 0);
            var confirm = window.OwnedWindows.Single().GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault);
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string shared = Path.Combine(fixture.Game, folder, same), scoped = Path.Combine(versionRoot, folder, same);
            Wait(() => !File.Exists(shared) || !File.Exists(scoped));
            Assert.True(File.Exists(shared), "A deletion from an isolated version must not remove the same name in shared.");
            Assert.Equal("shared original", File.ReadAllText(shared));
            Assert.False(File.Exists(scoped));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            page.ShellDetach();
            Dlg.Owner = oldOwner;
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    });

    [Theory]
    [InlineData("mod", "mods", ".jar")]
    [InlineData("resourcepack", "resourcepacks", ".zip")]
    public void ExportAllUsesTheDisplayedRowsAndKeepsTheirTargetDuringThePicker(string key, string dir, string ext) => Run(window =>
    {
        using var fixture = new ImportFixture();
        string file = "both" + ext;
        ImportFixture.Write(fixture.Game, $"{dir}/{file}", "shared bytes");
        ImportFixture.Write(fixture.Game, $"versions/{ImportFixture.Version}/{dir}/{file}", "selected bytes");
        string output = Directory.CreateDirectory(Path.Combine(fixture.Dir, "export")).FullName;
        var picked = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>();
        int requests = 0;
        var provider = StoragePickerPathTests.Stub.Create<IStorageProvider>(m =>
        {
            if (m.Name != nameof(IStorageProvider.OpenFolderPickerAsync)) throw new NotSupportedException(m.Name);
            requests++;
            return picked.Task;
        });
        typeof(TopLevel).GetField("_storageProvider", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, provider);
        var previous = Dlg.Owner;
        var context = SynchronizationContext.Current;
        var page = new CatalogPage(CatalogKind.All.Single(k => k.Key == key));
        void Wait(Func<bool> ready)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && timer.Elapsed.TotalSeconds < 8) { Render(window); Thread.Sleep(10); }
            Assert.True(ready());
        }
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Dlg.Owner = window;
            window.Content = page;
            page.ShellAttach(null);
            Wait(() => Field<ComboBox>(page, "_inst").SelectedItem as string == Instances.RootName());
            Field<ToggleButton>(page, "_modeInstalled").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var target = Field<ComboBox>(page, "_installedVer");
            Wait(() => target.Items.Count == 2 && Field<ScrollViewer>(page, "_resultsScroll").IsVisible);
            target.SelectedIndex = 1;
            Wait(() => Field<ScrollViewer>(page, "_resultsScroll").IsVisible);
            var export = page.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("全部导出"));
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => requests == 1);
            target.SelectedIndex = 0;
            var folder = StoragePickerPathTests.Stub.Create<IStorageFolder>(m => m.Name == "get_Path"
                ? new Uri(output) : throw new NotSupportedException(m.Name));
            picked.SetResult(new[] { folder });
            string dest = Path.Combine(output, file);
            Wait(() => File.Exists(dest));
            Assert.Equal("selected bytes", File.ReadAllText(dest));
            File.Delete(Path.Combine(fixture.Game, dir, file));
            target.SelectedIndex = 1;
            Wait(() => Field<ScrollViewer>(page, "_resultsScroll").IsVisible);
            target.SelectedIndex = 0;
            Wait(() => !Field<ScrollViewer>(page, "_resultsScroll").IsVisible);
            Assert.False(export.IsEnabled);
        }
        finally
        {
            picked.TrySetResult(Array.Empty<IStorageFolder>());
            page.ShellDetach();
            Dlg.Owner = previous;
            SynchronizationContext.SetSynchronizationContext(context);
        }
    });

    [Fact]
    public void DirectoryPickerImportsAndQueryStayLiveAcrossPackRemoval() => Run(window =>
    {
        var library = new LibraryPage();
        var path = Field<TextBlock>(library, "_folderPath");
        path.Text = "/instances/.minecraft";
        var search = Field<TextBox>(library, "_search");
        var picker = Assert.IsType<StackPanel>(path.Parent);
        var original = picker.Children.ToArray();
        var versions = Field<StackPanel>(library, "_rightCol");
        window.Content = library;
        Render(window);
        var manage = Named<Button>(library, "ManageGameDirectories");
        var current = Named<TextBlock>(library, "CurrentGameDirectory");
        Assert.Equal(".minecraft", current.Text);
        Assert.False(picker.IsEffectivelyVisible);
        double fullWidth = versions.Bounds.Width;
        Assert.True(fullWidth > 600);
        Press(window, manage);
        Assert.True(picker.IsEffectivelyVisible);
        Assert.True(versions.Bounds.Width < fullWidth);
        path.Text = "/instances/NeoForge";
        Assert.Equal("NeoForge", current.Text);
        Assert.Equal(path.Text, AutomationProperties.GetHelpText(current));
        Press(window, manage);
        Assert.Equal(fullWidth, versions.Bounds.Width, 1);
        Press(window, Named<Button>(library, "SimpleImports"));
        Assert.True(Named<Button>(library, "OpenLauncherImport").IsEffectivelyVisible);
        search.Text = "fabric";
        Assert.True(search.Focus());
        using (ExtensionScope.Use())
        {
            SimpleLayoutHost.Refresh(window);
            Render(window);
            Assert.True(picker.IsEffectivelyVisible);
            Assert.Equal(original, picker.Children);
            Assert.True(search.IsKeyboardFocusWithin);
            Assert.Equal("fabric", search.Text);
            path.Text = "/instances/another";
            Assert.Equal("NeoForge", current.Text); // removed listener
        }
        SimpleLayoutHost.Refresh(window);
        Render(window);
        Assert.Equal("another", Named<TextBlock>(library, "CurrentGameDirectory").Text);
        Assert.Same(search, Field<TextBox>(library, "_search"));
    });

    [Fact]
    public void EveryChannelKeepsItsTargetAndToolsAndTheReleaseListStaysVirtual() => Run(window =>
    {
        foreach (var kind in CatalogKind.All)
        {
            var page = new CatalogPage(kind);
            // Initial ComboBox template selection can trigger a real search.
            // Match the page's own loading guard only for the first mount.
            var sync = typeof(CatalogPage).GetField("_sync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            sync.SetValue(page, true);
            window.Content = page;
            Render(window);
            sync.SetValue(page, false);
            var target = Field<ComboBox>(page, "_inst");
            int changes = 0;
            target.SelectionChanged += (_, _) => changes++;
            var input = Field<TextBox>(page, "_search");
            var tools = Named<Button>(page, "CatalogTools");
            var link = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == I18nCore.Tr("链接安装"));
            Assert.True(target.IsEffectivelyVisible);
            Assert.False(link.IsEffectivelyVisible);
            Press(window, tools);
            Assert.True(link.IsEffectivelyVisible);
            Assert.True(input.Focus());
            using (ExtensionScope.Use())
            {
                SimpleLayoutHost.Refresh(window);
                Render(window);
                Assert.Same(target, Field<ComboBox>(page, "_inst"));
                Assert.True(input.IsKeyboardFocusWithin && link.IsEffectivelyVisible);
            }
            SimpleLayoutHost.Refresh(window);
            Render(window);
            Assert.False(link.IsEffectivelyVisible);
            Assert.Equal(0, changes);
        }

        var downloads = new DownloadPage();
        var rows = Field<List<DownloadPage.VersionRow>>(downloads, "_all");
        for (int i = 0; i < 900; i++) rows.Add(new() { Version = $"snap-{i}", Type = "snapshot" });
        window.Content = downloads;
        Render(window);
        Press(window, Named<Button>(downloads, "SimpleVersionFilter"));
        Press(window, Field<Button[]>(downloads, "_filters")[1]);
        var list = Field<ListBox>(downloads, "_list");
        Assert.Equal(900, list.Items.Count);
        list.ScrollIntoView(899);
        Render(window);
        Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 50);
        Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "snap-899");
    });
}
