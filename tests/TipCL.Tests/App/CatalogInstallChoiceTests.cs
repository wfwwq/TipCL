using System.Reflection;
using System.Net;
using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogInstallChoiceTests
{
    private static void Wait(Func<bool> predicate)
    {
        var until = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate() && until.Elapsed.TotalSeconds < 8) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Assert.True(predicate());
    }

    // Run the real install command and its owned modal, with only the public catalog network replaced.
    private static void Run(CatalogKind kind, Action<CatalogPage, Window, ImportFixture> exercise) => TestApp.Run(() =>
    {
        using var files = TestNetworkIsolation.Fake(req => req.RequestUri?.AbsolutePath.EndsWith("/project/synthetic/version") == true
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
              [{"id":"first","version_number":"A","game_versions":["1.21"],"loaders":["fabric"],"files":[{"filename":"A.jar","primary":true}]},
               {"id":"second","version_number":"B","game_versions":["1.20"],"loaders":["forge"],"files":[{"filename":"B.jar","primary":true}]}]
              """) } : new HttpResponseMessage(HttpStatusCode.NotFound));
        using var fixture = new ImportFixture();
        var oldOwner = Dlg.Owner;
        var context = SynchronizationContext.Current;
        var owner = new Window();
        var page = new CatalogPage(kind);
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Dlg.Owner = owner;
            owner.Content = page;
            owner.Show();
            var inst = (ComboBox)typeof(CatalogPage).GetField("_inst", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            inst.Items.Add(Instances.RootName());
            inst.SelectedIndex = 0;
            exercise(page, owner, fixture);
        }
        finally
        {
            foreach (var win in owner.OwnedWindows.ToArray()) win.Close();
            owner.Close();
            Dlg.Owner = oldOwner;
            SynchronizationContext.SetSynchronizationContext(context);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VersionPickerOnlyReturnsAVisibleMatchingFile(bool match) => Run(CatalogKind.Mod, (page, owner, _) =>
    {
        var item = new CatalogItem { Source = "Modrinth", Slug = "synthetic", Name = "Synthetic" };
        var extra = new Dictionary<string, object?> { ["source"] = item.Source, ["slug"] = item.Slug };
        var method = typeof(CatalogPage).GetMethod("PickVersionFileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = (Task<Dictionary<string, object?>?>)method.Invoke(page, new object[] { item, extra })!;
        Wait(() => owner.OwnedWindows.Count == 1);
        var picker = owner.OwnedWindows.Single();
        var boxes = picker.GetLogicalDescendants().OfType<ComboBox>().ToArray();
        Assert.Equal(2, boxes.Length);
        boxes[0].SelectedItem = match ? "1.20" : "1.21";
        boxes[1].SelectedItem = "forge";
        var selected = picker.GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault);
        Assert.Equal(match, selected.IsEnabled);
        if (selected.IsEnabled) selected.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else picker.Close();
        Wait(() => result.IsCompleted);
        if (match) Assert.Equal("B.jar", result.GetAwaiter().GetResult()!["filename"]);
        else Assert.Null(result.GetAwaiter().GetResult());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelingDataPackDestinationDoesNotQueueAnInstall(bool closeWindow) => Run(CatalogKind.Datapack, (page, owner, fixture) =>
    {
        ImportFixture.Write(fixture.Game, "saves/Synthetic/level.dat", "offline world fixture");
        string title = "synthetic-cancel-" + Guid.NewGuid().ToString("N");
        var method = typeof(CatalogPage).GetMethod("InstallAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var install = (Task)method.Invoke(page, new object[] { new CatalogItem { Name = title, Source = "Modrinth" } })!;
        Wait(() => owner.OwnedWindows.Count == 1);
        var picker = owner.OwnedWindows.Single();
        Assert.Contains(picker.GetLogicalDescendants().OfType<ComboBox>().Single().Items, v => Equals(v, "Synthetic"));
        if (closeWindow) picker.Close();
        else picker.GetLogicalDescendants().OfType<Button>().Single(b => b.IsCancel)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        Assert.DoesNotContain(TaskStore.Rows, row => row.Title.Contains(title, StringComparison.Ordinal));
    });
    [Fact]
    public void DatapackWorldPickerKeepsTheProfileChosenBeforeTheFileDialog() => Run(CatalogKind.Datapack, (page, owner, fixture) =>
    {
        ImportFixture.Write(fixture.Game, "saves/SharedOnly/level.dat", "shared world");
        ImportFixture.Write(fixture.Game, $"versions/{ImportFixture.Version}/saves/IsolatedOnly/level.dat", "isolated world");
        var target = SelectInstalledTarget(page, 1);
        var method = typeof(CatalogPage).GetMethod("InstallAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var install = (Task)method.Invoke(page, new object[] { new CatalogItem
        {
            Name = "Synthetic datapack target", Source = "Modrinth", Slug = "synthetic",
        } })!;
        Wait(() => owner.OwnedWindows.Count == 1);
        var files = owner.OwnedWindows.Single();
        target.SelectedIndex = 0;
        files.GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => owner.OwnedWindows.Any(w => w != files));
        var world = owner.OwnedWindows.Single();
        var choices = world.GetLogicalDescendants().OfType<ComboBox>().Single().Items;
        Assert.Contains("IsolatedOnly", choices);
        Assert.DoesNotContain("SharedOnly", choices);
        world.Close();
        Wait(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
    });

    private static ComboBox SelectInstalledTarget(CatalogPage page, int index)
    {
        page.ShellAttach(null);
        var mode = (ToggleButton)typeof(CatalogPage).GetField("_modeInstalled", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        mode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var target = (ComboBox)typeof(CatalogPage).GetField("_installedVer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        Wait(() => target.Items.Count == 2);
        target.SelectedIndex = index;
        Wait(() => target.SelectedIndex == index);
        return target;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DroppingAJarOnTheCatalogUsesItsDisplayedTarget(bool isolated) => Run(CatalogKind.Mod, (page, _, fixture) =>
    {
        string file = Path.Combine(fixture.Dir, "drop-fixture.jar");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
            writer.Write("""{"id":"testdrop","version":"1","name":"Test Drop"}""");
        string shared = Path.Combine(fixture.Game, "mods", Path.GetFileName(file));
        string selected = Path.Combine(fixture.Game, "versions", ImportFixture.Version, "mods", Path.GetFileName(file));
        SelectInstalledTarget(page, isolated ? 1 : 0);
        try
        {
            var storageFile = StoragePickerPathTests.Stub.Create<IStorageFile>(m => m.Name == "get_Path"
                ? new Uri(file) : throw new NotSupportedException(m.Name));
            var data = new DataObject();
            data.Set(DataFormats.Files, new IStorageItem[] { storageFile });
            var drop = new DragEventArgs(DragDrop.DropEvent, data, page, new Point(4, 4), KeyModifiers.None);
            page.RaiseEvent(drop);
            Assert.True(drop.Handled);
            Wait(() => File.Exists(shared) || File.Exists(selected));
            Assert.True(File.Exists(isolated ? selected : shared), "Dropped JAR must land in the displayed target.");
            Assert.False(File.Exists(isolated ? shared : selected), "A different target must stay untouched.");
        }
        finally { page.ShellDetach(); }
    });

    [Fact]
    public void RefreshKeepsProfileIdentityWhenANewProfileSortsBeforeIt() => Run(CatalogKind.Mod, (page, _, fixture) =>
    {
        var target = SelectInstalledTarget(page, 1);
        string? selected = target.SelectedItem as string;
        Assert.Contains(ImportFixture.Version, selected);
        try
        {
            ImportFixture.Write(fixture.Game, "versions/0-New/0-New.json", """{"id":"0-New","libraries":[]}""");
            page.ShellEvent(new ApiEvent { Event = "finished", Success = true });
            Wait(() => target.Items.Count == 3);
            Assert.Equal(selected, target.SelectedItem);
        }
        finally { page.ShellDetach(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CatalogWorldInstallerUsesTheSelectedSaveGroup(bool cancel) => Run(CatalogKind.World, (page, owner, fixture) =>
    {
        ImportFixture.Write(fixture.Game, "saves/Unrelated/level.dat", "existing shared world");
        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var entry = new StreamWriter(archive.CreateEntry("SampleWorld/level.dat").Open())) entry.Write("downloaded level");
            bytes = stream.ToArray();
        }
        using var net = TestNetworkIsolation.Fake(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/mods/727/files")) return new(HttpStatusCode.OK)
                { Content = new StringContent("""{"data":[{"id":17,"fileName":"sample-world.zip","gameVersions":["1.21.10"],"downloadUrl":"https://fixture.invalid/sample-world.zip"}]}""") };
            if (path.EndsWith("/sample-world.zip")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            return new(HttpStatusCode.NotFound);
        });
        string name = "world-choice-" + Guid.NewGuid().ToString("N");
        var install = (Task)typeof(CatalogPage).GetMethod("InstallAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, new object[] { new CatalogItem { Name = name, Source = "CurseForge", Id = System.Text.Json.JsonSerializer.SerializeToElement("727") } })!;
        Wait(() => owner.OwnedWindows.Count == 1);
        var first = owner.OwnedWindows.Single().GetLogicalDescendants().OfType<Button>().Single(b =>
            b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == I18nCore.Tr("安装最新")));
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => owner.OwnedWindows.Any(w => w.Title?.Contains("装进哪里", StringComparison.Ordinal) == true));
        var destination = owner.OwnedWindows.Single();
        var choice = destination.GetLogicalDescendants().OfType<ComboBox>().Single();
        Assert.Equal(2, choice.Items.Count);
        choice.SelectedIndex = 1;
        destination.GetLogicalDescendants().OfType<Button>().Single(b => cancel ? b.IsCancel : b.IsDefault)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        if (cancel)
            Assert.DoesNotContain(TaskStore.Rows, row => row.Title.Contains(name, StringComparison.Ordinal));
        else
        {
            Wait(() => TaskStore.Rows.Any(row => row.Title.Contains(name, StringComparison.Ordinal) && row.Finished));
            var task = TaskStore.Rows.Single(row => row.Title.Contains(name, StringComparison.Ordinal));
            try
            {
                Assert.True(task.Success, task.Status);
                string shared = Path.Combine(fixture.Game, "saves", "SampleWorld", "level.dat");
                Assert.False(File.Exists(shared), "Selected isolated save group was ignored.");
                Assert.Equal("downloaded level", File.ReadAllText(Path.Combine(fixture.Game, "versions", ImportFixture.Version, "saves", "SampleWorld", "level.dat")));
            }
            finally { TaskStore.Remove(task.Id); }
        }
        Assert.Equal("existing shared world", File.ReadAllText(Path.Combine(fixture.Game, "saves", "Unrelated", "level.dat")));
    });

}
