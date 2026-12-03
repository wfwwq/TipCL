import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';
import {
  NbtCompound, NbtInt, NbtString, readNbt, writeNbt,
} from '../lib/nbt.mjs';
import { BlockStateTable, decodeChunk, encodeChunk } from '../lib/chunk.mjs';
import { RegionFile } from '../lib/region.mjs';
import { SnapshotStore } from '../lib/snapshot.mjs';
import { clusterChanges, diffManifests, diffWorld, parseRegionRel } from '../lib/diff.mjs';
import { floor, makeWorld } from '../test-support/world.mjs';

function house() {
  const edits = [];
  for (let x = 0; x <= 9; x++) for (let y = -60; y <= -58; y++) for (let z = 0; z <= 9; z++) {
    edits.push({ x, y, z, state: 'minecraft:oak_planks' });
  }
  return edits;
}

function farm() {
  const edits = [];
  for (let x = 0; x <= 5; x++) for (let z = 0; z <= 5; z++) {
    edits.push({ x: 16 + x, y: -64, z, state: 'minecraft:farmland' });
    edits.push({ x: 16 + x, y: -63, z, state: 'minecraft:wheat' });
  }
  return edits;
}

test('diff：解析 region 相对路径 → 维度与区域坐标', () => {
  assert.deepEqual(parseRegionRel('region/r.0.0.mca'), {
    dimension: 'minecraft:overworld', regionX: 0, regionZ: 0,
  });
  assert.deepEqual(parseRegionRel('DIM-1/region/r.-1.2.mca'), {
    dimension: 'minecraft:the_nether', regionX: -1, regionZ: 2,
  });
  assert.deepEqual(parseRegionRel('dimensions/minecraft/the_end/region/r.0.-1.mca'), {
    dimension: 'minecraft:the_end', regionX: 0, regionZ: -1,
  });
  assert.equal(parseRegionRel('data/nope.mca'), null);
});

test('diff + 聚类：快照 vs 世界，房子/农田各自成操作，新生成区块不计入变化', () => {
  const baseWorld = makeWorld('diff-base', {
    '0,0': floor(),
    '1,0': floor(16, 0),
  });
  const store = new SnapshotStore(path.join(path.dirname(baseWorld), 'store'));
  const table = new BlockStateTable();
  const snap = store.takeSnapshot(baseWorld, { id: 'base' });

  const headWorld = makeWorld('diff-head', {
    '0,0': [...floor(), ...house()],
    '1,0': [...floor(16, 0), ...farm()],
    '2,0': floor(32, 0),
  });
  const diff = diffWorld(snap, store, headWorld, table);
  assert.equal(diff.changes.length, 300 + 72);
  assert.equal(diff.comparedChunks, 2);
  assert.equal(diff.changedChunks, 2);
  assert.equal(diff.newChunks, 1);
  assert.equal(diff.deletedChunks, 0);
  assert.equal(diff.warnings.length, 0);

  const houseChanges = diff.changes.filter((c) => c.dimension === 'minecraft:overworld' && c.x <= 9 && c.z <= 9);
  assert.equal(houseChanges.length, 300);
  assert.ok(houseChanges.every((c) => c.before === table.air && c.y >= -60 && c.y <= -58));

  const ops = clusterChanges(diff.changes, table);
  assert.equal(ops.length, 2, `应聚成两个操作，实际: ${ops.map((o) => o.name).join(' / ')}`);
  const building = ops.find((o) => o.name.startsWith('建造'));
  const farming = ops.find((o) => o.name.startsWith('农田'));
  assert.ok(building, '应有建造操作');
  assert.ok(farming, '应有农田操作');
  assert.equal(building.changes.length, 300);
  assert.equal(building.name, '建造 · 橡木木板为主 · 300 块');
  assert.equal(farming.changes.length, 72);
  assert.equal(farming.name, '农田 · 耕地 · 72 块');
  assert.deepEqual([building.id, farming.id].sort(), ['op-1', 'op-2']);

  // 快照 vs 快照：结果应与快照 vs 世界一致。
  const headSnap = store.takeSnapshot(headWorld, { id: 'head', previous: snap });
  const diff2 = diffManifests(snap, headSnap, store, table);
  assert.equal(diff2.changes.length, diff.changes.length);
  assert.equal(diff2.newChunks, 1);
});

test('diff：只有方块实体变化时也产出一条 before==after 的变化', () => {
  const baseWorld = makeWorld('be-base', {
    '0,0': [...floor(), { x: 1, y: -60, z: 1, state: 'minecraft:chest' }],
  });
  const store = new SnapshotStore(path.join(path.dirname(baseWorld), 'store'));
  const table = new BlockStateTable();
  const snap = store.takeSnapshot(baseWorld, { id: 'be-base' });

  // 手工改 head 区块里的 block_entities（方块不变，只加箱子内容）。
  const file = path.join(baseWorld, 'region', 'r.0.0.mca');
  const region = RegionFile.open(file);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(0, 0)), table);
  const be = new NbtCompound();
  be.set('id', new NbtString('minecraft:chest'));
  be.set('x', new NbtInt(1));
  be.set('y', new NbtInt(-60));
  be.set('z', new NbtInt(1));
  be.set('LootTable', new NbtString('minecraft:chests/simple_dungeon'));
  chunk.setBlockEntity(1, -60, 1, be);
  encodeChunk(chunk, table);
  region.setChunk(0, 0, writeNbt(chunk.root), 2);
  region.save();
  region.close();

  const diff = diffWorld(snap, store, baseWorld, table);
  assert.equal(diff.changes.length, 1);
  const c = diff.changes[0];
  assert.equal(c.x, 1);
  assert.equal(c.y, -60);
  assert.equal(c.z, 1);
  assert.equal(c.before, c.after);
  assert.equal(c.beBefore, null);
  assert.equal(c.beAfter.getString('LootTable'), 'minecraft:chests/simple_dungeon');
});

test('diff：head 区块不是 full 时跳过（与 C# 一致）', () => {
  const baseWorld = makeWorld('prototype-base', { '0,0': floor() });
  const store = new SnapshotStore(path.join(path.dirname(baseWorld), 'store'));
  const table = new BlockStateTable();
  const snap = store.takeSnapshot(baseWorld, { id: 'base' });

  // 直接把 head 的一个区块状态改成 minecraft:prototype。
  const file = path.join(baseWorld, 'region', 'r.0.0.mca');
  const region = RegionFile.open(file);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(0, 0)), table);
  chunk.root.set('Status', new NbtString('minecraft:prototype'));
  chunk.setBlock(0, -64, 0, table.intern('minecraft:gold_block'));
  encodeChunk(chunk, table);
  region.setChunk(0, 0, writeNbt(chunk.root), 2);
  region.save();
  region.close();

  const diff = diffWorld(snap, store, baseWorld, table);
  assert.equal(diff.changes.length, 0);
  assert.equal(diff.changedChunks, 0);
});

test('聚类：小于 8 块、附近没有大操作的碎片归「零散改动」', () => {
  const table = new BlockStateTable();
  const changes = [];
  for (let i = 0; i < 5; i++) {
    changes.push({ dimension: 'minecraft:overworld', x: 200 + i, y: 0, z: 200, before: table.air, after: table.intern('minecraft:stone') });
  }
  const ops = clusterChanges(changes, table);
  assert.equal(ops.length, 1);
  assert.equal(ops[0].name, '零散改动');
  assert.equal(ops[0].changes.length, 5);
});

test('聚类：相邻的建筑与农田在同一个连通分量里，也会按类别拆成两个操作', () => {
  const table = new BlockStateTable();
  const planks = table.intern('minecraft:oak_planks');
  const farmland = table.intern('minecraft:farmland');
  const changes = [];
  for (let x = 0; x <= 9; x++) {
    for (let z = 0; z <= 3; z++) {
      changes.push({ dimension: 'minecraft:overworld', x, y: 0, z, before: table.air, after: planks });
      changes.push({ dimension: 'minecraft:overworld', x: x + 10, y: 0, z, before: table.air, after: farmland });
    }
  }
  const ops = clusterChanges(changes, table);
  assert.equal(ops.length, 2, ops.map((o) => o.name).join(' / '));
  assert.deepEqual(ops.map((o) => o.category).sort(), [1, 2]);
  assert.deepEqual(ops.map((o) => o.changes.length).sort(), [40, 40]);
  const names = ops.map((o) => o.name).sort();
  assert.deepEqual(names, ['农田 · 耕地 · 40 块', '建造 · 橡木木板为主 · 40 块']);
});

test('diff：外置 .mcc 单独变化也能被发现（不能被 .mca 的快速路径跳过）', () => {
  const world = makeWorld('mcc-diff', { '0,0': floor() });
  const table = new BlockStateTable();
  const regionFile = path.join(world, 'region', 'r.0.0.mca');

  // 把 0,0 改成外置 zlib（0x82），生成 .mcc。
  let region = RegionFile.open(regionFile);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(0, 0)), table);
  region.setChunk(0, 0, writeNbt(chunk.root), 0x82);
  region.save();
  region.close();
  assert.ok(fs.existsSync(path.join(world, 'region', 'c.0.0.mcc')));

  const store = new SnapshotStore(path.join(path.dirname(world), 'store'));
  const snap = store.takeSnapshot(world, { id: 'mcc-base' });

  // 只改 .mcc，不动 .mca 头部。
  const mcc = path.join(world, 'region', 'c.0.0.mcc');
  const ext = decodeChunk(readNbt(zlib.inflateSync(fs.readFileSync(mcc))), table);
  ext.setBlock(3, -60, 3, table.intern('minecraft:gold_block'));
  encodeChunk(ext, table);
  fs.writeFileSync(mcc, zlib.deflateSync(writeNbt(ext.root)));

  const diff = diffWorld(snap, store, world, table);
  assert.equal(diff.changes.length, 1);
  assert.equal(diff.changes[0].x, 3);
  assert.equal(diff.changes[0].y, -60);
  assert.equal(diff.changes[0].z, 3);
  assert.equal(table.nameOf(diff.changes[0].after), 'minecraft:gold_block');
});
