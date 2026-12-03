// 测试用的小世界构造器：用真实的 region/chunk 编解码器搭一个 26.3 形状的存档。
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  NbtByte, NbtCompound, NbtInt, NbtList, NbtString, TagType, readNbt, writeNbt, writeNbtGzip,
} from '../lib/nbt.mjs';
import { BlockStateTable, decodeChunk, encodeChunk } from '../lib/chunk.mjs';
import { RegionFile } from '../lib/region.mjs';
import { regionDirOf } from '../lib/snapshot.mjs';
import { writeBlocks } from '../lib/edit.mjs';

export function tempDir(tag) {
  return fs.mkdtempSync(path.join(os.tmpdir(), `tipcl-tm-${tag}-`));
}

export function emptyChunkRoot() {
  const states = new NbtCompound();
  states.set('palette', new NbtList(TagType.String, [new NbtString('minecraft:air')]));
  const sec = new NbtCompound();
  sec.set('Y', new NbtByte(-4));
  sec.set('block_states', states);
  const root = new NbtCompound();
  root.set('DataVersion', new NbtInt(5023));
  root.set('Status', new NbtString('minecraft:full'));
  root.set('sections', new NbtList(TagType.Compound, [sec]));
  root.set('block_entities', new NbtList(TagType.Compound, []));
  return root;
}

/**
 * chunks: { '0,0': [{x,y,z,state}, …], '1,0': … }
 * 坐标是世界坐标；chunk key 是区块坐标。
 */
export function writeChunks(worldDir, dimension, chunks) {
  const table = new BlockStateTable();
  const byRegion = new Map();
  for (const [key, edits] of Object.entries(chunks)) {
    const [cx, cz] = key.split(',').map(Number);
    const chunk = decodeChunk(emptyChunkRoot(), table);
    for (const e of edits ?? []) chunk.setBlock(e.x & 15, e.y, e.z & 15, table.intern(e.state));
    encodeChunk(chunk, table);
    const regionKey = `${cx >> 5},${cz >> 5}`;
    if (!byRegion.has(regionKey)) byRegion.set(regionKey, []);
    byRegion.get(regionKey).push({ cx, cz, root: chunk.root });
  }
  const dir = regionDirOf(worldDir, dimension);
  fs.mkdirSync(dir, { recursive: true });
  for (const [regionKey, list] of byRegion) {
    const [rx, rz] = regionKey.split(',').map(Number);
    const file = path.join(dir, `r.${rx}.${rz}.mca`);
    const region = RegionFile.open(file);
    for (const c of list) region.setChunk(c.cx & 31, c.cz & 31, writeNbt(c.root), 2);
    region.save();
    region.close();
  }
}

export function makeWorld(tag, chunks) {
  const world = path.join(tempDir(tag), 'world');
  writeChunks(world, 'minecraft:overworld', chunks);
  const level = new NbtCompound();
  const data = new NbtCompound();
  data.set('DataVersion', new NbtInt(5023));
  const version = new NbtCompound();
  version.set('Name', new NbtString('26.3'));
  data.set('Version', version);
  level.set('Data', data);
  fs.writeFileSync(path.join(world, 'level.dat'), writeNbtGzip(level));
  return world;
}

export function floor(offsetX = 0, offsetZ = 0) {
  const edits = [];
  for (let x = 0; x < 16; x++) {
    for (let z = 0; z < 16; z++) edits.push({ x: offsetX + x, y: -64, z: offsetZ + z, state: 'minecraft:stone' });
  }
  return edits;
}

/** 直接改世界里的方块（测试里模拟玩家操作）。 */
export function writeEdits(worldDir, dimension, edits) {
  return writeBlocks(worldDir, dimension, edits);
}

/** 统计一个区块里各方块名的数量。 */
export function countStates(worldDir, dimension, chunkX, chunkZ) {
  const table = new BlockStateTable();
  const file = path.join(regionDirOf(worldDir, dimension), `r.${chunkX >> 5}.${chunkZ >> 5}.mca`);
  const region = RegionFile.open(file);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(chunkX & 31, chunkZ & 31)), table);
  region.close();
  const counts = new Map();
  for (const sec of chunk.sections.values()) {
    for (let i = 0; i < 4096; i++) {
      const id = sec.paletteIds[sec.blocks[i]];
      if (id === table.air) continue;
      const name = table.nameOf(id);
      counts.set(name, (counts.get(name) ?? 0) + 1);
    }
  }
  return counts;
}

/** 找出一个区块里指定方块名的所有坐标（世界坐标）。 */
export function findBlocks(worldDir, dimension, chunkX, chunkZ, blockName) {
  const table = new BlockStateTable();
  const file = path.join(regionDirOf(worldDir, dimension), `r.${chunkX >> 5}.${chunkZ >> 5}.mca`);
  const region = RegionFile.open(file);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(chunkX & 31, chunkZ & 31)), table);
  region.close();
  const out = [];
  for (const sec of chunk.sections.values()) {
    for (let i = 0; i < 4096; i++) {
      const id = sec.paletteIds[sec.blocks[i]];
      if (table.nameOf(id) !== blockName) continue;
      out.push({
        x: chunkX * 16 + (i & 15),
        y: sec.y * 16 + ((i >> 8) & 15),
        z: chunkZ * 16 + ((i >> 4) & 15),
      });
    }
  }
  return out;
}
