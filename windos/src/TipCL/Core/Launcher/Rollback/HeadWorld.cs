// Head 世界读取器（IBlockReader 的实现）：按需打开 region 文件、缓存解码后的区块。
// Planner 用它做三方比对，Applier 用它确认写回前的状态。
using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public sealed class HeadWorld : IBlockReader, IEntityReader, IDisposable
{
    private readonly string _worldDir;
    private readonly BlockStateTable _table;
    private readonly Dictionary<string, RegionFile?> _regions = new Dictionary<string, RegionFile?>(StringComparer.Ordinal);
    private readonly Dictionary<string, RegionFile?> _entityRegions = new Dictionary<string, RegionFile?>(StringComparer.Ordinal);
    private readonly Dictionary<string, DecodedChunk?> _chunks = new Dictionary<string, DecodedChunk?>(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]?> _entityChunks = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<long, byte[]>> _beCache = new Dictionary<string, Dictionary<long, byte[]>>(StringComparer.Ordinal);

    public HeadWorld(string worldDir, BlockStateTable table)
    {
        _worldDir = worldDir;
        _table = table;
    }

    public string WorldDir => _worldDir;

    private static string ChunkKey(string dim, int cx, int cz) => dim + "|" + cx + "|" + cz;

    private RegionFile? RegionFor(string dim, int rx, int rz)
    {
        string key = dim + "|" + rx + "|" + rz;
        if (_regions.TryGetValue(key, out RegionFile? rf)) return rf;
        string path = Path.Combine(Dimensions.RegionDir(_worldDir, dim), "r." + rx + "." + rz + ".mca");
        RegionFile? opened = File.Exists(path) ? RegionFile.Open(path) : null;
        _regions[key] = opened;
        return opened;
    }

    public DecodedChunk ChunkAt(string dim, int chunkX, int chunkZ)
    {
        string key = ChunkKey(dim, chunkX, chunkZ);
        if (_chunks.TryGetValue(key, out DecodedChunk? cached))
        {
            return cached ?? throw new RollbackChunkMissingException($"区块不存在: {dim} {chunkX},{chunkZ}");
        }
        RegionFile? region = RegionFor(dim, chunkX >> 5, chunkZ >> 5);
        if (region == null)
        {
            _chunks[key] = null;
            throw new RollbackChunkMissingException($"区域文件不存在: {dim} {chunkX >> 5},{chunkZ >> 5}");
        }
        int lx = chunkX & 31;
        int lz = chunkZ & 31;
        if (!region.HasChunk(lx, lz))
        {
            _chunks[key] = null;
            throw new RollbackChunkMissingException($"区块不存在: {dim} {chunkX},{chunkZ}");
        }
        byte[]? raw = region.ReadChunkRaw(lx, lz);
        if (raw == null)
        {
            _chunks[key] = null;
            throw new RollbackChunkMissingException($"区块读不出来: {dim} {chunkX},{chunkZ}");
        }
        DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), _table);
        _chunks[key] = chunk;
        return chunk;
    }

    public int GetBlock(string dimension, int x, int y, int z)
    {
        DecodedChunk chunk = ChunkAt(dimension, x >> 4, z >> 4);
        return chunk.GetBlock(x & 15, y, z & 15);
    }

    /// <summary>读实体区块的规范化 Entities 载荷；文件 / 区块不存在都当作「没有实体」。</summary>
    public byte[]? GetEntityChunk(string dimension, int chunkX, int chunkZ)
    {
        string key = ChunkKey(dimension, chunkX, chunkZ);
        if (_entityChunks.TryGetValue(key, out byte[]? cached)) return cached;
        int rx = chunkX >> 5;
        int rz = chunkZ >> 5;
        string regionKey = dimension + "|" + rx + "|" + rz;
        if (!_entityRegions.TryGetValue(regionKey, out RegionFile? region))
        {
            string path = Path.Combine(Dimensions.EntityDir(_worldDir, dimension), "r." + rx + "." + rz + ".mca");
            region = File.Exists(path) ? RegionFile.Open(path) : null;
            _entityRegions[regionKey] = region;
        }
        byte[]? payload = null;
        int lx = chunkX & 31;
        int lz = chunkZ & 31;
        if (region != null && region.HasChunk(lx, lz))
        {
            byte[]? raw = region.ReadChunkRaw(lx, lz);
            if (raw != null)
            {
                NbtCompound root = (NbtCompound)NbtIo.Read(raw);
                payload = EntityDiff.CanonicalEntities(root.GetList("Entities"));
            }
        }
        _entityChunks[key] = payload;
        return payload;
    }

    public byte[]? GetBlockEntity(string dimension, int x, int y, int z)
    {
        string key = ChunkKey(dimension, x >> 4, z >> 4);
        if (!_beCache.TryGetValue(key, out Dictionary<long, byte[]>? map))
        {
            DecodedChunk chunk = ChunkAt(dimension, x >> 4, z >> 4);
            map = WorldDiff.ExtractBlockEntities(chunk.Root);
            _beCache[key] = map;
        }
        return map.TryGetValue(WorldDiff.PackKey(x, y, z), out byte[]? bytes) ? bytes : null;
    }

    /// <summary>写回之后要让缓存失效（撤销回滚 / 连续回滚时同一个进程会再读）。</summary>
    public void Invalidate()
    {
        foreach (RegionFile? rf in _regions.Values) rf?.Dispose();
        _regions.Clear();
        foreach (RegionFile? rf in _entityRegions.Values) rf?.Dispose();
        _entityRegions.Clear();
        _chunks.Clear();
        _entityChunks.Clear();
        _beCache.Clear();
    }

    public void Dispose() => Invalidate();
}
