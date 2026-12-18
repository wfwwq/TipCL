using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginHostIsolationTests
{
    [Theory]
    [InlineData("add_offline_account")]
    [InlineData("remove_account")]
    [InlineData("set_active_account")]
    [InlineData("set_account_skin")]
    [InlineData("start_microsoft_login")]
    [InlineData("start_authlib_login")]
    [InlineData("start_nide8_login")]
    public void LauncherPermissionDoesNotAuthorizeAccountEditsOrLogin(string operation)
    {
        // No backend, account database, task manager or network is involved: the boundary
        // must reject the operation before looking up a backend or even binding arguments.
        var api = new PluginHostApi(null);
        Assert.Equal("permission_denied",
            Assert.Throws<PluginRpcException>(() => api.LauncherCall(operation, null, null)).Code);
    }

    [Fact]
    public void LauncherPermissionDoesNotStandInForNativeSaveConfirmation()
    {
        var api = new PluginHostApi(null);
        Assert.Equal("permission_denied",
            Assert.Throws<PluginRpcException>(() => api.LauncherCall("restore_selected_save_backup", null, null)).Code);
        Assert.Equal("permission_denied",
            Assert.Throws<PluginRpcException>(() => api.LauncherCall("restore_classic_save_backup", null, null)).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LauncherPermissionDoesNotStandInForNativeSelfUpdateConfirmation(bool repair)
    {
        var api = new PluginHostApi(null);
        var parameters = repair ? PyDict.Of("runtime_bundle", new string('0', 64)) : null;
        Assert.Equal("permission_denied",
            Assert.Throws<PluginRpcException>(() => api.LauncherCall("start_self_update", null, parameters)).Code);
    }

    [Fact]
    public void SharedHomeKeepsAvaloniaConsentAndHostBoundaryAcrossUnrelatedSaves()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var review = PyDict.Of("managed", true, "requiresConsent", true, "pinnedVersion", "1.0.0",
            "contentHash", new string('a', 64), "manifestHash", new string('b', 64), "hostMode", "isolated");
        File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("version", 1L, "plugins",
            PyDict.Of("sample", review))));
        var store = new PluginStateStore(dirs.StateFile);
        store.Load();
        store.Update("unrelated", r => r.Enabled = false);
        var reopened = new PluginStateStore(dirs.StateFile);
        reopened.Load();
        var saved = reopened.Get("sample").ToDict();
        foreach (var kv in review) Assert.Equal(kv.Value, saved[kv.Key]);
        Assert.False(reopened.Get("unrelated").Enabled);
    }

    [Fact]
    public void SharedHomeCannotReloadReplaceOrReactivateAVerifiedPeerInstallation()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        Directory.CreateDirectory(dirs.PluginDir("sample"));
        File.WriteAllText(Path.Combine(dirs.PluginDir("sample"), PluginManifest.FileName),
            "{\"id\":\"sample\",\"name\":\"Example\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\"}");
        File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("version", 1L, "plugins",
            PyDict.Of("sample", PyDict.Of("enabled", true, "managed", true, "hostMode", "isolated")))));
        var attachments = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        try
        {
            manager.Discover();
            Assert.NotNull(manager.Get("sample").Manifest);
            Assert.Throws<ValueError>(() => manager.SetEnabled("sample", true));
            Assert.Throws<ValueError>(() => manager.Market.Uninstall("sample", true));
            Assert.Equal("unsupported", Assert.Throws<PluginRpcException>(() => manager.Reload("sample")).Code);
            Assert.Equal("unsupported", Assert.Throws<PluginRpcException>(() =>
                manager.Api.Invoke("sample", "plugin.reload", new PyDict())).Code);
            Assert.False(manager.HostRunning);
            Assert.True(manager.State.Get("sample").Enabled);
            Assert.True(Directory.Exists(dirs.PluginDir("sample")));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = attachments;
            PluginHooks.OnError = hook;
        }
    }
}
