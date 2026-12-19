using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.App;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class B01LifecycleFailureTests
{
    private const string Id = "rule-save-presentation", Capability = "service.saves", Provider = "community." + Id;

    [Fact]
    public void FailedPresentationApprovalLeavesBothLiveAndDurableGrantsEmpty()
    {
        using var fixture = new B01ReadFixture();
        using var session = new Session(fixture.Home);
        session.Install(fixture.Home);
        byte[] before = File.ReadAllBytes(session.Dirs.StateFile);
        Directory.CreateDirectory(session.Dirs.StateFile + ".tmp");
        try
        {
            WriteFails(session.Approve);
            Assert.Equal(before, File.ReadAllBytes(session.Dirs.StateFile));
            Unapproved(session.Plugins.StateStore.Get(Id));
            Unapproved(new PluginStateStore(session.Dirs.StateFile).Get(Id));
            Assert.False(session.Plugins.Runtime.Providers.Bound(Id));
            Assert.False(session.Plugins.IsRunning(Id));
            Assert.Throws<ValueError>(() => session.Plugins.SetEnabled(Id, true));
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(Capability, Provider));
            Assert.False(File.Exists(session.Dirs.StateFile + ".tmp"));
        }
        finally { Directory.Delete(session.Dirs.StateFile + ".tmp"); }
        session.Approve();
        Assert.True(session.Plugins.IsRunning(Id));
        Assert.True(SavePresentationApproval.Matches(session.Plugins.StateStore.Get(Id)));
        Unchanged(fixture);
    }

    [Fact]
    public void FailedDisableReportsFailureWithoutInventingARevocation()
    {
        using var fixture = new B01ReadFixture();
        using var session = new Session(fixture.Home);
        session.Install(fixture.Home);
        session.Approve();
        session.Host.Select(Capability, Provider);
        byte[] before = File.ReadAllBytes(session.Dirs.StateFile);
        Directory.CreateDirectory(session.Dirs.StateFile + ".tmp");
        try
        {
            WriteFails(() => session.Plugins.SetEnabled(Id, false));
            Assert.Equal(before, File.ReadAllBytes(session.Dirs.StateFile));
            Assert.True(session.Plugins.StateStore.Get(Id).Enabled);
            Assert.True(new PluginStateStore(session.Dirs.StateFile).Get(Id).Enabled);
            Assert.True(session.Plugins.Runtime.Providers.Bound(Id));
            Assert.Equal(Provider, session.Host.Provider(Capability));
        }
        finally { Directory.Delete(session.Dirs.StateFile + ".tmp"); }
        session.Plugins.SetEnabled(Id, false);
        Assert.False(session.Plugins.StateStore.Get(Id).Enabled);
        Assert.False(new PluginStateStore(session.Dirs.StateFile).Get(Id).Enabled);
        Detached(session);
        Unchanged(fixture);
    }

    [Fact]
    public void DeselectDisableAndUninstallHaveDistinctDurableEffects()
    {
        using var fixture = new B01ReadFixture();
        string receipt;
        using (var session = new Session(fixture.Home))
        {
            session.Install(fixture.Home);
            session.Approve();
            session.Host.Select(Capability, Provider);
            receipt = session.Plugins.StateStore.Get(Id).SavePresentationReceipt;
            session.Host.Select(Capability, null);
            Assert.True(session.Plugins.Runtime.Providers.Bound(Id));
            Assert.True(session.Plugins.StateStore.Get(Id).Enabled);
            Assert.Equal(receipt, session.Plugins.StateStore.Get(Id).SavePresentationReceipt);
            Assert.DoesNotContain(Capability, session.Host.Pending);
            Assert.Same(SaveIndex.Standard, BusinessServices.SaveCatalog);
            session.Host.Select(Capability, Provider);
            session.Plugins.SetEnabled(Id, false);
            Detached(session);
            Assert.Equal(new[] { Capability }, session.Plugins.StateStore.Get(Id).GrantedPermissions);
            Assert.Equal(receipt, session.Plugins.StateStore.Get(Id).SavePresentationReceipt);
        }
        using (var reopened = new Session(fixture.Home))
        {
            reopened.Plugins.LoadEnabled();
            Detached(reopened);
            Assert.False(reopened.Plugins.StateStore.Get(Id).Enabled);
            Assert.Equal(receipt, reopened.Plugins.StateStore.Get(Id).SavePresentationReceipt);
            reopened.Plugins.SetEnabled(Id, true);
            Assert.Equal(Provider, reopened.Host.Provider(Capability));
            reopened.Plugins.Uninstall(Id, deleteData: true);
            Assert.Null(reopened.Plugins.StateStore.Get(Id));
            Assert.Null(new PluginStateStore(reopened.Dirs.StateFile).Get(Id));
            Assert.False(Directory.Exists(reopened.Dirs.PluginDir(Id)));
            Detached(reopened);
        }
        using (var afterRemoval = new Session(fixture.Home))
        {
            afterRemoval.Plugins.LoadEnabled();
            Detached(afterRemoval);
            Assert.Null(afterRemoval.Plugins.StateStore.Get(Id));
            afterRemoval.Install(fixture.Home);
            Unapproved(afterRemoval.Plugins.StateStore.Get(Id));
            Assert.Throws<ValueError>(() => afterRemoval.Plugins.SetEnabled(Id, true));
            Detached(afterRemoval);
        }
        Unchanged(fixture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ColdMissingOrChangedPackageCannotUseThePersistedApproval(bool missing)
    {
        using var fixture = new B01ReadFixture();
        byte[] state, profile;
        using (var session = new Session(fixture.Home))
        {
            session.Install(fixture.Home);
            session.Approve();
            session.Host.Select(Capability, Provider);
            state = File.ReadAllBytes(session.Dirs.StateFile);
            profile = File.ReadAllBytes(Path.Combine(fixture.Home, "composition.json"));
        }
        var dirs = new PluginDirs(fixture.Home);
        string manifest = Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName);
        if (missing) File.Delete(manifest);
        else File.AppendAllText(manifest, "\n "); // Valid inert JSON, but not the exact approved package.
        using (var reopened = new Session(fixture.Home))
        {
            reopened.Plugins.LoadEnabled();
            Detached(reopened);
            Assert.True(reopened.Plugins.StateStore.Get(Id).Enabled);
            Assert.Equal(new[] { Capability }, reopened.Plugins.StateStore.Get(Id).GrantedPermissions);
            Assert.True(SavePresentationApproval.Matches(reopened.Plugins.StateStore.Get(Id)));
            Assert.Equal(state, File.ReadAllBytes(dirs.StateFile));
            Assert.Equal(profile, File.ReadAllBytes(Path.Combine(fixture.Home, "composition.json")));
            Assert.ThrowsAny<PyException>(() => reopened.Plugins.SetEnabled(Id, true));
            Detached(reopened);
        }
        Unchanged(fixture);
    }

    [Fact]
    public void AnAlreadyCapturedReadPlanStaysImmutableAfterRuntimeRevocation()
    {
        using var fixture = new B01ReadFixture();
        using var session = new Session(fixture.Home);
        session.Install(fixture.Home);
        session.Approve();
        session.Host.Select(Capability, Provider);
        var captured = BusinessServices.SaveCatalog;
        var facts = captured.Presentation.Facts.ToArray();
        var groups = SaveManager.GroupsOf(new Instance(B01ReadFixture.InstanceName), B01ReadFixture.InstanceName);
        var sections = captured.Presentation.Groups(groups).ToArray();
        Assert.Equal("rules", captured.Kind);
        Assert.True(captured.HasOwnPresentation);
        session.Plugins.SetEnabled(Id, false);
        Detached(session);
        Assert.Equal(facts, captured.Presentation.Facts);
        Assert.All(sections, section => Assert.False(section.ShowNested));
        Assert.Equal(SaveViewFact.Size, facts[0]);
        Assert.NotSame(captured, BusinessServices.SaveCatalog);
        Assert.Same(SaveIndex.Rescue, BusinessServices.SaveCatalog);
        Unchanged(fixture);
    }

    private static void WriteFails(Action action)
    {
        var error = Record.Exception(action);
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "Expected a failed atomic write.");
    }

    private static void Detached(Session session)
    {
        Assert.False(session.Plugins.Runtime.Providers.Bound(Id));
        Assert.False(session.Plugins.IsRunning(Id));
        Assert.False(session.Plugins.Runtime.HostRunning);
        Assert.Contains(Capability, session.Host.Pending);
        Assert.Equal("tipcl.saves", session.Host.Provider(Capability));
        Assert.Same(SaveIndex.Rescue, BusinessServices.SaveCatalog);
    }

    private static void Unapproved(PluginRecord record)
    {
        Assert.True(record.Managed);
        Assert.True(record.RequiresConsent);
        Assert.False(record.Enabled);
        Assert.Empty(record.GrantedPermissions);
        Assert.Empty(record.SavePresentationReceipt);
    }

    private static void Unchanged(B01ReadFixture fixture)
    {
        fixture.RequireNoRecoveryArtifacts();
        Assert.Equal(fixture.OriginalGameState.OrderBy(x => x.Key, StringComparer.Ordinal),
            fixture.GameState().OrderBy(x => x.Key, StringComparer.Ordinal));
    }

    private sealed class Session : IDisposable
    {
        internal readonly PluginDirs Dirs;
        internal readonly CompositionHost Host;
        internal readonly PluginHost Plugins;
        private readonly IDisposable _scope, _defaults;
        private readonly Action<string, string, string, PyDict> _failure = PluginHooks.OnFailure;

        internal Session(string home)
        {
            Dirs = new PluginDirs(home);
            Host = new CompositionHost(Path.Combine(home, "composition.json"));
            _scope = CompositionHost.UseForTests(Host);
            _defaults = new DefaultServiceBundle(Host);
            Plugins = new PluginHost(Dirs);
            Plugins.Runtime.Locate = _ => throw new InvalidOperationException("B01 declarations must not start Node.");
        }

        internal void Install(string home)
        {
            // Each reinstall gets its own archive; the normal installer always decides consent state.
            string source = Path.Combine(home, "package-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(source);
            File.Copy(ReviewedPlan.Sample(Id), Path.Combine(source, PluginManifest.FileName));
            var manager = Plugins.Management();
            manager.Entries = () => throw new InvalidOperationException("No marketplace in an offline B01 fixture.");
            using var plan = manager.PrepareLocal(source);
            manager.Execute(plan);
        }

        internal void Approve() => Plugins.ApproveAndEnable(Id, new[] { Capability },
            Plugins.StateStore.Get(Id).ContentHash, ProviderReviewPurpose.SavePresentationV2);

        public void Dispose()
        {
            Plugins.Dispose();
            _defaults.Dispose();
            _scope.Dispose();
            PluginHooks.OnFailure = _failure;
        }
    }
}
