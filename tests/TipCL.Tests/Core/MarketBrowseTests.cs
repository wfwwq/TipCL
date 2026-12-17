using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class MarketBrowseTests
{
    internal const string Id = "quiet-market", Cap = MarketBrowsePlan.Capability;

    // Neither synthetic listing is an installed extension or an executable file.
    internal static void SetLocalIndex(string home)
    {
        static PyDict Row(string id, string name, string runtime) => PyDict.Of("id", id,
            "name", name, "version", "1.0.0", "runtime", runtime, "verified", false,
            "download", PyDict.Of("url", "https://example.invalid/" + id, "sha256", new string('0', 64)));
        string path = Path.Combine(home, "listings.json");
        File.WriteAllText(path, PyJson.Dumps(PyDict.Of("schema", 1, "plugins", new List<object>
        {
            Row("sample.node", "Alpha", "node"), Row("sample.rules", "Zulu", "declarative")
        })));
        Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { path });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("receipt")]
    [InlineData("permission")]
    [InlineData("safe")]
    public async Task ColdReviewedRankingOnlyChangesPresentation(string state)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-market-rank-").FullName;
        string root = Utils.ROOT;
        var config = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(home);
            SetLocalIndex(home);
            string profile = Path.Combine(home, "composition.json");
            var initial = new CompositionHost(profile);
            await ReviewedPlan.WithManager(initial, home, manager =>
            {
                ReviewedPlan.Install(manager, initial, Id, Cap, ReviewedPlan.Package(home, Id));
                if (state == "receipt")
                    File.AppendAllText(Path.Combine(new PluginDirs(home).PluginDir(Id), PluginManifest.FileName), " ");
                if (state == "permission")
#if WPF_CLIENT_TESTS
                    manager.State.Update(Id, rec => rec.GrantedPermissions.Clear());
#else
                    manager.StateStore.Update(Id, rec => rec.GrantedPermissions.Clear());
#endif
                return Task.CompletedTask;
            });

            var saved = File.ReadAllBytes(profile);
            var host = new CompositionHost(profile, safeMode: state == "safe");
            await ReviewedPlan.WithManager(host, home, manager =>
            {
#if WPF_CLIENT_TESTS
                manager.Discover();
#endif
                manager.LoadEnabled();
                var stock = ReviewedPlan.Expected("market-browse", "565B530899D267EA9DB269D1F1035533408415C38C291EC81E0D92AC4C543C76");
                Assert.Equal(stock == "publisher" ? stock : "rescue", MarketBrowsePlan.Default.Kind);
#if WPF_CLIENT_TESTS
                var market = manager.Market;
                var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
                // Isolate the real RPC dispatch from the process-global plugin discovery thread.
                var singleton = typeof(PluginManager).GetProperty(nameof(PluginManager.Instance))!;
                object? previous = singleton.GetValue(null);
                PyDict Browse()
                {
                    try
                    {
                        singleton.SetValue(null, manager);
                        return Assert.IsType<PyDict>(rpc.Call("plugins_market", new PyDict()));
                    }
                    finally { singleton.SetValue(null, previous); }
                }
#else
                var market = new PluginMarket();
                PyDict Browse() => market.Rows(refresh: false);
#endif
                market.FetchJson = _ => throw new InvalidOperationException("Browsing a local catalog must not fetch an index.");
                void CheckRows(params string[] ids)
                {
                    var reply = Browse();
                    Assert.Empty(Py.ListOr(reply.Get("errors")));
                    var rows = Py.ListOr(reply.Get("plugins")).Cast<PyDict>().ToList();
                    Assert.Equal(ids, rows.Select(row => Py.S(row.Get("id"))));
                    foreach (var row in rows)
                    {
                        string id = Py.S(row.Get("id"));
                        var entry = market.Find(id);
                        Assert.False(Py.Truthy(row.Get("verified")));
                        Assert.Equal(entry.Get("download"), row.Get("download"));
                        Assert.Equal(entry.Get("market"), row.Get("market"));
                        Assert.False(Py.Truthy(row.Get("installed")));
                    }
                    Assert.Equal(new[] { "sample.node", "sample.rules" }, market.Entries(false).Select(row => Py.S(row.Get("id"))));
                }

                if (state == "valid")
                {
                    Assert.Equal("community." + Id, host.Provider(Cap));
                    CheckRows("sample.rules", "sample.node");
                    manager.SetEnabled(Id, false);
                }
                if (state != "safe") Assert.Contains(Cap, host.Pending);
                else Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                CheckRows("sample.node", "sample.rules");
                Assert.Equal(saved, File.ReadAllBytes(profile));
                return Task.CompletedTask;
            });
        }
        finally
        {
            Utils.SetRoot(root);
            Config.CONFIG.data = config;
            Directory.Delete(home, true);
        }
    }

    [Theory]
    [InlineData("\"updates\"", "\"declarative\"")]
    [InlineData("\"installed\"", "\"verified\"")]
    [InlineData("\"index\":", "\"download\":")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    public void RejectsUnknownOrRepeatedPrioritiesAndCode(string from, string to)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(from, to)));
    }
}
