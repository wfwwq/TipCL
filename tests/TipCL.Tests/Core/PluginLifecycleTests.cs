using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginLifecycleTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-managed-").FullName;
    private readonly PluginHost _host;
    private readonly PluginLifecycle _manager;

    public PluginLifecycleTests()
    {
        _host = new PluginHost(new PluginDirs(_home));
        _manager = _host.Management();
        _manager.Entries = () => new List<PyDict>(); // No marketplace access.
    }

    // host.mjs requests its mandatory theme subscription asynchronously at startup.
    // An empty RPC queue *before* that request arrives is not a ready extension.
    private void WaitForIdle() => Assert.True(SpinWait.SpinUntil(() =>
        _host.Runtime.SubscriptionsOf("sample").Contains("theme.changed") &&
        _host.CanReload("sample"), TimeSpan.FromSeconds(3)));

    public void Dispose()
    {
        _host.Dispose();
        Directory.Delete(_home, true);
    }

    private string Source(string version, string id = "sample", string extra = "")
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, id + "-" + version)).FullName;
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            "{\"id\":\"" + id + "\",\"name\":\"Test\",\"version\":\"" + version +
            "\",\"runtime\":\"node\",\"main\":\"main.js\",\"permissions\":[\"ui\"]" + extra + "}");
        File.WriteAllText(Path.Combine(dir, "main.js"), "// inert " + version);
        return dir;
    }

    private void Install(string path)
    {
        using var plan = _manager.PrepareLocal(path);
        Assert.Contains("SHA-256:", plan.Describe());
        _manager.Execute(plan);
        Assert.Throws<ValueError>(() => _manager.Execute(plan));
    }

    private sealed class InMemoryTasks : IPluginTaskBackend
    {
        public void Start(string plugin, string taskId, string title, string detail, bool indeterminate, long total) { }
        public void Progress(string plugin, string taskId, double? progress, long? done, long? total, string detail) { }
        public void Finish(string plugin, string taskId, bool success, string message) { }
        public void Cancelled(string plugin, string taskId) { }
        public void CancelPending(string plugin, string taskId) { }
    }

    [Fact]
    public void FileChangesAfterReviewRejectActivationWithoutSpawning()
    {
        Install(Source("1.0.0"));
        Assert.False(_host.CanReload("sample"));
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        string script = Path.Combine(_host.Dirs.PluginDir("sample"), "main.js");
        File.AppendAllText(script, "// changed after install");
        var m = _host.Info("sample").Manifest;
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable("sample", m.Permissions));
        Assert.True(_host.StateStore.Get("sample").RequiresConsent);
        Assert.False(_host.Runtime.HostRunning);
    }

    [Theory]
    [InlineData("isolated")]
    [InlineData("shared")]
    public void ReloadReviewedNodeReplacesOnlyAnIdleMatchingProcessAndRefreshesItsUi(string mode)
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return; // CI supplies Node 22+.
        var source = Source("1.0.0");
        File.WriteAllText(Path.Combine(source, "main.js"), """
            module.exports = {
              apply(ctx) {
                ctx.ui.page({ id: 'panel', label: 'Panel ' + process.pid, view: 'panel.html' });
                ctx.effect(() => () => ctx.logger.info('unmounted'), 'page');
              }
            };
            """);
        Install(source);
        _manager.SetHostMode("sample", mode);
        var m = _host.Info("sample").Manifest;
        var started = _host.ApproveAndEnable("sample", m.Permissions);
        Assert.True(_host.IsRunning("sample"), PyJson.Dumps(started));
        string Label() => Py.S(((PyDict)Assert.Single(_host.UiContributions()).Get("spec")).Get("label"));
        var old = _host.Runtime.CurrentHost("sample");
        var label = Label();
        WaitForIdle();

        var tasks = _host.Runtime.Api.Tasks;
        tasks.Backend = new InMemoryTasks();
        var task = tasks.Start(m, PyDict.Of("title", "active task"));
        Assert.False(_host.CanReload("sample"));
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        task["success"] = true;
        tasks.Finish("sample", task);
        Assert.Same(old, _host.Runtime.CurrentHost("sample"));

        string script = Path.Combine(_host.Dirs.PluginDir("sample"), "main.js");
        byte[] original = File.ReadAllBytes(script);
        File.AppendAllText(script, "// file changed without review");
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        Assert.Equal(label, Label());
        Assert.Same(old, _host.Runtime.CurrentHost("sample"));
        File.WriteAllBytes(script, original);

        Assert.True(Py.Truthy(_host.Reload("sample").Get("ok")));
        Assert.False(old.Running);
        Assert.True(old.ConfirmedStopped);
        Assert.NotSame(old, _host.Runtime.CurrentHost("sample"));
        Assert.NotEqual(label, Label());
        Assert.Single(_host.Runtime.LoadedIds());
        Assert.Single(_host.UiContributions());
        WaitForIdle();
        Assert.True(Py.Truthy(_host.Reload("sample").Get("ok")));
        WaitForIdle();
        Assert.Single(_host.UiContributions());
        _host.SetEnabled("sample", false);
        Assert.False(_host.CanReload("sample"));
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        Assert.False(_host.IsRunning("sample"));
        Assert.Empty(_host.UiContributions());
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("isolated")]
    public void ShutdownRemovesLiveStateButLoadEnabledStartsTheReviewedExtensionAgain(string mode)
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return; // CI supplies Node 22+.
        const string preset = "plugin:sample/demo";
        var previous = AiPresets.StoreFileOverride;
        AiPresets.StoreFileOverride = Path.Combine(_home, "presets.json");
        AiPresets.Reset();
        try
        {
            var source = Source("1.0.0", extra: ""","contributes":{"agentPresets":[{"id":"demo"}]}""");
            File.WriteAllText(Path.Combine(source, "main.js"), "module.exports = { apply() {} };");
            Install(source);
            _manager.SetHostMode("sample", mode);
            _host.ApproveAndEnable("sample", _host.Info("sample").Manifest.Permissions);
            Assert.True(_host.IsRunning("sample"));
            Assert.NotNull(AiPresets.Get(preset));

            _host.Runtime.ShutdownHost();
            var stopped = _host.Info("sample").State;
            var stalePreset = AiPresets.Get(preset);
            Assert.True(_host.StateStore.Get("sample").Enabled);
            var restarted = _host.LoadEnabled();
            Assert.Multiple(
                () => Assert.Equal("stopped", stopped),
                () => Assert.Null(stalePreset),
                () => Assert.Contains("sample", restarted));
            Assert.True(_host.Runtime.IsLoaded("sample"));
            Assert.NotNull(AiPresets.Get(preset));
        }
        finally
        {
            _host.Stop("sample");
            AiPresets.StoreFileOverride = previous;
            AiPresets.Reset();
        }
    }

    [Fact]
    public void NodeConfigListenersOnlySeeCommittedValues()
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return;
        var source = Source("1.0.0", extra: ""","config":{"mode":{"type":"string","enum":["old","new"],"default":"old"},"count":{"type":"integer","default":1}}""");
        File.WriteAllText(Path.Combine(source, "main.js"), """
            const fs = require("node:fs"), path = require("node:path");
            module.exports = { async apply(ctx) {
              const events = [];
              ctx.config.onChange((key, value) => events.push([key, value]));
              let rejected = false;
              try { await ctx.config.set("mode", "not offered"); } catch { rejected = true; }
              const previous = ctx.config.get().mode;
              await ctx.config.set("count", "2");
              fs.writeFileSync(path.join(ctx.paths.data, "observed.json"),
                JSON.stringify([rejected, previous, ctx.config.get().count, events]));
            }};
            """);
        Install(source);
        var started = _host.ApproveAndEnable("sample", _host.Info("sample").Manifest.Permissions);
        Assert.True(_host.IsRunning("sample"), PyJson.Dumps(started));
        var persisted = new PluginStateStore(_host.Dirs.StateFile).Get("sample").Config;
        Assert.False(persisted.ContainsKey("mode"));
        Assert.Equal(2L, persisted.Get("count"));
        Assert.Equal("""[true,"old",2,[["count",2]]]""",
            File.ReadAllText(Path.Combine(_host.Dirs.DataDir("sample"), "observed.json")));
    }

    [Fact]
    public void CannotPersistChangedFilesAsApprovedAndBrokenManifestDoesNotPreventDisabling()
    {
        Install(Source("1.0.0"));
        _host.StateStore.Update("sample", r =>
        {
            r.RequiresConsent = false;
            r.GrantedPermissions = new List<string> { "ui", PluginPermissions.System };
        });
        var directory = _host.Dirs.PluginDir("sample");
        File.AppendAllText(Path.Combine(directory, "main.js"), "// changed since the last successful review");
        Assert.Throws<ValueError>(() => _host.SetEnabled("sample", true));
        Assert.False(_host.StateStore.Get("sample").Enabled);
        Assert.False(_host.Runtime.HostRunning);
        File.WriteAllText(Path.Combine(directory, PluginManifest.FileName), "{");
        _host.StateStore.Update("sample", r => r.Enabled = true);
        Assert.True(Py.Truthy(_host.SetEnabled("sample", false).Get("ok")));
        Assert.False(_host.StateStore.Get("sample").Enabled);
    }

    [Theory]
    [InlineData("isolated")]
    [InlineData("shared")]
    public void TransientFailureCanOnlyRecoverTheReviewedCodeWithoutDuplicateContributions(string mode)
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return;
        var path = Source("1.0.0");
        File.WriteAllText(Path.Combine(path, "main.js"),
            "module.exports = { apply(ctx) { ctx.ui.page({id:'status',label:'Status',view:'page.html'}); } };");
        Install(path);
        _manager.SetHostMode("sample", mode);
        var approved = _host.Info("sample").Manifest.Permissions.ToArray();
        Assert.Contains(PluginPermissions.System, approved);
        _host.ApproveAndEnable("sample", approved);
        WaitForIdle();
        var runtime = _host.Runtime;
        var old = runtime.CurrentHost("sample");
        var locate = runtime.Locate;
        int attempts = 0;
        runtime.Locate = d => old.ConfirmedStopped && Interlocked.Increment(ref attempts) == 1
            ? throw new IOException("simulated transient provisioning error") : locate(d);
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        Assert.True(old.ConfirmedStopped);
        Assert.Equal(2, attempts);
        Assert.NotSame(old, runtime.CurrentHost("sample"));
        Assert.True(_host.IsRunning("sample"));
        Assert.Single(_host.UiContributions());
        Assert.Single(runtime.LoadedIds());
        Assert.Equal(approved, _host.StateStore.Get("sample").GrantedPermissions);
    }

    [Fact]
    public void ASecondSharedExtensionBlocksProcessReplacementWithoutDisturbingEither()
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return;
        foreach (var id in new[] { "sample", "other" })
        {
            var path = Source("1.0.0", id);
            File.WriteAllText(Path.Combine(path, "main.js"), "module.exports = { apply(ctx) {} };");
            Install(path);
            _host.ApproveAndEnable(id, _host.Info(id).Manifest.Permissions);
        }
        var old = _host.Runtime.CurrentHost("sample");
        Assert.NotNull(old);
        Assert.Same(old, _host.Runtime.CurrentHost("other"));
        Assert.False(_host.CanReload("sample"));
        Assert.Throws<ValueError>(() => _host.Reload("sample"));
        Assert.Same(old, _host.Runtime.CurrentHost("other"));
        Assert.Equal(2, _host.Runtime.LoadedIds().Count);
    }

    [Fact]
    public void InstallationIsInertAndApprovalMustMatchReviewedVersionAndRights()
    {
        Install(Source("1.0.0"));
        var record = _host.StateStore.Get("sample");
        Assert.False(record.Enabled);
        Assert.True(record.RequiresConsent);
        Assert.Empty(record.GrantedPermissions);
        Assert.Empty(_host.LoadEnabled());
        Assert.False(_host.Runtime.HostRunning);
        Assert.False(Py.Truthy(_host.Start("sample").Get("ok")));
        Assert.Throws<ValueError>(() => _host.SetEnabled("sample", true));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable("sample", new[] { "ui" }));
        var path = Path.Combine(_host.Dirs.PluginDir("sample"), PluginManifest.FileName);
        File.WriteAllText(path, File.ReadAllText(path).Replace("1.0.0", "2.0.0"));
        Assert.Throws<ValueError>(() => _host.ApproveAndEnable("sample", new[] { "ui", "system" }));
        Assert.False(_host.Runtime.HostRunning);
    }

    [Fact]
    public void PinAndRollbackRespectUserDataAndNeverSnapshotSecrets()
    {
        Install(Source("1.0.0"));
        var dir = Directory.CreateDirectory(_host.Dirs.DataDir("sample")).FullName;
        string data = Path.Combine(dir, "user.dat"), secret = Path.Combine(dir, "secrets.json");
        File.WriteAllText(data, "previous");
        File.WriteAllText(secret, "opaque");
        _manager.SetPinned("sample", true);
        string next = Source("2.0.0");
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(next));
        _manager.SetPinned("sample", false);
        Install(next);
        File.WriteAllText(data, "current");
        File.WriteAllText(secret, "unchanged");
        Assert.Empty(Directory.EnumerateFiles(_host.Dirs.PluginsRoot, "secrets.json", SearchOption.AllDirectories));
        string key = Py.S(_manager.History("sample").Single(row => Py.S(row.Get("version")) == "1.0.0").Get("key"));
        Assert.Throws<ValueError>(() => _manager.Rollback("sample", "../other", true));
        _manager.Rollback("sample", key, false);
        Assert.Equal("1.0.0", _host.Info("sample").Manifest.Version);
        Assert.Equal("current", File.ReadAllText(data));
        Assert.True(_host.StateStore.Get("sample").RequiresConsent);
        _manager.Rollback("sample", key, true);
        Assert.Equal("previous", File.ReadAllText(data));
        Assert.Equal("unchanged", File.ReadAllText(secret));
        Assert.False(_host.StateStore.Get("sample").Enabled);
    }

    [Fact]
    public void RestoreDataCanReturnToAnEmptySnapshotWithoutRemovingCurrentSecrets()
    {
        Install(Source("1.0.0"));
        string dir = _host.Dirs.DataDir("sample");
        Assert.False(Directory.Exists(dir));
        Install(Source("2.0.0"));
        string key = Py.S(_manager.History("sample").Single(row => Py.S(row.Get("version")) == "1.0.0").Get("key"));
        Directory.CreateDirectory(dir);
        string data = Path.Combine(dir, "new.dat"), secret = Path.Combine(dir, "secrets.json");
        File.WriteAllText(data, "created in v2");
        File.WriteAllText(secret, "current");

        _manager.Rollback("sample", key, false);
        Assert.Equal("created in v2", File.ReadAllText(data));
        _manager.Rollback("sample", key, true);
        Assert.False(File.Exists(data));
        Assert.Equal("current", File.ReadAllText(secret));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingSavedDataDoesNotReportSuccessfulFullRollback(bool legacyMetadata)
    {
        Install(Source("1.0.0"));
        string dir = Directory.CreateDirectory(_host.Dirs.DataDir("sample")).FullName;
        string data = Path.Combine(dir, "state.dat");
        File.WriteAllText(data, "v1");
        Install(Source("2.0.0"));
        File.WriteAllText(data, "v2");
        string key = Py.S(_manager.History("sample").Single(row => Py.S(row.Get("version")) == "1.0.0").Get("key"));
        string snapshot = Path.Combine(_host.Dirs.PluginsRoot, ".history", "sample", key);
        Directory.Delete(Path.Combine(snapshot, "data"), true);
        if (legacyMetadata)
        {
            string file = Path.Combine(snapshot, "snapshot.json");
            var meta = (PyDict)PyJson.Loads(File.ReadAllText(file));
            meta.Remove("hasData");
            File.WriteAllText(file, PyJson.Dumps(meta));
        }
        int historyCount = _manager.History("sample").Count;

        Assert.Throws<InvalidDataException>(() => _manager.Rollback("sample", key, true));
        Assert.Equal("2.0.0", _host.Info("sample").Manifest.Version);
        Assert.Equal(historyCount, _manager.History("sample").Count);
        Assert.Equal("v2", File.ReadAllText(data));
        _manager.Rollback("sample", key, false);
        Assert.Equal("1.0.0", _host.Info("sample").Manifest.Version);
        Assert.Equal("v2", File.ReadAllText(data));
    }

    [Fact]
    public void CancelledInstallRestoresOldCodeAndSettings()
    {
        Install(Source("1.0.0"));
        _host.StateStore.Update("sample", r => r.Config["setting"] = "preserved");
        using var cancellation = new CancellationTokenSource();
        using var plan = _manager.PrepareLocal(Source("2.0.0"));
        var apply = _manager.Install;
        _manager.Cancellation = cancellation.Token;
        _manager.Install = i => { apply(i); cancellation.Cancel(); };
        Assert.Throws<OperationCanceledException>(() => _manager.Execute(plan));
        Assert.Equal("1.0.0", _host.Info("sample").Manifest.Version);
        Assert.Equal("preserved", _host.StateStore.Get("sample").Config["setting"]);
        Assert.Throws<OperationCanceledException>(() => _manager.ProvisionNode("sample"));
    }

    [Fact]
    public void BadPlansNeverReachAnInstaller()
    {
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(Source("1.0.0", ExtensionPacks.Layout)));
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(Source("1.0.0", "old", ",\"migrate\":\"migration.js\"")));
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(Source("1.0.0", "loop", ",\"dependencies\":{\"loop\":\"*\"}")));
        using var plan = _manager.PrepareLocal(Source("1.0.0"));
        File.AppendAllText(Path.Combine(plan.Items.Single().Package, "main.js"), "// changed");
        Assert.Throws<ValueError>(() => _manager.Execute(plan));
        Assert.Null(_host.StateStore.Get("sample"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreferenceCommandsPreserveChangesMadeByAnotherOpenHost(bool pin)
    {
        Install(Source("1.0.0"));
        using var other = new PluginHost(new PluginDirs(_home));
        Install(Source("1.0.0", "neighbor")); // The other window still has its old inventory.
        _host.StateStore.Update("sample", r => r.Config["new-key"] = "new value");

        var manager = other.Management();
        if (pin) manager.SetPinned("sample", true);
        else manager.SetHostMode("sample", "isolated");
        _host.StateStore.Load();
        Assert.NotNull(_host.StateStore.Get("neighbor"));
        var current = _host.StateStore.Get("sample");
        Assert.Equal("new value", current.Config.Get("new-key"));
        Assert.Equal(pin ? "1.0.0" : "", current.PinnedVersion);
        Assert.Equal(pin ? "shared" : "isolated", current.HostMode);
    }

    [Fact]
    public void PreferenceCommandsRefuseAnActivePackageTransactionAndCanRetry()
    {
        Install(Source("1.0.0"));
        using (var lease = _manager.Acquire())
        {
            Assert.Throws<ValueError>(() => _manager.SetPinned("sample", true));
            Assert.Throws<ValueError>(() => _manager.SetHostMode("sample", "isolated"));
        }
        Assert.Equal("", _host.StateStore.Get("sample").PinnedVersion);
        Assert.Equal("shared", _host.StateStore.Get("sample").HostMode);
        _manager.SetPinned("sample", true);
        Assert.Equal("1.0.0", _host.StateStore.Get("sample").PinnedVersion);
    }

    [Fact]
    public void UnrelatedCorruptDirectoriesCannotBlockDisablingOrRemovingAnExtension()
    {
        Install(Source("1.0.0"));
        _host.StateStore.Update("broken", r => r.Enabled = true);
        var dir = Directory.CreateDirectory(_host.Dirs.PluginDir("broken")).FullName;
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), "invalid");
        _host.SetEnabled("sample", false);
        _host.Uninstall("sample", false);
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void NewSnapshotKeyUsesGregorianUtcEvenWithADifferentSystemCalendar()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            Install(Source("1.0.0"));
            var row = Assert.Single(_manager.History("sample"));
            Assert.Equal(Py.S(row.Get("time")).Substring(0, 4), Py.S(row.Get("key")).Substring(0, 4));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void LegacyCalendarFoldersCannotDisplaceRecentRollbackHistory()
    {
        for (int version = 1; version <= 3; version++) Install(Source(version + ".0.0"));
        string history = Path.Combine(_host.Dirs.PluginsRoot, ".history", "sample");
        foreach (var row in _manager.History("sample"))
        {
            var key = Py.S(row.Get("key"));
            var oldYear = int.Parse(key.Substring(0, 4), System.Globalization.CultureInfo.InvariantCulture) + 543;
            Directory.Move(Path.Combine(history, key), Path.Combine(history,
                oldYear.ToString(System.Globalization.CultureInfo.InvariantCulture) + key.Substring(4)));
        }
        Install(Source("4.0.0"));
        Install(Source("5.0.0"));
        var rows = _manager.History("sample");
        Assert.Equal(new[] { "4.0.0", "3.0.0", "2.0.0" }, rows.Select(r => Py.S(r.Get("version"))));
        _manager.Rollback("sample", Py.S(rows[0].Get("key")), false);
        Assert.Equal("4.0.0", _host.Info("sample").Manifest.Version);
    }

    [Fact]
    public void BulkDisableKeepsRunningDependentsUntilAllDisabledFlagsAreSaved()
    {
        if (NodeRuntime.Locate(_host.Dirs) == null) return; // this case needs the real Node runtime
        string baseId = "sample";
        string[] dependentIds = { "first", "second" };
        foreach (string id in dependentIds.Prepend(baseId))
        {
            string source = Source("1.0.0", id, id == baseId ? "" : ",\"dependencies\":{\"sample\":\"1.0.0\"}");
            File.WriteAllText(Path.Combine(source, "main.js"), "module.exports = { apply() {} };");
            Install(source);
            _host.ApproveAndEnable(id, _host.Info(id).Manifest.Permissions);
            Assert.True(_host.IsRunning(id));
        }
        string receipt = File.ReadAllText(_host.Dirs.StateFile);
        string obstacle = _host.Dirs.StateFile + ".tmp";
        Directory.CreateDirectory(obstacle);
        var refused = Record.Exception(() => _manager.DisableDependents(baseId, dependentIds));
        Assert.True(refused is IOException || refused is UnauthorizedAccessException, refused?.ToString());
        Directory.Delete(obstacle);
        Assert.Equal(receipt, File.ReadAllText(_host.Dirs.StateFile));
        Assert.All(dependentIds, id => Assert.True(_host.IsRunning(id)));

        var stops = new List<string>();
        _manager.Stop = id =>
        {
            var saved = new PluginStateStore(_host.Dirs.StateFile);
            Assert.All(dependentIds, dep => Assert.False(saved.Get(dep).Enabled));
            _host.Runtime.Stop(id);
            stops.Add(id);
        };
        Assert.Equal(dependentIds, _manager.DisableDependents(baseId, dependentIds));
        Assert.Equal(dependentIds, stops);
        Assert.All(dependentIds, id => Assert.False(_host.IsRunning(id)));
        Assert.True(_host.IsRunning(baseId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablingConfirmedDependentsPreservesConcurrentInstallAndSettings(bool graphChanged)
    {
        Install(Source("1.0.0"));
        const string deps = ",\"dependencies\":{\"sample\":\"1.0.0\"}";
        Install(Source("1.0.0", "first", deps));
        _host.StateStore.Update("first", r => r.Enabled = true);
        using var other = new PluginHost(new PluginDirs(_home));
        var manager = other.Management();
        var stopped = new List<string>();
        manager.Stop = stopped.Add;
        var confirmed = manager.Dependents("sample");
        Assert.Equal("first", Assert.Single(confirmed));

        Install(Source("1.0.0", "neighbor", graphChanged ? deps : ""));
        _host.StateStore.Update("neighbor", r => r.Enabled = true);
        _host.StateStore.Update("first", r => r.Config["theme"] = "blue");
        if (graphChanged)
        {
            Assert.Throws<ValueError>(() => manager.DisableDependents("sample", confirmed));
            Assert.Empty(stopped);
            _host.StateStore.Load();
            Assert.True(_host.StateStore.Get("first").Enabled);
            Assert.True(_host.StateStore.Get("neighbor").Enabled);
            confirmed = manager.Dependents("sample"); // Reopen confirmation after the rejected command.
            Assert.Equal(new[] { "first", "neighbor" }, confirmed);
        }
        Assert.Equal(confirmed, manager.DisableDependents("sample", confirmed));
        Assert.Equal(confirmed, stopped);
        _host.StateStore.Load();
        Assert.Equal("blue", _host.StateStore.Get("first").Config["theme"]);
        Assert.False(_host.StateStore.Get("first").Enabled);
        Assert.Equal(!graphChanged, _host.StateStore.Get("neighbor").Enabled);
    }

    [Fact]
    public void DisableDependentsDoesNotStopAnythingDuringAnotherPackageTransaction()
    {
        Install(Source("1.0.0"));
        Install(Source("1.0.0", "first", ",\"dependencies\":{\"sample\":\"1.0.0\"}"));
        _host.StateStore.Update("first", r => r.Enabled = true);
        var stopped = new List<string>();
        _manager.Stop = stopped.Add;
        using (var lease = _manager.Acquire())
            Assert.Throws<ValueError>(() => _manager.DisableDependents("sample"));
        Assert.Empty(stopped);
        Assert.True(_host.StateStore.Get("first").Enabled);
        Assert.Equal("first", Assert.Single(_manager.DisableDependents("sample")));
    }

    [Fact]
    public void DependencyGuardsPreventRemovalOrCrossProcessAccess()
    {
        Install(Source("1.0.0"));
        Install(Source("1.0.0", "dependent", ",\"dependencies\":{\"sample\":\">=1.0.0 <2.0.0\"}"));
        Assert.Throws<ValueError>(() => _manager.SetHostMode("sample", "isolated"));
        Assert.Throws<ValueError>(() => _manager.SetHostMode("dependent", "isolated"));
        Assert.Throws<ValueError>(() => _manager.PrepareLocal(Source("2.0.0")));
        _host.StateStore.Update("dependent", record => record.Enabled = true);
        Assert.Throws<ValueError>(() => _host.Uninstall("sample", false));
        Assert.Equal("dependent", Assert.Single(_manager.DisableDependents("sample")));
        _host.Uninstall("sample", false);
        Assert.Null(_host.StateStore.Get("sample"));
    }

    [Fact]
    public void LockedDependencyArchiveRequiresExactSha512AndNoScripts()
    {
        string source = Source("1.0.0");
        byte[] tarball;
        using (var memory = new MemoryStream())
        {
            using (var gzip = new GZipStream(memory, CompressionMode.Compress, true))
            using (var writer = new TarWriter(gzip))
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"name\":\"sample\"}"));
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "package/package.json") { DataStream = stream });
            }
            tarball = memory.ToArray();
        }
        string hash = Convert.ToBase64String(SHA512.HashData(tarball));
        string lockfile = Path.Combine(source, "package-lock.json");
        void Write(bool script) => File.WriteAllText(lockfile, PyJson.Dumps(PyDict.Of(
            "lockfileVersion", 3, "packages", PyDict.Of("", new PyDict(), "node_modules/sample", PyDict.Of(
            "integrity", "sha512-" + hash, "hasInstallScript", script,
            "resolved", "https://registry.npmjs.org/sample/-/sample-1.0.0.tgz")))));
        Write(true);
        Assert.Throws<ValueError>(() => NodeRuntime.InstallLockedDependencies(source, "", null, default,
            _ => throw new Exception("Should not fetch a scripted dependency.")));
        Write(false);
        Assert.Throws<ValueError>(() => NodeRuntime.InstallLockedDependencies(source, "", null, default, _ => new byte[] { 1 }));
        NodeRuntime.InstallLockedDependencies(source, "", null, default, _ => tarball);
        Assert.True(File.Exists(Path.Combine(source, "node_modules/sample/package.json")));
    }
}
