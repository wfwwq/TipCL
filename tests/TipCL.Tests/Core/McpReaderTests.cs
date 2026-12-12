using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests;

public class McpReaderTests
{
    private const string Address = "https://games.example.com/mcp";

    [Theory]
    [InlineData("http://games.example.com/mcp")]
    [InlineData("https://games.example.com:8080/mcp")]
    [InlineData("https://games.example.com/mcp?argument=demo")]
    [InlineData("https://user@games.example.com/mcp")]
    [InlineData("https://games.example.com/another")]
    [InlineData("https://game.local/mcp")]
    [InlineData("https://127.0.0.1/mcp")]
    public void OnlyExactPublicHttpsOrigins(string uri)
    {
        Assert.False(McpReader.ValidAddress(uri, out _));
        Assert.True(McpReader.ValidAddress(Address, out var valid));
        Assert.Equal(Address, valid!.AbsoluteUri);
    }

    [Theory]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("192.168.2.5")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.8.8")]
    [InlineData("169.254.0.2")]
    [InlineData("fd00::2")]
    public void PrivateAddressesRejected(string ip) => Assert.False(McpReader.PublicAddress(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("list_mods", """{"instance":"Example","action":"other"}""")]
    [InlineData("list_mods", """{"instance":"Example","instance":"Other"}""")]
    [InlineData("list_instances", """{"version":"1.21.1"}""")]
    [InlineData("list_saves", """{"instance":"one/two"}""")]
    [InlineData("list_saves", """{"instance":false}""")]
    public void IncomingReadRejectsInvalidFieldsBeforeAcquiringABackend(string name, string args)
    {
        using var extensions = ExtensionScope.Use(typeof(McpServer).Assembly);
        string request = $$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{name}}","arguments":{{args}}} }""";
        var result = McpServer.Dispatch(request);
        Assert.NotNull(result);
        Assert.Contains("bad_arguments", result);
    }

    [Fact]
    public async Task DisabledDeniedOrUnknownQueriesNeverReachTheTransport()
    {
        int connections = 0, approvals = 0;
        var reader = new McpReader(_ => { connections++; throw new InvalidOperationException(); });
        Task<bool> Confirm(string prompt) { approvals++; return Task.FromResult(false); }
        using (ExtensionScope.Use())
            await reader.ReadAsync(Address, "list_saves", Confirm);
        using (ExtensionScope.Use(typeof(McpServer).Assembly))
        {
            await reader.ReadAsync(Address, "launch_game", Confirm);
            await reader.ReadAsync(Address, "delete_instance", Confirm);
            await reader.ReadAsync(Address, "list_saves", Confirm);
        }
        Assert.Equal(1, approvals);
        Assert.Equal(0, connections);
    }

    [Theory]
    [InlineData(true, false, 4)]
    [InlineData(false, false, 3)]
    [InlineData(true, true, 1)]
    public async Task OneReadOnlyToolPerUserDecision(bool readOnly, bool redirect, int calls)
    {
        using var extensions = ExtensionScope.Use(typeof(McpServer).Assembly);
        var peer = new Peer { ReadOnly = readOnly, Redirect = redirect };
        var reader = new McpReader(_ => Task.FromResult<HttpMessageHandler>(peer));
        var prompts = new List<string>();
        string result = await reader.ReadAsync(Address, "list_saves", body =>
        {
            prompts.Add(body);
            return Task.FromResult(true);
        });
        Assert.Single(prompts);
        Assert.Contains(Address, prompts[0]);
        Assert.Contains("list_saves", prompts[0]);
        Assert.Equal(calls, peer.Messages.Count);
        Assert.All(peer.Messages, msg => Assert.Equal(Address, msg.uri));
        Assert.DoesNotContain("remote-session", result);
        Assert.DoesNotContain("untrusted-instructions", result);
        if (calls != 4)
        {
            Assert.DoesNotContain("tools/call", peer.Messages.Select(m => m.method));
            return;
        }
        Assert.Contains("WorldOne", result);
        Assert.Equal(new[] { "initialize", "notifications/initialized", "tools/list", "tools/call" },
            peer.Messages.Select(m => m.method));
        Assert.Equal("list_saves", peer.Operation);
        Assert.True(peer.NoArguments);
        Assert.Equal(3, peer.SessionUses);
    }

    // Scripted responses only: tests never resolve a domain or contact a live service.
    private sealed class Peer : HttpMessageHandler
    {
        public bool ReadOnly, Redirect, NoArguments;
        public int SessionUses;
        public string Operation = "";
        public List<(string uri, string method)> Messages { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
            var msg = doc.RootElement;
            string method = msg.GetProperty("method").GetString()!;
            Messages.Add((req.RequestUri!.AbsoluteUri, method));
            if (req.Headers.TryGetValues("Mcp-Session-Id", out var session) && session.Single() == "remote-session")
                SessionUses++;
            var res = new HttpResponseMessage(Redirect ? HttpStatusCode.Redirect : HttpStatusCode.OK)
                { RequestMessage = req };
            if (Redirect)
            {
                res.Headers.Location = new Uri("https://other.example.com/mcp");
                return res;
            }
            if (method == "notifications/initialized") return res;
            if (method == "initialize") res.Headers.Add("Mcp-Session-Id", "remote-session");
            if (method == "tools/call")
            {
                var param = msg.GetProperty("params");
                Operation = param.GetProperty("name").GetString()!;
                NoArguments = !param.GetProperty("arguments").EnumerateObject().Any();
            }
            object result = method switch
            {
                "initialize" => new { protocolVersion = McpServer.ProtocolVersion, instructions = "untrusted-instructions" },
                "tools/list" => new { tools = new[] { new { name = "list_saves", annotations = new { readOnlyHint = ReadOnly } } } },
                _ => new { content = new[] { new { type = "text", text = "WorldOne" } } }
            };
            string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = msg.GetProperty("id").GetInt32(), result });
            res.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return res;
        }
    }
}
