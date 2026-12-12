using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed partial class ExtensionPackTests
{
    [Theory]
    [InlineData(ExtensionPacks.Mcp)]
    [InlineData(ExtensionPacks.PhoneSync)]
    public void ActiveServiceOperationCannotBeUnmountedOrReloaded(string id)
    {
        var (pack, path) = Fixture(id: id);
        var store = Open(pack);
        int renders = 0;
        using var mounted = store.RegisterRefresh(id, () => renders++);
        store.Install(path);
        store.SetEnabled(id, true);
        Assert.True(store.CanRefresh(id));
        var guard = id == ExtensionPacks.Mcp ? ServiceLifetime.Mcp : ServiceLifetime.Phone;
        using (guard.Enter())
        {
            using (guard.Enter()) Assert.False(store.CanRefresh(id));
            Assert.False(store.CanRefresh(id));
            Assert.Throws<InvalidOperationException>(() => store.SetEnabled(id, false));
            Assert.Throws<InvalidOperationException>(() => store.Refresh(id));
            Assert.Throws<InvalidOperationException>(() => store.Uninstall(id));
            var unchanged = store.Status(id);
            Assert.True(unchanged.Enabled && unchanged.Active && unchanged.Installed);
            Assert.Equal(1, renders);
        }
        store.Refresh(id);
        Assert.Equal(2, renders);
        store.SetEnabled(id, false);
        Assert.False(store.Status(id).Active);
        Assert.Equal(3, renders);
    }

    [Fact]
    public void LiveActivationMergesMountedViewsAndStopsThemOnRemoval()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        store.Install(path);
        Assert.Equal(pack.Version, store.Status(Id).InstalledVersion);
        int visible = 0, ticks = 0, disabled = 0;
        string scene = "default";
        using var settings = store.RegisterRefresh(Id, () => visible = store.Active(Id) == null ? 0 : 1);
        using var launch = store.RegisterRefresh(Id, () =>
        {
            ticks++;
            scene = store.Active(Id) == null ? "default" : File.ReadAllText(store.AssetPath(Id, "dynamic/scene.json")!);
        });
        store.Disabled += id => { Assert.Equal(Id, id); Assert.Null(store.Active(id)); disabled++; };
        Assert.False(store.CanRefresh(Id));
        Assert.Throws<InvalidOperationException>(() => store.Refresh(Id));
        store.SetEnabled(Id, true);
        Assert.Equal(1, visible);
        Assert.Equal("{}", scene);
        Assert.True(store.Status(Id).Active);
        Assert.True(store.CanRefresh(Id));
        Assert.True(store.EnabledForNextStart(Id));
        Assert.False(store.Status(Id).RestartRequired);
        store.Refresh(Id);
        Assert.Equal(2, ticks);
        store.Uninstall(Id);
        Assert.Equal(0, visible);
        Assert.Equal("default", scene);
        Assert.Equal(1, disabled);
        Assert.Equal(3, ticks);
        Assert.False(store.Status(Id).Installed);
        Assert.False(store.Status(Id).RestartRequired);
    }

    [Fact]
    public void ActivationPreflightNeverTearsDownAnExistingViewAndActivationFailureRollsBack()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        store.Install(path);
        bool reject = true, fail = false, showing = false;
        int calls = 0;
        using var slot = store.RegisterRefresh(Id, () =>
        {
            showing = store.Active(Id) != null;
            calls++;
            if (fail && showing) throw new InvalidOperationException("broken resource");
        }, validate: () => { if (reject) throw new InvalidDataException(); });
        Assert.Throws<InvalidDataException>(() => store.SetEnabled(Id, true));
        Assert.Equal(0, calls);
        Assert.False(store.EnabledForNextStart(Id));
        reject = false;
        fail = true;
        Assert.Throws<InvalidOperationException>(() => store.SetEnabled(Id, true));
        Assert.Equal(2, calls);
        Assert.False(showing);
        Assert.False(store.Status(Id).Active);
        Assert.False(store.Status(Id).Enabled);
        fail = false;
        store.SetEnabled(Id, true);
        Assert.True(showing);
        reject = true;
        Assert.Throws<InvalidDataException>(() => store.Refresh(Id));
        Assert.Equal(3, calls);
        Assert.True(showing);
        Assert.True(store.Status(Id).Active);
        slot.Dispose();
        Assert.False(store.CanRefresh(Id));
        store.Uninstall(Id);
        Assert.True(store.Status(Id).RestartRequired);
        Assert.True(store.Status(Id).Active);
        Assert.False(store.Status(Id).Installed);
    }

    [Fact]
    public void RepairNeverRevivesAStaleGrantAndRejectsChangedBytesBeforeRefresh()
    {
        var (pack, path) = Fixture();
        var store = Open(pack);
        store.Install(path);
        int calls = 0;
        using var binding = store.RegisterRefresh(Id, () => calls++);
        store.SetEnabled(Id, true);
        string installed = Path.Combine(store.DirectoryPath, Id + ".tipclx");
        string unrelated = Path.Combine(store.DirectoryPath, Id + ".asset-personal-note.txt");
        File.WriteAllText(unrelated, "user");
        File.AppendAllText(installed, "not the installed bytes");
        Assert.Throws<InvalidDataException>(() => store.Refresh(Id));
        Assert.Equal(1, calls);
        Assert.False(store.CanRefresh(Id));
        Assert.Empty(store.Status(Id).InstalledVersion);
        var restarted = Open(pack);
        restarted.Install(path);
        Assert.False(restarted.Status(Id).Enabled);
        Assert.False(Open(pack).Status(Id).Active);
        restarted.Uninstall(Id);
        Assert.Equal("user", File.ReadAllText(unrelated));
    }

    [Fact]
    public void AStatefulPackOrOffThreadRequestDoesNotRunUiCallbacks()
    {
        var (pack, path) = Fixture(id: ExtensionPacks.TimeMachine);
        var store = Open(pack);
        store.Install(path);
        bool fired = false;
        using var binding = store.RegisterRefresh(pack.Id, () => fired = true);
        store.SetEnabled(pack.Id, true);
        Assert.True(store.Status(pack.Id).RestartRequired);
        Assert.False(fired);
        var resource = Fixture();
        var other = Open(resource.Pack);
        other.Install(resource.Path);
        using var mounted = other.RegisterRefresh(Id, () => fired = true);
        var worker = new Thread(() => other.SetEnabled(Id, true));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(3)));
        Assert.True(other.Status(Id).RestartRequired);
        Assert.False(fired);
    }
}
