using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher.Rollback;
using System.Linq;
using System.Text;
using System.Threading;

namespace TipCL.Core.Launcher;

public sealed class BedrockWorldInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Archive { get; set; }
    public bool HasAddons { get; set; }
    public override string ToString() => Name + " · " + Version + " — " + Path;
}

/// <summary>基岩存档识别和迁入。只读取原档；LevelDB 必须整体复制，不能当 Java saves 解包。</summary>
public static class BedrockWorlds
{
    public const long MaxBytes = 64L * 1024 * 1024 * 1024;
    public const int MaxFiles = 200000;
    private static readonly object PublishGate = new object();

    public static List<string> DefaultRoots()
    {
        var roots = new List<string>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(local))
            foreach (string package in new[] { "Microsoft.MinecraftUWP_8wekyb3d8bbwe", "Microsoft.MinecraftWindowsBeta_8wekyb3d8bbwe" })
                roots.Add(Path.Combine(local, "Packages", package, "LocalState", "games", "com.mojang", "minecraftWorlds"));
        if (!string.IsNullOrEmpty(roaming))
            foreach (string edition in new[] { "Minecraft Bedrock", "Minecraft Bedrock Preview" })
            {
                string users = Path.Combine(roaming, edition, "users");
                roots.Add(Path.Combine(users, "shared", "games", "com.mojang", "minecraftWorlds"));
                try
                {
                    if (Directory.Exists(users))
                        foreach (string user in Directory.EnumerateDirectories(users).Take(512))
                            if (!IsLink(user)) roots.Add(Path.Combine(user, "games", "com.mojang", "minecraftWorlds"));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        return roots.Distinct(LauncherDiscovery.PathComparer).ToList();
    }

    public static List<BedrockWorldInfo> Discover(IEnumerable<string> roots, CancellationToken token = default,
        IProgress<string> progress = null)
    {
        var result = new List<BedrockWorldInfo>();
        var seen = new HashSet<string>(LauncherDiscovery.PathComparer);
        var queue = new Queue<Tuple<string, int>>();
        foreach (string root in roots.Take(12000)) if (!string.IsNullOrWhiteSpace(root)) queue.Enqueue(Tuple.Create(LauncherDiscovery.FullPath(root), 0));
        int visited = 0;
        while (queue.Count > 0 && visited++ < 12000)
        {
            token.ThrowIfCancellationRequested();
            var entry = queue.Dequeue();
            if (!seen.Add(entry.Item1)) continue;
            try
            {
                if (File.Exists(entry.Item1))
                {
                    var archive = InspectArchive(entry.Item1);
                    if (archive != null) result.Add(archive);
                    continue;
                }
                if (!Directory.Exists(entry.Item1) || IsLink(entry.Item1)) continue;
                if (entry.Item2 == 0) LauncherDiscovery.NoLinks(entry.Item1);
                var world = Probe(entry.Item1);
                if (world != null) { result.Add(world); continue; }
                if (entry.Item2 >= 4) continue;
                progress?.Report(I18nCore.Tr("检查基岩世界：") + entry.Item1);
                foreach (string dir in Directory.EnumerateDirectories(entry.Item1))
                {
                    token.ThrowIfCancellationRequested();
                    if (queue.Count + visited >= 12000) break;
                    string name = Path.GetFileName(dir);
                    if (new[] { "db", "resource_packs", "behavior_packs", "node_modules", ".git" }.Contains(name)) continue;
                    queue.Enqueue(Tuple.Create(dir, entry.Item2 + 1));
                }
            }
            catch (IOException ex) { progress?.Report(entry.Item1 + I18nCore.Tr("：") + ex.Message); }
            catch (UnauthorizedAccessException ex) { progress?.Report(entry.Item1 + I18nCore.Tr("：") + ex.Message); }
        }
        return result.OrderBy(w => w.Name).ToList();
    }

    public static bool IsBedrockDirectory(string path)
    {
        string level = Path.Combine(path, "level.dat");
        if (!Directory.Exists(Path.Combine(path, "db")) || !File.Exists(level)) return false;
        LauncherDiscovery.NoLinks(path);
        RejectLink(level);
        using var input = new FileStream(level, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return !WorldLevelFormat.HasJavaHeader(input, input.Length);
    }

    public static BedrockWorldInfo Probe(string path)
    {
        if (!IsBedrockDirectory(path)) return null;
        path = Path.GetFullPath(path);
        LauncherDiscovery.NoLinks(path);
        RejectLink(Path.Combine(path, "db"));
        RejectLink(Path.Combine(path, "level.dat"));
        string levelPath = Path.Combine(path, "level.dat");
        if (new FileInfo(levelPath).Length > 16 * 1024 * 1024) throw new InvalidDataException(I18nCore.Tr("level.dat 过大"));
        var data = ReadLevel(File.ReadAllBytes(levelPath));
        string name = data.Get("LevelName") as string;
        string nameFile = Path.Combine(path, "levelname.txt");
        if (string.IsNullOrWhiteSpace(name) && File.Exists(nameFile))
        {
            RejectLink(nameFile);
            if (new FileInfo(nameFile).Length < 4096) name = File.ReadAllText(nameFile, Encoding.UTF8).Trim();
        }
        string version = string.Join(".", Py.ListOr(data.Get("lastOpenedWithVersion")).Take(3).Select(Py.Str));
        return new BedrockWorldInfo { Path = path, Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name,
            Version = version.Length == 0 ? "Bedrock" : version, Source = path.IndexOf("Preview", StringComparison.OrdinalIgnoreCase) >= 0 ? "Bedrock Preview" : "Bedrock",
            HasAddons = File.Exists(Path.Combine(path, "world_behavior_packs.json")) || File.Exists(Path.Combine(path, "world_resource_packs.json")) };
    }

    public static BedrockWorldInfo InspectArchive(string path)
    {
        if (!File.Exists(path)) return null;
        string ext = Path.GetExtension(path);
        if (!ext.Equals(".mcworld", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return null;
        LauncherDiscovery.NoLinks(path);
        using (var file = new FullClientArchive.ArchiveFile(path))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
        {
            if (zip.Entries.Count > MaxFiles) throw new InvalidDataException(I18nCore.Tr("压缩包条目过多"));
            file.DirectoryRead();
            var levels = zip.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith("level.dat", StringComparison.Ordinal)
                && Path.GetFileName(e.FullName.Replace('\\', '/')) == "level.dat").ToList();
            if (levels.Count != 1)
            {
                if (ext.Equals(".mcworld", StringComparison.OrdinalIgnoreCase) ||
                    zip.Entries.Any(e => e.FullName.Replace('\\', '/').EndsWith("db/CURRENT", StringComparison.Ordinal))) throw new InvalidDataException(I18nCore.Tr("请选择仅包含一个世界的压缩包"));
                return null; // 非基岩 ZIP 交回原有 Java 导入器，保留原有校验行为。
            }
            string prefix = levels[0].FullName.Replace('\\', '/');
            prefix = prefix.Substring(0, prefix.Length - 9);
            if (!zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith(prefix + "db/", StringComparison.Ordinal)))
            {
                if (ext.Equals(".mcworld", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(I18nCore.Tr("缺少基岩版世界数据库"));
                return null;
            }
            SaveSafety.ValidateArchive(zip);
            if (!ext.Equals(".mcworld", StringComparison.OrdinalIgnoreCase))
            {
                using var header = levels[0].Open();
                if (WorldLevelFormat.HasJavaHeader(header, levels[0].Length)) return null;
            }
            if (levels[0].Length > 16 * 1024 * 1024) throw new InvalidDataException(I18nCore.Tr("level.dat 过大"));
            PyDict data;
            using (var input = levels[0].Open()) using (var buffer = new MemoryStream())
            { CopyStream(input, buffer, CancellationToken.None, 16 * 1024 * 1024); data = ReadLevel(buffer.ToArray()); }
            return new BedrockWorldInfo { Path = Path.GetFullPath(path), Archive = true,
                Name = data.Get("LevelName") as string ?? Path.GetFileNameWithoutExtension(path),
                Version = string.Join(".", Py.ListOr(data.Get("lastOpenedWithVersion")).Take(3).Select(Py.Str)), Source = "mcworld",
                HasAddons = zip.Entries.Any(e => e.FullName.EndsWith("world_behavior_packs.json", StringComparison.Ordinal) || e.FullName.EndsWith("world_resource_packs.json", StringComparison.Ordinal)) };
        }
    }

    public static string Import(BedrockWorldInfo source, string destination, CancellationToken token = default, IProgress<string> progress = null)
    {
        destination = LauncherDiscovery.FullPath(destination);
        if (!source.Archive && (SaveSafety.Inside(source.Path, destination) || SaveSafety.Inside(destination, source.Path)))
            throw new IOException(I18nCore.Tr("来源和目标相同或互相包含"));
        // 本接口只接收明确的基岩世界容器，不把 LevelDB 误放进 Java saves。
        if (!string.Equals(Path.GetFileName(destination.TrimEnd('\\', '/')), "minecraftWorlds", StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18nCore.Tr("请选择基岩版 minecraftWorlds 文件夹；转 Java 请使用转换入口"));
        token.ThrowIfCancellationRequested();
        LauncherDiscovery.NoLinks(destination);
        Directory.CreateDirectory(destination);
        string stage = Path.Combine(destination, ".tipcl-bedrock-" + Guid.NewGuid().ToString("N"));
        try
        {
            Snapshot(source, stage, token, progress);
            token.ThrowIfCancellationRequested();
            lock (PublishGate)
            {
                string name = SaveManager.UniqueFolder(destination, source.Name);
                string target = SaveSafety.Child(destination, name);
                Directory.Move(stage, target);
                return target;
            }
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    private static string ManifestPath(string root)
    {
        string current = Path.Combine(root, "db", "CURRENT");
        RejectLink(current);
        if (!File.Exists(current) || new FileInfo(current).Length > 512) throw new IOException(I18nCore.Tr("缺少有效 LevelDB CURRENT 文件"));
        string manifestName = File.ReadAllText(current).Trim();
        if (!manifestName.StartsWith("MANIFEST-", StringComparison.Ordinal)
            || !int.TryParse(manifestName.Substring(9), out int number) || number < 0)
            throw new InvalidDataException(I18nCore.Tr("无效 LevelDB MANIFEST 路径"));
        string path = Path.Combine(root, "db", manifestName);
        RejectLink(path);
        if (!File.Exists(path)) throw new InvalidDataException(I18nCore.Tr("缺少 LevelDB MANIFEST"));
        return path;
    }

    internal static void Snapshot(BedrockWorldInfo source, string stage, CancellationToken token, IProgress<string> progress = null)
    {
        if (Directory.Exists(stage) || File.Exists(stage)) throw new IOException(I18nCore.Tr("暂存目录必须不存在"));
        Directory.CreateDirectory(stage);
        try
        {
            if (source.Archive) Extract(source.Path, stage, token, progress);
            else
            {
                if (Probe(source.Path) == null) throw new InvalidDataException(I18nCore.Tr("来源不是基岩世界"));
                string lockFile = Path.Combine(source.Path, "db", "LOCK");
                RejectLink(lockFile);
                // 原版基岩客户端未必持有 LOCK，但会占用 CURRENT 指向的 MANIFEST。
                string manifestPath = ManifestPath(source.Path);
                if (WorldInUse.Check(source.Path, null, out string busyReason)) throw new IOException(I18nCore.Tr("世界正被占用：") + busyReason);
                using (var held = File.Exists(lockFile) ? new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None) : null)
                using (var manifest = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var stamps = WorldImportFiles.Snapshot(source.Path, token);
                    long bytes = 0;
                    foreach (string file in stamps.Keys)
                    {
                        token.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(source.Path, file);
                        if (rel.Replace('\\', '/') == "db/LOCK" || SaveSafety.Transient(rel)) continue;
                        string output = Path.Combine(stage, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(output));
                        progress?.Report(I18nCore.Tr("复制基岩世界：") + rel);
                        using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            if (LauncherDiscovery.SamePath(file, manifestPath))
                            { manifest.Position = 0; bytes += CopyStream(manifest, target, token, MaxBytes - bytes); }
                            else using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                                bytes += CopyStream(input, target, token, MaxBytes - bytes);
                        }
                    }
                    WorldImportFiles.Unchanged(source.Path, stamps, token);
                }
            }
            if (Probe(stage) == null) throw new InvalidDataException(I18nCore.Tr("暂存世界无效"));
            ManifestPath(stage);
        }
        catch { if (Directory.Exists(stage)) Directory.Delete(stage, true); throw; }
    }

    private static void Extract(string archive, string stage, CancellationToken token, IProgress<string> progress)
    {
        if (InspectArchive(archive) == null) throw new InvalidDataException(I18nCore.Tr("压缩包不是基岩世界"));
        using (var file = new FullClientArchive.ArchiveFile(archive))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
        {
            SaveSafety.ValidateArchive(zip);
            file.DirectoryRead();
            if (zip.Entries.Count > MaxFiles) throw new InvalidDataException(I18nCore.Tr("压缩包条目过多"));
            var level = zip.Entries.Single(e => Path.GetFileName(e.FullName.Replace('\\', '/')) == "level.dat");
            string prefix = level.FullName.Replace('\\', '/'); prefix = prefix.Substring(0, prefix.Length - 9);
            long bytes = 0;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                string name = SaveSafety.EntryName(entry);
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string rel = name.Substring(prefix.Length);
                if (rel.Length == 0 || rel == "db/LOCK" || SaveSafety.Transient(rel)) continue;
                string target = Path.GetFullPath(Path.Combine(stage, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(Path.GetFullPath(stage).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, SaveSafety.PathComparison))
                    throw new InvalidDataException(I18nCore.Tr("非法压缩包路径"));
                if (name.EndsWith("/", StringComparison.Ordinal)) { Directory.CreateDirectory(target); continue; }
                if (entry.Length > MaxBytes - bytes) throw new InvalidDataException(I18nCore.Tr("解压总量超出限制"));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                progress?.Report(I18nCore.Tr("解包：") + rel);
                using (var input = entry.Open()) using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                    bytes += CopyStream(input, output, token, MaxBytes - bytes);
            }
        }
    }

    private static long CopyStream(Stream input, Stream output, CancellationToken token, long budget)
    {
        byte[] buffer = new byte[131072]; long total = 0; int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested(); total += count;
            if (total > budget) throw new InvalidDataException(I18nCore.Tr("复制或解压总量超出限制"));
            output.Write(buffer, 0, count);
        }
        return total;
    }
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static void RejectLink(string path) => SaveSafety.RejectLink(path);

    /// <summary>Bedrock level.dat：8 字节小端头＋小端 NBT；不使用 Java 大端解析器。</summary>
    public static PyDict ReadLevel(byte[] bytes)
    {
        if (bytes.Length < 12 || bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException(I18nCore.Tr("无效基岩 level.dat 大小"));
        using (var stream = new MemoryStream(bytes)) using (var reader = new BinaryReader(stream, Encoding.UTF8))
        {
            int version = reader.ReadInt32(), length = reader.ReadInt32();
            if (version < 1 || version > 100 || length != bytes.Length - 8) throw new InvalidDataException(I18nCore.Tr("不是有效的基岩 level.dat"));
            if (reader.ReadByte() != 10) throw new InvalidDataException(I18nCore.Tr("NBT 根标签必须为 Compound"));
            ReadString(reader);
            int budget = 1000000;
            var result = (PyDict)ReadTag(reader, 10, 0, ref budget);
            if (stream.Position != stream.Length) throw new InvalidDataException(I18nCore.Tr("基岩世界数据不完整"));
            return result;
        }
    }
    private static string ReadString(BinaryReader r)
    {
        int n = r.ReadUInt16(); byte[] bytes = r.ReadBytes(n);
        if (bytes.Length != n) throw new EndOfStreamException();
        return new UTF8Encoding(false, true).GetString(bytes);
    }
    private static object ReadTag(BinaryReader r, byte type, int depth, ref int budget)
    {
        if (depth > 128 || --budget < 0) throw new InvalidDataException(I18nCore.Tr("NBT 超出复杂度限制"));
        switch (type)
        {
            case 1: return (long)r.ReadSByte(); case 2: return (long)r.ReadInt16(); case 3: return (long)r.ReadInt32();
            case 4: return r.ReadInt64(); case 5: return (double)r.ReadSingle(); case 6: return r.ReadDouble();
            case 8: return ReadString(r);
            case 10:
                var compound = new PyDict(); byte child;
                while ((child = r.ReadByte()) != 0) { string key = ReadString(r); compound[key] = ReadTag(r, child, depth + 1, ref budget); }
                return compound;
            case 7: case 9: case 11: case 12:
                byte item = type == 9 ? r.ReadByte() : (byte)(type == 7 ? 1 : type == 11 ? 3 : 4);
                int count = r.ReadInt32(); if (count < 0 || count > budget) throw new InvalidDataException(I18nCore.Tr("NBT 列表长度无效"));
                var list = new List<object>();
                for (int i = 0; i < count; i++) list.Add(ReadTag(r, item, depth + 1, ref budget));
                return list;
            default: throw new InvalidDataException(I18nCore.Tr("未知 NBT 类型：") + type);
        }
    }
}
