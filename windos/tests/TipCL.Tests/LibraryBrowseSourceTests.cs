using System.IO;
using Xunit;

namespace TipCL.Tests;

public sealed class LibraryBrowseSourceTests
{
    // The WPF test project runs as a managed net8 host even on Linux, so the
    // actual visual tree is not mounted here. Guard the UI wiring separately.
    [Fact]
    public void PassiveLibraryBrowsingNeverWritesTheDefaultAndUsesItsOwnRequestGeneration()
    {
        DirectoryInfo? root = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "TipCL.Linux.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        string source = File.ReadAllText(Path.Combine(root!.FullName, "windos", "src", "TipCL", "Pages", "LibraryPage.cs"));
        string Method(string start, string end)
        {
            int first=source.IndexOf(start, System.StringComparison.Ordinal);
            int last=source.IndexOf(end, first + start.Length, System.StringComparison.Ordinal);
            Assert.True(first>=0 && last>first);
            return source.Substring(first, last-first);
        }
        string load = Method("protected override async Task LoadAsync()", "public override async Task RefreshAsync()");
        string read = Method("private async Task ReloadVersionsAsync()", "private static string LastPlayedText");
        string select = Method("private void SelectFolder(", "private string FolderPathFor(");
        string detail = Method("private Task OpenDetailAsync()", "private async Task UninstallAsync(");
        Assert.DoesNotContain("SetDefaultAsync", load + read + select + detail);
        Assert.Contains("instance = folder", read);
        Assert.Contains("get_playtime", read);
        Assert.Contains("generation != _versionGeneration || folder != _folder", read);
        Assert.True(select.IndexOf("_vers.Clear()", System.StringComparison.Ordinal) <
                    select.IndexOf("await ReloadVersionsAsync()", System.StringComparison.Ordinal));
        Assert.Contains("RenderGroups();", select);
        Assert.Contains("await InstancePage.SetDefaultAsync(instance);", source);
    }
}
