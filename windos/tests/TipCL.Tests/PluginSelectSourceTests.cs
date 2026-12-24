using System.IO;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginSelectSourceTests
{
    [Fact]
    public void DynamicSelectUsesOptionIdentityRatherThanResolvingItsDisplayLabelAgain()
    {
        DirectoryInfo? root = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "TipCL.Linux.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root!.FullName, "windos", "src", "TipCL", "Pages", "Plugins", "PluginSettingsForm.cs"));
        int a = source.IndexOf("case \"select\":", System.StringComparison.Ordinal);
        int z = source.IndexOf("case \"slider\":", a, System.StringComparison.Ordinal);
        Assert.True(a>=0 && z>a);
        string select=source.Substring(a,z-a);
        int resolved=select.IndexOf("combo.SelectedIndex = idx;", System.StringComparison.Ordinal);
        int changed=select.IndexOf("combo.SelectionChanged +=", System.StringComparison.Ordinal);
        Assert.True(resolved>=0 && resolved<changed);
        Assert.DoesNotContain("labels[idx]", select);
    }
}
