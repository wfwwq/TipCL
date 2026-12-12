#nullable enable
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Core.Launcher.Ai;

/// <summary>No arbitrary file paths, command arguments or hidden fields in incoming list requests.</summary>
internal static class McpListArguments
{
    internal static bool TryRead(string name, JsonElement parameters, out string json)
    {
        json = "{}";
        if (!parameters.TryGetProperty("arguments", out var args)) return true;
        if (args.ValueKind != JsonValueKind.Object || args.GetRawText().Length > 400) return false;
        var keys = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var property in args.EnumerateObject())
        {
            if (name == "list_instances" || !keys.Add(property.Name) ||
                !(property.Name == "instance" || (property.Name == "version" && name == "list_saves")) ||
                property.Value.ValueKind != JsonValueKind.String) return false;
            string value = property.Value.GetString() ?? "";
            if (value.Length > 96 || value != value.Trim() || value == "." || value == ".." ||
                value.Any(c => char.IsControl(c) || c is '/' or '\\' or ':' ||
                    char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                return false;
        }
        json = args.GetRawText();
        return true;
    }
}

/// <summary>One user-selected HTTPS origin, one approved read. No legacy command settings,
/// model-controlled addresses, remote instructions, credentials, cookies, redirects or proxy.</summary>
internal sealed class McpReader
{
    internal static string Label(string zh, string en) => I18nCore.CurrentLanguage() == "en" ? en : zh;
    internal static string[] Lists => new[] { "list_instances", "list_installed_versions", "list_mods", "list_saves" };
    private readonly Func<Uri, Task<HttpMessageHandler>> _connect;

    internal McpReader() : this(ConnectAsync) { }

    // Offline tests inject a protocol peer, never a real network operation.
    internal McpReader(Func<Uri, Task<HttpMessageHandler>> connect) => _connect = connect;

    internal static bool ValidAddress(string address, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrEmpty(address) || address.Length > 270 || address.Any(c => c > 127 || char.IsControl(c)) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var value) ||
            value.HostNameType != UriHostNameType.Dns || value.IsLoopback ||
            !value.Host.Contains(".") || value.Host.EndsWith(".", StringComparison.Ordinal) ||
            !address.Equals("https://" + value.IdnHost + "/mcp", StringComparison.OrdinalIgnoreCase) ||
            value.AbsolutePath != "/mcp") return false;
        if (new[] { ".local", ".localhost", ".internal", ".lan", ".home", ".localdomain" }
            .Any(suffix => value.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) return false;
        uri = value;
        return true;
    }

    internal static bool PublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8);
        return ip.AddressFamily == AddressFamily.InterNetwork && b[0] is > 0 and < 224 and not 10 and not 127
            && !(b[0] == 100 && b[1] is >= 64 and < 128)
            && !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] is 0 or 168) && !(b[0] == 198 && b[1] is 18 or 19)
            && !(b[0] == 198 && b[1] == 51 && b[2] == 100)
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    private static async Task<HttpMessageHandler> ConnectAsync(Uri endpoint)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(endpoint.IdnHost).ConfigureAwait(false);
        if (addresses.Length == 0 || !addresses.All(PublicAddress)) throw new InvalidOperationException();
        return new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            UseDefaultCredentials = false, AutomaticDecompression = DecompressionMethods.None
        };
    }

    internal async Task<string> ReadAsync(string address, string name, Func<string, Task<bool>> confirm)
    {
        string denied = Label("未授权读取。", "Read not permitted.");
        if (!McpServer.IsExposed(name) || !Lists.Contains(name)) return denied;
        if (!ValidAddress(address, out var endpoint) || endpoint == null)
            return Label("请使用受信任的公开 HTTPS 域名，格式 https://example.com/mcp，不含密钥或参数。",
                "Use a trusted public URL like https://example.com/mcp without credentials or parameters.");
        try
        {
            if (!await confirm(Label($"仅本次向 {endpoint.AbsoluteUri} 查询 {name}。不会发送本机游戏资料、登录信息或聊天内容。",
                $"Read {name} from {endpoint.AbsoluteUri} once? No game, account or chat data will be sent.")).ConfigureAwait(false)
                || !McpServer.IsExposed(name)) return denied;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var client = new HttpClient(await _connect(endpoint).ConfigureAwait(false))
                { MaxResponseContentBufferSize = 65536 };
            string? session = null;
            async Task<JsonElement> Send(int id, string method, object parameters)
            {
                if (!McpServer.IsExposed(name)) throw new InvalidOperationException();
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                req.Headers.Add("Accept", "application/json, text/event-stream");
                if (id != 1) req.Headers.Add("MCP-Protocol-Version", McpServer.ProtocolVersion);
                if (session != null) req.Headers.Add("Mcp-Session-Id", session);
                string json = id == 0
                    ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method })
                    : JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                using var res = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode || res.RequestMessage?.RequestUri != endpoint)
                    throw new InvalidOperationException();
                if (id == 0) return default;
                if (res.Content.Headers.ContentType?.MediaType != "application/json")
                    throw new InvalidOperationException();
                if (id == 1 && res.Headers.TryGetValues("Mcp-Session-Id", out var values))
                {
                    session = values.Single();
                    if (session.Length is < 1 or > 128 || session.Any(c => c < 33 || c > 126))
                        throw new InvalidOperationException();
                }
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                var root = doc.RootElement;
                if (root.GetProperty("jsonrpc").GetString() != "2.0" || root.GetProperty("id").GetInt32() != id
                    || root.TryGetProperty("error", out _)) throw new InvalidOperationException();
                return root.GetProperty("result").Clone();
            }

            var init = await Send(1, "initialize", new
            {
                protocolVersion = McpServer.ProtocolVersion, capabilities = new { },
                clientInfo = new { name = "TipCL", version = "1.0" }
            }).ConfigureAwait(false);
            if (init.GetProperty("protocolVersion").GetString() != McpServer.ProtocolVersion) return denied;
            await Send(0, "notifications/initialized", new { }).ConfigureAwait(false);
            var catalog = await Send(2, "tools/list", new { }).ConfigureAwait(false);
            var tool = catalog.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == name);
            if (!tool.TryGetProperty("annotations", out var annotations)
                || !annotations.TryGetProperty("readOnlyHint", out var read) || read.ValueKind != JsonValueKind.True
                || (annotations.TryGetProperty("destructiveHint", out var destroy) && destroy.ValueKind != JsonValueKind.False))
                return denied;
            var result = await Send(3, "tools/call", new { name, arguments = new { } }).ConfigureAwait(false);
            if (result.TryGetProperty("isError", out var error) && error.ValueKind != JsonValueKind.False) return denied;
            string text = string.Join("\n", result.GetProperty("content").EnumerateArray()
                .Where(item => item.GetProperty("type").GetString() == "text")
                .Select(item => item.GetProperty("text").GetString()));
            // Plain text only. No links, console output, AI ingestion or further tool requests.
            return Label("远程返回（不受信任）\n", "Remote text (untrusted)\n") + (text.Length <= 4096 ? text : text.Substring(0, 4096) + "…");
        }
        catch (Exception)
        {
            return Label("读取失败。请检查 HTTPS 服务、协议版本和只读权限。",
                "Read failed. Check the HTTPS service, protocol version and read-only permissions.");
        }
    }
}
