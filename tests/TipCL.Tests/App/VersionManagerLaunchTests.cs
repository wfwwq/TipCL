using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class VersionManagerLaunchTests
{
    [Fact]
    public Task DoubleClickReachesLaunchAccountGateWithoutChangingDefault() => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-manager-launch-").FullName;
        string old = Utils.ROOT;
        var oldPrompt = AccountGate.Prompt;
        MainWindow? window = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            const string name = "Other", version = "SoloPack";
            await InProcessApi.Instance.CallAsync<object>("create_instance", new { name });
            var inst = new Instance(name);
            string dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), version)).FullName;
            File.WriteAllText(Path.Combine(dir, version + ".json"), """{"id":"SoloPack","type":"release","mainClass":"Fixture","libraries":[]}""");
            Config.CONFIG.UpdateAndSave(PyDict.Of("default_instance", name, "homepage_mode", "blank", "auto_check_update", false, "first_run", false));
            var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            AccountGate.Prompt = _ => { prompt.TrySetResult(); return Task.FromResult<(string Name, string Skin)?>(null); };
            window = new MainWindow { Width = 1100, Height = 720 };
            window.Show();
            window.Navigate("instance", instant: true);
            var page = Assert.IsType<VersionManagePage>(window.CurrentPage);
            TextBlock? title = null;
            for (int i = 0; i < 200 && title == null; i++)
            {
                await Task.Delay(15);
                window.UpdateLayout();
                title = page.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == version && t.IsEffectivelyVisible);
            }
            Assert.NotNull(title);
            // The page stays open while the default changes elsewhere.
            string rootName = Instances.RootName();
            Config.CONFIG.UpdateAndSave(PyDict.Of("default_instance", rootName));
            var point = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            for (int i = 0; i < 2; i++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            await Task.WhenAny(prompt.Task, Task.Delay(2500));
            Assert.Equal("launch", window.CurrentPageId);
            Assert.True(prompt.Task.IsCompleted, "Double-click only navigated; it never requested the launch account.");
            Assert.Equal(rootName, Config.CONFIG.Get("default_instance"));
        }
        finally
        {
            window?.Close();
            AccountGate.Prompt = oldPrompt;
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
