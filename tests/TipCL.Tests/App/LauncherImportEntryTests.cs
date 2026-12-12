using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class LauncherImportEntryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LibraryOpensDiscoveryAndRequiresTrustBeforeAttachingOrCopying(bool copy) => TestApp.RunAsync(async () =>
    {
        using var f = new ImportFixture();
        f.Pcl();
        string? previous = Environment.GetEnvironmentVariable("HMCL_HOME");
        var oldOwner = Dlg.Owner;
        var page = new LibraryPage();
        var owner = new Window { Width = 1000, Height = 810, Content = page };
        try
        {
            Environment.SetEnvironmentVariable("HMCL_HOME", f.Source);
            Dlg.Owner = owner;
            owner.Show();
            Click(Find<Button>(owner, "OpenLauncherImport"));
            await Wait(() => owner.OwnedWindows.Count == 1);
            var panel = Assert.Single(owner.OwnedWindows);
            var filter = Find<TextBox>(panel, "LauncherFilter");
            await Wait(() => filter.IsEnabled);
            filter.Text = ImportFixture.Selected;
            var sources = Find<ListBox>(panel, "LauncherSources");
            await Wait(() => sources.Items.Count == 1);
            var import = Find<Button>(panel, "LauncherImport");
            Assert.False(import.IsEnabled);
            Assert.Empty(ExternalInstances.Names());
            Find<CheckBox>(panel, "LauncherTrust").IsChecked = true;
            if (copy)
            {
                Click(Find<Button>(panel, "LauncherCopy"));
                Click(Find<Button>(panel, "LauncherSelectAll"));
                Assert.False(import.IsEnabled); // Fabric -> vanilla requires an explicit mismatch decision.
                Find<CheckBox>(panel, "LauncherCompatibility").IsChecked = true;
            }
            await Wait(() => import.IsEnabled);
            Click(import);
            await Wait(() => filter.IsEnabled);
            if (copy)
            {
                Assert.Empty(ExternalInstances.Names());
                string game = VersionSettings.GameDir(new Instance(), ImportFixture.Version);
                Assert.Equal("inert mod", File.ReadAllText(Path.Combine(game, "mods/demo.jar")));
                Assert.True(File.Exists(Path.Combine(game, "mods/off.jar.disabled")));
                Assert.False(Directory.Exists(Path.Combine(game, "saves")));
            }
            else
            {
                string name = Assert.Single(ExternalInstances.Names());
                Assert.Equal(f.Isolated, new Instance(name).GameDataPath);
            }
            Assert.Equal("", Config.CONFIG.Get("default_instance"));
            Assert.False(File.Exists(Path.Combine(f.Source, ".instance.json")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HMCL_HOME", previous);
            Close(owner, oldOwner);
        }
    });

    [Fact]
    public Task BedrockDropCopiesOnlyToTheSelectedBedrockFolder() => TestApp.RunAsync(async () =>
    {
        using var f = new ImportFixture();
        var oldOwner = Dlg.Owner;
        var owner = new Window { Width = 900, Height = 680, Content = new Border() };
        try
        {
            Dlg.Owner = owner;
            owner.Show();
            Task drop = FileDrop.HandleAsync(owner, [f.Bedrock(true)]);
            await Wait(() => owner.OwnedWindows.Count == 1);
            var panel = Assert.Single(owner.OwnedWindows);
            var mode = Find<ComboBox>(panel, "BedrockMode");
            await Wait(() => mode.IsEnabled);
            mode.SelectedIndex = 1;
            var go = Find<Button>(panel, "BedrockImport");
            Assert.False(go.IsEnabled);
            mode.SelectedIndex = 0;
            string path = Path.Combine(f.Dir, "minecraftWorlds");
            Find<TextBox>(panel, "BedrockDestination").Text = path;
            await Wait(() => go.IsEnabled);
            Click(go);
            await Wait(() => mode.IsEnabled);
            Assert.True(File.Exists(Path.Combine(path, "Test World/db/000001.ldb")), Find<TextBlock>(panel, "BedrockStatus").Text);
            Assert.False(Directory.Exists(Path.Combine(f.Game, "saves")));
            panel.Close();
            await Wait(() => drop.IsCompleted);
            await drop;
        }
        finally { Close(owner, oldOwner); }
    });

    // Explicitly opt in with the published SHA-pinned JAR and the corresponding
    // upstream integration world. Never downloads a fixture or launches Minecraft.
    private sealed class LocalChunkerFact : FactAttribute
    {
        public LocalChunkerFact()
        {
            if (Environment.GetEnvironmentVariable("TIPCL_CHUNKER_TEST_JAR") == null &&
                Environment.GetEnvironmentVariable("TIPCL_CHUNKER_TEST_WORLD") == null)
                Skip = "Requires the pinned local Chunker CLI and upstream BEDROCK_R20_80.zip";
        }
    }

    [LocalChunkerFact]
    public Task PinnedWorkerConvertsViaDropAndChecksEveryJavaChunk() => TestApp.RunAsync(async () =>
    {
        using var f = new ImportFixture();
        string jar = Environment.GetEnvironmentVariable("TIPCL_CHUNKER_TEST_JAR")!;
        string world = Environment.GetEnvironmentVariable("TIPCL_CHUNKER_TEST_WORLD")!;
        const string fixtureHash = "7EA33BE4CE3881C6256A379D48D1C4F6B575D645C46E861F0EA5BA73DD8ACEA3";
        Assert.Equal(fixtureHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(world))));
        Assert.Equal(BedrockConversion.EngineSha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(jar))).ToLowerInvariant());
        string install = Path.Combine(f.Dir, "tools", "bedrock-converter");
        Directory.CreateDirectory(install);
        File.Copy(jar, Path.Combine(install, BedrockConversion.EngineName));
        Assert.Equal("", BedrockConversion.CheckEngine());
        string source = Path.Combine(f.Dir, "World.mcworld");
        File.Copy(world, source);
        string saves = Path.Combine(VersionSettings.GameDir(new Instance(), ImportFixture.Version), "saves");
        ImportFixture.Write(saves, "Chunker Testing NEW (Java)/level.dat", "keep");
        var oldOwner = Dlg.Owner;
        var owner = new Window { Width = 900, Height = 680, Content = new Border() };
        try
        {
            Dlg.Owner = owner;
            owner.Show();
            Task drop = FileDrop.HandleAsync(owner, [source]);
            await Wait(() => owner.OwnedWindows.Count == 1);
            var panel = Assert.Single(owner.OwnedWindows);
            var mode = Find<ComboBox>(panel, "BedrockMode");
            await Wait(() => mode.IsEnabled);
            mode.SelectedIndex = 1;
            var go = Find<Button>(panel, "BedrockImport");
            var status = Find<TextBlock>(panel, "BedrockStatus");
            Assert.False(go.IsEnabled);
            Assert.Single(Find<ComboBox>(panel, "BedrockJavaTarget").Items);
            Find<CheckBox>(panel, "BedrockConfirm").IsChecked = true;
            Assert.True(go.IsEnabled, status.Text);
            Click(go);
            await Wait(() => mode.IsEnabled, 180);
            Assert.Equal(fixtureHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(saves, "Chunker Testing NEW (Java)/level.dat")));
            Assert.Empty(Directory.EnumerateDirectories(saves, ".tipcl-convert-*"));
            var reports = Directory.GetFiles(saves, "tipcl-conversion-report.json", SearchOption.AllDirectories);
            Assert.True(reports.Length == 1, status.Text);
            using var doc = JsonDocument.Parse(File.ReadAllBytes(reports[0]));
            var result = doc.RootElement;
            Assert.Equal(4556, result.GetProperty("dataVersion").GetInt32());
            Assert.Equal(5, result.GetProperty("localInventorySlots").GetInt32());
            foreach (var dimension in new[] { "overworld", "nether", "end" })
                Assert.True(result.GetProperty("dimensions").GetProperty(dimension).GetInt32() > 0);
            Assert.True(result.GetProperty("warnings").GetProperty("entity").GetInt32() > 0);
            Assert.True(result.GetProperty("warnings").GetProperty("block").GetInt32() > 0);
            panel.Close();
            await Wait(() => drop.IsCompleted);
            await drop;
        }
        finally { Close(owner, oldOwner); }
    });

    private static void Close(Window owner, Window? previous)
    {
        foreach (var window in owner.OwnedWindows.ToList()) window.Close();
        owner.Close();
        Dlg.Owner = previous;
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);

    private static async Task Wait(Func<bool> ready, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!ready() && DateTime.UtcNow < deadline)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
        Assert.True(ready());
    }
}
