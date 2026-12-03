// 直接改存档里的方块：验收 / 测试 / 排障用的小工具（宿主不需要它，游戏自己会写）。
// 与回滚一样走 region + chunk 编解码，写完重排扇区并原子替换。

import fs from 'node:fs';
import path from 'node:path';
import { RegionFile } from './region.mjs';
import { readNbt, writeNbt } from './nbt.mjs';
import { BlockStateTable, decodeChunk, encodeChunk } from './chunk.mjs';
import { regionDirOf } from './snapshot.mjs';

/**
 * edits: [{ x, y, z, state, be? }]
 *   state 是规范方块状态串；null / '' / 'minecraft:air' 都按空气处理。
 *   be 省略 = 不动方块实体；null = 删除；NbtCompound = 写入。
 * @returns {{ blocks: number, chunks: number }}
 */
export function writeBlocks(worldDir, dimension, edits, table = new BlockStateTable()) {
  const byChunk = new Map();
  for (const e of edits) {
    const key = `${e.x >> 4},${e.z >> 4}`;
    if (!byChunk.has(key)) byChunk.set(key, []);
    byChunk.get(key).push(e);
  }
  let blocks = 0;
  for (const [key, list] of byChunk) {
    const [cx, cz] = key.split(',').map(Number);
    const file = path.join(regionDirOf(worldDir, dimension), `r.${cx >> 5}.${cz >> 5}.mca`);
    const region = RegionFile.open(file);
    try {
      const raw = region.readChunkRaw(cx & 31, cz & 31);
      if (!raw) throw new Error(`区块不存在: ${dimension} ${cx},${cz}`);
      const chunk = decodeChunk(readNbt(raw), table);
      for (const e of list) {
        const state = e.state == null || e.state === '' ? 'minecraft:air' : e.state;
        chunk.setBlock(e.x & 15, e.y, e.z & 15, table.intern(state));
        if (e.be !== undefined) chunk.setBlockEntity(e.x, e.y, e.z, e.be);
        blocks += 1;
      }
      encodeChunk(chunk, table);
      region.setChunk(cx & 31, cz & 31, writeNbt(chunk.root), 2);
      region.save();
    } finally {
      region.close();
    }
  }
  return { blocks, chunks: byChunk.size };
}

export function fillBlocks(worldDir, dimension, x1, y1, z1, x2, y2, z2, state) {
  const edits = [];
  for (let x = Math.min(x1, x2); x <= Math.max(x1, x2); x++) {
    for (let y = Math.min(y1, y2); y <= Math.max(y1, y2); y++) {
      for (let z = Math.min(z1, z2); z <= Math.max(z1, z2); z++) edits.push({ x, y, z, state });
    }
  }
  return writeBlocks(worldDir, dimension, edits);
}

export function readBlock(worldDir, dimension, x, y, z, table = new BlockStateTable()) {
  const file = path.join(regionDirOf(worldDir, dimension), `r.${x >> 9}.${z >> 9}.mca`);
  if (!fs.existsSync(file)) return null;
  const region = RegionFile.open(file);
  try {
    const raw = region.readChunkRaw((x >> 4) & 31, (z >> 4) & 31);
    if (!raw) return null;
    const chunk = decodeChunk(readNbt(raw), table);
    return table.get(chunk.getBlock(x & 15, y, z & 15));
  } finally {
    region.close();
  }
}
