using System.Reflection;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ServerAddressRoundTripTests
{
    [Theory]
    [InlineData("2001:db8::42", 25570, "[2001:db8::42]:25570")]
    [InlineData("example.test", 25570, "example.test:25570")]
    public async Task ServerSettingsRoundTripGameFileTextAndDescription(string host, int port, string formatted)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-server-roundtrip-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            var api = new InProcessApi();
            await api.CallAsync<object>("add_server", new { ip = host, port, name = "Fixture", description = "local note" });
            string gameFile = Path.Combine(Instances.RootDir(), Servers.GAME_FILE);
            var saved = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(gameFile)));
            Assert.Equal(formatted, saved.Get("ip"));
            var settings = Assert.IsType<PyDict>(Assert.Single((await api.CallAsync<List<object>>("list_servers"))!));
            Assert.Equal(host, settings.Get("ip"));
            Assert.Equal((long)port, settings.Get("port"));
            Assert.Equal("local note", settings.Get("description"));
            string text = (await api.CallAsync<string>("export_servers"))!;
            Assert.Contains("Fixture\t" + formatted, text);
            Assert.Equal(0L, await api.CallAsync<long>("import_servers", new { text }));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }

    [Theory]
    [InlineData("2001:db8::42", 25565)]
    [InlineData("[2001:db8::42]:25570", 25570)]
    public async Task TextImportPreservesIpv6HostAndPort(string address, int port)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-server-import-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var api = new InProcessApi();
            Assert.Equal(1L, await api.CallAsync<long>("import_servers", new { text = "Example\t" + address }));
            var settings = Assert.IsType<PyDict>(Assert.Single((await api.CallAsync<List<object>>("list_servers"))!));
            Assert.Equal("2001:db8::42", settings.Get("ip"));
            Assert.Equal((long)port, settings.Get("port"));
            Assert.Equal(0L, await api.CallAsync<long>("import_servers", new { text = "Example\t" + address }));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }

    [Theory]
    [InlineData("2001:db8::42", "2001:db8::42", "25565")]
    [InlineData("[2001:db8::42]:25570", "2001:db8::42", "25570")]
    [InlineData("[2001:db8::42]", "2001:db8::42", "25565")]
    [InlineData("2001:db8:1::", "2001:db8:1::", "25565")]
    [InlineData("192.0.2.17:25570", "192.0.2.17", "25570")]
    [InlineData("example.test", "example.test", "25565")]
    [InlineData("example.test:25570", "example.test", "25570")]
    public void LaunchPopupDirectConnectKeepsTheHostWhole(string input, string host, string port) => TestApp.Run(() =>
    {
        var page = new LaunchPage();
        var window = new Window { Content = page };
        try
        {
            window.Show();
            var popup = page.OpenConfigPopupForProbe();
            var field = Assert.IsType<TextBox>(page.ConfigProbeControls().Single(c => c.Label == "直连 TextBox").Control);
            field.Text = input;
            var args = (string[])typeof(LaunchPage).GetMethod("ExtraArgs", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
            Assert.Equal(new[] { "--server", host, "--port", port }, args);
            popup.IsOpen = false;
        }
        finally { window.Close(); }
    });
}
