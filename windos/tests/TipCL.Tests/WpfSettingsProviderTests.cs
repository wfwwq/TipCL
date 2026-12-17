using System;
using System.IO;
using TipCL.Core;
using TipCL.Tests.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class WpfSettingsProviderTests
{
    const string Id = "rule-settings-search", Cap = SettingsSearchPlan.Capability, Owner = "community." + Id;

    [Theory]
    [InlineData("valid")]
    [InlineData("receipt")]
    [InlineData("permission")]
    [InlineData("payload")]
    [InlineData("disabled")]
    [InlineData("uninstalled")]
    [InlineData("safe")]
    public void ReviewedZipRemainsIndependentAtColdStartAndRevocation(string state)
    {
        ReviewedPlan.CheckSettingsPayload();
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        string profile = Path.Combine(home.Dir, "composition.json");
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        try
        {
            var host = new CompositionHost(profile);
            using (ReviewedPlan.Scope(host))
            using (var bundle = new DefaultServiceBundle(host))
            {
                var manager = new PluginManager(null, null, dirs);
                try
                {
                    ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(home.Dir, Id));
                    if (state == "disabled") manager.SetEnabled(Id, false);
                    if (state == "uninstalled") manager.Market.Uninstall(Id, false);
                    if (state == "permission") manager.State.Update(Id, r => r.GrantedPermissions.Clear());
                    if (state == "payload")
                        File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
                }
                finally
                {
                    manager.Shutdown(TimeSpan.FromSeconds(1));
                }
            }

            if (state == "receipt")
            {
                var registrations = (PyDict)PyJson.Loads(File.ReadAllText(dirs.StateFile));
                var record = (PyDict)((PyDict)registrations["plugins"])[Id];
                Assert.NotEmpty(Py.S(record["manifestHash"]));
                record["manifestHash"] = "";
                File.WriteAllText(dirs.StateFile, PyJson.Dumps(registrations));
            }
            var original = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile, safeMode: state == "safe");
            using var coldScope = ReviewedPlan.Scope(cold);
            using var defaults = new DefaultServiceBundle(cold);
            var restarted = new PluginManager(null, null, dirs);
            try
            {
                restarted.Discover();
                restarted.LoadEnabled();
                Assert.False(restarted.HostRunning);
                Assert.Equal(original, File.ReadAllBytes(profile));
                if (state == "disabled") Assert.False(restarted.State.Get(Id).Enabled);
                if (state == "uninstalled") Assert.Null(restarted.State.Get(Id));
                var current = SettingsSearchPlan.Current(cold);
                if (state != "valid")
                {
                    Assert.DoesNotContain(cold.Describe(), x => x.IsAdapter);
                    if (state == "safe") Assert.Same(SettingsSearchPlan.Default, current);
                    else
                    {
                        Assert.Contains(Cap, cold.Pending);
                        Assert.False(current.Available);
                        cold.Select(Cap, null);
                        Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(cold));
                        Assert.DoesNotContain(Cap, cold.Pending);
                    }
                    return;
                }
                Assert.Equal(Owner, cold.Provider(Cap));
                Assert.False(current.FocusEditor);
                Assert.Equal(0, current.Select("hydrate", "默认内存", "Default memory", "", "game", "field", false));
                Assert.Equal(-1, current.Select("java", "默认 Java", "Default Java", "", "java", "field", false));
                Assert.Equal(3, current.Select("java", "Java", "Java", "", "java", "page", false));
                restarted.SetEnabled(Id, false);
                Assert.Contains(Cap, cold.Pending);
                Assert.False(SettingsSearchPlan.Current(cold).Available);
                cold.Select(Cap, null);
                Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(cold));
                restarted.SetEnabled(Id, true);
                cold.Select(Cap, Owner);
                restarted.Market.Uninstall(Id, false);
                Assert.False(SettingsSearchPlan.Current(cold).Available);
            }
            finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
        }
        finally
        {
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
        }
    }
}
