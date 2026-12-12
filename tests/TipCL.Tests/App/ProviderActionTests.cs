using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class ProviderActionTests
{
    [Fact]
    public void SelectAndRestoreOnlyAReviewedRunningAdapter() => TestApp.Run(() =>
    {
        const string key = "slot.launch.news";
        var registry = new CompositionHost();
        using var scope = CompositionHost.UseForTests(registry);
        using var standard = registry.RegisterDefault<IPageProvider>(key, "tipcl.launch.news",
            new PagePresentation("Standard", Array.Empty<PageCard>()));
        using var news = registry.RegisterDefault<INewsPolicy>("service.news", "tipcl.news", new NewsPolicy(NewsMode.Official));
        var home = Directory.CreateTempSubdirectory("tipcl-pick-");
        var window = new Window { Width = 360, Height = 320 };
        try
        {
            using var host = new PluginHost(new PluginDirs(home.FullName));
            var source = home.CreateSubdirectory("sample");
            File.WriteAllText(Path.Combine(source.FullName, PluginManifest.FileName), PluginProviderTests.Sample());
            var m = host.InstallLocal(source.FullName);
            var item = new PluginInfo
            {
                Id = m.Id, Name = m.Name, Version = m.Version, Runtime = m.Runtime,
                Enabled = true, State = "running", Granted = m.Permissions
            };
            WrapPanel? Buttons() => PluginsPage.ProviderActions(item, registry, Draw);
            void Draw() => window.Content = Buttons();
            Assert.Null(Buttons()); // self-declared identity does not create a selectable provider
            host.ApproveAndEnable(m.Id, m.Permissions);
            Draw();
            window.Show();
            Button Slot() => Assert.Single(Assert.IsType<WrapPanel>(window.Content).Children.OfType<Button>(),
                b => AutomationProperties.GetAutomationId(b) == "provider." + key);
            var first = Slot();
            Assert.True(first.Focus(NavigationMethod.Tab));
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("community.reading-desk", registry.Provider(key));
            Assert.Equal("tipcl.news", registry.Provider("service.news"));
            var restore = Slot();
            Assert.NotSame(first, restore);
            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("tipcl.launch.news", registry.Provider(key));
            var stale = Slot();
            host.SetEnabled(m.Id, false);
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(window.Content);
            Assert.Equal("tipcl.launch.news", registry.Provider(key));
        }
        finally
        {
            window.Close();
            home.Delete(recursive: true);
        }
    });
}
