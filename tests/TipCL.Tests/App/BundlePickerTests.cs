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
                .Where(x => x.Name is "RestoreCompositionProfile" or "ApplyCompositionProfile").ToArray();
            Assert.Equal(2, buttons.Length);
            Assert.All(buttons, button => Assert.False(button.IsEnabled));
            Assert.Equal("broken", File.ReadAllText(dir.Path));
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
