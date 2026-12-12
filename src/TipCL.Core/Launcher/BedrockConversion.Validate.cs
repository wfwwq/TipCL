using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher;

public static partial class BedrockConversion
{
    private static InvalidDataException InvalidOutput() =>
        new(I18nCore.Tr("生成的 Java 世界数据未通过校验，未导入。"));

    // The host must not depend on the optional Time Machine assembly. Check the
    // narrower format emitted by this specific CLI, not arbitrary Anvil imports.
    internal static (Dictionary<string, int> Dimensions, int Inventory) ValidateOutput(string output, CancellationToken token)
    {
        var files = WorldImportFiles.Snapshot(output, token);
        string levelFile = Path.Combine(output, "level.dat");
        if (!files.TryGetValue(levelFile, out var info) || info.Length > 16 << 20) throw InvalidOutput();
        using var levelStream = File.OpenRead(levelFile);
        using var gzip = new GZipStream(levelStream, CompressionMode.Decompress);
        var level = ReadBounded(gzip, token).GetCompound("Data");
        if (level?.GetInt("DataVersion") != TargetDataVersion) throw InvalidOutput();
        var dimensions = new Dictionary<string, int>();
        foreach (string file in files.Keys)
        {
            token.ThrowIfCancellationRequested();
            string rel = Path.GetRelativePath(output, file).Replace('\\', '/');
            if (rel == "level.dat" || Regex.IsMatch(rel, @"\Adata/[a-zA-Z0-9_-]+\.dat\z")) continue;
            var match = Regex.Match(rel, @"\A(?:(DIM1|DIM-1)/)?(region|entities|poi)/r\.(-?[0-9]+)\.(-?[0-9]+)\.mca\z");
            if (!match.Success || !int.TryParse(match.Groups[3].Value, out int rx) ||
                !int.TryParse(match.Groups[4].Value, out int rz)) throw InvalidOutput();
            bool terrain = match.Groups[2].Value == "region";
            int count = CheckRegion(file, rx, rz, terrain, token);
            if (!terrain || count == 0) continue;
            string dimension = match.Groups[1].Value switch { "DIM1" => "end", "DIM-1" => "nether", _ => "overworld" };
            dimensions[dimension] = checked(dimensions.GetValueOrDefault(dimension) + count);
        }
        if (dimensions.GetValueOrDefault("overworld") == 0) throw InvalidOutput();
        return (dimensions, level.GetCompound("Player")?.GetList("Inventory")?.Count ?? 0);
    }

    private static NbtCompound ReadBounded(Stream data, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        byte[] block = new byte[16 * 1024];
        int n;
        while ((n = data.Read(block, 0, block.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.Length + n > 16 << 20) throw InvalidOutput();
            buffer.Write(block, 0, n);
        }
        return NbtIo.Read(buffer.ToArray()) as NbtCompound ?? throw InvalidOutput();
    }

    private static int CheckRegion(string path, int rx, int rz, bool terrain, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        const int sector = 4096;
        if (file.Length < 2 * sector || file.Length % sector != 0) throw InvalidOutput();
        byte[] header = new byte[sector], prefix = new byte[5];
        file.ReadExactly(header);
        var seen = new HashSet<int>();
        int count = 0;
        for (int slot = 0; slot < 1024; slot++)
        {
            token.ThrowIfCancellationRequested();
            uint entry = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(slot * 4));
            if (entry == 0) continue;
            int offset = (int)(entry >> 8), size = (int)(entry & 255);
            if (offset < 2 || size == 0 || (offset + size) * (long)sector > file.Length) throw InvalidOutput();
            for (int i = offset; i < offset + size; i++) if (!seen.Add(i)) throw InvalidOutput();
            file.Position = offset * (long)sector;
            file.ReadExactly(prefix);
            int bytes = BinaryPrimitives.ReadInt32BigEndian(prefix);
            if (bytes <= 1 || bytes > size * sector - 4 || prefix[4] != 2) throw InvalidOutput();
            byte[] compressed = new byte[bytes - 1];
            file.ReadExactly(compressed);
            using var raw = new MemoryStream(compressed);
            using var zlib = new ZLibStream(raw, CompressionMode.Decompress);
            NbtCompound data = ReadBounded(zlib, token);
            if (data.GetInt("DataVersion") != TargetDataVersion) throw InvalidOutput();
            if (terrain && (!data.Has("xPos") || !data.Has("zPos") ||
                data.GetInt("xPos") != checked(rx * 32 + slot % 32) ||
                data.GetInt("zPos") != checked(rz * 32 + slot / 32))) throw InvalidOutput();
            count++;
        }
        return count;
    }
}
