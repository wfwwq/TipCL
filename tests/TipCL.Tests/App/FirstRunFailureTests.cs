using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FirstRunFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedWizardSaveKeepsLiveAndPersistedChoicesUntilExplicitRetry(bool skip) => TestApp.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        byte[] saved = File.ReadAllBytes(Config.CONFIG_FILE);
        long revision = Config.CONFIG.revision;
        Task wizard = FirstRunWizard.MaybeShowAsync();
        Window panel = Assert.Single(fixture.Owner.OwnedWindows);
        if (!skip) ChangeMemoryAndAdvance(panel);
        string blocked = Config.CONFIG_FILE;
        string preserved = blocked + ".fixture";
        File.Move(blocked, preserved);
        Directory.CreateDirectory(blocked);
        bool firstRunAfterFailure;
        long memoryAfterFailure, revisionAfterFailure;
        try
        {
            Click(panel, skip ? "跳过向导" : "开始使用");
            await wizard.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(fixture.Owner.OwnedWindows);
            firstRunAfterFailure = Py.Truthy(Config.CONFIG.Get("first_run"));
            memoryAfterFailure = Py.Int(Config.CONFIG.Get("default_memory_mb"));
            revisionAfterFailure = Config.CONFIG.revision;
            Assert.Equal(saved, File.ReadAllBytes(preserved));
        }
        finally
        {
            Directory.Delete(blocked);
            File.Move(preserved, blocked);
        }

        // The failed explicit commit must not become a silent delayed save once the obstruction goes away.
        await Task.Delay(TimeSpan.FromSeconds(2.25));
        Assert.True(firstRunAfterFailure, "Failed save must not mark first run complete in memory.");
        Assert.Equal(4096L, memoryAfterFailure);
        Assert.Equal(revision, revisionAfterFailure);
        Assert.Equal(saved, File.ReadAllBytes(blocked));
        Config.Reset();
        Assert.True(Py.Truthy(Config.CONFIG.Get("first_run")));
        wizard = FirstRunWizard.MaybeShowAsync();
        panel = Assert.Single(fixture.Owner.OwnedWindows);
        if (!skip) ChangeMemoryAndAdvance(panel);
        Click(panel, skip ? "跳过向导" : "开始使用");
        await wizard.WaitAsync(TimeSpan.FromSeconds(5));
        Config.Reset();
        Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
        Assert.Equal(skip ? 4096L : 8192L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
        Assert.Equal(fixture.Game, Config.CONFIG.instances_dir);
        Assert.Equal("retained-model", Config.CONFIG.Get("ai_model"));
        Assert.False(Directory.Exists(fixture.Game));
        Assert.Equal(0, fixture.NetworkAttempts);
        await FirstRunWizard.MaybeShowAsync();
        Assert.Empty(fixture.Owner.OwnedWindows);
    });

    [Fact]
    public Task CancelingDirectoryConfirmationDoesNotSubmitWizardSettings() => TestApp.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        byte[] saved = File.ReadAllBytes(Config.CONFIG_FILE);
        var wizard = FirstRunWizard.ShowAsync();
        var panel = Assert.Single(fixture.Owner.OwnedWindows);
        Click(panel, "下一步");
        string requested = Path.Combine(fixture.Home, "uncopied-choice");
        Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible).Text = requested;
        Click(panel, "下一步");
        SetMemory(panel);
        AdvanceToFinish(panel);
        Click(panel, "开始使用");
        var confirm = Assert.Single(fixture.Owner.OwnedWindows);
        Assert.NotSame(panel, confirm);
        var cancel = Assert.Single(confirm.GetLogicalDescendants().OfType<Button>(), button => button.IsCancel);
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await wizard.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(fixture.Owner.OwnedWindows);
        Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
        Config.Reset();
        Assert.True(Py.Truthy(Config.CONFIG.Get("first_run")));
        Assert.Equal(fixture.Game, Config.CONFIG.instances_dir);
        Assert.Equal(4096L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
        Assert.False(Directory.Exists(requested));
        Assert.False(Directory.Exists(fixture.Game));
        Assert.Equal(0, fixture.NetworkAttempts);
    });

    private static void ChangeMemoryAndAdvance(Window panel)
    {
        Click(panel, "下一步");
        Click(panel, "下一步");
        SetMemory(panel);
        AdvanceToFinish(panel);
    }

    private static void SetMemory(Window panel) =>
        Assert.Single(panel.GetLogicalDescendants().OfType<Slider>(), slider => slider.IsEffectivelyVisible).Value = 8192;

    private static void AdvanceToFinish(Window panel)
    {
        for (int i = 0; i < 5 && Find(panel, "下一步") != null; i++)
            Click(panel, "下一步");
        Assert.NotNull(Find(panel, "开始使用"));
    }

    private static Button? Find(Window panel, string label) =>
        panel.GetLogicalDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && AutomationProperties.GetName(button) == I18nCore.Tr(label));

    private static void Click(Window panel, string label) =>
        Assert.IsType<Button>(Find(panel, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class Offline : HttpMessageHandler
    {
        private readonly Action _attempt;
        internal Offline(Action attempt) => _attempt = attempt;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            _attempt();
            throw new InvalidOperationException("Synthetic wizard must not send HTTP.");
        }
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly string Home = Directory.CreateTempSubdirectory("tipcl-s01-durable-").FullName;
        internal readonly Window Owner = new() { Width = 900, Height = 650 };
        internal string Game => Path.Combine(Home, "synthetic-game");
        internal int NetworkAttempts;
        private readonly Window? _previousOwner = Dlg.Owner;
        private readonly string _previousRoot = Utils.ROOT;
        private readonly Func<HttpMessageHandler, string, HttpMessageHandler>? _previousHandler = HttpHandlerHook.Wrap;
        private readonly IDisposable _packs, _scope, _defaults;

        internal Fixture()
        {
            _packs = ExtensionScope.Use();
            var host = new CompositionHost(Path.Combine(Home, "composition.json"));
            _scope = CompositionHost.UseForTests(host);
            _defaults = new DefaultServiceBundle(host);
            Utils.SetRoot(Home);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Game);
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("default_memory_mb", 4096L);
            Config.CONFIG.Set("ai_model", "retained-model");
            Config.CONFIG.Save();
            HttpHandlerHook.Wrap = (_, _) => new Offline(() => Interlocked.Increment(ref NetworkAttempts));
            Net.ResetClients();
            Dlg.Owner = Owner;
            Owner.Show();
        }

        public void Dispose()
        {
            Owner.Close();
            Dlg.Owner = _previousOwner;
            HttpHandlerHook.Wrap = _previousHandler;
            Net.ResetClients();
            Utils.SetRoot(_previousRoot);
            Config.Reset();
            _defaults.Dispose();
            _scope.Dispose();
            _packs.Dispose();
            Directory.Delete(Home, recursive: true);
        }
    }
}
