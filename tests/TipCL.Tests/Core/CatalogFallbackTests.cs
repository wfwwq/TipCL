using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CatalogFallbackTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnusableRowsDoNotHideAUsablePackageFromTheNextSource(bool blankUrl)
    {
        const string url = "https://packages.example.invalid/pack.zip";
        string good = new string('A', 64);
        PyDict Entry(string id, bool usable) => PyDict.Of("id", id, "version", "1.0.0", "download",
            PyDict.Of("url", !usable && blankUrl ? "   " : url, "sha256", !usable && !blankUrl ? good.Substring(0, 63) + "Q" : good));
        PyDict Index(params PyDict[] entries) => PyDict.Of("schema", 1L, "plugins", entries.Cast<object>().ToList());
        var rows = PluginMarket.MergeIndexes(new List<(string, PyDict)>
        {
            ("first", Index(Entry("sample", false), Entry("unavailable", false), Entry("normal", true))),
            ("second", Index(Entry("sample", true), Entry("normal", true)))
        });
        Assert.Equal(2, rows.Count);
        Assert.Equal("second", rows.Single(r => Equals(r.Get("id"), "sample")).Get("market"));
        Assert.Equal("first", rows.Single(r => Equals(r.Get("id"), "normal")).Get("market"));
    }
}
