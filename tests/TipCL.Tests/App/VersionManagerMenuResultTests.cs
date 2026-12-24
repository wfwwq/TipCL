using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class VersionManagerMenuResultTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public Task OpeningNamedFolderUsesTheMenuSelection() => TestApp.RunAsync(async () =>
    {
        string root = Directory.CreateTempSubdirectory("tipcl-menu-instance-").FullName;
        string previous = Utils.ROOT;
        var previousOpen = Crash.ShellOpenHook;
        var anchor = new Button();
        var window = new Window { Content = anchor };
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            string selected = Path.Combine(Config.CONFIG.instances_dir, "Other");
            Directory.CreateDirectory(selected);
            File.WriteAllText(Path.Combine(selected, ".instance.json"), "{}");
            var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Crash.ShellOpenHook = path => opened.TrySetResult(path);
            window.Show();
            var page = new VersionManagePage();
            typeof(VersionManagePage).GetMethod("FolderMenu", Private)!.Invoke(page, new object[] { anchor, "Other" });
            Click(anchor, "打开实例文件夹");
            Assert.Equal(selected, await opened.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            // Existing callers that use the legacy instance parameter still resolve to the same folder.
            Assert.Equal(selected, await InProcessApi.Instance.CallAsync<string>("open_instance_folder", new { instance = "Other" }));
        }
        finally
        {
            window.Close();
            Crash.ShellOpenHook = previousOpen;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public Task FailedScriptExportNeverReportsThatTheFileWasWritten() => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-menu-export-").FullName;
        string previous = Utils.ROOT;
        var (previousOwner, previousToast) = (Dlg.Owner, ToastHost.Owner);
        var anchor = new Button();
        var owner = new Window { Content = anchor };
        TaskRow? row = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            ToastHost.Owner = owner;
            Dlg.Owner = owner;
            owner.Show();
            string dest = Path.Combine(home, "launch.sh");
            var file = StoragePickerPathTests.Stub.Create<IStorageFile>(m => m.Name == "get_Path"
                ? new Uri(dest) : throw new NotSupportedException(m.Name));
            var provider = StoragePickerPathTests.Stub.Create<IStorageProvider>(m => m.Name == nameof(IStorageProvider.SaveFilePickerAsync)
                ? Task.FromResult<IStorageFile?>(file) : throw new NotSupportedException(m.Name));
            typeof(TopLevel).GetField("_storageProvider", Private)!.SetValue(owner, provider);
            string id = "no-version-" + Guid.NewGuid().ToString("N");
            var page = new VersionManagePage();
            var versionType = typeof(VersionManagePage).GetNestedType("Ver", BindingFlags.NonPublic)!;
            var version = Activator.CreateInstance(versionType)!;
            versionType.GetField("Id")!.SetValue(version, id);
            typeof(VersionManagePage).GetMethod("VerMenu", Private)!.Invoke(page, new[] { anchor, version });
            Click(anchor, "导出启动脚本");
            string[] Toasts() => OverlayLayer.GetOverlayLayer(owner)!.GetLogicalDescendants()
                .OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
            for (int i = 0; i < 150; i++)
            {
                row = TaskStore.Rows.FirstOrDefault(r => r.Title.Contains(id));
                if (row?.Finished == true && Toasts().Any(t => t == I18nCore.Tr("已导出") || t == I18nCore.Tr("已加入队列"))) break;
                await Task.Delay(20);
            }
            Assert.NotNull(row);
            Assert.True(row.Finished);
            Assert.False(row.Success);
            Assert.False(File.Exists(dest));
            Assert.DoesNotContain(I18nCore.Tr("已导出"), Toasts());
            Assert.Contains(I18nCore.Tr("已加入队列"), Toasts());
        }
        finally
        {
            if (row != null) TaskStore.Remove(row.Id);
            owner.Close();
            Dlg.Owner = previousOwner;
            ToastHost.Owner = previousToast;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    private static void Click(Button anchor, string label)
    {
        var entry = anchor.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, I18nCore.Tr(label)));
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
}
