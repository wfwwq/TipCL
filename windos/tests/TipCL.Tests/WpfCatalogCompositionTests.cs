using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class WpfCatalogCompositionTests
{
    [Theory]
    [InlineData("selected")]
    [InlineData("unselected")]
    [InlineData("disabled")]
    [InlineData("foreign")]
    [InlineData("changed")]
    [InlineData("safe")]
    [InlineData("bad-state")]
    [InlineData("bad-state-with-backup")]
    public async Task ColdCatalogUsesOnlyTheExistingWpfReceipt(string state)
    {
        const string id = "rule-versions", cap = "service.download.versions", owner = "community.rule-versions";
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        string profile = Path.Combine(home.Dir, "composition.json");
        var first = new CompositionHost(profile);
        await ReviewedPlan.WithManager(first, home.Dir, manager =>
        {
            ReviewedPlan.Install(manager, first, id, cap, ReviewedPlan.Package(home.Dir, id));
            if (state == "unselected") first.Select(cap, null);
            if (state == "disabled") manager.SetEnabled(id, false);
            if (state == "foreign") manager.State.Update(id, record => record.Source = "local");
            return Task.CompletedTask;
        });
        bool corrupt = state.StartsWith("bad-state", StringComparison.Ordinal);
        string backup = dirs.StateFile + ".corrupt";
        if (corrupt) File.WriteAllText(dirs.StateFile, "broken-state");
        if (state == "bad-state-with-backup") File.WriteAllText(backup, "previous-rescue");
        if (state == "changed") File.AppendAllText(Path.Combine(dirs.PluginDir(id), PluginManifest.FileName), "\n");
        byte[] before = File.ReadAllBytes(profile), receipt = File.ReadAllBytes(dirs.StateFile);

        int Run(StringWriter output, params string[] args)
        {
            var host = new CompositionHost(profile, state == "safe");
            using var scope = ReviewedPlan.Scope(host);
            string[] command = ["--composition", .. args];
            const BindingFlags staticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
            var cli = typeof(PluginManager).Assembly.GetType("TipCL.ExtensionUi.BundleCommand", throwOnError: true)!;
            if (OperatingSystem.IsWindows())
            {
                var run = cli.GetMethod("Run", staticPrivate)!.CreateDelegate<Func<string[], TextWriter, TextWriter, int>>();
                return run(command, output, TextWriter.Null);
            }

            // Linux can run the net48 command backend, but not the PresentationFramework page bundle.
            using var defaults = new DefaultServiceBundle(host);
            var execute = cli.GetMethod("Execute", staticPrivate)!
                .CreateDelegate<Func<CompositionHost, string[], TextWriter, TextWriter, int>>();
            var restore = typeof(PluginManager).GetMethod("RestoreCatalogChoices", staticPrivate)!;
            var bindingsType = restore.GetParameters()[0].ParameterType;
            // Do not construct bindings in safe mode; they read CompositionHost.Current.
            var bindings = host.SafeMode ? null : Activator.CreateInstance(bindingsType, nonPublic: true);
            try
            {
                if (bindings != null) restore.Invoke(null, new object[] { bindings, command });
                return execute(host, command, output, TextWriter.Null);
            }
            catch (InvalidOperationException) { return 1; }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { return 1; }
            finally
            {
                if (bindings != null)
                    bindingsType.GetMethod("Clear", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(bindings, null);
            }
        }

        var output = new StringWriter();
        Assert.Equal(0, Run(output, "list"));
        var info = Assert.IsType<PyDict>(PyJson.Loads(output.ToString()));
        var selected = Assert.IsType<PyDict>(info.Get("selected"));
        Assert.Equal(state == "safe", info.Get("safeMode"));
        Assert.Equal(state is "selected" ? owner : "tipcl.download.versions", selected.Get(cap));
        bool denied = state is "disabled" or "foreign" or "changed" || corrupt;
        Assert.Equal(denied, Py.ListOr(info.Get("pending")).Contains(cap));
        Assert.Equal(before, File.ReadAllBytes(profile));
        bool allowed = state is "selected" or "unselected";
        Assert.Equal(allowed ? 0 : 1, Run(new StringWriter(), "select", cap, owner + "@1.0.0"));
        if (!allowed) Assert.Equal(before, File.ReadAllBytes(profile));
        Assert.Equal(receipt, File.ReadAllBytes(dirs.StateFile));
        if (corrupt)
        {
            Assert.Equal(1, Run(new StringWriter(), "doctor"));
            Assert.Equal(0, Run(new StringWriter(), "inventory"));
            Assert.Equal(before, File.ReadAllBytes(profile));
            Assert.Equal(receipt, File.ReadAllBytes(dirs.StateFile));
            if (state == "bad-state-with-backup") Assert.Equal("previous-rescue", File.ReadAllText(backup));
            else Assert.False(File.Exists(backup));
            _ = new PluginStateStore(dirs.StateFile); // The normal desktop recovery still keeps the bad bytes.
            Assert.Equal(receipt, File.ReadAllBytes(backup));
        }
    }
}
