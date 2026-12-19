using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public sealed class ExistingFolderImportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("tipcl-folder-test-").FullName;
    private readonly string previousRoot = Utils.ROOT;

    public ExistingFolderImportTests() => Utils.SetRoot(root);

    public void Dispose()
    {
        Utils.SetRoot(previousRoot);
        Directory.Delete(root, true);
    }

    private string Source()
    {
        string src = Path.Combine(root, "source");
        Directory.CreateDirectory(Path.Combine(src, "versions", "demo"));
        File.WriteAllText(Path.Combine(src, "versions", "demo", "demo.json"), """{"id":"demo","libraries":[]}""");
        Directory.CreateDirectory(Path.Combine(src, "assets", "indexes"));
        File.WriteAllText(Path.Combine(src, "assets", "indexes", "5.json"), "{\"objects\":{}}");
        return src;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FolderImportPublishesOnlyAfterCancellationCheck(bool share, bool cancel)
    {
        Config.CONFIG.Set("shared_assets", share);
        Config.CONFIG.Set("shared_libraries", share);
        string src = Source();
        var original = Instances.CreateUniqueInstance("original");
        Config.CONFIG.Set("default_instance", original.name);
        string sourceJson = Path.Combine(src, "versions", "demo", "demo.json");
        File.WriteAllText(sourceJson, """{"id":"demo","libraries":[{"name":"group:lib:1","downloads":{"artifact":{"path":"group/lib/1/lib-1.jar"}}}]}""");
        string lib = Path.Combine(src, "libraries", "group", "lib", "1", "lib-1.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(lib)!);
        File.WriteAllText(lib, "inert library");
        var before = File.ReadAllBytes(sourceJson);
        string target = Path.Combine(Instances.RootDir(), "imported");
        string cache = Path.Combine(Config.CONFIG.AssetsDir(target), "indexes", "5.json");
        using var cts = new System.Threading.CancellationTokenSource();
        bool staged = false;
        int Run() => ExistingFolderImport.Install(src, "imported", cts.Token, () =>
        {
            Assert.False(Directory.Exists(target));
            Assert.False(File.Exists(cache));
            Assert.DoesNotContain("imported", Instances.ListInstances());
            Assert.Equal(original.name, Config.CONFIG.Get("default_instance"));
            staged = true;
            if (cancel) cts.Cancel();
        });
        if (cancel)
        {
            Assert.Throws<OperationCanceledException>(() => Run());
            Assert.False(Directory.Exists(target));
            Assert.False(File.Exists(cache));
        }
        else
        {
            Assert.Equal(1, Run());
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(target, "versions", "demo", "demo.json")));
            Assert.Equal("{\"objects\":{}}", File.ReadAllText(cache));
            var instance = new Instance("imported");
            Assert.Equal("inert library", File.ReadAllText(Path.Combine(instance.LibrariesDir(), "group", "lib", "1", "lib-1.jar")));
            Assert.Equal(Path.GetFullPath(Config.CONFIG.AssetsDir(target)), Path.GetFullPath(instance.AssetsDir()));
        }
        Assert.True(staged);
        Assert.Equal(before, File.ReadAllBytes(sourceJson));
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir(), ".tipcl-folder-*"));
    }

    [Fact]
    public void FolderImportDoesNotReplaceAConflictingSharedAsset()
    {
        Config.CONFIG.Set("shared_assets", true);
        string src = Source();
        string target = Path.Combine(Instances.RootDir(), "imported");
        string cache = Path.Combine(Config.CONFIG.AssetsDir(target), "indexes", "5.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache, "existing");
        Assert.Throws<IOException>(() => ExistingFolderImport.Install(src, "imported", default));
        Assert.Equal("existing", File.ReadAllText(cache));
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir(), ".tipcl-folder-*"));
    }

}
