using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Desired on-disk state; Active describes the current session, not an unverified file.</summary>
public sealed class ExtensionPackStatus
{
    public ExtensionPack Manifest { get; internal set; }
    public bool Installed { get; internal set; }
    public string InstalledVersion { get; internal set; } = "";
    public bool UpgradeAvailable { get; internal set; }
    // A known older grant is a preference for the confirmation dialog, never an activation token.
    internal bool PreviouslyEnabled { get; set; }
    public bool Enabled { get; internal set; }
    public bool HasSavedData { get; internal set; }
    public bool Active { get; internal set; }
    public string Problem { get; internal set; } = "";
    internal bool Incomplete { get; set; }
    public bool RestartRequired => Incomplete || Active != Enabled;
}

/// <summary>
/// First-party packs use a separate storage lane. A legacy plugin with the same id never grants
/// access. Missing or incompatible packages fail closed. No migration deletes user settings.
/// </summary>
public sealed partial class ExtensionPackStore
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
            if (!File.Exists(Archive(pack)) || !File.Exists(Marker(pack))) continue;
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
    private bool WantsEnabled(ExtensionPack pack) => HasGrant(pack, pack.Sha256);
    private bool HasGrant(ExtensionPack pack, string hash) => hash.Length == 64 &&
        File.Exists(Marker(pack)) && new FileInfo(Marker(pack)).Length == 64 &&
        (File.GetAttributes(Marker(pack)) & FileAttributes.ReparsePoint) == 0 &&
        File.ReadAllText(Marker(pack)) == hash;
    internal VerifiedPack? Active(string id)
    {
        lock (_gate) return _active.TryGetValue(id, out var result) ? result : null;
    }

    internal void RecordFailure(string id, string message)
    {
        lock (_gate) _failures[id] = message;
    }

    private bool HasIcons()
    {
        try
        {
            var dir = Path.Combine(_home, "instance-icons");
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.icon").Any();
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // Presence only: don't deserialize phone pairing secrets or MCP command settings.
    private bool HasSavedData(string id) => id switch
    {
        ExtensionPacks.TimedWallpaper => new[] { "schedule.json", "day.png", "night.png" }
            .Any(file => File.Exists(Path.Combine(_home, "wallpapers", "timed", file))),
        ExtensionPacks.InstanceIcons => HasIcons(),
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
                Active = Active(id) != null, Incomplete = _unsafe.Contains(id), HasSavedData = HasSavedData(id)
            };
            try
            {
                if (status.Installed)
                {
                    VerifiedPack.Read(Archive(pack), Catalog, id);
                    status.InstalledVersion = pack.Version;
                    status.Enabled = WantsEnabled(pack);
                }
                if (_failures.TryGetValue(id, out var error)) status.Problem = error;
            }
            catch (Exception ex)
            {
                status.Problem = ex.Message;
                string hash = LocalHash(Archive(pack));
                status.InstalledVersion = PreviousPackBuild.Version(pack.Id, hash);
                status.UpgradeAvailable = status.InstalledVersion.Length > 0 && pack.Compatible &&
                    pack.Sha256.Length == 64 && pack.Sha256 != hash;
                if (status.UpgradeAvailable)
                {
                    try { status.PreviouslyEnabled = HasGrant(pack, hash); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return status;
        }
    }

    private static string LocalHash(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= VerifiedPack.MaxBytes &&
                (file.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                using var input = File.OpenRead(path);
                using var reader = new BinaryReader(input);
                if (input.Length <= VerifiedPack.MaxBytes) return VerifiedPack.Hash(reader.ReadBytes((int)input.Length));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    // Atomic replacement retains the previous package on failure. An enable grant is bound
    // to one archive hash; a different build cannot inherit the permission.
    public ExtensionPack Install(string path, string? expectedId = null)
        => InstallVerified(VerifiedPack.Read(path, Catalog, expectedId));

    internal ExtensionPack InstallVerified(VerifiedPack package, ExtensionPackStatus? reviewed = null)
    {
        lock (_gate)
        {
            var pack = package.Manifest;
            if (!Catalog.Contains(pack)) throw new InvalidDataException("Unknown package.");
            RequireIdle(pack.Id);
            string previous = LocalHash(Archive(pack));
            // A slow download must not undo a disable, uninstall or another
            // installation since the user reviewed this particular upgrade.
            if (reviewed != null && (reviewed.Manifest != pack ||
                reviewed.Installed != File.Exists(Archive(pack)) ||
                (reviewed.UpgradeAvailable && (reviewed.InstalledVersion != PreviousPackBuild.Version(pack.Id, previous)
                    || reviewed.PreviouslyEnabled != HasGrant(pack, previous)))))
                throw new InvalidOperationException(I18nCore.Tr("扩展正在切换状态，请稍后重试。"));
            if (previous != pack.Sha256)
            {
                // Never revive a stale grant after repairing a corrupt file, even when
                // the replacement matches the hash once granted to the damaged file.
                if (PreviousPackBuild.Version(pack.Id, previous).Length > 0)
                {
                    string saved = Path.Combine(_directory, "retained", previous + ".tipclx");
                    if (LocalHash(saved) != previous)
                    {
                        byte[] bytes = VerifiedPack.ReadBounded(Archive(pack));
                        if (VerifiedPack.Hash(bytes) != previous) throw new IOException("Extension changed.");
                        WriteAtomic(saved, bytes);
                    }
                }
                DeleteIfExists(Marker(pack));
            }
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
            RequireIdle(id);
            var next = enabled ? VerifiedPack.Read(Archive(pack), Catalog, id) : null;
            bool wasGranted = WantsEnabled(pack);
            void Grant(bool allow)
            {
                if (allow) WriteAtomic(Marker(pack), Encoding.ASCII.GetBytes(pack.Sha256));
                else DeleteIfExists(Marker(pack));
            }
            Grant(enabled);
            try
            {
                if (Eligible(id, true) && (Active(id) != null) != enabled)
                    Rebind(id, next);
            }
            catch
            {
                Grant(wasGranted);
                throw;
            }
            if (!enabled) NotifyDisabled(id);
        }
    }

    public void Uninstall(string id)
    {
        lock (_gate)
        {
            var pack = Find(id);
            RequireIdle(id);
            SetEnabled(id, false);
            DeleteIfExists(Archive(pack));
            if (!_unsafe.Contains(id)) _failures.Remove(id);
            // Remove only this package's generated asset cache. Never delete plugin-data,
            // launcher preferences, a linked development directory, saves, or user wallpapers.
            if (Directory.Exists(_directory))
                foreach (var file in Directory.EnumerateFiles(_directory, pack.Id + ".asset-*"))
                {
                    string prefix = pack.Id + ".asset-";
                    string name = Path.GetFileName(file);
                    if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string digest = Path.GetFileNameWithoutExtension(name.Substring(prefix.Length));
                    if (digest.Length == 64 && LocalHash(file) == digest) File.Delete(file);
                }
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
            if (LocalHash(path) != hash)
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
