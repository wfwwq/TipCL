using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginConfigResetTests
{
    [Theory]
    [InlineData("limit", 12L, 7L)]
    [InlineData("mode", "custom", "standard")]
    public void ClearingAnOverrideRestoresTheManifestDefaultAfterReopen(string key, object value, object expected)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        try
        {
            var folder = Directory.CreateDirectory(dirs.PluginDir("sample")).FullName;
            File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), """
                {"id":"sample","version":"1.0.0","runtime":"node","main":"main.js",
                 "config":{"limit":{"type":"integer","default":7,"min":1},
                           "mode":{"type":"string","enum":["standard","custom"],"default":"standard"}}}
                """);
            manager.Discover(); // Metadata only: no script exists or is started.
            var plugin = manager.Require("sample");
            manager.SetConfig("sample", key, value);
            Assert.Equal(value, manager.EffectiveConfig(plugin)[key]);
            manager.SetConfig("sample", key, null);
            Assert.Equal(expected, manager.EffectiveConfig(plugin)[key]);
            var persisted = new PluginStateStore(dirs.StateFile).Get("sample");
            Assert.False(persisted.Config.ContainsKey(key));
            Assert.False(persisted.Enabled);
            Assert.Throws<ValueError>(() => manager.SetConfig("sample", "undeclared", null));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }
}
