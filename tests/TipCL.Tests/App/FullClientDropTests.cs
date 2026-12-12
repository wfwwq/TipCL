using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using System.IO.Compression;
using TipCL.App.Common;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FullClientDropTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DropRequiresTrustAndQueuesTheSelectedRoot(bool accept) => TestApp.RunAsync(async () =>
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-client-ui-").FullName;
        string path = Path.Combine(dir, "client.zip");
        var previous = Dlg.Owner;
        object previousRoot = Config.CONFIG.Get("instances_dir");
        var owner = new Window { Width = 600, Height = 480, Content = new Border() };
        try
        {
            Config.CONFIG.Set("instances_dir", Path.Combine(dir, "game"));
            Dlg.Owner = owner;
            owner.Show();
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (string root in new[] { "One", "Two" })
                {
                    string prefix = root + "/a/b/c/versions/Game/Game";
                    using (var writer = new StreamWriter(zip.CreateEntry(prefix + ".json").Open()))
                        writer.Write("""{"id":"Game","mainClass":"net.minecraft.client.main.Main"}""");
                    using var jar = new StreamWriter(zip.CreateEntry(prefix + ".jar").Open());
                    jar.Write(root);
                }
            }
            Task drop = FileDrop.HandleAsync(owner, new[] { path });
            await Wait(() => owner.OwnedWindows.Count > 0);
            var dialog = Assert.Single(owner.OwnedWindows);
            var content = dialog.GetLogicalDescendants().ToList();
            Assert.Contains(content.OfType<TextBlock>(), tb => tb.Text == FullClientArchive.Warning);
            var picker = Assert.Single(content.OfType<ComboBox>());
            Assert.Equal(2, picker.Items.Count);
            picker.SelectedIndex = 1;
            Assert.Contains("Two", (string)picker.SelectedItem!);
            string target = "client-" + Guid.NewGuid().ToString("N");
            Assert.Single(content.OfType<TextBox>()).Text = target;
            Assert.False(Directory.Exists(Path.Combine(Instances.RootDir(), target)));
            var button = content.OfType<Button>().Single(b => accept ? b.IsDefault : b.IsCancel);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => drop.IsCompleted);
            await drop;
            TaskRow? row = TaskStore.Rows.FirstOrDefault(r => r.Title.Contains(target));
            if (!accept)
            {
                Assert.Null(row);
                Assert.False(Directory.Exists(Path.Combine(Instances.RootDir(), target)));
                return;
            }
            Assert.NotNull(row);
            // TaskStore sets Finished just before publishing Success and Status.
            await Wait(() => row.Finished && row.Success && row.Status.Contains(target));
            Assert.True(row.Success, row.LogText + row.Status);
            var instance = new Instance(target);
            Assert.Contains(target, Instances.ListInstances());
            Assert.Equal("Two", File.ReadAllText(Path.Combine(instance.path, "versions/Game/Game.jar")));
            TaskStore.Remove(row.Id);
        }
        finally
        {
            foreach (var window in owner.OwnedWindows.ToList()) window.Close();
            owner.Close();
            Dlg.Owner = previous;
            Config.CONFIG.Set("instances_dir", previousRoot);
            Directory.Delete(dir, true);
        }
    });

    private static async Task Wait(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!ready() && DateTime.UtcNow < deadline)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(ready());
    }
}
