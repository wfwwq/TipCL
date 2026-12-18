using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Core.Launcher;

/// <summary>Restore shipped policies beside a matching WPF executable. Never update an exe here.</summary>
internal static class WpfRuntimeBundle
{
    private const string Prefix = "official-runtime/";
    private const int MaxPolicyBytes = 64 * 1024;
    private const int ZipOverhead = 128 * 1024;
    private const int MaxHostBytes = 16 * 1024 * 1024;

    internal static bool Missing(string directory)
    {
        try { File.GetAttributes(Path.Combine(directory, "official-runtime")); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static bool IsReleaseUri(Uri uri) => uri != null && uri.IsAbsoluteUri &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private static string Digest(Stream stream, long length, CancellationToken token)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[32768];
        long remaining = length;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining + 1));
            if (read == 0) break;
            remaining -= read;
            if (remaining < 0) throw new InvalidDataException("Unexpected decompressed length in runtime repair.");
            sha.TransformBlock(buffer, 0, read, buffer, 0);
        }
        if (remaining != 0) throw new InvalidDataException("Truncated input in runtime repair.");
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
    }

    internal static async Task Restore(string installation, Uri origin, string hostPin, string zipPin,
        CancellationToken token, HttpMessageHandler transport = null)
    {
        if (!IsReleaseUri(origin)) throw new InvalidDataException("Runtime repair requires an HTTPS release URL.");
        if (!Missing(installation)) throw new IOException("An existing official-runtime must be left untouched.");
        string exe = Path.Combine(installation, "TipCL.exe");
        if ((File.GetAttributes(installation) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(exe) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installed launcher is not a regular file or directory.");
        using var installed = File.OpenRead(exe);
        long hostBytes = installed.Length;
        if (hostBytes <= 0 || hostBytes > MaxHostBytes || Digest(installed, hostBytes, token) != hostPin)
            throw new InvalidDataException("Installed TipCL.exe does not match the bounded WPF release.");

        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var inventory = typeof(WpfRuntimeBundle).Assembly.GetManifestResourceStream("TipCL.OfficialRuntimeInventory"))
        {
            if (inventory == null) throw new InvalidDataException("Missing embedded policy inventory.");
            using var lines = new StreamReader(inventory);
            string line;
            while ((line = lines.ReadLine()) != null)
            {
                int separator = line.IndexOf('=');
                if (separator < 0 || !line.StartsWith(Prefix, StringComparison.Ordinal))
                    throw new InvalidDataException("Invalid embedded policy inventory.");
                expected.Add(line.Substring(0, separator), line.Substring(separator + 1));
            }
        }
        if (expected.Count == 0 || expected.Count > 64) throw new InvalidDataException("Invalid policy count.");
        // Prior portable host ~5.8 MB; 38 real policies total ~15 KB (largest ~5.5 KB).
        // Leave room for policy growth and incompressible data without accepting a generic archive.
        long zipLimit = hostBytes + (long)expected.Count * MaxPolicyBytes + ZipOverhead;
        string temp = Path.Combine(Path.GetTempPath(), ".tipcl-runtime-" + Guid.NewGuid().ToString("N"));
        using var source = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 32768,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await Download(origin, source, zipLimit, TimeSpan.FromSeconds(45), token, transport).ConfigureAwait(false);
        source.Position = 0;
        if (Digest(source, source.Length, token) != zipPin)
            throw new InvalidDataException("Portable ZIP does not match its release digest.");

        // The portable writer emits small, single-volume, comment-free ZIPs. Bound both the
        // declared count and the central-directory bytes before ZipArchive materializes entries.
        if (source.Length < 22) throw new InvalidDataException("Truncated portable ZIP.");
        source.Position = source.Length - 22;
        using var tail = new BinaryReader(source, System.Text.Encoding.UTF8, leaveOpen: true);
        if (tail.ReadUInt32() != 0x06054b50 || tail.ReadUInt16() != 0 || tail.ReadUInt16() != 0)
            throw new InvalidDataException("Unsupported portable ZIP directory.");
        int localCount = tail.ReadUInt16(), count = tail.ReadUInt16();
        long directoryBytes = tail.ReadUInt32(), offset = tail.ReadUInt32();
        if (count < expected.Count + 1 || count > expected.Count + 2 || localCount != count ||
            directoryBytes > count * 1024 || offset + directoryBytes != source.Length - 22 || tail.ReadUInt16() != 0)
            throw new InvalidDataException("Portable ZIP directory exceeds the release layout.");
        source.Position = 0;
        using var archive = new ZipArchive(source, ZipArchiveMode.Read);
        if (archive.Entries.Count != count) throw new InvalidDataException("Wrong portable ZIP entry count.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if (!seen.Add(entry.FullName)) throw new InvalidDataException("Duplicate portable ZIP entry.");
            if (entry.FullName == "TipCL.exe")
            {
                if (entry.Length != hostBytes) throw new InvalidDataException("ZIP contains a different launcher.");
                using var binary = entry.Open();
                if (Digest(binary, hostBytes, token) != hostPin)
                    throw new InvalidDataException("ZIP contains a different launcher.");
            }
            else if (entry.FullName == Prefix && entry.Length == 0) { }
            else if (!expected.ContainsKey(entry.FullName) || entry.Length <= 0 || entry.Length > MaxPolicyBytes)
                throw new InvalidDataException("Unexpected or invalid policy in portable ZIP: " + entry.FullName);
        }
        if (!seen.Contains("TipCL.exe") || !seen.IsSupersetOf(expected.Keys))
            throw new InvalidDataException("Incomplete portable ZIP.");

        string staging = Path.Combine(installation, ".tipcl-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var policy in expected)
            {
                var entry = archive.GetEntry(policy.Key);
                using var input = entry.Open();
                using var reader = new BinaryReader(input);
                byte[] data = reader.ReadBytes(checked((int)entry.Length + 1));
                if (data.Length != entry.Length) throw new InvalidDataException("Truncated or oversized policy.");
                using var payload = new MemoryStream(data, writable: false);
                if (!string.Equals(Digest(payload, entry.Length, token), policy.Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Policy does not match the installed launcher: " + policy.Key);
                using var output = new FileStream(Path.Combine(staging, policy.Key.Substring(Prefix.Length)), FileMode.CreateNew);
                output.Write(data, 0, data.Length);
            }
            token.ThrowIfCancellationRequested();
            // Same volume; a directory created between confirmation and this point is never replaced.
            Directory.Move(staging, Path.Combine(installation, "official-runtime"));
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    internal static async Task<string> ReadManifest(Uri origin, CancellationToken token, HttpMessageHandler transport = null)
    {
        using var text = new MemoryStream();
        await Download(origin, text, 64 * 1024, TimeSpan.FromSeconds(12), token, transport).ConfigureAwait(false);
        text.Position = 0;
        using var reader = new StreamReader(text);
        return reader.ReadToEnd();
    }

    private static async Task Download(Uri origin, Stream target, long limit, TimeSpan timeout,
        CancellationToken cancellation, HttpMessageHandler transport)
    {
        if (!IsReleaseUri(origin)) throw new InvalidDataException("Runtime repair requires an HTTPS release URL.");
        using var client = new HttpClient(transport ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None
        });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        Uri url = origin;
        for (int redirects = 0; ; ++redirects)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
            {
                var location = response.Headers.Location;
                if (redirects == 3 || location == null || !Uri.TryCreate(url, location, out var next) ||
                    !IsReleaseUri(next) || (!next.IdnHost.Equals(url.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                    !(url.IdnHost == "github.com" && url.AbsolutePath.StartsWith("/wfwwq/TipCL/releases/download/", StringComparison.Ordinal) &&
                      next.IdnHost == "release-assets.githubusercontent.com")))
                    throw new InvalidDataException("Unapproved portable ZIP redirect.");
                url = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            long? advertised = response.Content.Headers.ContentLength;
            if (advertised > limit || advertised == 0) throw new InvalidDataException("Portable ZIP download exceeds its release size.");
            using var cancel = token.Register(response.Dispose);
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[32768];
            long downloaded = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, limit - downloaded + 1), token).ConfigureAwait(false);
                if (read == 0) break;
                downloaded += read;
                if (downloaded > limit) throw new InvalidDataException("Portable ZIP download exceeds its release size.");
                await target.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
            }
            if (downloaded == 0 || (advertised.HasValue && downloaded != advertised.Value))
                throw new InvalidDataException("Truncated portable ZIP download.");
            return;
        }
    }
}
