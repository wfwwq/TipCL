using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(GlobalStateCollection.Name)]
public sealed class TimeMachineConsentTests
{
    private sealed class Backend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => throw new InvalidOperationException("A refused write must never reach the backend.");
    }

    [Fact]
    public async Task WorldWritesCannotInheritConsent()
    {
        using var scope = ExtensionScope.Use(typeof(RollbackService).Assembly);
        var previous = Config.CONFIG.Get("ai_permission_dont_ask");
        var rules = Config.CONFIG.Get("ai_permission_rules");
        try
        {
            Config.CONFIG.Set("ai_permission_dont_ask", true);
            Config.CONFIG.Set("ai_permission_rules", new List<object>());
            foreach (var name in new[] { "rollback_operations", "undo_rollback" })
            {
                var runner = new ToolRunner(new Backend());
                runner.AllowAlways(name);
                Assert.False(runner.IsAllowedAlways(name));
                foreach (var mode in new[] { "default", "acceptEdits", "yolo", "auto", "build", "edit", "bypassPermissions", "dontAsk" })
                {
                    runner.PermissionMode = mode;
                    Assert.Equal("ask", runner.Decide(name).decision);
                }
                runner.PermissionMode = "plan";
                Assert.Equal("deny", runner.Decide(name).decision);
                runner.PermissionMode = "yolo";
                int prompts = 0;
                runner.Confirm = (_, _, _, _) => { prompts++; return Task.FromResult((false, true)); };
                for (int i = 0; i < 2; i++)
                {
                    var result = await runner.RunAsync(new ToolCall("tm" + i, name, PyDict.Of("world", "missing-world")));
                    Assert.Contains("permission_denied", result);
                }
                Assert.Equal(2, prompts);
                Assert.False(runner.IsAllowedAlways(name));
            }
        }
        finally
        {
            Config.CONFIG.Set("ai_permission_dont_ask", previous);
            Config.CONFIG.Set("ai_permission_rules", rules);
        }
    }
}
