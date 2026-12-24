using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ServerRowLifetimeTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public Task OpenDialogOnlyModifiesItsOriginalServer(bool edit, bool removedWhileOpen) => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-server-dialog-").FullName;
        var oldRoot = Utils.ROOT;
        var previousOwner = Dlg.Owner;
        Window? window = null;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var api = InProcessApi.Instance;
            foreach (var name in new[] { "Original", "Neighbor" })
                await api.CallAsync<object>("add_server", new { name, ip = name.ToLowerInvariant() + ".example.test", description = "Note " + name });
            var page = new ServersView();
            window = new Window { Content = page, Width = 850, Height = 650 };
            Dlg.Owner = window;
            window.Show();
            page.ShellAttach(null);
            async Task<TextBlock> Find(string name)
            {
                for (int i = 0; i < 200; i++)
                {
                    window.UpdateLayout();
                    var label = page.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == name);
                    if (label != null) return label;
                    await Task.Delay(15);
                }
                throw new TimeoutException(name);
            }
            var oldLabel = await Find("Original");
            var action = oldLabel.GetVisualAncestors().OfType<Border>()
                .SelectMany(c => c.GetVisualDescendants().OfType<Button>())
                .First(b => AutomationProperties.GetName(b) == I18nCore.Tr(edit ? "编辑" : "删除"));
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows);
            // The game can rewrite its own servers.dat while the launcher dialog is open.
            // Remove just the selected record, preserving the neighbor in the game file.
            if (edit) dialog.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Text == "Original").Text = "Renamed";
            if (removedWhileOpen)
            {
                string path = Path.Combine(Instances.RootDir(), Servers.GAME_FILE);
                var rows = Terracotta.ReadGameServers(path).Cast<PyDict>().Where(s => !Equals(s.Get("name"), "Original")).Cast<object>().ToList();
                Assert.Single(rows);
                Terracotta.WriteGameServers(path, rows);
            }
            var confirm = dialog.GetLogicalDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, I18nCore.Tr(edit ? "保存" : "删除")));
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && oldLabel.GetVisualRoot() != null; i++) await Task.Delay(15);
            Assert.Null(oldLabel.GetVisualRoot());
            var saved = (await api.CallAsync<List<object>>("list_servers"))!.Cast<PyDict>().ToList();
            Assert.Equal(edit && !removedWhileOpen ? new[] { "Renamed", "Neighbor" } : new[] { "Neighbor" },
                saved.Select(s => Py.S(s.Get("name"))));
            var neighbor = saved[^1];
            Assert.Equal("neighbor.example.test", neighbor.Get("ip"));
            Assert.Equal("Note Neighbor", neighbor.Get("description"));
        }
        finally
        {
            if (window != null) foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window?.Close();
            Dlg.Owner = previousOwner;
            Utils.SetRoot(oldRoot); Config.Reset(); Directory.Delete(home, recursive: true);
        }
    });
}
