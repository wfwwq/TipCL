#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Official listings are part of the launcher, not assertions made by a third-party
/// index. An external catalog is only a locator for an exact, already pinned build.
/// Neither browsing nor opening an install dialog makes an official network request.
/// </summary>
public sealed class ExtensionMarket
{
    private const string Repository = "wfwwq/TipCL";
    private const int MaxCatalog = 256 * 1024;
    private readonly ExtensionPackStore _store;
    private readonly byte[]? _catalog;
    private readonly string _sourceFile;
    private readonly Func<HttpMessageHandler> _transport;
    private readonly Dictionary<string, int> _sizes = new Dictionary<string, int>();
    private readonly string _tag = "";
    private readonly bool _preview;
    public string CatalogFile => "catalog-" + ExtensionPack.Target + ".json";
    public string? BuildUrl { get; }
    public bool Available => _catalog != null;
    public bool Connected => File.Exists(_sourceFile);
    public bool OnlineSource => _tag.Length > 0 || _preview;
    public string Publisher => Repository;
    public IReadOnlyList<ExtensionPack> Listings => _store.Catalog;

    internal static ExtensionMarket Open(ExtensionPackStore store)
    {
        using var stream = typeof(ExtensionMarket).Assembly.GetManifestResourceStream("TipCL.Extensions.market.json");
        byte[]? data = null;
        if (stream != null && stream.Length <= MaxCatalog)
        {
            using var reader = new BinaryReader(stream);
            data = reader.ReadBytes((int)stream.Length);
        }
        return new ExtensionMarket(store, data);
    }

    internal ExtensionMarket(ExtensionPackStore store, byte[]? data, Func<HttpMessageHandler>? transport = null)
    {
        _store = store;
        _sourceFile = Path.Combine(store.DirectoryPath, "market-source.txt");
        _transport = transport ?? (() => new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        });
        if (data == null || data.Length > MaxCatalog) return; // Ordinary developer build.
        // Parse ONLY the embedded file, never a selected file or a community index.
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("repository").GetString() != Repository ||
            root.GetProperty("target").GetString() != ExtensionPack.Target) return;
        foreach (var item in root.GetProperty("packs").EnumerateArray())
        {
            var pack = Listings.SingleOrDefault(p => p.Id == item.GetProperty("id").GetString());
            int size = item.GetProperty("size").GetInt32();
            if (pack == null || _sizes.ContainsKey(pack.Id) || size <= 0 || size > VerifiedPack.MaxBytes ||
                pack.Sha256.Length != 64 || pack.Sha256 != item.GetProperty("sha256").GetString() ||
                pack.FileName != item.GetProperty("file").GetString() || pack.Version != item.GetProperty("version").GetString() ||
                pack.HostApi != item.GetProperty("hostApi").GetInt32()) return;
            _sizes.Add(pack.Id, size);
        }
        if (_sizes.Count == 0 || _sizes.Count != Listings.Count) return;
        string tag = root.GetProperty("releaseTag").GetString() ?? "";
        bool preview = root.GetProperty("preview").GetBoolean();
        if (tag.Length != 0 && (preview || !Regex.IsMatch(tag, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,95}\z"))) return;
        string run = root.GetProperty("runId").GetString() ?? "";
        if (Regex.IsMatch(run, @"\A[1-9][0-9]{0,19}\z"))
            BuildUrl = "https://github.com/" + Repository + "/actions/runs/" + run;
        _catalog = data;
        _preview = preview;
        _tag = tag;
    }

    public IEnumerable<ExtensionPack> Search(string query)
    {
        string search = (query ?? "").Trim();
        return Listings.Where(p => search.Length == 0 ||
            new[] { Publisher, p.Name, p.NameEn, p.Id, p.Description, p.DescriptionEn }
                .Concat(p.Capabilities).Any(value => value.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0));
    }

    private static InvalidDataException Mismatch() =>
        new InvalidDataException(I18nCore.Tr("目录不匹配。请选择与此启动器同一次构建的官方目录。"));

    private string CheckedDirectory(string path)
    {
        if (_catalog == null || !Path.IsPathRooted(path) || new Uri(path).IsUnc ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Mismatch();
        using var file = File.OpenRead(path);
        if (file.Length != _catalog.Length) throw Mismatch();
        using var reader = new BinaryReader(file);
        if (!reader.ReadBytes(_catalog.Length).SequenceEqual(_catalog)) throw Mismatch();
        return Path.GetDirectoryName(path)!;
    }

    public void Connect(string path)
    {
        string full = Path.GetFullPath(path);
        string directory = CheckedDirectory(full);
        if (!Listings.Any(p => File.Exists(Path.Combine(directory, p.FileName)))) throw Mismatch();
        // Save only a local location. Re-check its bytes every time; never auto-install.
        ExtensionPackStore.WriteAtomic(_sourceFile, Encoding.UTF8.GetBytes(full));
    }

    public void Disconnect()
    {
        if (Connected) File.Delete(_sourceFile);
    }

    public Uri? DownloadUri(ExtensionPack pack)
    {
        if (!Available || !Listings.Contains(pack) || !pack.Compatible) return null;
        if (_preview)
            return new Uri("https://raw.githubusercontent.com/wfwwq/TipCL-market/extension-previews/sha256/" +
                pack.Sha256 + ".tipclx");
        if (_tag.Length > 0)
            return new Uri("https://github.com/" + Repository + "/releases/download/" + _tag + "/" + pack.FileName);
        return null;
    }

    internal string? Adjacent(ExtensionPack pack)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "extensions", pack.FileName);
        return File.Exists(file) ? file : null;
    }

    public async Task<ExtensionPack> InstallAsync(string id, CancellationToken token = default, bool allowDownload = true)
    {
        var pack = Listings.SingleOrDefault(p => p.Id == id);
        if (pack == null || !Available || !pack.Compatible) throw Mismatch();
        token.ThrowIfCancellationRequested();
        string? local;
        if (Connected)
        {
            if (new FileInfo(_sourceFile).Length > 32768) throw Mismatch();
            string directory = CheckedDirectory(File.ReadAllText(_sourceFile));
            local = Path.Combine(directory, pack.FileName);
        }
        else local = Adjacent(pack);
        if (local != null)
        {
            // A corrupt or incomplete local source never falls back to an unexpected download.
            if (!File.Exists(local) || (File.GetAttributes(local) & FileAttributes.ReparsePoint) != 0) throw Mismatch();
            return _store.Install(local, id);
        }
        if (!allowDownload) throw Mismatch(); // A disappearing local file cannot authorize a download.
        var url = DownloadUri(pack) ?? throw new InvalidOperationException(I18nCore.Tr("选择同一次构建的官方目录文件。"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var bytes = await FetchAsync(url, _sizes[id], timeout.Token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return _store.InstallVerified(VerifiedPack.Check(bytes, Listings, id));
    }

    private async Task<byte[]> FetchAsync(Uri url, int size, CancellationToken token)
    {
        using var client = new HttpClient(_transport());
        for (int step = 0; step < 2; step++)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (step == 0 && _tag.Length > 0 && (code == 301 || code == 302 || code == 303 || code == 307 || code == 308))
            {
                Uri? next = response.Headers.Location;
                if (next == null || !next.IsAbsoluteUri || next.Scheme != Uri.UriSchemeHttps ||
                    !next.IsDefaultPort || next.UserInfo.Length != 0 || next.Fragment.Length != 0 ||
                    (next.IdnHost != "release-assets.githubusercontent.com" && next.IdnHost != "objects.githubusercontent.com"))
                    throw Mismatch();
                url = next;
                continue;
            }
            long? declared = response.Content.Headers.ContentLength;
            if (code != 200 || (declared.HasValue && declared.Value != size)) throw Mismatch();
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var registration = token.Register(stream.Dispose);
            var bytes = new byte[size];
            int offset = 0;
            while (offset < size)
            {
                int count = await stream.ReadAsync(bytes, offset, size - offset, token).ConfigureAwait(false);
                if (count == 0) throw Mismatch();
                offset += count;
            }
            if (await stream.ReadAsync(new byte[1], 0, 1, token).ConfigureAwait(false) != 0) throw Mismatch();
            return bytes;
        }
        throw Mismatch();
    }
}
