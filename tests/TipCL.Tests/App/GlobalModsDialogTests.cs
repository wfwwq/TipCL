using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class GlobalModsDialogTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleCanBeReversedAndReflectsRefusedWrites(bool collision) => TestApp.Run(() =>
    {
        using var fixture = new ImportFixture();
        string mods = Path.Combine(fixture.Dir, "global");
        Config.CONFIG.Set("global_mods_dir", mods);
        ImportFixture.Write(mods, "global.jar", "original bytes");
        if (collision) ImportFixture.Write(mods, "global.jar.disabled", "other file");
        var owner = new Window();
        var before = Dlg.Owner;
        var context = SynchronizationContext.Current;
        void Wait(Func<bool> condition)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && timer.Elapsed.TotalSeconds < 4) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            Assert.True(condition());
        }
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            owner.Show();
            Dlg.Owner = owner;
            var dialog = GlobalModsDialog.ShowAsync();
            Wait(() => owner.OwnedWindows.Count == 1);
            var panel = owner.OwnedWindows.Single();
            CheckBox? Toggle(string file) => (panel.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == file)?.Parent as Grid)
                ?.Children.OfType<CheckBox>().SingleOrDefault();
            Toggle("global.jar")!.IsChecked = false;
            if (collision)
            {
                Wait(() => Toggle("global.jar")?.IsChecked == true);
                Assert.Equal("other file", File.ReadAllText(Path.Combine(mods, "global.jar.disabled")));
            }
            else
            {
                Wait(() => File.Exists(Path.Combine(mods, "global.jar.disabled")));
                Wait(() => panel.GetLogicalDescendants().OfType<CheckBox>().Any(c => c.IsEnabled));
                (Toggle("global.jar.disabled") ?? Toggle("global.jar"))!.IsChecked = true;
                Wait(() => File.Exists(Path.Combine(mods, "global.jar")));
                Assert.False(File.Exists(Path.Combine(mods, "global.jar.disabled")));
            }
            Assert.Equal("original bytes", File.ReadAllText(Path.Combine(mods, "global.jar")));
            panel.Close();
            Wait(() => dialog.IsCompleted);
            dialog.GetAwaiter().GetResult();
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
            owner.Close();
            Dlg.Owner = before;
            SynchronizationContext.SetSynchronizationContext(context);
        }
    });
}
