using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
#endif

namespace TipCL.Tests;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class EditIsolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsSaveSeparatesNewlyPrivateModsBeforeTheNextModAction(bool inherit)
    {
        string oldRoot = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-edit-layout-").FullName;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
#if WPF_CLIENT_TESTS
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            object? Call(string method, PyDict args) => rpc.Call(method, args);
#else
            object? Call(string method, PyDict args) => InProcessApi.Instance.CallAsync<object>(method, args).GetAwaiter().GetResult();
#endif
            const string name = "edit-layout", version = "v1";
            Call("create_instance", PyDict.Of("name", name));
            var inst = new Instance(name);
            string game = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), version)).FullName;
            Utils.WriteJson(Path.Combine(game, version + ".json"), PyDict.Of("id", version));
            string shared = Directory.CreateDirectory(Path.Combine(inst.path, "mods")).FullName;
            string local = Path.Combine(game, "mods");
#if WPF_CLIENT_TESTS
            var prior = VersionSettings.Save(inst, version, PyDict.Of("isolation", "saves"));
            if (OperatingSystem.IsWindows()) VersionSettings.ApplyIsolation(inst, version, prior);
            else Directory.CreateSymbolicLink(local, shared);
#else
            VersionSettings.SetIsolation(inst, version, "saves");
#endif
            Assert.True(SingleRoot.IsLink(local));
            File.WriteAllText(Path.Combine(shared, "same.jar"), "shared");
            Config.CONFIG.Set("default_isolation", "all");
            var edit = PyDict.Of("instance", name, "version", version, "data", PyDict.Of("isolation", inherit ? "" : "all"));
            string liveWorld = Directory.CreateDirectory(Path.Combine(game, "saves", "Current")).FullName;
            using (new FileStream(Path.Combine(liveWorld, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => Call("save_version_settings", edit));
                Assert.True(SingleRoot.IsLink(local));
                Assert.Equal("saves", Py.S(VersionSettings.Load(inst, version).Get("isolation")));
            }
            VersionSettings.SaveEdited(inst, version, PyDict.Of("memory_mb", 2048L), gameRunning: true);
            Assert.True(SingleRoot.IsLink(local));
            Assert.ThrowsAny<IOException>(() => VersionSettings.SaveEdited(inst, version, Py.D(edit.Get("data")), gameRunning: true));
            string custom = Path.Combine(game, "screenshots");
            if (!OperatingSystem.IsWindows())
            {
                string privateStorage = Directory.CreateDirectory(Path.Combine(root, "my-private-screenshots")).FullName;
                Directory.CreateSymbolicLink(custom, privateStorage);
            }
            Call("save_version_settings", edit);
            if (!OperatingSystem.IsWindows()) Assert.True(SingleRoot.IsLink(custom));
            if (inherit)
            {
                var stored = Py.D(Call("get_version_settings", PyDict.Of("instance", name, "version", version, "for_edit", true)));
                Assert.Equal("", Py.S(stored.Get("isolation")));
            }
            Assert.Equal("all", Py.S(VersionSettings.Load(inst, version).Get("isolation")));
            // Exercise the real mod action before launch or any explicit apply/repair.
            var args = PyDict.Of("instance", name, "version", version, "filename", "same.jar");
            var missing = Record.Exception(() => Call("disable_mod", args));
            Assert.True(File.Exists(Path.Combine(shared, "same.jar")), "Version mod toggle modified shared storage");
            Assert.NotNull(missing);
            Assert.False(SingleRoot.IsLink(local));
            Assert.True(Directory.Exists(local));
            File.WriteAllText(Path.Combine(local, "same.jar"), "local");
            Call("disable_mod", args);
            Assert.Equal("local", File.ReadAllText(Path.Combine(local, "same.jar.disabled")));
            Assert.Equal("shared", File.ReadAllText(Path.Combine(shared, "same.jar")));
        }
        finally
        {
            Utils.SetRoot(oldRoot);
            Config.Reset();
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("publish")]
    [InlineData("layout")]
    [InlineData("concurrent-content")]
    public void FailedChangeRetainsOldSettingsAndBothKindsOfData(string failure)
    {
        string oldRoot = Utils.ROOT, root = Directory.CreateTempSubdirectory("tipcl-isolation-undo-").FullName;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            Config.CONFIG.Set("default_isolation", "saves");
            var instance = new Instance("tx") { path = Path.Combine(root, "instance") };
            string game = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), "v1")).FullName;
            string shared = Directory.CreateDirectory(Path.Combine(instance.path, "mods")).FullName;
            string local = Path.Combine(game, "mods"), settings = Path.Combine(game, "tipcl.json");
            if (OperatingSystem.IsWindows()) VersionSettings.ApplyIsolation(instance, "v1", PyDict.Of("isolation", "saves"));
            else Directory.CreateSymbolicLink(local, shared);
            File.WriteAllText(Path.Combine(shared, "origin.txt"), "original");
            byte[]? oldSettings = null;
            if (failure == "publish")
            {
                Directory.CreateDirectory(settings);
                File.WriteAllText(Path.Combine(settings, "existing"), "do not replace");
            }
            else
            {
                VersionSettings.Save(instance, "v1", PyDict.Of("isolation", "saves", "note", "prior settings"));
                oldSettings = File.ReadAllBytes(settings);
            }
            if (failure == "concurrent-content")
            {
                var method = typeof(VersionSettings).GetMethod("ApplyEditedLayout", BindingFlags.NonPublic | BindingFlags.Static)!;
                Action busy = () =>
                {
                    File.WriteAllText(Path.Combine(local, "new.txt"), "concurrent");
                    throw new IOException("simulated final publication refusal");
                };
                var ex = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, new object[]{game, instance.path, "all", busy}));
                var report = Assert.IsType<AggregateException>(ex.InnerException);
                string kept = Assert.Single(Directory.GetDirectories(game, ".tipcl-isolation-*"));
                Assert.Contains(kept, report.ToString());
                Assert.True(SingleRoot.IsLink(kept));
                Assert.Equal("original", File.ReadAllText(Path.Combine(kept, "origin.txt")));
                Assert.Equal("concurrent", File.ReadAllText(Path.Combine(local, "new.txt")));
            }
            else
            {
                string obstruction = Path.Combine(game, "config");
                if (failure == "layout")
                {
                    if (SingleRoot.IsLink(obstruction)) Assert.True(SingleRoot.DropLink(obstruction));
                    File.WriteAllText(obstruction, "keep existing file");
                }
                var ex = Record.Exception(() => VersionSettings.SaveEdited(instance, "v1", PyDict.Of("isolation", "all"), false));
                Assert.NotNull(ex);
                Assert.True(SingleRoot.IsLink(local));
                Assert.Equal("original", File.ReadAllText(Path.Combine(local, "origin.txt")));
                Assert.Empty(Directory.GetFileSystemEntries(game, ".tipcl-isolation-*"));
                if (failure == "layout") Assert.Equal("keep existing file", File.ReadAllText(obstruction));
                else Assert.Equal("do not replace", File.ReadAllText(Path.Combine(settings, "existing")));
            }
            if (oldSettings != null) Assert.Equal(oldSettings, File.ReadAllBytes(settings));
            Assert.Equal("saves", Py.S(VersionSettings.Load(instance, "v1").Get("isolation")));
            Assert.Equal("original", File.ReadAllText(Path.Combine(shared, "origin.txt")));
        }
        finally { Utils.SetRoot(oldRoot); Config.Reset(); Directory.Delete(root, true); }
    }
}
