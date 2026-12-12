using System;
using System.Linq;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Sync;
using Xunit;

namespace TipCL.Tests;

public class AdvancedPackTests
{
    [Fact]
    public void OffMeansNoSchemasDispatchOrListenersEvenWhenAssembliesArePresent()
    {
        using var packs = ExtensionScope.Use();
        var names = Tools.Names();
        foreach (string name in new[] { "layout_apply", "preview_rollback", "phone_sync",
            "create_test_instance", "mod_workshop_build", "get_task_status",
            "create_datapack", "create_resourcepack", "write_kubejs_script", "validate_content" })
        {
            Assert.DoesNotContain(name, names);
            Assert.Null(ToolMeta.Get(name));
        }
        foreach (string name in new[] { "get_crash_report", "backup_save", "restore_save_backup" })
            Assert.Contains(name, names);
        Assert.False(McpServer.IsExposed("list_instances"));
        Assert.Contains("-32601", McpServer.Dispatch("""{"jsonrpc":"2.0","method":"tools/list","id":1}"""));
        using var server = new McpHttpServer();
        Assert.False(server.Start(0));
        Assert.Throws<InvalidOperationException>(() => new PhoneClient("127.0.0.1:1", "000000").Ping());
        Assert.NotSame(typeof(Tools).Assembly, typeof(PhoneClient).Assembly);
        Assert.NotSame(typeof(Tools).Assembly, typeof(McpServer).Assembly);
    }

    [Fact]
    public void EnablingMcpDoesNotEnableOtherPacksOrStartTheServer()
    {
        using var packs = ExtensionScope.Use(typeof(McpServer).Assembly);
        Assert.True(McpServer.IsExposed("list_instances"));
        Assert.False(McpServer.Running);
        Assert.False(McpServer.IsExposed("install_local_mod"));
        Assert.Null(ToolMeta.Get("layout_get"));
        Assert.Null(ToolMeta.Get("mod_workshop_create"));
        Assert.Throws<InvalidOperationException>(() => new PhoneClient("127.0.0.1:1", "000000").Ping());
    }

    [Fact]
    public void DevToolsDoNotLeakOutOfTheEnabledSession()
    {
        using var empty = ExtensionScope.Use();
        Assert.DoesNotContain("mod_workshop_create", Tools.Names());
        using (ExtensionScope.Use(typeof(ModDevOps).Assembly))
        {
            Assert.Contains("mod_workshop_create", Tools.Names());
            Assert.NotNull(ToolMeta.Get("create_test_instance"));
            Assert.False(McpServer.IsExposed("list_instances"));
            Assert.DoesNotContain("phone_sync", Tools.Names());
        }
        Assert.Null(ToolMeta.Get("create_test_instance"));
        Assert.DoesNotContain("mod_workshop_create", Tools.Names());
    }
}
