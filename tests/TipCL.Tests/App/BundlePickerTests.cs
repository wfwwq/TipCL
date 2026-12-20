using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Settings;
using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class BundlePickerTests
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void DraftDeclineBusyFailureAndRestoreKeepOtherEditsAndTheSelectedProfile() => TestApp.Run(() =>
    {
        using var dir = new TemporaryProfile();
        var host = new CompositionHost(dir.Path);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        bool approve = false;
        int prompts = 0;
        var picker = new BundlePicker(host, (_, _) => { prompts++; return Task.FromResult(approve); });
        var other = new TextBox { Text = "unsaved" };
        var window = new Window { Width = 480, Height = 320, Content = new StackPanel { Children = { picker, other } } };
        try
        {
            window.Show();
            window.UpdateLayout();
            var elements = picker.GetVisualDescendants().ToArray();
            var draft = elements.OfType<ComboBox>().Single(x => x.Name == "CompositionProfileDraft");
            var use = elements.OfType<Button>().Single(x => x.Name == "ApplyCompositionProfile");
            var reset = elements.OfType<Button>().Single(x => x.Name == "RestoreCompositionProfile");
            Assert.Equal(0, draft.SelectedIndex);
            draft.SelectedIndex = 1;
            Assert.False(host.HasProfile);
            Click(use);
            Assert.Equal(1, prompts);
            Assert.Equal(0, draft.SelectedIndex);
            Assert.False(host.HasProfile);

            approve = true;
            draft.SelectedIndex = 1;
            Click(use);
            Assert.Equal("minimal", BundleProfiles.Active(host));
            Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>("page.launch"));
            Assert.Equal(NewsMode.CacheOnly, host.Resolve<INewsPolicy>("service.news")!.Mode);
            var saved = File.ReadAllBytes(dir.Path);

            using (host.Acquire("service.download.transfer"))
            {
                draft.SelectedIndex = 2;
                Click(use);
                Assert.Equal(1, draft.SelectedIndex);
                Assert.Equal("minimal", BundleProfiles.Active(host));
                Assert.Equal(saved, File.ReadAllBytes(dir.Path));
            }
            draft.SelectedIndex = 2;
            Click(use);
            Assert.Equal("replacement", BundleProfiles.Active(host));
            Assert.Equal(1, host.Resolve<TransferPlan>("service.download.transfer")!.WorkerCount(4, 8));
            Assert.Equal("replacement", Reopen(dir.Path));
            approve = false;
            Click(reset);
            Assert.Equal(2, draft.SelectedIndex);
            approve = true;
            Click(reset);
            Assert.Equal("default", Reopen(dir.Path));
            Assert.Equal(0, draft.SelectedIndex);
            Assert.IsType<NativePageFactory>(host.Resolve<IPageProvider>("page.launch"));
            Assert.Equal("unsaved", other.Text);
            Assert.Same(picker, window.GetVisualDescendants().OfType<BundlePicker>().Single());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DamagedFileLeavesSettingsAndRestoreReadOnly() => TestApp.Run(() =>
    {
        using var dir = new TemporaryProfile();
        File.WriteAllText(dir.Path, "broken");
        var host = new CompositionHost(dir.Path);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        using var scope = CompositionHost.UseForTests(host);
        var page = new SettingsPage();
        var window = new Window { Width = 1100, Height = 800, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var picker = Assert.Single(page.GetVisualDescendants().OfType<BundlePicker>());
            Assert.True(host.SafeMode);
            Assert.False(picker.GetVisualDescendants().OfType<ComboBox>().Single().IsEnabled);
            var buttons = picker.GetVisualDescendants().OfType<Button>()
                .Where(x => x.Name is "RestoreCompositionProfile" or "ApplyCompositionProfile" or "ImportCompositionProfile").ToArray();
            Assert.Equal(3, buttons.Length);
            Assert.All(buttons, button => Assert.False(button.IsEnabled));
            Assert.Equal("broken", File.ReadAllText(dir.Path));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task CopyExportsOnlyCommittedSchemeWithoutChangingDraftOrFiles() => TestApp.RunAsync(async () =>
    {
        using var dir = new TemporaryProfile();
        var host = new CompositionHost(dir.Path);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        BundleProfiles.Apply(host, "minimal");
        string other = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dir.Path)!, "config.json");
        File.WriteAllText(other, """{"sample":"not a composition field"}""");
        byte[] profile = File.ReadAllBytes(dir.Path), config = File.ReadAllBytes(other);
        using var cli = new StringWriter();
        Assert.Equal(0, BundleCommand.Execute(host, new[] { BundleCommand.Flag, "export" }, cli, TextWriter.Null));

        string? copied = null;
        int calls = 0, confirmations = 0;
        bool fail = false;
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var picker = new BundlePicker(host, (_, _) => { confirmations++; return Task.FromResult(true); }, text =>
        {
            calls++;
            if (fail) throw new InvalidOperationException("Synthetic clipboard unavailable.");
            copied = text;
            return release.Task;
        });
        var window = new Window { Width = 600, Height = 320, Content = picker };
        try
        {
            window.Show();
            var controls = picker.GetVisualDescendants().ToArray();
            var draft = controls.OfType<ComboBox>().Single(x => x.Name == "CompositionProfileDraft");
            var copy = controls.OfType<Button>().Single(x => x.Name == "CopyCompositionProfile");
            var apply = controls.OfType<Button>().Single(x => x.Name == "ApplyCompositionProfile");
            var status = controls.OfType<TextBlock>().Single(x => x.Name == "CompositionProfileStatus");
            Assert.Equal(1, draft.SelectedIndex);
            draft.SelectedIndex = 2;
            Assert.Equal(0, calls);
            Click(copy);
            Assert.False(copy.IsEnabled);
            Click(copy);
            Assert.Equal(1, calls);
            Assert.Equal(host.ExportJson(), copied);
            Assert.Equal(copied + cli.NewLine, cli.ToString());
            Assert.Equal(2, draft.SelectedIndex);
            release.SetResult(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!copy.IsEnabled) await Task.Delay(10, timeout.Token);
            Assert.True(apply.IsEnabled);
            Assert.Contains(TipCL.Core.Launcher.I18nCore.Tr("轻量方案"), status.Text);
            Assert.Contains(TipCL.Core.Launcher.I18nCore.Tr("已复制"), status.Text);
            Assert.Equal("minimal", BundleProfiles.Active(host));
            Assert.Equal(2, draft.SelectedIndex);
            Assert.Equal(0, confirmations);
            Assert.Equal(profile, File.ReadAllBytes(dir.Path));
            Assert.Equal(config, File.ReadAllBytes(other));

            fail = true;
            Click(copy);
            Assert.Equal(2, calls);
            Assert.Contains(TipCL.Core.Launcher.I18nCore.Tr("复制失败"), status.Text);
            Assert.Equal(2, draft.SelectedIndex);
            Assert.True(apply.IsEnabled);
            Assert.Equal(profile, File.ReadAllBytes(dir.Path));
            Assert.Equal(config, File.ReadAllBytes(other));
            Click(apply);
            Assert.Equal(1, confirmations);
            Assert.Equal("replacement", BundleProfiles.Active(host));

            window.Content = null;
            Click(copy);
            Assert.Equal(2, calls);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CopyIsDisabledForDamagedProfileAndDoesNotInvokeClipboard() => TestApp.Run(() =>
    {
        using var dir = new TemporaryProfile();
        File.WriteAllText(dir.Path, "broken");
        var host = new CompositionHost(dir.Path);
        int copies = 0;
        var picker = new BundlePicker(host, (_, _) => throw new InvalidOperationException(),
            _ => { copies++; return Task.CompletedTask; });
        var window = new Window { Width = 600, Height = 320, Content = picker };
        try
        {
            window.Show();
            var copy = picker.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "CopyCompositionProfile");
            Assert.False(copy.IsEnabled);
            Click(copy);
            Assert.Equal(0, copies);
            Assert.True(host.SafeMode);
            Assert.Equal("broken", File.ReadAllText(dir.Path));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ImportAppliesACompositionProfileAndCancelOrDamageKeepsTheCurrentGraph() => TestApp.RunAsync(async () =>
    {
        using var dir = new TemporaryProfile();
        var host = new CompositionHost(dir.Path);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        BundleProfiles.Apply(host, "minimal");
        string folder = System.IO.Path.GetDirectoryName(dir.Path)!;
        string profile = System.IO.Path.Combine(folder, "exported-profile.json");
        File.WriteAllText(profile, host.ExportJson());
        BundleProfiles.Apply(host, "replacement");
        Assert.Equal("replacement", BundleProfiles.Active(host));

        string? pick = null;
        var picker = new BundlePicker(host, (_, _) => Task.FromResult(true), copy: null,
            pickFile: () => Task.FromResult(pick));
        var window = new Window { Width = 700, Height = 320, Content = picker };
        try
        {
            window.Show();
            var import = picker.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "ImportCompositionProfile");
            var status = picker.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "CompositionProfileStatus");

            // 取消选择文件：当前方案不变
            Click(import);
            Assert.Equal("replacement", BundleProfiles.Active(host));

            pick = profile;
            Click(import);
            Assert.Equal("minimal", BundleProfiles.Active(host));
            Assert.Contains(TipCL.Core.Launcher.I18nCore.Tr("已导入方案"), status.Text);

            string broken = System.IO.Path.Combine(folder, "broken-profile.json");
            File.WriteAllText(broken, "not a composition profile");
            pick = broken;
            Click(import);
            Assert.Contains(TipCL.Core.Launcher.I18nCore.Tr("导入失败：不是有效的组合方案文件"), status.Text);
            Assert.Equal("minimal", BundleProfiles.Active(host));
        }
        finally { window.Close(); }
    });

    private static string Reopen(string path)
    {
        var host = new CompositionHost(path);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        return BundleProfiles.Active(host);
    }

    private sealed class TemporaryProfile : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("tipcl-profiles-");
        internal string Path => System.IO.Path.Combine(_dir.FullName, "composition.json");
        public void Dispose() => _dir.Delete(true);
    }
}
