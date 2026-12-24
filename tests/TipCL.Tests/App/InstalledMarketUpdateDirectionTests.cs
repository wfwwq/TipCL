using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class InstalledMarketUpdateDirectionTests
{
    private sealed class PackHandler(byte[] bytes, Action? onFirstRead) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            if (req.RequestUri?.Host != "packages.example.invalid")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Interlocked.Increment(ref Calls) == 1) onFirstRead?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    [Theory]
    [InlineData("1.0.0", false, false)]
    [InlineData("2.0.0", false, false)]
    [InlineData("3.0.0", true, false)]
    [InlineData("3.0.0", true, true)]
    public Task UpdateOnlyRequestsANewerCatalogVersion(string version, bool update, bool changesWhileDownloading) => TestApp.RunAsync(async () =>
    {
        var host = Runtime.Host;
        string id = "market-direction-" + Guid.NewGuid().ToString("N");
        var temp = Directory.CreateTempSubdirectory("tipcl-update-direction-");
        var previousUrls = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        var previousHook = HttpHandlerHook.Wrap;
        var previousOwner = Dlg.Owner;
        var owner = new Window();
        var rows = new List<TaskRow>();
        void Added(TaskRow row) { if (row.Title == I18nCore.Tr("下载并解析扩展依赖") || row.Title == I18nCore.Tr("安装扩展及依赖")) rows.Add(row); }
        string Manifest(string v) => "{\"id\":\"" + id + "\",\"version\":\"" + v + "\",\"runtime\":\"node\",\"main\":\"main.js\"}";
        try
        {
            string local = Directory.CreateDirectory(Path.Combine(temp.FullName,"local")).FullName;
            File.WriteAllText(Path.Combine(local, PluginManifest.FileName), Manifest("2.0.0"));
            File.WriteAllText(Path.Combine(local, "main.js"), "// version 2.0.0");
            var mgr = host.Management();
            using (var p = mgr.PrepareLocal(local)) mgr.Execute(p);
            host.StateStore.Update(id, rec => rec.Source = "market");
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen:true))
            {
                void Add(string path, string data) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(data); }
                Add(PluginManifest.FileName, Manifest(version)); Add("main.js", "// version " + version);
            }
            byte[] bytes = stream.ToArray();
            var fake = new PackHandler(bytes, changesWhileDownloading ? () =>
            {
                File.WriteAllText(Path.Combine(local, PluginManifest.FileName), Manifest("4.0.0"));
                using var replacement = mgr.PrepareLocal(local);
                mgr.Execute(replacement);
            } : null);
            HttpHandlerHook.Wrap = (_, _) => fake;
            Net.ResetClients();
            var entry = PyDict.Of("id",id,"version",version,"verified",true,"download",
                PyDict.Of("url","https://packages.example.invalid/pack.zip","sha256",Convert.ToHexString(SHA256.HashData(bytes))));
            string index = Path.Combine(temp.FullName,"index.json");
            File.WriteAllText(index, PyJson.Dumps(PyDict.Of("schema",1,"plugins",new List<object>{entry})));
            Config.CONFIG.Set(PluginMarket.SettingIndexes,new List<object>{index});
            var page = new PluginsPage();
            owner.Content=page; owner.Show(); Dlg.Owner=owner; TaskStore.Added+=Added;
            var task = page.UpdateFromMarketAsync(new PluginInfo { Id=id, Version="2.0.0", Source="market" });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (!task.IsCompleted && !owner.OwnedWindows.Any()) await Task.Delay(20, timeout.Token);
            if (!task.IsCompleted)
            {
                var dialog = Assert.Single(owner.OwnedWindows);
                var accept = Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b=>b.IsDefault);
                accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await task.WaitAsync(timeout.Token);
            Assert.Equal(changesWhileDownloading ? "4.0.0" : update ? version : "2.0.0", new PluginStateStore(host.Dirs.StateFile).Get(id).Version);
            Assert.Equal(update, fake.Calls > 0);
        }
        finally
        {
            TaskStore.Added -= Added; foreach(var row in rows) if(row.Finished) TaskStore.Remove(row.Id);
            Dlg.Owner=previousOwner; owner.Close();
            if (previousUrls==null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes,previousUrls);
            HttpHandlerHook.Wrap=previousHook; Net.ResetClients();
            if(host.StateStore.Get(id)!=null) host.Uninstall(id,true);
            temp.Delete(true);
        }
    });
}
