using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class StaleInstanceScopeTests
{
    private static void AddVersion(Instance instance, string version)
    {
        string dir = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), version)).FullName;
        File.WriteAllText(Path.Combine(dir, version + ".json"), "{\"id\":\"" + version + "\"}");
        VersionSettings.Save(instance, version, PyDict.Of("isolation", "all"));
    }

    [Fact]
    public void RemovedNamedInstanceDoesNotReadRootVersions()
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            AddVersion(root, "root-only");
            AddVersion(viewed, "viewed-only");
            Assert.Equal("viewed-only", Assert.IsType<PyDict>(Assert.Single(Assert.IsType<System.Collections.Generic.List<object>>(rpc.Call("get_version_rows", PyDict.Of("instance", viewed.name)))))["id"]);
            rpc.Call("delete_instance", PyDict.Of("name", viewed.name));
            Assert.Empty(Assert.IsType<System.Collections.Generic.List<object>>(rpc.Call("get_version_rows", PyDict.Of("instance", viewed.name))));
            Assert.False(Directory.Exists(viewed.path));
            Assert.Equal("root-only", Assert.IsType<PyDict>(Assert.Single(Assert.IsType<System.Collections.Generic.List<object>>(rpc.Call("get_version_rows", new PyDict()))))["id"]);
        }
        finally { Config.Reset(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleDetailDeletionNeverTouchesMatchingResourceInRoot(bool rename)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            AddVersion(root, "same-version");
            AddVersion(viewed, "same-version");
            string Put(Instance i, string value)
            {
                string dir = Directory.CreateDirectory(Path.Combine(i.VersionsDir(), "same-version", "resourcepacks")).FullName;
                string file = Path.Combine(dir, "same-name.zip");
                File.WriteAllText(file, value);
                return file;
            }
            string rootPack = Put(root, "root content");
            Put(viewed, "viewed content");
            if (rename)
                rpc.Call("rename_instance", PyDict.Of("name", viewed.name, "new_name", "new-viewed"));
            else
                rpc.Call("delete_instance", PyDict.Of("name", viewed.name));

            Assert.Throws<InstanceError>(() => rpc.Call("delete_resourcepack", PyDict.Of("instance", "viewed", "filename", "same-name.zip", "version", "same-version")));
            Assert.Equal("root content", File.ReadAllText(rootPack));
            Assert.False(Directory.Exists(viewed.path));
            if (rename)
                Assert.Equal("viewed content", File.ReadAllText(Path.Combine(Instances.GetInstancePath("new-viewed"), "versions", "same-version", "resourcepacks", "same-name.zip")));
            // Explicit root is still a real target; this is not a blanket refusal.
            rpc.Call("delete_resourcepack", PyDict.Of("instance", root.name, "filename", "same-name.zip", "version", "same-version"));
            Assert.False(File.Exists(rootPack));
        }
        finally { Config.Reset(); }
    }

    [Fact]
    public void StaleVersionRenameDoesNotRenameRootVersion()
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            AddVersion(root, "same-version");
            AddVersion(viewed, "same-version");
            rpc.Call("delete_instance", PyDict.Of("name", viewed.name));
            Assert.Throws<InstanceError>(() => rpc.Call("rename_version", PyDict.Of("instance", viewed.name, "version", "same-version", "new_id", "renamed")));
            Assert.True(root.HasVersion("same-version"));
            Assert.False(root.HasVersion("renamed"));
            Assert.False(Directory.Exists(viewed.path));
        }
        finally { Config.Reset(); }
    }
    [Theory]
    [InlineData("delete_mod")]
    [InlineData("enable_mod")]
    [InlineData("disable_mod")]
    [InlineData("copy_version")]
    [InlineData("hide_version")]
    [InlineData("save_version_settings")]
    [InlineData("set_version_isolation")]
    [InlineData("uninstall_version")]
    public void OtherExistingVersionAndContentActionsRejectTheMissingInstance(string method)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            AddVersion(root, "same-version");
            AddVersion(viewed, "same-version");
            string mods = Directory.CreateDirectory(VersionSettings.ModsDir(root, "same-version")).FullName;
            string jar = Path.Combine(mods, "same.jar");
            string disabled = jar + ".disabled";
            string file = method == "enable_mod" ? disabled : jar;
            File.WriteAllText(file, "precious mod");
            rpc.Call("delete_instance", PyDict.Of("name", viewed.name));
            PyDict args = method switch
            {
                "delete_mod" or "enable_mod" or "disable_mod" => PyDict.Of("instance", viewed.name, "version", "same-version", "filename", Path.GetFileName(file)),
                "copy_version" => PyDict.Of("instance", viewed.name, "version", "same-version", "new_id", "new-copy"),
                "hide_version" => PyDict.Of("instance", viewed.name, "version", "same-version", "hidden", true),
                "save_version_settings" => PyDict.Of("instance", viewed.name, "version", "same-version", "data", PyDict.Of("memory_mb", 4096L)),
                "set_version_isolation" => PyDict.Of("instance", viewed.name, "version", "same-version", "mode", "none"),
                "uninstall_version" => PyDict.Of("spec", viewed.name + " / same-version"),
                _ => throw new System.ArgumentException(method)
            };
            Assert.Throws<InstanceError>(() => rpc.Call(method, args));
            Assert.True(root.HasVersion("same-version"));
            Assert.False(root.HasVersion("new-copy"));
            Assert.Equal("precious mod", File.ReadAllText(file));
            PyDict settings = VersionSettings.Load(root, "same-version");
            Assert.False(Py.Truthy(settings["hidden"]));
            Assert.Null(settings["memory_mb"]);
            Assert.Equal("all", settings["isolation"]);
            Assert.False(Directory.Exists(viewed.path));
        }
        finally { Config.Reset(); }
    }

}
