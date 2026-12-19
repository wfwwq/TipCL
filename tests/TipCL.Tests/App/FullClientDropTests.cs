using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using System.IO.Compression;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Version;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FullClientDropTests
{
    [Theory]
    [InlineData("drop", false, true)]
    [InlineData("drop", true, true)]
    [InlineData("versions", false, false)]
    [InlineData("versions", true, true)]
    [InlineData("catalog", false, false)]
    [InlineData("catalog", true, true)]
    public Task LocalRoutesRequireTrustAndQueueOnlyTheSelectedRoot(string route, bool accept, bool multiple) => TestApp.RunAsync(async () =>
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
            var previousDefault = Config.CONFIG.Get("default_instance");
            var existing = new Instance("untouched");
            existing.Create();
            string marker = Path.Combine(existing.path, "sentinel.txt");
            File.WriteAllText(marker, "preserve");
            byte[] metadata = File.ReadAllBytes(Path.Combine(existing.path, Instances.INSTANCE_META));
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (string root in multiple ? new[] { "One", "Two" } : new[] { "One" })
                {
                    string prefix = root + "/a/b/c/versions/Game/Game";
                    using (var writer = new StreamWriter(zip.CreateEntry(prefix + ".json").Open()))
                        writer.Write("""{"id":"Game","mainClass":"net.minecraft.client.main.Main"}""");
                    using var jar = new StreamWriter(zip.CreateEntry(prefix + ".jar").Open());
                    jar.Write(root);
                }
            }
            byte[] archive = File.ReadAllBytes(path);
            var oldTasks = TaskStore.Rows.Select(r => r.Id).ToHashSet();
            Task<ImportBatch>? batch = null;
            Task drop = route switch
            {
                "drop" => FileDrop.HandleAsync(owner, new[] { path }),
                "versions" => new VersionManagePage().ImportPackFileAsync(path, existing.name),
                "catalog" => batch = new CatalogPage(CatalogKind.Modpack).ImportLocalFilesAsync(new[] { path }),
                _ => throw new ArgumentOutOfRangeException(nameof(route))
            };
            await Wait(() => owner.OwnedWindows.Count > 0);
            var dialog = Assert.Single(owner.OwnedWindows);
            var content = dialog.GetLogicalDescendants().ToList();
            Assert.Contains(content.OfType<TextBlock>(), tb => tb.Text == FullClientArchive.Warning);
            var picker = Assert.Single(content.OfType<ComboBox>());
            Assert.Equal(multiple ? 2 : 1, picker.Items.Count);
            picker.SelectedIndex = multiple ? 1 : 0;
            string selected = multiple ? "Two" : "One";
            Assert.Contains(selected, (string)picker.SelectedItem!);
            string target = "client-" + Guid.NewGuid().ToString("N");
            Assert.Single(content.OfType<TextBox>()).Text = target;
            Assert.False(Directory.Exists(Path.Combine(Instances.RootDir(), target)));
            var button = content.OfType<Button>().Single(b => accept ? b.IsDefault : b.IsCancel);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => drop.IsCompleted);
            await drop;
            if (batch != null)
            {
                var outcome = await batch;
                Assert.Equal(accept ? 1 : 0, outcome.OkCount);
                Assert.Equal(accept ? 0 : 1, outcome.SkippedCount);
                Assert.False(outcome.AnyFailed);
            }
            TaskRow? row = TaskStore.Rows.SingleOrDefault(r => !oldTasks.Contains(r.Id));
            void AssertUnchanged()
            {
                Assert.Equal(previousDefault, Config.CONFIG.Get("default_instance"));
                Assert.Equal("preserve", File.ReadAllText(marker));
                Assert.Equal(metadata, File.ReadAllBytes(Path.Combine(existing.path, Instances.INSTANCE_META)));
                Assert.Equal(archive, File.ReadAllBytes(path));
            }
            if (!accept)
            {
                AssertUnchanged();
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
            Assert.Equal(selected, File.ReadAllText(Path.Combine(instance.path, "versions/Game/Game.jar")));
            AssertUnchanged();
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OrdinaryArchiveKeepsThePageSelectedInstance(bool fromCatalog) => TestApp.RunAsync(async () =>
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-standard-pack-").FullName;
        object previousRoot = Config.CONFIG.Get("instances_dir");
        try
        {
            Config.CONFIG.Set("instances_dir", Path.Combine(dir, "game"));
            var selected = new Instance("chosen");
            selected.Create();
            string path = Path.Combine(dir, "standard-" + Guid.NewGuid().ToString("N") + ".zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("config/test.txt").Open()))
                writer.Write("selected only");

            if (fromCatalog)
            {
                var page = new CatalogPage(CatalogKind.Modpack);
                // Populate the selector the way LoadAsync does, without requesting the remote catalog.
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var selector = Assert.IsType<ComboBox>(typeof(CatalogPage).GetField("_inst", flags)?.GetValue(page));
                var sync = typeof(CatalogPage).GetField("_sync", flags);
                Assert.NotNull(sync);
                sync.SetValue(page, true);
                selector.Items.Add(selected.name);
                selector.SelectedItem = selected.name;
                sync.SetValue(page, false);
                var result = await page.ImportLocalFilesAsync(new[] { path });
                Assert.Equal(1, result.OkCount);
            }
            else await new VersionManagePage().ImportPackFileAsync(path, selected.name);

            var row = Assert.Single(TaskStore.Rows.Where(r => r.Title.Contains(Path.GetFileName(path))));
            await Wait(() => row.Finished && row.Success);
            Assert.Equal("selected only", File.ReadAllText(Path.Combine(selected.path, "config", "test.txt")));
            Assert.False(File.Exists(Path.Combine(Instances.RootDir(), "config", "test.txt")));
            TaskStore.Remove(row.Id);
        }
        finally
        {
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
