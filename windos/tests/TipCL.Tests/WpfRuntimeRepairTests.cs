using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TipCL.Tests;

public class WpfRuntimeRepairTests
{
    private static readonly Func<string, Uri, string, string, CancellationToken, HttpMessageHandler, Task> Restore =
        Assembly.Load("TipCL").GetType("TipCL.Core.Launcher.WpfRuntimeBundle", true)!
            .GetMethod("Restore", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Uri, string, string, CancellationToken, HttpMessageHandler, Task>>();

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class Responses : HttpMessageHandler
    {
        internal Func<Uri, HttpResponseMessage> Reply = null!;
        internal List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(Reply(request.RequestUri!));
        }
    }

    private sealed class UnboundedTestInput : Stream
    {
        internal long BytesRead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            BytesRead += count;
            return Task.FromResult(count);
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("same-host")]
    [InlineData("github-cdn")]
    [InlineData("cross-host")]
    [InlineData("wrong-github-path")]
    [InlineData("downgrade")]
    [InlineData("wrong-port")]
    [InlineData("userinfo")]
    [InlineData("redirect-loop")]
    [InlineData("cancelled")]
    [InlineData("oversized-length")]
    [InlineData("oversized-stream")]
    [InlineData("wrong-length")]
    [InlineData("wrong-host-pin")]
    [InlineData("wrong-bundle-pin")]
    [InlineData("different-exe")]
    [InlineData("missing-policy")]
    [InlineData("changed-policy")]
    [InlineData("oversized-policy")]
    [InlineData("extra-path")]
    [InlineData("too-many-entries")]
    [InlineData("oversized-central-directory")]
    [InlineData("duplicate")]
    [InlineData("existing-directory")]
    public async Task OnlyBoundedMatchingReleaseDataCanRestoreMissingPolicies(string scenario)
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source != null && !File.Exists(Path.Combine(source.FullName, "shared", "Extensions", "ExtensionHost.targets")))
            source = source.Parent;
        Assert.NotNull(source);
        var policies = Directory.GetDirectories(Path.Combine(source!.FullName, "official"))
            .Select(path => (Name: Path.GetFileName(path) + ".json", Data: File.ReadAllBytes(Path.Combine(path, "default.json"))))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(policies);
        string home = Directory.CreateTempSubdirectory("tipcl-wpf-policy-repair-").FullName;
        try
        {
            var exe = new byte[] { 1, 3, 3, 7 }; // Never executed.
            string host = Path.Combine(home, "TipCL.exe"), runtime = Path.Combine(home, "official-runtime");
            string sentinel = Path.Combine(home, "user.txt");
            File.WriteAllBytes(host, exe);
            File.WriteAllText(sentinel, "preserve me");
            if (scenario == "existing-directory") Directory.CreateDirectory(runtime);
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Put(string name, byte[] data)
                {
                    using var entry = archive.CreateEntry(name).Open();
                    entry.Write(data);
                }
                Put("TipCL.exe", scenario == "different-exe" ? new byte[] { 1, 3, 3, 8 } : exe);
                for (int i = 0; i < policies.Length; ++i)
                {
                    if (i == 0 && scenario == "missing-policy") continue;
                    Put("official-runtime/" + policies[i].Name, i == 0
                        ? (scenario == "changed-policy" ? new byte[] { 123, 125 }
                            : scenario == "oversized-policy" ? new byte[65537] : policies[i].Data)
                        : policies[i].Data);
                }
                if (scenario == "extra-path") Put("official-runtime/../user.txt", new byte[] { 9 });
                if (scenario == "too-many-entries")
                {
                    Put("official-runtime/", Array.Empty<byte>());
                    Put("extra.txt", new byte[] { 9 });
                }
                if (scenario == "oversized-central-directory") Put(new string('x', 60000), new byte[] { 9 });
                if (scenario == "duplicate") Put("TipCL.exe", exe);
            }
            byte[] bytes = zip.ToArray();
            long limit = exe.Length + policies.Length * 65536L + 131072L;
            var unbounded = new UnboundedTestInput();
            string hostPin = scenario == "wrong-host-pin" ? new string('0', 64) : Hash(exe);
            string zipPin = scenario == "wrong-bundle-pin" ? new string('0', 64) : Hash(bytes);
            var uri = new Uri(scenario switch
            {
                "github-cdn" => "https://github.com/wfwwq/TipCL/releases/download/vN/TipCL-wpf.zip",
                "wrong-github-path" => "https://github.com/unrelated/project/releases/download/vN/TipCL-wpf.zip",
                _ => "https://release.example.invalid/start"
            });
            using var transport = new Responses();
            transport.Reply = address =>
            {
                string? redirect = scenario switch
                {
                    "redirect-loop" => "/start",
                    "same-host" when address.AbsolutePath == "/start" => "/archive",
                    "cross-host" => "https://other.example.invalid/archive",
                    "github-cdn" or "wrong-github-path" when address.Host == "github.com" =>
                        "https://release-assets.githubusercontent.com/archive",
                    "downgrade" => "http://release.example.invalid/archive",
                    "wrong-port" => "https://release.example.invalid:444/archive",
                    "userinfo" => "https://user@release.example.invalid/archive",
                    _ => null
                };
                if (redirect != null)
                {
                    var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                    response.Headers.Location = new Uri(redirect, UriKind.RelativeOrAbsolute);
                    return response;
                }
                var content = new StreamContent(scenario is "oversized-length" or "oversized-stream"
                    ? unbounded : new MemoryStream(bytes));
                if (scenario == "oversized-length") content.Headers.ContentLength = limit + 1;
                if (scenario == "wrong-length") content.Headers.ContentLength = bytes.Length + 1;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            };
            using var cancel = new CancellationTokenSource();
            if (scenario == "cancelled") cancel.Cancel();
            Task Run() => Restore(home, uri, hostPin, zipPin, cancel.Token, transport);

            if (scenario is "valid" or "same-host" or "github-cdn")
            {
                await Run();
                Assert.Equal(policies.Length, Directory.GetFiles(runtime).Length);
                foreach (var p in policies) Assert.Equal(p.Data, File.ReadAllBytes(Path.Combine(runtime, p.Name)));
                Assert.Equal(scenario == "valid" ? 1 : 2, transport.Requests.Count);
            }
            else if (scenario == "existing-directory")
            {
                await Assert.ThrowsAsync<IOException>(Run);
                Assert.Empty(Directory.GetFileSystemEntries(runtime));
                Assert.Empty(transport.Requests);
            }
            else
            {
                if (scenario == "cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
                else await Assert.ThrowsAsync<InvalidDataException>(Run);
                Assert.False(Directory.Exists(runtime));
                if (scenario is "cancelled" or "wrong-host-pin") Assert.Empty(transport.Requests);
                if (scenario is "cross-host" or "wrong-github-path" or "downgrade" or "wrong-port" or "userinfo")
                    Assert.Single(transport.Requests);
                if (scenario == "redirect-loop") Assert.Equal(4, transport.Requests.Count);
                if (scenario == "oversized-length") Assert.Equal(0L, unbounded.BytesRead);
                if (scenario == "oversized-stream") Assert.Equal(limit + 1, unbounded.BytesRead);
            }
            Assert.Equal(exe, File.ReadAllBytes(host));
            Assert.Equal("preserve me", File.ReadAllText(sentinel));
            Assert.Empty(Directory.GetDirectories(home, ".tipcl-runtime-*"));
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [Theory]
    [InlineData("manifest-valid")]
    [InlineData("manifest-cross-origin")]
    [InlineData("manifest-downgrade")]
    [InlineData("manifest-oversized-length")]
    [InlineData("manifest-oversized-stream")]
    public async Task RepairMetadataIsAlsoBoundedAndDoesNotFollowMirrors(string scenario)
    {
        var read = Assembly.Load("TipCL").GetType("TipCL.Core.Launcher.WpfRuntimeBundle", true)!
            .GetMethod("ReadManifest", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Uri, CancellationToken, HttpMessageHandler, Task<string>>>();
        var host = new Uri("https://raw.githubusercontent.com/wfwwq/TipCL/main/update.json");
        const string json = "{\"version\":\"1.2.3\"}";
        var unbounded = new UnboundedTestInput();
        using var transport = new Responses();
        transport.Reply = _ =>
        {
            if (scenario == "manifest-valid")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            if (scenario is "manifest-cross-origin" or "manifest-downgrade")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri(scenario == "manifest-cross-origin"
                    ? "https://mirror.example.invalid/update.json" : "http://raw.githubusercontent.com/update.json");
                return redirect;
            }
            var content = new StreamContent(unbounded);
            if (scenario == "manifest-oversized-length") content.Headers.ContentLength = 65537;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };
        Task<string> Run() => read(host, CancellationToken.None, transport);
        if (scenario == "manifest-valid") Assert.Equal(json, await Run());
        else await Assert.ThrowsAsync<InvalidDataException>(Run);
        Assert.Single(transport.Requests);
        if (scenario == "manifest-oversized-length") Assert.Equal(0L, unbounded.BytesRead);
        if (scenario == "manifest-oversized-stream") Assert.Equal(65537L, unbounded.BytesRead);
    }
}
