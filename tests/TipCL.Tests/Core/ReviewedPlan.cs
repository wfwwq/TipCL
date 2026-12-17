using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
#if WPF_CLIENT_TESTS
using Manager = TipCL.Core.Plugins.PluginManager;
#else
using Manager = TipCL.Core.Plugins.PluginHost;
#endif

namespace TipCL.Tests.Core;

internal static class ReviewedPlan
{
    internal static async Task WithManager(CompositionHost host, string root, Func<Manager, Task> run)
    {
#if WPF_CLIENT_TESTS
        using var scope = ReviewedPlan.Scope(host);
        using var bundle = new DefaultServiceBundle(host);
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, new PluginDirs(root));
        try { await run(manager); }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
        }
#else
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var manager = new PluginHost(new PluginDirs(root));
        await run(manager);
#endif
    }

    internal static T ReadDto<T>(string json)
    {
#if WPF_CLIENT_TESTS
        // WPF uses STJ 8.0.0.5 and net8 tests 8.0.0.0. Both the options and JsonElement must use the host's assembly.
        var options = typeof(TipCL.Services.BridgeClient).GetField("JsonOpt")!.GetValue(null)!;
        var serializer = options.GetType().Assembly.GetType("System.Text.Json.JsonSerializer", true)!;
        var read = serializer.GetMethod("Deserialize", new[] { typeof(string), typeof(Type), options.GetType() })!;
        return Assert.IsType<T>(read.Invoke(null, new[] { json, typeof(T), options }));
#else
        return Assert.IsType<T>(System.Text.Json.JsonSerializer.Deserialize<T>(json));
#endif
    }

    internal static string Sample(string id)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root != null; root = root.Parent)
        {
            string path = Path.Combine(root.FullName, "plugins", "examples", id, PluginManifest.FileName);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Missing policy example: " + id);
    }

    internal static string Package(string home, string id, string? manifest = null)
    {
        string path = Path.Combine(home, id + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var entry = zip.CreateEntry(PluginManifest.FileName).Open();
        byte[] payload = manifest == null ? File.ReadAllBytes(Sample(id)) : Encoding.UTF8.GetBytes(manifest);
        entry.Write(payload);
        return path;
    }

    internal static string Expected(string name, string pin)
    {
        string mode = Environment.GetEnvironmentVariable("TIPCL_TEST_" + name.Replace('-', '_').ToUpperInvariant()) ?? "publisher";
        string path = Path.Combine(AppContext.BaseDirectory, "official-runtime", name + ".json");
        Assert.Contains(mode, new[] { "publisher", "missing", "corrupt" });
        Assert.Equal(mode != "missing", File.Exists(path));
        if (File.Exists(path))
            Assert.Equal(mode == "publisher", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == pin);
        return mode == "publisher" ? "publisher" : "off";
    }

    internal static void CheckSettingsPayload() =>
        Assert.Equal(Expected("settings-search", "4FC9AD023DF72DBA0D9D58B2E5A5A7E9478371730A190073E14BDD8ED4BCB96E"),
            SettingsSearchPlan.Default.Kind);

#if WPF_CLIENT_TESTS
    internal static IDisposable Scope(CompositionHost host) =>
        (IDisposable)typeof(CompositionHost).GetMethod("UseForTests", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { host })!;

    internal static void Install(PluginManager manager, CompositionHost host, string id, string capability, string zip)
    {
        using var events = manager.Bus.Subscribe();
        try
        {
            manager.Market.InstallPackage(null, zip,
                new PluginMarket.InstallOptions { Source = "local", Verified = false, SkipConfirm = true });
            Assert.False(manager.State.Get(id).Enabled);
            Assert.Throws<InvalidOperationException>(() => host.Select(capability, "community." + id));
            Assert.True(Py.Truthy(manager.SetEnabled(id, true).Get("pending")));
            PyDict consent = null;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var message))
                    if (message.Get("event") is "plugins.confirm")
                    {
                        consent = (PyDict)message.Get("data");
                        return true;
                    }
                return false;
            }, TimeSpan.FromSeconds(5)));
            Assert.Equal("declarative", consent.Get("runtime"));
            Assert.False(Py.Truthy(consent.Get("system")));
            Assert.True(manager.Reply(Py.S(consent.Get("request_id")), true));
            Assert.True(SpinWait.SpinUntil(() => manager.Get(id).State == "running", TimeSpan.FromSeconds(5)),
                manager.Get(id).Error);
            Assert.Equal(new[] { capability }, manager.Granted(id));
            host.Select(capability, "community." + id);
        }
        finally { manager.Bus.Unsubscribe(events); }
    }
#else
    internal static void Install(PluginHost plugins, CompositionHost host, string id, string capability, string zip)
    {
        var manager = plugins.Management();
        manager.Entries = () => throw new InvalidOperationException("Local install must stay offline.");
        using var plan = manager.PrepareLocal(zip);
        manager.Execute(plan);
        Assert.True(plugins.StateStore.Get(id).RequiresConsent);
        Assert.Empty(plugins.StateStore.Get(id).GrantedPermissions);
        Assert.Throws<ValueError>(() => plugins.ApproveAndEnable(id, ["system"]));
        Assert.Throws<InvalidOperationException>(() => host.Select(capability, "community." + id));
        Assert.Equal("running", plugins.ApproveAndEnable(id, [capability]).Get("state"));
        Assert.NotEqual("community." + id, host.Provider(capability));
        host.Select(capability, "community." + id);
        Assert.False(plugins.Runtime.HostRunning);
    }
#endif
}
