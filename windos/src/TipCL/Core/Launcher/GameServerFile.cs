// Java Edition's servers.dat is plain big-endian NBT. Older TipCL versions used gzip.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher;

internal static class GameServerFile
{
    // Keep game-owned tags attached to the row being edited or reordered, not its index/address.
    // Only the public fields travel through the RPC and servers.json.
    private static readonly ConditionalWeakTable<PyDict, NbtCompound> Original = new();

    internal static PyDict Carry(PyDict source, PyDict projection)
    {
        if (Original.TryGetValue(source, out var original)) Original.Add(projection, original);
        return projection;
    }

    private static NbtCompound ReadRoot(string path)
    {
        FileStream input;
        try { input = File.OpenRead(PPath.Abs(path)); }
        catch (FileNotFoundException) { return EmptyRoot(); }
        catch (DirectoryNotFoundException) { return EmptyRoot(); }

        using (input)
        {
            bool compressed = input.ReadByte() == 0x1f && input.ReadByte() == 0x8b;
            input.Position = 0;
            using var gzip = compressed ? new GZipStream(input, CompressionMode.Decompress) : null;
            var root = (NbtCompound)(NbtIo.ReadServerFile(gzip == null ? (Stream)input : gzip, compressed));
            if (root.Get("servers") is not NbtList list ||
                list.ElementType != NbtTagType.Compound && !(list.Count == 0 && list.ElementType == NbtTagType.End))
                throw new InvalidDataException("servers.dat: expected list of servers");
            return root;
        }
    }

    private static NbtCompound EmptyRoot() => new NbtCompound().Set("servers", new NbtList(NbtTagType.Compound));

    internal static List<object> Read(string path) =>
        ReadRoot(path).GetList("servers")!.Cast<NbtCompound>().Select(t => (object)Row(t)).ToList();

    private static PyDict Row(NbtCompound tag)
    {
        var row = new PyDict();
        foreach (var field in tag)
        {
            if (field.Value is NbtString s) row[field.Key] = s.Value;
            else if (field.Value is NbtByte b) row[field.Key] = (long)(byte)b.Value;
            else if (field.Value is NbtList list)
                row[field.Key] = list.OfType<NbtCompound>().Select(t => (object)Row(t)).ToList();
        }
        Original.Add(row, tag);
        return row;
    }

    internal static byte[] Encode(List<object> rows, NbtCompound? root = null)
    {
        var list = new NbtList(NbtTagType.Compound);
        foreach (object item in rows)
        {
            if (item is not PyDict row) throw new AttributeError("'" + Py.TypeName(item) + "' object has no attribute 'get'");
            var entry = Original.TryGetValue(row, out var original) ? (NbtCompound)original.Clone() : new NbtCompound();
            entry.Set("name", new NbtString(Py.Str(Py.Or(row["name"], "陶瓦联机大厅"))));
            entry.Set("ip", new NbtString(Py.Str(Py.Or(row["ip"], ""))));
            bool hidden = Py.Truthy(row["hidden"]);
            if (original == null || entry.Has("hidden") || hidden) entry.Set("hidden", new NbtByte((sbyte)(hidden ? 1 : 0)));
            list.Add(entry);
        }
        return NbtIo.Write((root ?? new NbtCompound()).Set("servers", list));
    }

    internal static void Write(string path, List<object> rows)
    {
        string output = PPath.Abs(path);
        byte[] bytes = Encode(rows, ReadRoot(path));
        string temp = output + ".tipcl-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                stream.Write(bytes, 0, bytes.Length);
            if (File.Exists(output)) File.Replace(temp, output, null);
            else File.Move(temp, output);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
