using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class B01ReadEntryTests
{
    private const string SampleId = "rule-save-presentation";
    private static readonly string[] Alphabetical = { B01ReadFixture.SharedFolder, B01ReadFixture.SameScopeFolder };
    private static readonly string[] NewestFirst = { B01ReadFixture.SameScopeFolder, B01ReadFixture.SharedFolder };

    // Delegate to the actual application API, not a synthetic response source.
    private sealed class ApiBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default) =>
            InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }

    [Fact]
    public Task LocalApiAiAndValidatedLauncherBackendFollowTheSelectedReadPolicy() =>
        TestApp.RunAsync(async () =>
        {
            using var fixture = new B01ReadFixture();
            fixture.RequireNoRecoveryArtifacts();
            var beforeHook = PluginHooks.OnFailure;
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(fixture.Home));
            var bridge = new PluginLauncherBackend(InProcessApi.Instance);
            var runner = new ToolRunner(new ApiBackend()) { PermissionMode = "plan", Instance = B01ReadFixture.InstanceName };
            try
            {
                await Check(Alphabetical);
                ApproveSample(fixture, plugins, host);
                await Check(NewestFirst);
                plugins.SetEnabled(SampleId, false);
                Assert.Contains(BusinessServices.Saves, host.Pending);
                await Check(Alphabetical);
                host.Select(BusinessServices.Saves, null);
                Assert.DoesNotContain(BusinessServices.Saves, host.Pending);
                await Check(Alphabetical);
                AssertUnchanged(fixture);
            }
            finally { PluginHooks.OnFailure = beforeHook; }

            async Task Check(string[] expected)
            {
                foreach (string version in new[] { "", B01ReadFixture.IsolatedVersion })
                {
                    var args = PyDict.Of("instance", B01ReadFixture.InstanceName, "version", version);
                    string[] names = version.Length == 0 ? expected : new[] { B01ReadFixture.IsolatedFolder };
                    var apiRows = Assert.IsType<List<object>>(await InProcessApi.Instance.CallAsync<List<object>>("list_saves", args));
                    Assert.Equal(names, Names(apiRows));
                    var bridgeRows = Assert.IsType<List<object>>(bridge.Call("list_saves", args));
                    Assert.Equal(PyJson.Dumps(apiRows), PyJson.Dumps(bridgeRows));
                    foreach (var row in apiRows.Cast<PyDict>())
                    {
                        string game = version.Length == 0 ? fixture.SharedGameDir : fixture.IsolatedGameDir;
                        Assert.Equal(System.IO.Path.Combine(game, "saves", Py.S(row.Get("name"))), Py.S(row.Get("path")));
                        Assert.Equal(new[] { "bytes", "icon", "mtime", "name", "path" }, row.Keys.OrderBy(x => x, StringComparer.Ordinal));
                    }
                    var call = new ToolCall("b01-read", "list_saves", args);
                    var aiRows = Py.ListOr(PyJson.Loads(await runner.RunAsync(call)));
                    Assert.Equal(ToolCallStatus.COMPLETED, call.status);
                    Assert.Equal(names, Names(aiRows));
                    Assert.All(aiRows.Cast<PyDict>(), row =>
                        Assert.Equal(new[] { "bytes", "modified", "name", "size_mb" }, row.Keys.OrderBy(x => x, StringComparer.Ordinal)));
                }
            }
        });

    [Fact]
    public Task McpReadDispatcherRequiresEachConfirmationAndFollowsReadPolicy() =>
        TestApp.RunAsync(async () =>
        {
            using var fixture = new B01ReadFixture();
            fixture.RequireNoRecoveryArtifacts();
            using var extension = ExtensionScope.Use(typeof(McpServer).Assembly);
            var beforeHook = PluginHooks.OnFailure;
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(fixture.Home));
            bool approve = false;
            int confirmations = 0;
            using var server = new McpHttpServer
            {
                RunnerFactory = () => new ToolRunner(new ApiBackend())
                {
                    PermissionMode = "plan",
                    Instance = B01ReadFixture.InstanceName,
                    Confirm = (call, _, _, _) =>
                    {
                        Assert.Equal("list_saves", call.name);
                        confirmations++;
                        return Task.FromResult((approve, false));
                    },
                },
            };
            try
            {
                var denied = await Read("");
                Assert.True(denied.Error);
                Assert.Equal("permission_denied", denied.Text);
                Assert.Equal(1, confirmations);

                approve = true;
                await Check(Alphabetical);
                ApproveSample(fixture, plugins, host);
                await Check(NewestFirst);
                plugins.SetEnabled(SampleId, false);
                Assert.Contains(BusinessServices.Saves, host.Pending);
                await Check(Alphabetical);
                host.Select(BusinessServices.Saves, null);
                await Check(Alphabetical);

                approve = false;
                denied = await Read(B01ReadFixture.IsolatedVersion);
                Assert.True(denied.Error);
                Assert.Equal("permission_denied", denied.Text);
                Assert.Equal(10, confirmations); // Eight permitted reads and two individually denied reads.
                AssertUnchanged(fixture);
            }
            finally { PluginHooks.OnFailure = beforeHook; }

            async Task Check(string[] expected)
            {
                foreach (string version in new[] { "", B01ReadFixture.IsolatedVersion })
                {
                    int before = confirmations;
                    var result = await Read(version);
                    Assert.False(result.Error, result.Text);
                    Assert.Equal(before + 1, confirmations);
                    Assert.Equal(version.Length == 0 ? expected : new[] { B01ReadFixture.IsolatedFolder },
                        Names(Py.ListOr(PyJson.Loads(result.Text))));
                }
            }

            async Task<(bool Error, string Text)> Read(string version)
            {
                string request = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 1, method = "tools/call",
                    @params = new { name = "list_saves", arguments = new { instance = B01ReadFixture.InstanceName, version } },
                });
                // Exercise the real MCP request dispatcher, not socket transport or a native confirmation dialog.
                string? response = await Task.Run(() => server.Dispatch(request));
                Assert.NotNull(response);
                using var json = JsonDocument.Parse(response!);
                var result = json.RootElement.GetProperty("result");
                return (result.GetProperty("isError").GetBoolean(),
                    result.GetProperty("content")[0].GetProperty("text").GetString() ?? "");
            }
        });

    private static string[] Names(IEnumerable<object> rows) => rows.Cast<PyDict>().Select(row => Py.S(row.Get("name"))).ToArray();

    private static void ApproveSample(B01ReadFixture fixture, PluginHost plugins, CompositionHost host)
    {
        var manager = plugins.Management();
        manager.Entries = () => throw new InvalidOperationException("A local B01 fixture must not access a marketplace.");
        using var install = manager.PrepareLocal(ReviewedPlan.Package(fixture.Home, SampleId));
        manager.Execute(install);
        var pending = plugins.StateStore.Get(SampleId);
        Assert.True(pending.RequiresConsent);
        Assert.Empty(pending.GrantedPermissions);
        Assert.Equal("running", plugins.ApproveAndEnable(SampleId, new[] { BusinessServices.Saves },
            pending.ContentHash, ProviderReviewPurpose.SavePresentationV2).Get("state"));
        Assert.False(plugins.Runtime.HostRunning);
        host.Select(BusinessServices.Saves, "community." + SampleId);
    }

    private static void AssertUnchanged(B01ReadFixture fixture)
    {
        fixture.RequireNoRecoveryArtifacts();
        Assert.Equal(fixture.OriginalGameState.OrderBy(x => x.Key, StringComparer.Ordinal),
            fixture.GameState().OrderBy(x => x.Key, StringComparer.Ordinal));
    }
}
