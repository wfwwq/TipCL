using System.Reflection;
using System.Net;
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
}
