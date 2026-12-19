using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class StorageCleanerRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EmptyOrFailedScanAllowsRetryWithoutChangingTheConfirmation(bool fails)
        => TestApp.RunAsync(async () =>
        {
            string previousRoot = Utils.ROOT;
            string root = Directory.CreateTempSubdirectory("tipcl-cleaner-retry-").FullName;
            var previousOwner = Dlg.Owner;
            var window = new Window { Width = 980, Height = 740 };
            try
            {
                Utils.SetRoot(root);
                Config.Reset();
                Config.CONFIG.Set("instances_dir", Path.Combine(root, "managed"));
                Config.CONFIG.Set("shared_libraries", false);

                var page = new SettingsPage();
                window.Content = page;
                window.Show();
                Dlg.Owner = window;
                var button = Field<Button>(page, "_clean");
                var info = Field<TextBlock>(page, "_cleanInfo");
                await Until(() => Field<bool>(page, "_loaded") && button.IsEffectivelyEnabled && button.IsEffectivelyVisible);

                // A real read failure, not a mocked API: a malformed synthetic link registry.
                string registry = Path.Combine(root, "external-instances.json");
                const string malformed = "not a JSON document";
                if (fails) File.WriteAllText(registry, malformed);
                Click(button);
                await Until(() => info.Text == I18nCore.Tr(fails
                    ? "扫描失败:读不到可清理列表" : "当前没有可清理的缓存"));
                Assert.Empty(window.OwnedWindows);
                if (fails) Assert.Equal(malformed, File.ReadAllText(registry));
                Assert.True(button.IsEffectivelyEnabled);
                if (fails) File.Move(registry, registry + ".fixture");

                Directory.CreateDirectory(Config.CONFIG.cache_dir);
                string path = Path.Combine(Config.CONFIG.cache_dir, "retained.part");
                File.WriteAllText(path, "test fixture");
                Click(button);
                await Until(() => window.OwnedWindows.Any());
                var confirm = Assert.Single(window.OwnedWindows);
                Assert.Contains(confirm.GetLogicalDescendants().OfType<TextBlock>(),
                    t => t.Text?.Contains("共 1 个文件", StringComparison.Ordinal) == true);
                Assert.Equal("test fixture", File.ReadAllText(path));
                Click(Assert.Single(confirm.GetLogicalDescendants().OfType<Button>(), b => b.IsCancel));
                await Until(() => !window.OwnedWindows.Any());
                Assert.Equal("test fixture", File.ReadAllText(path));
            }
            finally
            {
                Dlg.Owner = previousOwner;
                window.Close();
                Utils.SetRoot(previousRoot);
                Config.Reset();
                Directory.Delete(root, recursive: true);
            }
        });

    private static T Field<T>(SettingsPage page, string name)
        => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }
}
