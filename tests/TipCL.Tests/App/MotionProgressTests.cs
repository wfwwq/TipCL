using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class MotionProgressTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReducedProgressRemovesOnlyItsOwnValueTransition(bool reduceThroughProvider) => TestApp.Run(() =>
    {
        string previousRoot = Utils.ROOT, previousLocale = I18nCore.CurrentLang;
        bool previousMotion = Motion.UserEnabled;
        var previousHook = PluginHooks.OnFailure;
        var previousConfig = Config.CONFIG.data.Copy();
        var home = Directory.CreateTempSubdirectory("tipcl-progress-motion-");
        var opacity = new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromSeconds(1) };
        var external = new DoubleTransition { Property = RangeBase.ValueProperty, Duration = TimeSpan.FromSeconds(1) };
        var managed = new ProgressBar { Transitions = new Transitions { opacity } };
        var callerOwned = new ProgressBar { Transitions = new Transitions { external } };
        var panel = new StackPanel { Children = { managed, callerOwned } };
        var window = new Window { Width = 400, Height = 200, Content = panel };
        void Tick()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            using var packs = ExtensionScope.Use();
            using var offline = TestNetworkIsolation.Fake(_ =>
                new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = reduceThroughProvider ? new PluginHost(new PluginDirs(home.FullName)) : null;
            Motion.Enabled = true;
            window.Show();
            Tick();
            Assert.True(managed.IsLoaded);
            bool stock = Motion.Enabled;
            Motion.Progress(managed, 30);
            Motion.Progress(callerOwned, 30);
            Assert.Equal(stock ? 2 : 1, managed.Transitions!.Count);
            Assert.Same(external, Assert.Single(callerOwned.Transitions!));

            if (plugins != null)
                ReviewedPlan.Install(plugins, host, "rule-appearance", AppearancePlan.Capability,
                    ReviewedPlan.Package(home.FullName, "rule-appearance"));
            else Motion.Enabled = false;
            Assert.False(Motion.Enabled);
            Motion.Progress(managed, 78);
            Motion.Progress(callerOwned, 78);
            Assert.Same(opacity, Assert.Single(managed.Transitions));
            Assert.Equal(78d, managed.Value);
            Assert.Same(external, Assert.Single(callerOwned.Transitions!));
        }
        finally
        {
            window.Close();
            Tick();
            PluginHooks.OnFailure = previousHook;
            Motion.Enabled = previousMotion;
            I18nCore.CurrentLang = previousLocale;
            Utils.SetRoot(previousRoot);
            Config.Reset();
            Config.CONFIG.data = previousConfig;
            home.Delete(true);
        }
    });
}
