using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class SettingsProviderTests
{
    internal const string Id = "rule-settings-search", Owner = "community." + Id, Cap = SettingsSearchPlan.Capability;

    internal static void Install(PluginHost plugins, CompositionHost host) =>
        ReviewedPlan.Install(plugins, host, Id, Cap, ReviewedPlan.Package(plugins.Dirs.Home, Id));

    [Theory]
    [InlineData("valid")]
    [InlineData("receipt")]
    [InlineData("payload")]
    [InlineData("permission")]
    [InlineData("disabled")]
    [InlineData("uninstalled")]
    [InlineData("safe")]
    public void ColdReviewedZipUsesOnlyItsOwnRulesAndFailsClosed(string state)
    {
        ReviewedPlan.CheckSettingsPayload();
        var home = Directory.CreateTempSubdirectory("tipcl-search-cold-");
        try
        {
            string profile = Path.Combine(home.FullName, "composition.json");
            var first = new CompositionHost(profile);
            var dirs = new PluginDirs(home.FullName);
            using (CompositionHost.UseForTests(first))
            using (var bundle = new DefaultServiceBundle(first))
            using (var plugins = new PluginHost(dirs))
            {
                Install(plugins, first);
                if (state == "receipt") plugins.StateStore.Update(Id, x => x.ContentHash = "invalid");
                if (state == "disabled") plugins.SetEnabled(Id, false);
                if (state == "uninstalled") plugins.Uninstall(Id, false);
                if (state == "permission") plugins.StateStore.Update(Id, x => x.GrantedPermissions.Clear());
                if (state == "payload") File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            }
            var snapshot = File.ReadAllBytes(profile);
            var cold = new CompositionHost(profile, safeMode: state == "safe");
            using var scope = CompositionHost.UseForTests(cold);
            using var defaults = new DefaultServiceBundle(cold);
            using var restarted = new PluginHost(dirs);
            var loaded = restarted.LoadEnabled();
            Assert.False(restarted.Runtime.HostRunning);
            Assert.Equal(snapshot, File.ReadAllBytes(profile));
            if (state == "disabled") Assert.False(restarted.StateStore.Get(Id).Enabled);
            if (state == "uninstalled") Assert.Null(restarted.StateStore.Get(Id));
            var current = SettingsSearchPlan.Current(cold);
            if (state != "valid")
            {
                Assert.DoesNotContain(Id, loaded);
                Assert.DoesNotContain(cold.Describe(), entry => entry.IsAdapter);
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
            Assert.Contains(Id, loaded);
            Assert.Equal("rules", current.Kind);
            Assert.False(current.FocusEditor);
            Assert.Equal(0, current.Select("hydrate", "默认内存", "Default memory", "", "game", "field", false));
            Assert.Equal(-1, current.Select("xmx", "默认内存", "Default memory", "", "game", "field", false));
            Assert.Equal(-1, current.Select("java", "默认 Java", "Default Java", "", "java", "field", false));
            Assert.Equal(3, current.Select("java", "Java", "Java", "", "java", "page", false));
            restarted.SetEnabled(Id, false);
            Assert.Contains(Cap, cold.Pending);
            Assert.False(SettingsSearchPlan.Current(cold).Available);
            using (cold.Acquire(Cap)) Assert.Throws<InvalidOperationException>(() => cold.Select(Cap, null));
            int changed = 0;
            cold.Changed += key => { if (key == Cap) changed++; };
            cold.Select(Cap, null);
            Assert.Equal(1, changed);
            Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(cold));
            restarted.SetEnabled(Id, true);
            cold.Select(Cap, Owner);
            restarted.Uninstall(Id, false);
            Assert.False(SettingsSearchPlan.Current(cold).Available);
            cold.Select(Cap, null);
            Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(cold));
        }
        finally { home.Delete(true); }
    }

    [Theory]
    [InlineData("\"focus\": \"section\"", "\"focus\": \"run\"")]
    [InlineData("\"rank\": 3", "\"rank\": 0.25")]
    [InlineData("\"kind\": \"field\"", "\"kind\": \"formValue\"")]
    [InlineData("\"aliases\":", "\"script\":")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"x.js\"")]
    public void UntrustedRulesCannotChooseCommandsOrReadFormValues(string from, string to)
    {
        string example = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, example);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(example.Replace(from, to)));
    }
}
