using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages;
using TipCL.App.Pages.Feedback;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Version;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Presentation;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class CompactToolsTests
{
    private static T? Named<T>(Control root, string name) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().SingleOrDefault(c => c.Name == name);

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Until(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (!ready() && watch.Elapsed < TimeSpan.FromSeconds(8)) { Tick(); Thread.Sleep(10); }
        Assert.True(ready());
    }

    private static void Run(Action<Window, ImportFixture> check) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        using var fixture = new ImportFixture();
        using var pack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        var oldOwner = Dlg.Owner;
        var oldContext = SynchronizationContext.Current;
        var oldPrefs = Config.CONFIG.Get(UiPrefs.KEY);
        var owner = new Window { Content = new Border(), Width = 760, Height = 580 };
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Config.CONFIG.Set(UiPrefs.KEY, PyDict.Of("simple_layout", true));
            Dlg.Owner = owner;
            SimpleLayoutHost.Connect(owner);
            owner.Show();
            Tick();
            check(owner, fixture);
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
            owner.Close();
            Dlg.Owner = oldOwner;
            if (oldPrefs == null) Config.CONFIG.data.Remove(UiPrefs.KEY);
            else Config.CONFIG.Set(UiPrefs.KEY, oldPrefs);
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    });

    private static void Full(Window owner)
    {
        using var without = ExtensionScope.Use();
        SimpleLayoutHost.Refresh(owner);
        Tick();
    }

    private static Window Panel(Window owner, string marker)
    {
        Until(() => owner.OwnedWindows.Any(w => Named<Control>(w, marker) != null));
        return Assert.Single(owner.OwnedWindows);
    }

    private static void Close(Window panel, Task completion)
    {
        panel.Close();
        Until(() => completion.IsCompleted);
        Assert.True(completion.IsCompletedSuccessfully, completion.Exception?.Message);
    }

    [Fact]
    public void TaskSpeedStaysLiveAndReturnsToTheOriginalProgressRow() => Run((owner, _) =>
    {
        string id = Guid.NewGuid().ToString("N");
        var model = TaskStore.Add(id, id);
        var page = new TasksPage();
        try
        {
            owner.Content = page;
            Tick();
            var title = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == id);
            var line = Assert.IsType<Grid>(title.Parent);
            Assert.Equal("SimpleTaskTitle", line.Name);
            var speed = Assert.IsType<TextBlock>(line.Children[1]);
            model.Speed = "2.34 MB/s";
            model.Status = "status-" + id;
            TaskStore.Update(model);
            Assert.Equal(model.Speed, speed.Text);
            Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == model.Status && t.IsEffectivelyVisible);

            Full(owner);
            var original = Assert.IsType<Grid>(speed.Parent);
            Assert.IsType<ProgressBar>(original.Children[0]);
            SimpleLayoutHost.Refresh(owner);
            Tick();
            Assert.Same(title.Parent, speed.Parent);
            Assert.False(model.CancelRequested);
        }
        finally
        {
            owner.Content = null;
            TaskStore.Finish(model, true);
            TaskStore.Remove(id);
        }
    });

    [Fact]
    public void FeedbackKeepsItsDraftConsentAndKeyboardOperableHistory() => Run((owner, _) =>
    {
        var feedback = new FeedbackView();
        owner.Content = feedback;
        Tick();
        var editor = feedback.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Parent is StackPanel);
        var consent = feedback.GetLogicalDescendants().OfType<CheckBox>().Single();
        editor.Text = "Unsent draft";
        consent.IsChecked = false;
        var history = Named<Button>(feedback, "SimpleFeedbackHistory")!;
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(history)));
        Assert.True(history.Focus());
        owner.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        owner.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Tick();
        Assert.True(Assert.IsType<StackPanel>(history.Parent).Children.Last().IsVisible);
        Assert.Equal(96, editor.Height);
        Assert.True(editor.Focus());
        Full(owner);
        Assert.Null(Named<Button>(feedback, "SimpleFeedbackHistory"));
        Assert.Equal(130, editor.Height);
        Assert.Equal("Unsent draft", editor.Text);
        Assert.True(editor.IsFocused);
        Assert.False(consent.IsChecked);
    });

    [Fact]
    public void OwnedWorldManagerKeepsBackupRecoveryAndSelectionWithoutRunningAnAction() => Run((owner, fixture) =>
    {
        ImportFixture.Write(fixture.Game, "saves/World/level.dat", "inert");
        var shown = SaveManagerDialog.ShowAsync(owner: owner);
        var dialog = Panel(owner, "SimpleWorldTools");
        var details = Named<Button>(dialog, "SimpleWorldInfo")!;
        var more = Named<Button>(dialog, "SimpleWorldTools")!;
        var actions = Assert.IsType<WrapPanel>(more.Parent);
        Button Action(string label) => actions.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr(label));
        Assert.True(Action("备份").IsVisible);
        Assert.True(Action("从备份恢复…").IsVisible);
        Assert.False(Action("删除").IsVisible);
        Assert.True(details.IsVisible);
        var batch = Named<Button>(dialog, "SimpleBatchTools")!;
        var backup = Assert.IsType<StackPanel>(batch.Parent).Children.OfType<Button>().First();
        Assert.False(backup.IsEnabled);
        var choice = Named<Border>(dialog, "SaveWorldRow")!.GetLogicalDescendants().OfType<CheckBox>().Single();
        choice.IsChecked = true;
        choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(backup.IsEnabled);
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(Action("删除").IsVisible);
        Full(owner);
        Assert.Null(Named<Button>(dialog, "SimpleWorldTools"));
        Assert.True(choice.IsChecked);
        Assert.True(backup.IsEnabled);
        Assert.True(Action("删除").IsVisible);
        Close(dialog, shown);
        Assert.Equal("inert", File.ReadAllText(Path.Combine(fixture.Game, "saves/World/level.dat")));
    });

    [Fact]
    public void VersionFoldsOnlyWindowPreferencesAndPreservesAFocusedDraft() => Run((owner, fixture) =>
    {
        var shown = VersionSetupDialog.ShowAsync("", ImportFixture.Version);
        var dialog = Panel(owner, "SimpleWindowOptions");
        var disclosure = Named<Button>(dialog, "SimpleWindowOptions")!;
        var fields = Assert.IsType<StackPanel>(disclosure.Parent);
        var folded = fields.Children.Where(c => !c.IsVisible).ToArray();
        Assert.Equal(2, folded.Length);
        var title = folded[0].GetLogicalDescendants().OfType<TextBox>().Single();
        Assert.Equal(I18nCore.Tr("自定义游戏窗口标题"), title.Tag);
        Assert.Single(folded[1].GetLogicalDescendants().OfType<ComboBox>());
        disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        title.Text = "Uncommitted title";
        Assert.True(title.Focus());
        Full(owner);
        SimpleLayoutHost.Refresh(owner);
        Tick();
        Assert.True(title.IsEffectivelyVisible);
        Assert.True(title.IsFocused);
        Assert.Equal("Uncommitted title", title.Text);
        Close(dialog, shown);
        Assert.False(File.Exists(Path.Combine(fixture.Game, "versions", ImportFixture.Version, "tipcl.json")));
    });

    [Fact]
    public void ModFolderCommandsStayReachableWithoutChangingTarget() => Run((owner, _) =>
    {
        var shown = ModsDialog.ShowAsync("", ImportFixture.Version);
        var dialog = Panel(owner, "SimpleModTools");
        var disclosure = Named<Button>(dialog, "SimpleModTools")!;
        var tools = Assert.IsType<StackPanel>(disclosure.Parent);
        var target = dialog.GetLogicalDescendants().OfType<ComboBox>().Single();
        int selected = target.SelectedIndex;
        Assert.True(selected >= 0);
        Assert.Equal(2, tools.Children.Count(c => !c.IsVisible));
        disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.All(tools.Children, c => Assert.True(c.IsVisible));
        Full(owner);
        Assert.Null(Named<Button>(dialog, "SimpleModTools"));
        Assert.Equal(selected, target.SelectedIndex);
        Close(dialog, shown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportJarButtonWritesOnlyToSelectedModTarget(bool isolated) => Run((owner, fixture) =>
    {
        const string name = "import-target.jar";
        ImportFixture.Write(fixture.Dir, "source/" + name, "selected bytes");
        var shown = ModsDialog.ShowAsync("");
        var dialog = Panel(owner, "SimpleModTools");
        var target = dialog.GetLogicalDescendants().OfType<ComboBox>().Single();
        Assert.Equal(2, target.Items.Count);
        target.SelectedIndex = isolated ? 1 : 0;
        var import = dialog.GetLogicalDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("导入 jar"));
        string shared = Path.Combine(fixture.Game, "mods", name);
        string scoped = Path.Combine(fixture.Game, "versions", ImportFixture.Version, "mods", name);
        var oldPicker = Dlg.PickFilesOverride;
        try
        {
            Dlg.PickFilesOverride = (_, _) => new[] { Path.Combine(fixture.Dir, "source", name) };
            import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => File.Exists(shared) || File.Exists(scoped));
            Assert.False(File.Exists(isolated ? shared : scoped));
            Assert.Equal("selected bytes", File.ReadAllText(isolated ? scoped : shared));
        }
        finally
        {
            Dlg.PickFilesOverride = oldPicker;
            Close(dialog, shown);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UpdateModsButtonChecksAndReplacesOnlyTheSelectedCopy(bool scoped) => Run((owner, fixture) =>
    {
        string shared = Path.Combine(fixture.Game, "mods"), version = Path.Combine(fixture.Game, "versions", ImportFixture.Version, "mods");
        ImportFixture.Write(shared, "old.jar", "PK shared fixture");
        ImportFixture.Write(version, "old.jar", "PK isolated fixture");
        string active = scoped ? version : shared, other = scoped ? shared : version;
        string expectedHash = Utils.Sha1File(Path.Combine(active, "old.jar"));
        string otherHash = Utils.Sha1File(Path.Combine(other, "old.jar"));
        var requests = new System.Collections.Concurrent.ConcurrentBag<string>();
        byte[] replacement = System.Text.Encoding.ASCII.GetBytes("PK-updated-version-contents");
        using var net = TestNetworkIsolation.Fake(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            requests.Add(path);
            if (path.Contains("/version_file/"))
                return new(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"old","project_id":"mod"}""") };
            if (path.EndsWith("/project/mod/version"))
                return new(System.Net.HttpStatusCode.OK) { Content = new StringContent("""[{"id":"new","files":[{"filename":"new.jar","url":"https://fixture.invalid/new.jar","size":27}]}]""") };
            if (path.EndsWith("/new.jar"))
                return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(replacement) };
            return new(System.Net.HttpStatusCode.NotFound);
        });
        var shown = ModsDialog.ShowAsync("");
        var manager = Panel(owner, "SimpleModTools");
        manager.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedIndex = scoped ? 1 : 0;
        manager.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == I18nCore.Tr("检查更新"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => owner.OwnedWindows.Count == 2);
        var review = owner.OwnedWindows.Single(w => w != manager);
        review.GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(() => File.Exists(Path.Combine(active, "new.jar")) || File.Exists(Path.Combine(other, "new.jar")));
        Assert.Contains(requests, path => path.EndsWith(expectedHash, StringComparison.Ordinal));
        Assert.DoesNotContain(requests, path => path.EndsWith(otherHash, StringComparison.Ordinal));
        Assert.Equal(replacement, File.ReadAllBytes(Path.Combine(active, "new.jar")));
        Assert.False(File.Exists(Path.Combine(active, "old.jar")));
        Assert.False(File.Exists(Path.Combine(other, "new.jar")));
        Assert.Equal(otherHash, Utils.Sha1File(Path.Combine(other, "old.jar")));
        Close(manager, shown);
    });

    [Fact]
    public void ConvertingModeNeedsExplicitConsentBeforeAndAfterDetachingLayout() => Run((owner, fixture) =>
    {
        var shown = BedrockImportDialog.ShowAsync(fixture.Bedrock(false));
        var dialog = Panel(owner, "SimpleBedrockMode");
        var mode = Named<ComboBox>(dialog, "BedrockMode")!;
        Until(() => mode.IsEnabled);
        mode.SelectedIndex = 1;
        var check = Named<CheckBox>(dialog, "BedrockConfirm")!;
        var go = Named<Button>(dialog, "BedrockImport")!;
        Assert.True(check.IsEffectivelyVisible);
        Assert.False(check.IsChecked);
        Assert.False(go.IsEnabled);
        Full(owner);
        Assert.Null(Named<TextBlock>(dialog, "SimpleBedrockMode"));
        Assert.Equal(1, mode.SelectedIndex);
        Assert.False(go.IsEnabled);
        Close(dialog, shown);
    });
}
