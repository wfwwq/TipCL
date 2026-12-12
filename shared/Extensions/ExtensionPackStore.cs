using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Desired on-disk state; Active is the immutable state of this session.</summary>
public sealed class ExtensionPackStatus
{
    public ExtensionPack Manifest { get; internal set; }
    public bool Installed { get; internal set; }
    public bool Enabled { get; internal set; }
    public bool HasSavedData { get; internal set; }
    public bool Active { get; internal set; }
    public string Problem { get; internal set; } = "";
    public bool RestartRequired => Active != Enabled;
}

/// <summary>
/// First-party packs use a separate storage lane. A legacy plugin with the same id never grants
/// access. Missing or incompatible packages fail closed. No migration deletes user settings.
/// </summary>
public sealed class ExtensionPackStore
{
    private readonly string _directory;
    private readonly string _home;
    internal string DirectoryPath => _directory;
    public IReadOnlyList<ExtensionPack> Catalog { get; }
    private readonly object _gate = new object();
    private readonly Dictionary<string, VerifiedPack> _active = new Dictionary<string, VerifiedPack>();
    private readonly Dictionary<string, string> _failures = new Dictionary<string, string>();

    internal ExtensionPackStore(PluginDirs dirs, IReadOnlyList<ExtensionPack> catalog)
    {
        Catalog = catalog;
        _home = dirs.Home;
        _directory = Path.Combine(_home, "extensions", ExtensionPack.Target);
        foreach (var pack in Catalog)
        {
            if (!File.Exists(Marker(pack))) continue;
            try
            {
                if (WantsEnabled(pack))
                    _active.Add(pack.Id, VerifiedPack.Read(Archive(pack), Catalog, pack.Id));
            }
            catch (Exception ex) { _failures[pack.Id] = ex.Message; }
        }
    }

    private ExtensionPack Find(string id) => Catalog.FirstOrDefault(x => x.Id == id)
        ?? throw new ArgumentException(I18nCore.Tr("未知的官方扩展。"), nameof(id));
    private string Archive(ExtensionPack pack) => Path.Combine(_directory, pack.Id + ".tipclx");
    private string Marker(ExtensionPack pack) => Path.Combine(_directory, pack.Id + ".enabled");
    private bool WantsEnabled(ExtensionPack pack) => pack.Sha256.Length == 64 &&
        File.Exists(Marker(pack)) && File.ReadAllText(Marker(pack)) == pack.Sha256;
    internal VerifiedPack? Active(string id) => _active.TryGetValue(id, out var result) ? result : null;

    internal void RecordFailure(string id, string message)
    {
        lock (_gate) _failures[id] = message;
    }

    // Presence only: don't deserialize phone pairing secrets or MCP command settings.
    private bool HasSavedData(string id) => id switch
    {
        ExtensionPacks.Layout => File.Exists(Path.Combine(_home, "ui_layout_v2.json")) ||
            File.Exists(Path.Combine(_home, "ui_page_layouts.json")),
        ExtensionPacks.Wallpaper => Directory.Exists(Path.Combine(_home, "wallpapers", "dynamic")),
        ExtensionPacks.Mcp => File.Exists(Path.Combine(_home, "mcp_server.json")),
        ExtensionPacks.PhoneSync => File.Exists(Path.Combine(_home, "phone_link.json")),
        ExtensionPacks.TimeMachine => Directory.Exists(Path.Combine(_home, "timemachine")),
        _ => false
    };

    public ExtensionPackStatus Status(string id)
    {
        lock (_gate)
        {
            var pack = Find(id);
            var status = new ExtensionPackStatus
            {
                Manifest = pack, Installed = File.Exists(Archive(pack)),
                Active = Active(id) != null, HasSavedData = HasSavedData(id)
            };
            try
            {
                if (status.Installed)
                {
                    VerifiedPack.Read(Archive(pack), Catalog, id);
                    status.Enabled = WantsEnabled(pack);
                }
                if (_failures.TryGetValue(id, out var error)) status.Problem = error;
            }
            catch (Exception ex) { status.Problem = ex.Message; }
            return status;
        }
    }

    // Atomic replacement retains the previous package on failure. An enable grant is bound
    // to one archive hash; a different build cannot inherit the permission.
    public ExtensionPack Install(string path, string? expectedId = null)
        => InstallVerified(VerifiedPack.Read(path, Catalog, expectedId));

    internal ExtensionPack InstallVerified(VerifiedPack package)
    {
        lock (_gate)
        {
            var pack = package.Manifest;
            if (!Catalog.Contains(pack)) throw new InvalidDataException("Unknown package.");
            if (!File.Exists(Archive(pack))) DeleteIfExists(Marker(pack));
            package.Save(Archive(pack));
            _failures.Remove(pack.Id);
            return pack;
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (_gate)
        {
            var pack = Find(id);
            if (enabled)
            {
                VerifiedPack.Read(Archive(pack), Catalog, id);
                WriteAtomic(Marker(pack), Encoding.ASCII.GetBytes(pack.Sha256));
            }
            else DeleteIfExists(Marker(pack));
        }
    }

    public void Uninstall(string id)
    {
        lock (_gate)
        {
            var pack = Find(id);
            DeleteIfExists(Marker(pack));
            DeleteIfExists(Archive(pack));
            _failures.Remove(id);
            // Remove only this package's generated asset cache. Never delete plugin-data,
            // launcher preferences, a linked development directory, saves, or user wallpapers.
            if (Directory.Exists(_directory))
                foreach (var file in Directory.EnumerateFiles(_directory, pack.Id + ".asset-*"))
                    File.Delete(file);
        }
    }

    internal string? AssetPath(string id, string relative)
    {
        var package = Active(id);
        var bytes = package?.Asset(relative);
        if (bytes == null) return null;
        string hash = VerifiedPack.Hash(bytes);
        string path = Path.Combine(_directory, id + ".asset-" + hash + Path.GetExtension(relative));
        lock (_gate)
        {
            if (!File.Exists(path) || VerifiedPack.Hash(File.ReadAllBytes(path)) != hash)
                WriteAtomic(path, bytes);
            return path;
        }
    }

    private static void DeleteIfExists(string file)
    {
        if (File.Exists(file)) File.Delete(file);
    }

    internal static void WriteAtomic(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { DeleteIfExists(tmp); }
    }
}
