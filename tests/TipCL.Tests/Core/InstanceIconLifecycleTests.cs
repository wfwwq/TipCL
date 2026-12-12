using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using TipCL.Core.Plugins;
using TipCL.Extensions;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class InstanceIconLifecycleTests
{
    [Fact]
    public void HostChecksTheRealPackPinBeforeLiveActionsAndKeepsTheImageOnUninstall()
    {
        using var f = new ImportFixture();
        const string id = ExtensionPacks.InstanceIcons;
        var host = typeof(ExtensionPack).Assembly;
        string resource = host.GetManifestResourceNames()
            .Single(x => x.Replace('\\', '/') == $"TipCL.Extensions.{id}/manifest.json");
        using var source = host.GetManifestResourceStream(resource)!;
        var manifest = JsonNode.Parse(source)!.AsObject();
        manifest["target"] = ExtensionPack.Target;
        string archive = Path.Combine(f.Dir, "icons.tipclx");
        var extension = typeof(InstanceIconsFeature).Assembly;
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry("manifest.json").Open())
                JsonSerializer.Serialize(stream, manifest);
            zip.CreateEntryFromFile(extension.Location, extension.GetName().Name + ".dll");
        }

        using var doc = JsonDocument.Parse(manifest.ToJsonString());
        string pin = VerifiedPack.Hash(File.ReadAllBytes(archive));
        var pack = new ExtensionPack(doc.RootElement, new Dictionary<string, string> { [id] = pin });
        Assert.Contains(typeof(InstanceIconsFeature).FullName, pack.EntryPoints);
        Assert.Equal(extension.GetName().Name, pack.AssemblyName);
        var dirs = new PluginDirs(f.Dir);
        var store = new ExtensionPackStore(dirs, [pack]);
        var transitions = new List<bool>();
        using var hook = store.RegisterRefresh(id, () => transitions.Add(store.Active(id) != null));
        store.Install(archive, id);
        Assert.False(store.CanRefresh(id));
        store.SetEnabled(id, true);
        Assert.True(store.CanRefresh(id));
        Assert.False(store.Status(id).RestartRequired);
        var icon = InstanceIconTests.Store(InstanceIconTests.Add(f, "icons"));
        var pixels = InstanceIconImage.Import(InstanceIconTests.Raster(f));
        icon.Write(pixels);
        store.Refresh(id);
        Assert.True(new ExtensionPackStore(dirs, [pack]).Status(id).Active);
        store.SetEnabled(id, false);
        Assert.False(store.Status(id).Active);
        Assert.True(store.Status(id).HasSavedData);
        Assert.Equal(pixels, icon.Read());
        store.SetEnabled(id, true);
        File.AppendAllText(Path.Combine(store.DirectoryPath, id + ".tipclx"), "changed");
        Assert.Throws<InvalidDataException>(() => store.Refresh(id));
        Assert.Equal(new[] { true, true, false, true }, transitions);
        store.Uninstall(id);
        Assert.False(store.Status(id).Installed);
        Assert.False(store.Status(id).Active);
        Assert.False(transitions.Last());
        Assert.Equal(pixels, icon.Read());
    }
}
