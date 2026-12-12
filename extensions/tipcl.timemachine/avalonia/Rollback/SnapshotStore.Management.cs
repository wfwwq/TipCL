using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public sealed class SnapshotVerification
{
    public List<string> Errors = new List<string>();
    public long CheckedBytes;
    public bool Ok => Errors.Count == 0;
}

public sealed partial class SnapshotStore
{
    public SnapshotVerification Verify(SnapshotManifest manifest, Action<string, long, long>? progress = null)
    {
        using IDisposable worldLock = WorldLocks.Acquire(WorldPath, I18nCore.Tr("校验快照"));
        SnapshotVerification result = new SnapshotVerification();
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        long done = 0;
        foreach (var entry in manifest.Files)
        {
            try
            {
                if (!SnapshotCoverage.IsPersistentPath(entry.Key)) throw new IOException("Invalid snapshot path");
                SnapshotFile file = entry.Value;
                string path = ResolveObjectPath(file.Sha);
                if (!File.Exists(path)) throw new IOException(I18nCore.Tr("内容块缺失"));
                if (new FileInfo(path).Length != file.Size) throw new IOException(I18nCore.Tr("内容块大小不一致"));
                if (seen.Add(file.Sha))
                {
                    if (!string.Equals(Sha256File(path), file.Sha, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(I18nCore.Tr("内容块校验失败"));
                    result.CheckedBytes += file.Size;
                }
            }
            catch (Exception ex) { result.Errors.Add(entry.Key + ": " + ex.Message); }
            progress?.Invoke(entry.Key, ++done, manifest.Files.Count);
        }
        return result;
    }

    public void RequireVerified(SnapshotManifest manifest)
    {
        SnapshotVerification check = Verify(manifest);
        if (!check.Ok) throw new IOException(string.Join("\n", check.Errors));
    }

    public void UpdateMetadata(string id, string name, string note, bool pinned)
    {
        using IDisposable worldLock = WorldLocks.Acquire(WorldPath, I18nCore.Tr("编辑存档点"));
        SnapshotManifest manifest = LoadManifest(id) ?? throw new IOException(I18nCore.Tr("找不到快照"));
        manifest.Name = (name ?? "").Trim();
        manifest.Note = (note ?? "").Trim();
        if (manifest.Name.Length > 160 || manifest.Note.Length > 4000) throw new ArgumentException(I18nCore.Tr("名称或备注过长"));
        manifest.Pinned = pinned;
        SaveManifest(manifest);
    }

    public string RestoreCopy(string id, string savesDir, string? folder = null, Action<string, long, long>? progress = null)
    {
        using IDisposable worldLock = WorldLocks.Acquire(WorldPath, I18nCore.Tr("恢复为副本"));
        SnapshotManifest manifest = LoadManifest(id) ?? throw new IOException(I18nCore.Tr("找不到快照"));
        if (!manifest.FullCoverage || manifest.FormatVersion < SnapshotCoverage.FullFormat)
            throw new IOException(I18nCore.Tr("旧快照未记录完整世界，不能创建完整历史副本"));
        RequireVerified(manifest);
        Directory.CreateDirectory(savesDir);
        string name = folder ?? SaveManager.UniqueFolder(savesDir, SaveManager.SanitizeFolder(WorldName + "-restored"));
        string invalid = SaveManager.ValidateFolderName(name);
        if (invalid.Length > 0) throw new ArgumentException(invalid);
        string target = Path.Combine(savesDir, name);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException(I18nCore.Tr("目标已存在"));
        string staging = Path.Combine(savesDir, ".tipcl-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            long done = 0;
            foreach (var entry in manifest.Files)
            {
                string dst = SnapshotCoverage.Resolve(staging, entry.Key) ?? throw new IOException("Invalid snapshot path");
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(ResolveObjectPath(entry.Value.Sha), dst);
                if (!string.Equals(Sha256File(dst), entry.Value.Sha, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Restored content verification failed: " + entry.Key);
                progress?.Invoke(entry.Key, ++done, manifest.Files.Count);
            }
            Companion.WorldId.Write(staging, Guid.NewGuid().ToString("D"));
            Directory.Move(staging, target);
            return target;
        }
        catch
        {
            try { Directory.Delete(staging, true); } catch (Exception) { }
            throw;
        }
    }
}
