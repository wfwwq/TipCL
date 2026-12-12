using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// Exercise each client's actual embedded locale resources, including the WPF gzip copies.
public sealed class ExtensionNamingTests
{
    [Theory]
    [InlineData("插件", "扩展", "Extensions")]
    [InlineData("插件系统", "扩展系统", "Extension System")]
    [InlineData("插件市场", "扩展市场", "Extension Marketplace")]
    [InlineData("插件设置", "扩展设置", "Extension Settings")]
    public void LegacyAndCurrentLabelsAgreeInBothLanguages(string legacy, string current, string english)
    {
        foreach (string key in new[] { legacy, current })
        {
            Assert.Equal(current, I18nCore.Tr(key, "zh_CN"));
            Assert.Equal(english, I18nCore.Tr(key, "en"));
        }
    }

    [Fact]
    public void PreviouslyInstalledExtensionKeepsItsIdSettingsAndDataInPlace()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-naming-");
        try
        {
            const string id = "sample-plugin";
            const string custom = "我的插件";
            var dirs = new PluginDirs(home.FullName);
            string state = Path.Combine(home.FullName, "plugins.json");
            string install = Path.Combine(home.FullName, "plugins", id);
            string data = Path.Combine(home.FullName, "plugin-data", id);
            Directory.CreateDirectory(install);
            Directory.CreateDirectory(data);
            File.WriteAllText(state, """
                {"plugins":{"sample-plugin":{"enabled":false,"version":"1.2.3","source":"market",
                  "grantedPermissions":["ui"],"settings":{"displayName":"我的插件"}}}}
                """);
            Assert.Equal("tipcl-plugin.json", PluginManifest.FileName);
            Assert.Equal(install, dirs.PluginDir(id));
            Assert.Equal(data, dirs.DataDir(id));
            Assert.Equal(Path.Combine(home.FullName, "plugin-logs", id + ".log"), dirs.LogFile(id));
            Assert.Equal(state, dirs.StateFile);
            var store = new PluginStateStore(dirs.StateFile);
            var old = Assert.Single(store.All());
            Assert.Equal(id, old.Id);
            Assert.False(old.Enabled);
            store.Update(id, record => record.Enabled = true);
            var saved = Assert.Single(new PluginStateStore(state).All());
            Assert.True(saved.Enabled);
            Assert.Equal("1.2.3", saved.Version);
            Assert.Equal("market", saved.Source);
            Assert.Equal("ui", Assert.Single(saved.GrantedPermissions));
            Assert.Equal(custom, saved.Settings.Get("displayName"));
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }
}
