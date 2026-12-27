using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TipCL.Core.Launcher.Rollback;

public sealed partial class SnapshotStore
{
    private static readonly object MaterializeLock = new object();

    private bool HasStoredObject(string sha, long? expectedSize = null)
    {
        string path = ObjectPath(sha);
        try
        {
            if (File.Exists(path)) return expectedSize.HasValue
                ? new FileInfo(path).Length == expectedSize.Value : Sha256File(path) == sha;
            if (!File.Exists(path + ".parts")) return false;
            // 存在描述文件不等于内容齐全。损坏的分块必须从世界重建，不能污染后续所有快照。
            var pieces = ReadPieces(path + ".parts", sha, out long size);
            // Space preflight needs only the shape; the capture that reuses the object verifies hashes.
            if (expectedSize.HasValue) return size == expectedSize.Value
                && pieces.All(piece => new FileInfo(PiecePath(ObjectsDir, piece.Sha)).Length == piece.Size);
            using SHA256 hash = SHA256.Create();
            byte[] buffer = new byte[65536];
            foreach (var piece in pieces)
            {
                using FileStream input = File.OpenRead(PiecePath(ObjectsDir, piece.Sha));
                if (input.Length != piece.Size) return false;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0) hash.TransformBlock(buffer, 0, n, null, 0);
            }
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return BitConverter.ToString(hash.Hash!).Replace("-", "").ToLowerInvariant() == sha;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // 以 Anvil 扇区为边界存储压缩后的区块，保留头部、间隙和填充，重建必须逐字节相同。
    private void SplitRegionObject(string relative, string sha)
    {
        if (!relative.EndsWith(".mca", StringComparison.OrdinalIgnoreCase)) return;
        string source = ObjectPath(sha);
        if (!File.Exists(source) || new FileInfo(source).Length < 65536) return;
        using FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = input.Length;
        byte[] header = new byte[8192];
        ReadExactly(input, header);
        List<(long Start, long End)> ranges = new List<(long, long)> { (0, 8192) };
        for (int i = 0; i < 1024; i++)
        {
            int offset = (header[i * 4] << 16) | (header[i * 4 + 1] << 8) | header[i * 4 + 2];
            int sectors = header[i * 4 + 3];
            if (offset == 0 && sectors == 0) continue;
            if (offset < 2 || sectors == 0 || ((long)offset + sectors) * 4096 > length) return;
            ranges.Add(((long)offset * 4096, ((long)offset + sectors) * 4096));
        }
        ranges = ranges.OrderBy(r => r.Start).ToList();
        long previous = 0;
        foreach (var range in ranges)
        {
            if (range.Start < previous) return;
            previous = range.End;
        }
        List<object> pieces = new List<object>();
        long cursor = 0;
        foreach (var range in ranges)
        {
            AddPieces(input, cursor, range.Start - cursor, pieces);
            AddPieces(input, range.Start, range.End - range.Start, pieces);
            cursor = range.End;
        }
        AddPieces(input, cursor, length - cursor, pieces);
        TimelineStore.WriteDurable(source + ".parts", PyDict.Of("format", 1L, "sha", sha, "size", length, "pieces", pieces));
        input.Dispose();
        File.Delete(source);
    }

    private void AddPieces(FileStream input, long start, long length, List<object> pieces)
    {
        input.Position = start;
        while (length > 0)
        {
            int count = (int)Math.Min(length, 1024 * 1024);
            byte[] data = new byte[count];
            ReadExactly(input, data);
            string sha = Hash(data);
            string path = PiecePath(ObjectsDir, sha);
            if (!File.Exists(path) || !string.Equals(Sha256File(path), sha, StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                using (FileStream output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(data, 0, data.Length);
                    output.Flush(true);
                }
                ReplaceFile(tmp, path);
            }
            pieces.Add(PyDict.Of("sha", sha, "size", (long)count));
            length -= count;
        }
    }

    private static string Hash(byte[] data)
    {
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    private static string PiecePath(string objects, string sha)
    {
        if (sha.Length != 64 || !IsSha(sha)) throw new IOException("Invalid piece hash");
        return Path.Combine(objects, sha.Substring(0, 2), sha + ".blk");
    }

    private static void ReadExactly(Stream stream, byte[] data)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            int read = stream.Read(data, offset, data.Length - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private static List<(string Sha, long Size)> ReadPieces(string descriptor, string expectedSha, out long size)
    {
        PyDict d = Utils.ReadJson(descriptor) as PyDict ?? throw new IOException("Invalid region descriptor");
        if (Py.Int(d.Get("format")) != 1 || Py.Str(d.Get("sha")) != expectedSha)
            throw new IOException("Region descriptor mismatch");
        size = Py.Int(d.Get("size"));
        if (size < 0) throw new IOException("Invalid region size");
        List<(string, long)> result = new List<(string, long)>();
        long total = 0;
        if (d.Get("pieces") is not IEnumerable<object> pieces) throw new IOException("Missing region pieces");
        foreach (object item in pieces)
        {
            if (item is not PyDict p) throw new IOException("Invalid region piece");
            string sha = Py.Str(p.Get("sha"));
            long n = Py.Int(p.Get("size"));
            if (n <= 0 || n > 1024 * 1024 || sha.Length != 64 || !IsSha(sha))
                throw new IOException("Invalid region piece");
            total = checked(total + n);
            if (total > size) throw new IOException("Region descriptor exceeds expected size");
            result.Add((sha, n));
        }
        if (total != size) throw new IOException("Incomplete region descriptor");
        return result;
    }

    private string Materialize(string descriptor, string sha)
    {
        lock (MaterializeLock)
        {
            string objects = Path.GetDirectoryName(Path.GetDirectoryName(descriptor))!;
            var pieces = ReadPieces(descriptor, sha, out long size);
            foreach (var piece in pieces)
            {
                string path = PiecePath(objects, piece.Sha);
                if (!File.Exists(path) || new FileInfo(path).Length != piece.Size || Sha256File(path) != piece.Sha)
                    throw new IOException("Snapshot piece missing or corrupt: " + piece.Sha);
            }
            string cacheDir = Path.Combine(Root, "materialized");
            string cached = Path.Combine(cacheDir, sha + ".mca");
            if (File.Exists(cached) && new FileInfo(cached).Length == size && Sha256File(cached) == sha) return cached;
            Directory.CreateDirectory(cacheDir);
            string tmp = cached + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    foreach (var piece in pieces)
                    {
                        using FileStream input = File.OpenRead(PiecePath(objects, piece.Sha));
                        input.CopyTo(output);
                    }
                    output.Flush(true);
                }
                if (Sha256File(tmp) != sha) throw new IOException("Reassembled region hash mismatch");
                ReplaceFile(tmp, cached);
                return cached;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    private long CollectPieces(ISet<string> referenced, bool unreadable)
    {
        if (unreadable) return 0;
        HashSet<string> pieces = new HashSet<string>(StringComparer.Ordinal);
        // 先完整读取所有仍被引用的描述；有任何损坏时不删分块。
        foreach (string root in _readRoots)
            foreach (string sha in referenced)
            {
                string descriptor = ObjectPathAt(Path.Combine(root, "objects"), sha) + ".parts";
                if (!File.Exists(descriptor)) continue;
                foreach (var piece in ReadPieces(descriptor, sha, out _)) pieces.Add(piece.Sha);
            }
        long freed = 0;
        foreach (string root in _gcRoots)
        {
            string objects = Path.Combine(root, "objects");
            foreach (string dir in SafeEnumerateDirs(objects))
                foreach (string file in SafeEnumerate(dir, "*"))
                {
                    string name = Path.GetFileName(file);
                    if (name.EndsWith(".mca.parts", StringComparison.Ordinal))
                    {
                        string sha = name.Substring(0, name.Length - ".mca.parts".Length);
                        if (!referenced.Contains(sha)) freed += TryDelete(file);
                    }
                    else if (name.EndsWith(".blk", StringComparison.Ordinal) && !pieces.Contains(Path.GetFileNameWithoutExtension(name)))
                        freed += TryDelete(file);
                }
            foreach (string file in SafeEnumerate(Path.Combine(root, "materialized"), "*.mca"))
                freed += TryDelete(file); // 可重建缓存，不是恢复点；清理时持有世界锁。
        }
        return freed;
    }
}
