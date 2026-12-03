import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import {
  NbtCompound, NbtInt, NbtString, readNbt,
} from '../lib/nbt.mjs';
import { BlockStateTable, decodeChunk } from '../lib/chunk.mjs';
import { RegionFile } from '../lib/region.mjs';
import { SnapshotStore, regionDirOf } from '../lib/snapshot.mjs';
import { clusterChanges, diffWorld } from '../lib/diff.mjs';
import {
  WorldReader, listBackups, planRollback, rollbackOperations, undoLastRollback,
} from '../lib/apply.mjs';
import { countStates, floor, makeWorld, writeChunks, writeEdits } from '../test-support/world.mjs';

function chestBe(x, y, z) {
  const be = new NbtCompound();
  be.set('id', new NbtString('minecraft:chest'));
  be.set('x', new NbtInt(x));
  be.set('y', new NbtInt(y));
  be.set('z', new NbtInt(z));
  be.set('LootTable', new NbtString('minecraft:chests/simple_dungeon'));
  return be;
}

function buildHouse() {
  const edits = [];
  for (let x = 0; x <= 4; x++) {
    for (let y = -60; y <= -57; y++) {
      for (let z = 0; z <= 4; z++) edits.push({ x, y, z, state: 'minecraft:oak_planks' });
    }
  }
  edits.push({ x: 2, y: -59, z: 2, state: 'minecraft:chest', be: chestBe(2, -59, 2) });
  return edits;
}

function plantFarm() {
  const edits = [];
  for (let x = 16; x <= 18; x++) {
    for (let z = 0; z <= 2; z++) {
      edits.push({ x, y: -64, z, state: 'minecraft:farmland' });
      edits.push({ x, y: -63, z, state: 'minecraft:wheat' });
    }
  }
  return edits;
}

test('apply：只回滚建筑 → 房子没了、农田原样、备份可撤销', () => {
  const base = makeWorld('apply-base', { '0,0': floor(), '1,0': floor(16, 0) });
  const store = new SnapshotStore(path.join(path.dirname(base), 'store'));
  const snap = store.takeSnapshot(base, { id: 'base' });

  writeEdits(base, 'minecraft:overworld', [...buildHouse(), ...plantFarm()]);
  const table = new BlockStateTable();
  const diff = diffWorld(snap, store, base, table);
  assert.equal(diff.changes.length, 100 + 18);

  const ops = clusterChanges(diff.changes, table);
  assert.equal(ops.length, 2, ops.map((o) => o.name).join(' / '));
  const building = ops.find((o) => o.name.startsWith('建造'));
  const farming = ops.find((o) => o.name.startsWith('农田'));
  assert.ok(building, '应有建造操作');
  assert.ok(farming, '应有农田操作');
  assert.equal(building.changes.length, 100);
  assert.equal(building.name, '建造 · 橡木木板为主 · 100 块');

  fs.mkdirSync(path.join(base, 'data'), { recursive: true });
  fs.writeFileSync(path.join(base, 'data', 'extra.dat'), 'not-a-region');
  fs.writeFileSync(path.join(base, 'session.lock'), 'locked');

  const backupRoot = path.join(path.dirname(base), 'backups');
  const result = rollbackOperations(base, [building], table, { backupRoot });
  assert.equal(result.ok, true, result.errors.join('; '));
  assert.equal(result.writes, 100);
  assert.equal(result.conflicts, 0);
  assert.equal(result.blocksWritten, 100);
  assert.equal(result.blockEntitiesWritten, 1);
  assert.ok(result.backup?.id, '应生成备份');
  assert.ok(fs.existsSync(path.join(backupRoot, result.backup.id, 'meta.json')));
  assert.ok(fs.existsSync(path.join(backupRoot, result.backup.id, 'world', 'region', 'r.0.0.mca')));
  assert.ok(fs.existsSync(path.join(backupRoot, result.backup.id, 'world', 'data', 'extra.dat')), '整档备份应包含 data/');
  assert.equal(fs.existsSync(path.join(backupRoot, result.backup.id, 'world', 'session.lock')), false, '不该备份 session.lock');
  assert.equal(listBackups(backupRoot).length, 1);

  const houseCounts = countStates(base, 'minecraft:overworld', 0, 0);
  assert.equal(houseCounts.get('minecraft:oak_planks') ?? 0, 0, '房子应被清掉');
  assert.equal(houseCounts.get('minecraft:chest') ?? 0, 0, '箱子应被清掉');

  const farmCounts = countStates(base, 'minecraft:overworld', 1, 0);
  assert.equal(farmCounts.get('minecraft:farmland'), 9, '农田没被回滚');
  assert.equal(farmCounts.get('minecraft:wheat'), 9, '小麦没被回滚');

  const file = path.join(regionDirOf(base, 'minecraft:overworld'), 'r.0.0.mca');
  const region = RegionFile.open(file);
  const chunk = decodeChunk(readNbt(region.readChunkRaw(0, 0)), table);
  region.close();
  assert.equal(chunk.getBlockEntity(2, -59, 2), null, '箱子方块实体应删除');

  const reader = new WorldReader(base, table);
  const planAgain = planRollback([building], reader);
  reader.close();
  assert.equal(planAgain.writes.length, 0);
  assert.equal(planAgain.alreadyDone, 100);

  const undo = undoLastRollback(base, backupRoot);
  assert.equal(undo.ok, true, undo.errors.join('; '));
  assert.equal(undo.files, 3, '备份里 level.dat + 一个 region + data/extra.dat');
  const restored = countStates(base, 'minecraft:overworld', 0, 0);
  assert.equal(restored.get('minecraft:oak_planks'), 99);
  assert.equal(restored.get('minecraft:chest'), 1);
  const farmAfterUndo = countStates(base, 'minecraft:overworld', 1, 0);
  assert.equal(farmAfterUndo.get('minecraft:wheat'), 9, '撤销回滚不应动农田');
});

test('apply：Head 既不是 before 也不是 after → 冲突；force 时强写', () => {
  const world = makeWorld('apply-conflict', { '0,0': floor() });
  const table = new BlockStateTable();
  const before = table.air;
  const after = table.intern('minecraft:oak_planks');
  const other = table.intern('minecraft:stone');
  const change = {
    dimension: 'minecraft:overworld', x: 0, y: -60, z: 0,
    before, after, beBefore: null, beAfter: null,
  };
  const op = { id: 'op-1', name: '建造 · 橡木木板为主 · 1 块', changes: [change] };

  writeEdits(world, 'minecraft:overworld', [{ x: 0, y: -60, z: 0, state: 'minecraft:stone' }]);
  let reader = new WorldReader(world, table);
  const plan = planRollback([op], reader);
  reader.close();
  assert.equal(plan.writes.length, 0);
  assert.equal(plan.conflicts.length, 1);
  assert.equal(plan.conflicts[0].headState, other);

  const skipped = rollbackOperations(world, [op], table, {
    backupRoot: path.join(path.dirname(world), 'b'),
  });
  assert.equal(skipped.writes, 0);
  assert.equal(skipped.conflicts, 1);
  assert.equal(skipped.backup, null, '没有写入就不该备份');

  reader = new WorldReader(world, table);
  const forced = planRollback([op], reader, 'force');
  reader.close();
  assert.equal(forced.writes.length, 1);
  assert.equal(forced.conflicts.length, 0);
});

test('apply：跨维度写回（下界）', () => {
  const world = makeWorld('apply-dim', { '0,0': floor() });
  writeChunks(world, 'minecraft:the_nether', { '0,0': [] });

  const table = new BlockStateTable();
  const netherrack = table.intern('minecraft:netherrack');
  const change = {
    dimension: 'minecraft:the_nether', x: 0, y: 64, z: 0,
    before: netherrack, after: table.air, beBefore: null, beAfter: null,
  };
  const op = { id: 'op-1', name: '改动 · 下界岩 · 1 块', changes: [change] };
  const result = rollbackOperations(world, [op], table, {
    backupRoot: path.join(path.dirname(world), 'b-dim'),
  });
  assert.equal(result.ok, true, result.errors.join('; '));
  assert.equal(result.blocksWritten, 1);
  const reader = new WorldReader(world, table);
  assert.equal(reader.getBlock('minecraft:the_nether', 0, 64, 0), netherrack);
  reader.close();
});
