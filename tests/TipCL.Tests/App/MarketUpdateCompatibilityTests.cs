using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class MarketUpdateCompatibilityTests
{
    [Fact]
    public void IncompatibleInstalledVersionIsNotARecommendedUpdateOrAnInstalledBadge() => TestApp.Run(() =>
    {
        const string index = "https://example.invalid/synthetic-e05-index";
        var config = Config.CONFIG;
        var before = config.data;
        long revision = config.revision;
        var home = Directory.CreateTempSubdirectory("tipcl-update-offers-");
        using var packs = ExtensionScope.Use();
        using var registry = CompositionHost.UseForTests(new CompositionHost());
        try
        {
            config.data = before.Copy();
            config.Set(PluginMarket.SettingIndexes, new List<object> { index });
            var market = new PluginMarket
            {
                InstalledVersionOf = _ => "1.0.0",
                InstalledPinOf = id => id == "pinned-update" ? "1.0.0" : "",
                FetchJson = url =>
                {
                    Assert.Equal(index, url);
                    return PyDict.Of("schema", 1, "plugins", new List<object>
                    {
                        Offer("bad-update", "A incompatible", "2.0.0", ">" + AppInfo.APP_VERSION),
                        Offer("good-update", "B compatible", "2.0.0", "=" + AppInfo.APP_VERSION),
                        Offer("unknown-update", "C no engine requirement", "2.0.0"),
                        Offer("pinned-update", "D pinned", "2.0.0", "=" + AppInfo.APP_VERSION),
                        Offer("equal-update", "E already current", "1.0.0", "=" + AppInfo.APP_VERSION),
                    });
                }
            };

            var response = market.Rows(refresh: true);
            Assert.Empty(Py.ListOr(response.Get("errors")));
            var rows = Py.ListOr(response.Get("plugins")).Cast<PyDict>().ToDictionary(r => Py.S(r.Get("id")));
            Assert.Equal(5, rows.Count);
            MarketItem Read(PyDict row)
            {
                using var document = JsonDocument.Parse(PyJson.Dumps(row));
                return MarketItem.From(document.RootElement);
            }

            var dirs = new PluginDirs(home.FullName);
            var inventory = new ExtensionPackStore(dirs, Array.Empty<ExtensionPack>());
            var page = new PluginsPage(dirs, new PluginStateStore(dirs.StateFile), inventory);
            // Only feed actual projected rows to the detached page; never attach,
            // refresh the real market, open details or execute any row command.
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            void Set(string field, object value) => typeof(PluginsPage).GetField(field, flags)!.SetValue(page, value);
            void Call(string method) => typeof(PluginsPage).GetMethod(method, flags)!.Invoke(page, null);
            var installed = rows.Keys.Select(id => new PluginInfo { Id = id, Version = "1.0.0" }).ToList();
            Set("_market", rows.Values.Select(Read).ToList());
            Set("_marketLoaded", true);
            Set("_installed", installed);
            Call("ApplyMarketBadges");
            Call("RenderMarket");

            var actualCards = (UniformGrid)typeof(PluginsPage).GetField("_marketGrid", flags)!.GetValue(page)!;
            Assert.Equal(new[] { "good-update", "unknown-update", "bad-update", "pinned-update", "equal-update" },
                actualCards.Children.Cast<Grid>().Select(card => card.Tag));
            var incompatible = actualCards.Children.Cast<Grid>().Single(card => Equals(card.Tag, "bad-update"));
            Assert.Contains(incompatible.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == I18nCore.Tr("不兼容"));
            Assert.Empty(incompatible.Children.OfType<Button>().Where(b => b.Tag == null));
            Assert.Equal(new[] { "good-update", "unknown-update" },
                installed.Where(p => p.UpdateAvailable).Select(p => p.Id).OrderBy(id => id));

            Assert.False(Py.Truthy(rows["bad-update"].Get("compatible")));
            Assert.False(Py.Truthy(rows["bad-update"].Get("updatable")));
            Assert.False(Py.Truthy(rows["good-update"].Get("verified")));
            Assert.Equal(index, rows["good-update"].Get("market"));
            Assert.Equal("1.0.0", rows["pinned-update"].Get("pinnedVersion"));
            Assert.False(Directory.Exists(dirs.StagingRoot));
        }
        finally
        {
            config.data = before;
            config.revision = revision;
            home.Delete(recursive: true);
        }

        static PyDict Offer(string id, string title, string version, string? engine = null)
        {
            var entry = PyDict.Of("id", id, "name", title, "version", version, "runtime", "declarative",
                "verified", false, "download", PyDict.Of("url", "unused-package", "sha256", new string('0', 64)));
            if (engine != null) entry["engines"] = PyDict.Of("tipcl", engine);
            return entry;
        }
    });
}
