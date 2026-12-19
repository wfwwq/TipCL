using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

/// <summary>
/// M4-H P1 内容目录回归(下载页六分段 CatalogPage):
///   1) 六个分段的类别元数据与 IApi 契约名锁定(此前六个分段全是占位);
///   2) 「已装内容」链路(列 / 启停 / 删除)与收藏、导出往返走通真实文件系统;
///   3) DownloadPage 的分段宿主真的把 CatalogPage 挂进内容区(不再是占位空态)。
/// 走网络的方法(search_*)不在这里断言形状,只锁「不再落 NotImplementedException」的存在性由
/// IApi 契约测试覆盖(离线环境下不发起真实搜索)。
/// </summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class CatalogApiTests : IDisposable
{
    private readonly IApi _api = InProcessApi.Instance;
    private readonly string _inst = "ca-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    public CatalogApiTests()
    {
        TestApp.Run(() => _api.CallAsync<object>("create_instance", new { name = _inst }).GetAwaiter().GetResult());
    }

    public void Dispose()
    {
        TestApp.Run(() =>
        {
            try { _api.CallAsync<object>("delete_instance", new { name = _inst }).GetAwaiter().GetResult(); }
            catch (Exception) { }
        });
    }

    private string Dir(string sub)
    {
        string path = Path.Combine(Instances.GetInstancePath(_inst), sub);
        Directory.CreateDirectory(path);
        return path;
    }

    // ───────────────────────────── 类别元数据 ─────────────────────────────

    /// <summary>六个分段(不含原版)的类别键与契约方法名必须与 Windows 版 CatalogKind 一致。</summary>
    [Fact]
    public void CatalogKinds_SixSegments_MapToWindowsContracts()
    {
        var kinds = CatalogKind.All;
        Assert.Equal(6, kinds.Length);
        Assert.Equal(new[] { "mod", "modpack", "datapack", "resourcepack", "shader", "world" },
            kinds.Select(k => k.Key).ToArray());
        Assert.Equal(new[] { "search_mods", "search_modpacks", "search_datapacks", "search_resourcepacks", "search_shaders", "search_worlds" },
            kinds.Select(k => k.SearchMethod).ToArray());
        Assert.Equal(new[] { "install_mod", "install_modpack", "install_datapack", "install_resourcepack", "install_shader", "install_world" },
            kinds.Select(k => k.InstallMethod).ToArray());
        // 标题中文与 Windows 版一致
        Assert.Equal("Mod", kinds[0].Title);
        Assert.Equal("整合包", kinds[1].Title);
        Assert.Equal("数据包", kinds[2].Title);
        Assert.Equal("资源包", kinds[3].Title);
        Assert.Equal("光影包", kinds[4].Title);
        Assert.Equal("世界", kinds[5].Title);
        // 只有 Mod 走侧载检查更新;世界没有「已安装」列表(装好即出现在存档里)
        Assert.Equal("get_installed_mods", CatalogKind.Mod.InstalledMethod);
        Assert.Equal("", CatalogKind.World.InstalledMethod);
    }

    /// <summary>六种类别都必须能构建出带内容的页面(控件构造在无头 UI 线程上)。</summary>
    [Fact]
    public void CatalogPage_Constructs_ForEveryKind() => TestApp.Run(() =>
    {
        foreach (var kind in CatalogKind.All)
        {
            var page = new CatalogPage(kind);
            Assert.Equal("catalog-" + kind.Key, page.PageId);
            Assert.Equal(kind.Title, page.PageTitle);
            Assert.NotNull(page.Content);
        }
    });

    /// <summary>
    /// 下载页分段宿主:第 1~6 段必须挂上对应的 CatalogPage(而不是占位空态),第 0 段回到原版列表。
    /// 用反射调私有 ShowSeg 避免走真实网络搜索(页面构造只在挂载时才拉数据)。
    /// </summary>
    [Fact]
    public void DownloadPage_Segments_HostCatalogPages() => TestApp.Run(() =>
    {
        var page = new DownloadPage();
        var showSeg = typeof(DownloadPage).GetMethod("ShowSeg", BindingFlags.NonPublic | BindingFlags.Instance);
        var kindsField = typeof(DownloadPage).GetField("Kinds", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(showSeg);
        Assert.NotNull(kindsField);

        var kinds = (CatalogKind?[])kindsField!.GetValue(null)!;
        Assert.Equal(7, kinds.Length);
        Assert.Null(kinds[0]); // 原版分段不是目录页
        Assert.Equal(CatalogKind.All.Select(k => k.Key), kinds.Skip(1).Select(k => k!.Key));

        // 只切到第 1 段并立刻切回,锁「宿主真的换了内容」(一进一退,避免留下在途搜索)
        showSeg!.Invoke(page, new object[] { 1 });
        var host = (ContentControl)typeof(DownloadPage)
            .GetField("_host", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(page)!;
        Assert.IsType<CatalogPage>(host.Content);
        Assert.Equal("catalog-mod", ((CatalogPage)host.Content!).PageId);

        showSeg.Invoke(page, new object[] { 0 });
        Assert.IsNotType<CatalogPage>(host.Content);
    });

    // ───────────────────────────── 已装内容 ─────────────────────────────

    [Fact]
    public void InstalledMods_ListToggleDelete_RoundTrip() => TestApp.RunAsync(async () =>
    {
        string mods = Dir("mods");
        File.WriteAllText(Path.Combine(mods, "demo.jar"), "x");

        var entries = await _api.CallAsync<List<object>>("get_installed_mod_entries", new { instance = _inst, version = "" });
        Assert.NotNull(entries);
        Assert.Contains(entries!, e => Py.S(Py.D(e).Get("filename")) == "demo.jar" && Py.Truthy(Py.D(e).Get("enabled")));

        // 禁用 = 改名为 *.disabled(Core 语义),行里显示的文件名随之变化
        var off = await _api.CallAsync<PyDict>("disable_mod", new { instance = _inst, filename = "demo.jar", version = "" });
        string disabled = Py.S(off!.Get("file"));
        Assert.Equal("demo.jar.disabled", disabled);
        var entries2 = await _api.CallAsync<List<object>>("get_installed_mod_entries", new { instance = _inst, version = "" });
        Assert.Contains(entries2!, e => Py.S(Py.D(e).Get("filename")) == disabled && !Py.Truthy(Py.D(e).Get("enabled")));
        var enabledOnly = await _api.CallAsync<List<object>>("get_installed_mods", new { instance = _inst, version = "" });
        Assert.DoesNotContain("demo.jar", enabledOnly!.Select(Py.S));
        Assert.DoesNotContain(disabled, enabledOnly!.Select(Py.S));

        await _api.CallAsync<PyDict>("enable_mod", new { instance = _inst, filename = disabled, version = "" });
        enabledOnly = await _api.CallAsync<List<object>>("get_installed_mods", new { instance = _inst, version = "" });
        Assert.Contains("demo.jar", enabledOnly!.Select(Py.S));

        // 「已装于版本」下拉的数据源:至少要有实例共享目录一项
        var targets = await _api.CallAsync<List<object>>("get_mods_targets", new { instance = _inst });
        Assert.NotNull(targets);
        Assert.Contains(targets!, t => Py.S(Py.D(t).Get("value")) == "");

        await _api.CallAsync<PyDict>("delete_mod", new { instance = _inst, filename = "demo.jar", version = "" });
        Assert.False(File.Exists(Path.Combine(mods, "demo.jar")));
    });

    private string IsolatedDir(string sub, string version = "V")
    {
        string root = Dir(Path.Combine("versions", version));
        File.WriteAllText(Path.Combine(root, version + ".json"), "{}");
        File.WriteAllText(Path.Combine(root, "tipcl.json"), "{\"isolation\":\"all\"}");
        return Dir(Path.Combine("versions", version, sub));
    }

    [Fact]
    public Task ExplicitSharedListingPreservesAutomaticAndVersionedCallers() => TestApp.RunAsync(async () =>
    {
        File.WriteAllText(Path.Combine(Dir("mods"), "shared.jar"), "shared");
        File.WriteAllText(Path.Combine(IsolatedDir("mods"), "isolated.jar"), "isolated");
        async Task<string> Only(object args)
        {
            var entries = await _api.CallAsync<List<ModEntry>>("get_installed_mod_entries", args);
            return Assert.Single(entries!).Filename;
        }

        Assert.Equal("shared.jar", await Only(new { instance = _inst, version = "", shared = true }));
        Assert.Equal("isolated.jar", await Only(new { instance = _inst }));
        Assert.Equal("isolated.jar", await Only(new { instance = _inst, version = "" }));
        Assert.Equal("isolated.jar", await Only(new { instance = _inst, version = "V", shared = true }));
        await Assert.ThrowsAsync<PathEscapeError>(() => Only(new { instance = _inst, version = "../V", shared = true }));
    });

    [Theory]
    [InlineData("mod", "mods", "same.jar", true)]
    [InlineData("mod", "mods", "same.jar.disabled", true)]
    [InlineData("mod", "mods", "same.jar", false)]
    [InlineData("datapack", "datapacks", "same.zip", true)]
    [InlineData("resourcepack", "resourcepacks", "same.zip", true)]
    [InlineData("shader", "shaderpacks", "same.zip", true)]
    public Task InstalledRowDeletesOnlyItsListedScope(string kind, string folder, string file, bool isolated)
        => TestApp.RunAsync(async () =>
    {
        string shared = Path.Combine(Dir(folder), file);
        string local = Path.Combine(IsolatedDir(folder), file);
        File.WriteAllText(shared, "shared");
        File.WriteAllText(local, "local");
        string target = isolated ? local : shared;
        string other = isolated ? shared : local;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(other)!, "other-" + file), "other");

        var page = new CatalogPage(CatalogKind.All.Single(k => k.Key == kind));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        T Field<T>(string name) => (T)typeof(CatalogPage).GetField(name, flags)!.GetValue(page)!;
        var sync = typeof(CatalogPage).GetField("_sync", flags)!;
        var instance = Field<ComboBox>("_inst");
        var versions = Field<ComboBox>("_installedVer");
        var load = typeof(CatalogPage).GetMethod("LoadInstalledAsync", flags)!;
        sync.SetValue(page, true);
        instance.Items.Add(_inst);
        instance.SelectedIndex = 0;
        await (Task)load.Invoke(page, null)!;
        versions.SelectedIndex = isolated ? 1 : 0;
        IsolatedDir(folder, "A"); // 新版本排在 V 前面，刷新不能把旧下标当作版本。
        await (Task)load.Invoke(page, null)!;
        var row = Assert.Single(Field<StackPanel>("_results").Children);
        Assert.True(Field<Button>("_exportAll").IsVisible);
        var snapshot = Field<(string Instance, string Version, List<string> Names)>("_exports");
        Assert.Equal((_inst, isolated ? "V" : ""), (snapshot.Instance, snapshot.Version));
        Assert.Equal(file, Assert.Single(snapshot.Names));
        Assert.Contains(row.GetLogicalDescendants().OfType<Button>(), b =>
            Avalonia.Automation.AutomationProperties.GetName(b) == I18nCore.Tr("导出"));
        var delete = Assert.Single(row.GetLogicalDescendants().OfType<Button>(),
            b => b.Content is TextBlock t && t.Text == I18nCore.Tr("删除"));

        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            owner.Show();
            Dlg.Owner = owner;
            // 模拟旧行还在、实例已切换；确认框未关闭时再切版本。
            sync.SetValue(page, true);
            instance.Items.Add(_inst + "-other");
            instance.SelectedIndex = 1;
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(owner.OwnedWindows);
            versions.SelectedIndex = isolated ? 0 : 1;
            var accept = Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => b.IsDefault);
            accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (File.Exists(target) && File.Exists(other)) await Task.Delay(10, timeout.Token);
            Assert.False(File.Exists(target));
            Assert.Equal(isolated ? "shared" : "local", File.ReadAllText(other));
            instance.SelectedIndex = 0;
            versions.SelectedIndex = isolated ? 2 : 0;
            await (Task)load.Invoke(page, null)!;
            Assert.False(Field<Button>("_exportAll").IsVisible);
            Assert.Null(Field<object?>("_exports"));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previous;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectDetailsDialogUsesOnlySelectedSectionsOfTheExistingRow(bool alternate)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-project-detail-");
        const string id = "stable-files";
        const string summary = "Already loaded summary";
        const string author = "Existing author";
        const string tags = "Installed category";
        string profile = Path.Combine(home.FullName, "composition.json");
        var registry = new TipCL.Core.Plugins.CompositionHost(profile);
        try
        {
            await TipCL.Tests.Core.ReviewedPlan.WithManager(registry, home.FullName, async manager =>
            {
                if (alternate)
                    TipCL.Tests.Core.ReviewedPlan.Install(manager, registry, id, TipCL.Core.Plugins.CatalogFilesPlan.Capability,
                        TipCL.Tests.Core.ReviewedPlan.Package(home.FullName, id));
                int requests = 0;
                await TestApp.RunAsync(async () =>
                {
                    using var scope = TipCL.Core.Plugins.CompositionHost.UseForTests(registry);
                    using var offline = TestNetworkIsolation.Fake(_ =>
                    {
                        System.Threading.Interlocked.Increment(ref requests);
                        return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
                    });
                    var owner = new Window();
                    var previous = Dlg.Owner;
                    try
                    {
                        owner.Show();
                        Dlg.Owner = owner;
                        var item = new CatalogItem { Name = "Sample", Description = summary, Author = author,
                            Tags = new() { tags }, Updated = "2026-01-01" };
                        string text = await Inspect(item);
                        Assert.Contains(summary, text);
                        Assert.Contains(tags, text);
                        Assert.Equal(!alternate, text.Contains(author, StringComparison.Ordinal));
                        Assert.Equal(!alternate, text.IndexOf(summary, StringComparison.Ordinal) < text.IndexOf(tags, StringComparison.Ordinal));
                        Assert.Equal(summary, item.Description);
                        Assert.Equal(author, item.Author);
                        Assert.Equal(tags, Assert.Single(item.Tags));
                        Assert.Equal(I18nCore.Tr("暂无内容"), await Inspect(new CatalogItem { Name = "Unavailable metadata" }));
                    }
                    finally
                    {
                        owner.Close();
                        Dlg.Owner = previous;
                    }

                    async Task<string> Inspect(CatalogItem item)
                    {
                        var task = CatalogPage.ShowProjectDetailsAsync(item);
                        var dialog = Assert.Single(owner.OwnedWindows);
                        string text = dialog.GetLogicalDescendants().OfType<TextBlock>()
                            .Select(element => element.Text ?? "").Single(value => value.Contains(summary, StringComparison.Ordinal) ||
                                value == I18nCore.Tr("暂无内容"));
                        Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), button => button.IsDefault)
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await task.WaitAsync(TimeSpan.FromSeconds(5));
                        return text;
                    }
                });
                Assert.Equal(0, requests);
            });
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task FavoritesViewRefreshesOnlyItsCurrentApprovedProjection()
    {
        var oldFailureHook = TipCL.Core.Plugins.PluginHooks.OnFailure;
        var home = Directory.CreateTempSubdirectory("tipcl-favorites-live-");
        string previousRoot = Utils.ROOT;
        string profile = Path.Combine(home.FullName, "composition.json");
        var registry = new TipCL.Core.Plugins.CompositionHost(profile);
        const string capability = TipCL.Core.Plugins.CatalogFavoritesPlan.Capability;
        const string plugin = "sorted-favorites";
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            using var defaults = new TipCL.Core.Plugins.DefaultServiceBundle(registry);
            using var plugins = new TipCL.Core.Plugins.PluginHost(new TipCL.Core.Plugins.PluginDirs(home.FullName));
            using var scope = TipCL.Core.Plugins.CompositionHost.UseForTests(registry);
            await TestApp.RunAsync(async () =>
            {
                using var viewScope = TipCL.Core.Plugins.CompositionHost.UseForTests(registry);
                var reader = new FavoriteReadGate(_api, registry);
                int requests = 0;
                using var offline = TestNetworkIsolation.Fake(_ =>
                {
                    System.Threading.Interlocked.Increment(ref requests);
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
                });
                foreach (var item in new[] {
                    new { name = "Zulu", source = "Modrinth", kind = "mod", slug = "same" },
                    new { name = "Alpha", source = "CurseForge", kind = "mod", slug = "same" },
                    new { name = "Old", source = "Modrinth", kind = "", slug = "legacy" },
                    new { name = "World", source = "CurseForge", kind = "world", slug = "same" } })
                    await _api.CallAsync<object>("toggle_favorite", new { item });

                TipCL.Tests.Core.ReviewedPlan.Install(plugins, registry, plugin, capability,
                    TipCL.Tests.Core.ReviewedPlan.Package(home.FullName, plugin));
                registry.Select(capability, null);
                string config = Config.CONFIG_FILE;
                byte[] original = File.ReadAllBytes(config);
                var page = new CatalogPage(CatalogKind.Mod, reader);
                Field<ToggleButton>("_modeFav").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                page.ShellAttach(null);
                try
                {
                    await Until(() => Names().SequenceEqual(new[] { "Zulu", "Alpha", "Old" }), "stock list");
                    registry.Select(capability, "community." + plugin);
                    await Until(() => Names().SequenceEqual(new[] { "Alpha", "Zulu", "Old" }), "hot alternate");
                    registry.Select(capability, null);
                    await Until(() => Names().SequenceEqual(new[] { "Zulu", "Alpha", "Old" }), "hot stock");
                    TaskCompletionSource<bool> old = reader.HoldNext();
                    var load = (Task)typeof(CatalogPage).GetMethod("LoadFavoritesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(page, null)!;
                    await old.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    registry.Select(capability, "community." + plugin);
                    await Until(() => Names().SequenceEqual(new[] { "Alpha", "Zulu", "Old" }), "new list while old response is held");
                    reader.Release();
                    await load.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(new[] { "Alpha", "Zulu", "Old" }, Names());
                    Assert.Equal(original, File.ReadAllBytes(config));

                    var zulu = Field<StackPanel>("_results").Children.Single(row =>
                        row.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Zulu"));
                    Assert.Single(zulu.GetLogicalDescendants().OfType<ToggleButton>())
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(() => Names().SequenceEqual(new[] { "Alpha", "Old" }), "one source canceled");
                    var retained = (await _api.CallAsync<List<CatalogItem>>("catalog_favorites"))!;
                    Assert.Contains(retained, item => item.Name == "Alpha" && item.Source == "CurseForge");
                    Assert.Contains(retained, item => item.Name == "World" && item.Kind == "world");
                    Assert.DoesNotContain(retained, item => item.Name == "Zulu");
                    byte[] afterCancel = File.ReadAllBytes(config);

                    byte[] selected = File.ReadAllBytes(profile);
                    plugins.SetEnabled(plugin, false);
                    await Until(() => Field<StackPanel>("_placeholder").GetLogicalDescendants().OfType<TextBlock>()
                        .Any(t => t.Text == I18nCore.Tr("无法读取收藏")), "pending warning");
                    Assert.Equal(selected, File.ReadAllBytes(profile));
                    Assert.Equal(afterCancel, File.ReadAllBytes(config));

                    page.ShellDetach();
                    int detachedReads = reader.Reads;
                    registry.Select(capability, null);
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                    Assert.Equal(detachedReads, reader.Reads);
                    page.ShellAttach(null);
                    await Until(() => Names().SequenceEqual(new[] { "Alpha", "Old" }), "detached/reentered stock");
                    Assert.Equal(afterCancel, File.ReadAllBytes(config));
                    Assert.Equal(0, requests);
                }
                finally
                {
                    reader.Release();
                    page.ShellDetach();
                }

                T Field<T>(string name) => (T)typeof(CatalogPage).GetField(name,
                    BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
                string[] Names() => Field<ScrollViewer>("_resultsScroll").IsVisible
                    ? Field<StackPanel>("_results").Children.Select(row => row.GetLogicalDescendants().OfType<TextBlock>()
                        .First(text => text.Text is "Zulu" or "Alpha" or "Old" or "World").Text!).ToArray()
                    : Array.Empty<string>();

                async Task Until(Func<bool> condition, string observation)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { while (!condition()) await Task.Delay(10, timeout.Token); }
                    catch (OperationCanceledException)
                    {
                        throw new InvalidOperationException($"Did not observe {observation}; rows {string.Join(", ", Names())}; " +
                            $"reads {reader.Reads}; provider {registry.Provider(capability)}");
                    }
                }
            });
        }
        finally
        {
            TipCL.Core.Plugins.PluginHooks.OnFailure = oldFailureHook;
            Utils.SetRoot(previousRoot);
            Config.Reset();
            home.Delete(recursive: true);
        }
    }

    private sealed class FavoriteReadGate(IApi inner, TipCL.Core.Plugins.CompositionHost registry) : IApi
    {
        private TaskCompletionSource<bool>? _reached, _release;
        public int Reads { get; private set; }
        public TaskCompletionSource<bool> HoldNext()
        {
            _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        public void Release() => _release?.TrySetResult(true);
        public async Task<T?> TryCallAsync<T>(string method, T? fallback = default, object? args = null, CancellationToken ct = default)
        {
            if (method != "catalog_favorites") return await inner.TryCallAsync(method, fallback, args, ct);
            Reads++;
            using var scope = TipCL.Core.Plugins.CompositionHost.UseForTests(registry);
            var result = await inner.TryCallAsync(method, fallback, args, ct);
            if (_reached != null)
            {
                var reached = _reached;
                _reached = null;
                reached.TrySetResult(true);
                await _release!.Task.WaitAsync(ct);
            }
            return result;
        }
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default) =>
            inner.CallAsync<T>(method, args, ct);
        public Task<TaskRow> StartTaskAsync(string title, Func<TaskProgress, CancellationToken, Task> work, CancellationToken ct = default)
            => throw new InvalidOperationException("Favorites read fixture must not start launcher tasks.");
        public event Action<ApiEvent>? BridgeEvent { add { } remove { } }
        public void RaiseEvent(ApiEvent ev) => throw new InvalidOperationException();
        public bool CancelTask(string taskId) => false;
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("widen")]
    [InlineData("choose")]
    [InlineData("latest")]
    public Task VersionDialogOnlyInstallsAVisibleChoice(string action) => TestApp.RunAsync(async () =>
    {
        var files = Enumerable.Range(1, 81).Select(n => new CatalogFile
        {
            Id = System.Text.Json.JsonSerializer.SerializeToElement(n),
            Filename = n + ".jar",
            GameVersions = new() { n == 81 ? "1.18.2" : "1.21.1" },
            Loaders = new() { n == 81 ? "quilt" : "fabric" },
            Source = "curseforge",
        }).Prepend(new CatalogFile { Filename = "no-id.jar" }).ToList();
        var original = new Dictionary<string, object?> { ["instance"] = _inst, ["version"] = "V" };
        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            owner.Show();
            Dlg.Owner = owner;
            var task = CatalogPage.ChooseVersionFileAsync(new CatalogItem { Name = "demo" }, original, files,
                TipCL.Core.Plugins.CatalogFilesPlan.Require());
            var dialog = Assert.Single(owner.OwnedWindows);
            var filters = dialog.GetLogicalDescendants().OfType<ComboBox>().ToArray();
            var buttons = dialog.GetLogicalDescendants().OfType<Button>().ToList();
            var install = Assert.Single(buttons, b => b.IsDefault);
            var version = Assert.Single(filters, b => b.Items.Contains("1.18.2"));
            var loader = Assert.Single(filters, b => b.Items.Contains("fabric"));
            int Visible() => dialog.GetLogicalDescendants().OfType<Border>().Count(row => row.Tag is CatalogFile);

            Assert.Equal(80, Visible());
            version.SelectedItem = "1.18.2";
            Assert.Equal(1, Visible());
            if (action == "widen")
            {
                version.SelectedIndex = 0;
                Assert.Equal(80, Visible());
            }
            if (action is "empty" or "latest")
            {
                loader.SelectedItem = "fabric";
                Assert.Equal(0, Visible());
                Assert.False(install.IsEnabled);
                var button = Assert.Single(buttons, b => b.Content as string ==
                    I18nCore.Tr(action == "latest" ? "安装最新" : "取消"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var result = await task.WaitAsync(TimeSpan.FromSeconds(5));
                if (action == "latest") Assert.Same(original, result);
                else Assert.Null(result);
                return;
            }
            Assert.True(install.IsEnabled);
            install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var selected = await task.WaitAsync(TimeSpan.FromSeconds(5));
            long expected = action == "choose" ? 81L : 1L;
            Assert.Equal(expected, selected!["version_id"]);
            Assert.Equal(expected, selected["file_id"]);
            Assert.Equal(expected + ".jar", selected["filename"]);
            Assert.Equal(_inst, selected["instance"]);
            Assert.Equal("V", selected["version"]);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previous;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DatapackPickerUsesCapturedScopeAndHonorsCancel(bool cancel) => TestApp.RunAsync(async () =>
    {
        File.WriteAllText(Path.Combine(Dir("saves/Shared"), "level.dat"), "shared");
        File.WriteAllText(Path.Combine(IsolatedDir("saves/Local"), "level.dat"), "isolated");
        var previous = Dlg.Owner;
        var owner = new Window();
        try
        {
            owner.Show();
            Dlg.Owner = owner;
            var task = CatalogPage.PickSaveAsync(new() { ["instance"] = _inst, ["version"] = "V" });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!task.IsCompleted && owner.OwnedWindows.Count == 0) await Task.Delay(10, timeout.Token);
            var dialog = Assert.Single(owner.OwnedWindows);
            var pick = Assert.Single(dialog.GetLogicalDescendants().OfType<ComboBox>());
            Assert.Contains("Local", pick.Items.Cast<string>());
            Assert.DoesNotContain("Shared", pick.Items.Cast<string>());
            pick.SelectedItem = "Local";
            var button = Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(),
                b => cancel ? b.IsCancel : b.IsDefault);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = await task.WaitAsync(timeout.Token);
            if (cancel) Assert.Null(result);
            else Assert.Equal("Local", result!["save"]);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previous;
        }
    });

    [Fact]
    public void InstalledDatapacks_ListAndDelete_RoundTrip() => TestApp.RunAsync(async () =>
    {
        string dir = Dir("datapacks");
        File.WriteAllText(Path.Combine(dir, "demo-pack.zip"), "x");

        var rows = await _api.CallAsync<List<string>>("get_installed_datapacks", new { instance = _inst, version = "" });
        Assert.NotNull(rows);
        Assert.Contains("demo-pack.zip", rows!);

        await _api.CallAsync<PyDict>("delete_datapack", new { instance = _inst, filename = "demo-pack.zip", version = "" });
        rows = await _api.CallAsync<List<string>>("get_installed_datapacks", new { instance = _inst, version = "" });
        Assert.DoesNotContain("demo-pack.zip", rows!);
    });

    // ───────────────────────────── 收藏 ─────────────────────────────

    [Fact]
    public Task FavoritesShowOnlyMatchingKindsAndRequireConfirmationForLegacyEntries() => TestApp.RunAsync(async () =>
    {
        var before = Config.CONFIG.Get("catalog_favorites");
        var previous = Dlg.Owner;
        var owner = new Window();
        CatalogPage? page = null;
        try
        {
            Config.CONFIG.Set("catalog_favorites", new List<object>
            {
                PyDict.Of("name", "old", "source", "modrinth", "slug", "old"),
                PyDict.Of("name", "world-only", "source", "curseforge", "kind", "world", "id", 77L),
                PyDict.Of("name", "mod-only", "source", "modrinth", "kind", "mod", "slug", "demo")
            });
            page = new CatalogPage(CatalogKind.Mod);
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var favorites = (ToggleButton)typeof(CatalogPage).GetField("_modeFav", flags)!.GetValue(page)!;
            favorites.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.ShellAttach(null);
            var panel = (StackPanel)typeof(CatalogPage).GetField("_results", flags)!.GetValue(page)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (panel.Children.Count != 2) await Task.Delay(10, timeout.Token);
            var labels = panel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("mod-only", labels);
            Assert.DoesNotContain("world-only", labels);
            var legacy = Assert.Single(panel.Children, row =>
                row.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "old"));
            var install = Assert.Single(legacy.GetLogicalDescendants().OfType<Button>(), b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == I18nCore.Tr("安装"));
            owner.Show();
            Dlg.Owner = owner;
            install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(owner.OwnedWindows);
            Assert.Equal(I18nCore.Tr("确认收藏类型"), dialog.Title);
            Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => b.IsCancel)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(Dlg.AnyOpen);
        }
        finally
        {
            page?.ShellDetach();
            owner.Close();
            Dlg.Owner = previous;
            Config.CONFIG.Set("catalog_favorites", before);
        }
    });

    [Fact]
    public void Favorites_Toggle_RoundTrip() => TestApp.RunAsync(async () =>
    {
        var before = await _api.CallAsync<List<object>>("catalog_favorites");
        Assert.NotNull(before);

        var item = new { name = "测试模组", source = "modrinth", slug = "t-" + _inst, id = (object?)null };
        try
        {
            var after = await _api.CallAsync<List<object>>("toggle_favorite", new { item });
            Assert.NotNull(after);
            Assert.Contains(after!, r => Py.S(Py.D(r).Get("slug")) == "t-" + _inst);
            // 落盘:配置里能看到
            var saved = Py.ListOr(Config.CONFIG.Get("catalog_favorites"));
            Assert.Contains(saved, r => Py.S(Py.D(r).Get("slug")) == "t-" + _inst);

            // 再点一次 = 取消收藏
            var again = await _api.CallAsync<List<object>>("toggle_favorite", new { item });
            Assert.DoesNotContain("t-" + _inst, again!.Select(r => Py.S(Py.D(r).Get("slug"))));
        }
        finally
        {
            Config.CONFIG.Set("catalog_favorites", before!);
            Config.CONFIG.Save();
        }
    });

    // ───────────────────────────── 导出 ─────────────────────────────

    [Fact]
    public void Export_Content_And_ExportMany_RoundTrip() => TestApp.RunAsync(async () =>
    {
        string dir = Dir("datapacks");
        File.WriteAllText(Path.Combine(dir, "exp-pack.zip"), "x");
        string dest = Path.Combine(Path.GetTempPath(), "tipcl-exp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dest);
        try
        {
            // 记住导出目录(目录页的「上次:…」提示用)
            string remembered = await _api.CallAsync<string>("remember_export_dir", new { path = dest }) ?? "";
            Assert.False(string.IsNullOrEmpty(remembered));

            string one = await _api.CallAsync<string>("export_content", new
            {
                kind = "datapack",
                name = "exp-pack.zip",
                dest_dir = dest,
                version = "",
                instance = _inst,
            }) ?? "";
            Assert.True(File.Exists(one), "单件导出没有落盘: " + one);

            // 批量导出返回 {dir, exported[], failed[]} —— 页面按这个结构呈现成败
            var many = await _api.CallAsync<PyDict>("export_contents", new
            {
                kind = "datapack",
                names = new List<object> { "exp-pack.zip", "不存在.zip" },
                dest_dir = dest,
                version = "",
                instance = _inst,
            });
            Assert.NotNull(many);
            Assert.Single(Py.ListOr(many!.Get("exported")));
            Assert.Single(Py.ListOr(many.Get("failed")));
            Assert.Equal(dest, Py.S(many.Get("dir")));
        }
        finally
        {
            try { Directory.Delete(dest, true); } catch (Exception) { }
        }
    });
}
