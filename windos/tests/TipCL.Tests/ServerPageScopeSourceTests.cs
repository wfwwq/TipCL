using System;
using System.IO;
using Xunit;

namespace TipCL.Tests;

public sealed class ServerPageScopeSourceTests
{
    [Fact]
    public void RowActionsUseTheirRenderedInstanceAndExpectedServer()
    {
        DirectoryInfo? root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "TipCL.Linux.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root!.FullName, "windos", "src", "TipCL", "Pages", "ServersPage.cs"));
        Assert.Contains("JoinAsync(r, inst)", source);
        Assert.Contains("EditAsync(r, idx, inst)", source);
        Assert.Contains("index = idx, expected = Expected(r)", source);
        Assert.Contains("expected = Expected(row)", source);
        Assert.Contains("generation != _reloadGeneration || inst != _inst.Str()", source);
        int load = source.IndexOf("private async Task ReloadAsync()", StringComparison.Ordinal);
        int clear = source.IndexOf("_list.Children.Clear()", load, StringComparison.Ordinal);
        int request = source.IndexOf("await PageBase.Api.TryCallAsync", load, StringComparison.Ordinal);
        Assert.True(clear > load && clear < request);
    }
}
