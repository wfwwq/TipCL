using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class VersionManagerSelectionTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public Task RefreshDoesNotReplaceAnExplicitDefaultFromAnotherPage() => WithPage(async (page, selected) =>
    {
        await InProcessApi.Instance.CallAsync<object>("save_settings", new { data = new { default_instance = Instances.RootName() } });
        await Refresh(page);
        Assert.Equal(Instances.RootName(), Config.CONFIG.Get("default_instance"));

        var folders = Folders(page);
        var selectedRow = folders.Children.Single(c => c.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == selected));
        var more = selectedRow.GetLogicalDescendants().OfType<Button>().Single();
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var set = more.ContextMenu!.Items.OfType<MenuItem>().Single(m => Equals(m.Header, I18nCore.Tr("设为默认实例")));
        var before = folders.Children.First();
        set.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitForRender(folders, before);
        Config.Reset();
        Assert.Equal(selected, Config.CONFIG.Get("default_instance"));
    });

    [Fact]
    public Task IsolationSwitchOnlyEditsTheVersionInItsOwnRow() => WithPage(async (page, selected) =>
    {
        var switchBox = page.GetLogicalDescendants().OfType<CheckBox>().Single(b => ToolTip.GetTip(b) is string s && s.Contains("mods"));
        Assert.True(switchBox.IsChecked);
        var folders = Folders(page);
        var before = folders.Children.First();
        switchBox.IsChecked = false;
        await WaitForRender(folders, before);
        Assert.Equal("all", VersionSettings.Load(new Instance(""), "SharedId").Get("isolation"));
        Assert.Equal("none", VersionSettings.Load(new Instance(selected), "SharedId").Get("isolation"));
    });

    [Fact]
    public Task RejectedIsolationChangeRedrawsTheSwitchFromTheStoredSetting() => WithPage(async (page, selected) =>
    {
        var inst = new Instance(selected);
        Config.CONFIG.Set("default_isolation", "all");
        string path=VersionSettings._file(inst,"SharedId"), held=path+".fixture";
        File.Move(path,held);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path,"existing"),"keep me");
        try
        {
            CheckBox Switch() => page.GetLogicalDescendants().OfType<CheckBox>()
                .Single(b => ToolTip.GetTip(b) is string tip && tip.Contains("mods"));
            Assert.True(Switch().IsChecked);
            var rows=Folders(page);
            var before=rows.Children.First();
            Switch().IsChecked=false;
            await WaitForRender(rows,before);
            Assert.True(Switch().IsChecked);
            Assert.Equal("all",VersionSettings.Load(inst,"SharedId").Get("isolation"));
            Assert.Equal("keep me",File.ReadAllText(Path.Combine(path,"existing")));
        }
        finally{Directory.Delete(path,true);File.Move(held,path);}
    });

    private static StackPanel Folders(VersionManagePage page) =>
        (StackPanel)typeof(VersionManagePage).GetField("_folders", Private)!.GetValue(page)!;

    private static async Task Refresh(VersionManagePage page)
    {
        var folders = Folders(page);
        var before = folders.Children.FirstOrDefault();
        await page.RefreshAsync();
        await WaitForRender(folders, before);
    }

    private static async Task WaitForRender(StackPanel folders, Control? before)
    {
        for (int i = 0; i < 200; i++)
        {
            if (folders.Children.Count >= 2 && folders.Children[0] != before) return;
            await Task.Delay(15);
        }
        throw new TimeoutException("Version Manager did not finish refreshing its folder rows.");
    }

    private static Task WithPage(Func<VersionManagePage, string, Task> test) => TestApp.RunAsync(async () =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-manager-selection-").FullName;
        string old = Utils.ROOT;
        var window = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            const string name = "Other";
            await InProcessApi.Instance.CallAsync<object>("create_instance", new { name });
            foreach (var inst in new[] { new Instance(""), new Instance(name) })
            {
                string dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "SharedId")).FullName;
                File.WriteAllText(Path.Combine(dir, "SharedId.json"), """{"id":"SharedId","type":"release","mainClass":"Fixture","libraries":[]}""");
                VersionSettings.Save(inst, "SharedId", PyDict.Of("isolation", "all"));
            }
            await InProcessApi.Instance.CallAsync<object>("save_settings", new { data = new { default_instance = name } });
            var page = new VersionManagePage();
            window.Content = page;
            window.Show();
            await Refresh(page);
            await test(page, name);
        }
        finally
        {
            window.Close();
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
