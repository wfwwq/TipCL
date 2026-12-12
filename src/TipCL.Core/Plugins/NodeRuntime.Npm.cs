using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public static partial class NodeRuntime
{
	public static string FindNpmCli(string nodePath)
	{
		string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(nodePath));
		string[] candidates = new string[3]
		{
			System.IO.Path.Combine(dir, "node_modules", "npm", "bin", "npm-cli.js"),
			System.IO.Path.Combine(dir, "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
			System.IO.Path.Combine(dir, "..", "node_modules", "npm", "bin", "npm-cli.js")
		};
		return candidates.Select(System.IO.Path.GetFullPath).FirstOrDefault(File.Exists);
	}

    // No npm process, npmrc, credentials, alternate origins, binary links, git or install scripts.
    // Work only in fresh extension staging. Nothing becomes executable on installation.
    internal static void InstallLockedDependencies(string dir, string registry, Action<string> log,
        CancellationToken token, Func<Uri, byte[]> fetch = null)
    {
        if (!string.IsNullOrEmpty(registry) && registry.TrimEnd('/') != "https://registry.npmjs.org")
            throw new ValueError("Only the public npm registry is supported.");
        string path = Path.Combine(dir, "package-lock.json");
        if (File.Exists(Path.Combine(dir, "npm-shrinkwrap.json"))) path = Path.Combine(dir, "npm-shrinkwrap.json");
        if (Directory.Exists(Path.Combine(dir, "node_modules")) || !File.Exists(path)
            || new FileInfo(path).Length > 4 * 1024 * 1024
            || PyJson.Loads(File.ReadAllText(path)) is not PyDict root || Py.IntOr(root.Get("lockfileVersion"), 0) is not (2 or 3)
            || root.Get("packages") is not PyDict packages || packages.Get("") is not PyDict)
            throw new ValueError("npm requires a v2/v3 lockfile and a clean node_modules directory.");
        var entries = new List<(string Name, Uri Uri, byte[] Digest)>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in packages.OrderBy(kv => kv.Key.Length))
        {
            token.ThrowIfCancellationRequested();
            if (kv.Key == "") continue;
            if (kv.Value is not PyDict item) throw new ValueError("Invalid npm lock entry.");
            if (Py.Truthy(item.Get("dev"))) continue;
            const string name = @"[a-z0-9][a-z0-9._-]{0,127}";
            string resolved = Py.S(item.Get("resolved"));
            string integrity = Py.S(item.Get("integrity"));
            if (entries.Count >= 128 || kv.Key.Length > 512 || !unique.Add(kv.Key)
                || !Regex.IsMatch(kv.Key, @"\Anode_modules/(?:@" + name + "/)?" + name + @"(?:/node_modules/(?:@" + name + "/)?" + name + @")*\z")
                || kv.Key.Split('/').Any(k => k.EndsWith('.')) || Py.Truthy(item.Get("hasInstallScript")) || Py.Truthy(item.Get("link"))
                || !Regex.IsMatch(resolved, @"\Ahttps://registry\.npmjs\.org/(?:@" + name + "/)?" + name + @"/-/[a-zA-Z0-9._+-]{1,260}\.tgz\z")
                || !Regex.IsMatch(integrity, @"\Asha512-[A-Za-z0-9+/]{86}==\z"))
                throw new ValueError("Unpinned, scripted or unsupported npm package: " + kv.Key);
            entries.Add((kv.Key, new Uri(resolved), Convert.FromBase64String(integrity[7..])));
        }
        using var client = DownloadClient();
        long compressed = 0, remaining = 256L << 20;
        int files = 0;
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            log?.Invoke("npm · " + item.Name);
            byte[] blob = fetch?.Invoke(item.Uri) ?? Fetch(client, item.Uri, 32 << 20, token);
            if ((compressed += blob.Length) > (128L << 20) ||
                !CryptographicOperations.FixedTimeEquals(item.Digest, SHA512.HashData(blob)))
                throw new ValueError("npm SHA-512 or size check failed: " + item.Name);
            string target = Path.Combine(dir, item.Name);
            if (Directory.Exists(target)) throw new ValueError("Conflicting npm package path.");
            using var gzip = new GZipStream(new MemoryStream(blob), CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (tar.GetNextEntry() is { } file)
            {
                token.ThrowIfCancellationRequested();
                if (file.EntryType == TarEntryType.Directory) continue;
                if (++files > 30000 || (remaining -= file.Length) < 0 || file.Name.Length > 512 ||
                    file.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    || !file.Name.StartsWith("package/", StringComparison.Ordinal) || file.Name.Contains('\\')
                    || file.Name.Contains(':') || file.Name.Any(char.IsControl)
                    || file.Name.Split('/').Any(k => k is "." or ".." or "" || k.EndsWith('.') || k.EndsWith(' ')))
                    throw new ValueError("Invalid npm archive path, type or size.");
                string output = Path.Combine(target, file.Name["package/".Length..]);
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.DataStream?.CopyTo(stream);
            }
            if (!File.Exists(Path.Combine(target, "package.json"))) throw new ValueError("Missing npm package.json.");
        }
    }
}
