using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Models;
using Xunit;

namespace TipCL.Tests;

public sealed class InstanceDetailScopeTests
{
    private static string ContentVersion(VersionRowDto version, string folder) =>
        (string)typeof(VersionRowDto).GetMethod("ContentVersion", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(version, new object[] { folder })!;

    [Theory]
    [InlineData("all", "mods", "selected")]
    [InlineData("all", "shaderpacks", "selected")]
    [InlineData("saves", "saves", "selected")]
    [InlineData("saves", "mods", "")]
    [InlineData("mods", "mods", "selected")]
    [InlineData("mods", "saves", "")]
    [InlineData("mods", "resourcepacks", "")]
    [InlineData("none", "saves", "")]
    public void SharedAndPrivateFoldersUseTheirOwnTarget(string isolation, string folder, string expected)
    {
        var row = new VersionRowDto { Id = "selected", Isolation = isolation, IsolationLabel = "translated label" };
        Assert.Equal(expected, ContentVersion(row, folder));
    }

    [Fact]
    public void NamedDetailsReturnThatInstancesVersionsAndDeleteOnlyTheSelectedCopy()
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var first = new Instance("first");
            var viewed = new Instance("viewed");
            first.Create();
            viewed.Create();
            Config.CONFIG.Set("default_instance", first.name);
            void Add(Instance instance, string id)
            {
                string dir = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), id)).FullName;
                File.WriteAllText(Path.Combine(dir, id + ".json"), "{\"id\":\"" + id + "\",\"type\":\"release\"}");
                VersionSettings.Save(instance, id, PyDict.Of("isolation", "all"));
            }
            Add(first, "default-only");
            Add(viewed, "selected");
            Add(viewed, "sibling");

            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            List<PyDict> Rows(PyDict args) => Assert.IsType<List<object>>(rpc.Call("get_version_rows", args)).Cast<PyDict>().ToList();
            Assert.Equal("default-only", Assert.Single(Rows(new PyDict()))["id"]);
            var rows = Rows(PyDict.Of("instance", viewed.name));
            Assert.Equal(new[] { "selected", "sibling" }, rows.Select(x => (string)x["id"]).OrderBy(s => s));
            var selected = rows.Single(r => (string)r["id"] == "selected");
            var row = new VersionRowDto { Id = (string)selected["id"], Isolation = (string)selected["isolation"] };

            string WritePack(string parent, string value)
            {
                string directory = Directory.CreateDirectory(Path.Combine(parent, "resourcepacks")).FullName;
                string file = Path.Combine(directory, "same-name.zip");
                File.WriteAllText(file, value);
                return file;
            }
            string root = WritePack(viewed.path, "shared");
            string pick = WritePack(Path.Combine(viewed.VersionsDir(), "selected"), "picked");
            string sibling = WritePack(Path.Combine(viewed.VersionsDir(), "sibling"), "sibling");
            var args = PyDict.Of("instance", viewed.name, "version", ContentVersion(row, "resourcepacks"));
            Assert.Contains("same-name.zip", Assert.IsType<List<object>>(rpc.Call("get_installed_resourcepacks", args)));
            args["filename"] = "same-name.zip";
            rpc.Call("delete_resourcepack", args);
            Assert.False(File.Exists(pick));
            Assert.Equal("shared", File.ReadAllText(root));
            Assert.Equal("sibling", File.ReadAllText(sibling));
        }
        finally { Config.Reset(); }
    }
}
