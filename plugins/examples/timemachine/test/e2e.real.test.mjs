// 真实 26.3 存档端到端：快照 → 改方块 → diff → 只回滚建筑 → 读回验证。
// 需要本机的验收存档；没有就 skip。原档只读，所有操作都在 ~/.capy/work 下的副本里。
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { BlockStateTable } from '../lib/chunk.mjs';
import { SnapshotStore } from '../lib/snapshot.mjs';
import { clusterChanges, diffWorld } from '../lib/diff.mjs';
import { WorldReader, rollbackOperations, undoLastRollback } from '../lib/apply.mjs';
import { countStates, findBlocks, writeEdits } from '../test-support/world.mjs';

const REAL_SAVE = process.env.TM_REAL_SAVE ?? path.join(os.homedir(), '.capy', 'work', 'tm-inst2', 'saves', 'tm2');
const SRC_REGION = path.join(REAL_SAVE, 'dimensions', 'minecraft', 'overworld', 'region', 'r.0.0.mca');
const WORK_ROOT = process.env.TM_E2E_ROOT ?? path.join(os.homedir(), '.capy', 'work');

function copyWorld() {
  const root = fs.mkdtempSync(path.join(WORK_ROOT, 'tm17-e2e-'));
  const world = path.join(root, 'world');
  fs.cpSync(REAL_SAVE, world, { recursive: true });
  return { root, world };
}

/** 拆掉验收存档里原来的房子（x 100..109, y -60..-57, z 100..109），留下地基那层泥土。 */
function removeOriginalHouse(world) {
  const edits = [];
  for (let x = 100; x <= 109; x++) {
    for (let y = -60; y <= -57; y++) {
      for (let z = 100; z <= 109; z++) edits.push({ x, y, z, state: 'minecraft:air' });
    }
  }
  edits.push({ x: 106, y: -59, z: 104, state: 'minecraft:air', be: null });
  writeEdits(world, 'minecraft:overworld', edits);
}

function buildHouse() {
  const edits = [];
  for (let x = 100; x <= 109; x++) {
    for (let y = -60; y <= -57; y++) {
      for (let z = 100; z <= 109; z++) edits.push({ x, y, z, state: 'minecraft:oak_planks' });
    }
  }
  return edits;
}

function harvestWheat(world, count) {
  // 农田是 10×10 里 96 格（另外 4 格是泥土），所以按真实小麦坐标收，别按矩形硬点。
  const wheat = findBlocks(world, 'minecraft:overworld', 7, 6, 'minecraft:wheat');
  return { edits: wheat.slice(0, count).map((p) => ({ ...p, state: 'minecraft:air' })), wheat };
}

test('真实存档端到端：快照 → 造房+收麦 → diff → 只回滚建筑 → 农田没变、房子没了 → 撤销', (t) => {
  if (!fs.existsSync(SRC_REGION)) {
    t.skip(`没有真实存档: ${SRC_REGION}`);
    return;
  }

  const { root, world } = copyWorld();
  t.diagnostic(`工作副本: ${world}`);
  t.diagnostic(`原档大小: ${(fs.statSync(SRC_REGION).size / 1024 / 1024).toFixed(2)} MiB (r.0.0.mca)`);

  const table = new BlockStateTable();
  const store = new SnapshotStore(path.join(root, 'timemachine', 'store'));

  // 1) 先把原房子拆掉，得到「快照前」的基线世界（只剩农田）。
  removeOriginalHouse(world);
  const baseCounts = countStates(world, 'minecraft:overworld', 6, 6);
  assert.equal(baseCounts.get('minecraft:oak_planks') ?? 0, 0, '基线里不应有木板');
  t.diagnostic(`基线 chunk(6,6): planks=0 dirt=${baseCounts.get('minecraft:dirt')} grass=${baseCounts.get('minecraft:grass_block')}`);

  // 2) 快照。
  let t0 = performance.now();
  const snap = store.takeSnapshot(world, { id: 'before-build' });
  t.diagnostic(`快照 ${snap.id}: ${Object.keys(snap.files).length} 个文件, ${(performance.now() - t0).toFixed(1)} ms`);

  // 刚拍完、什么都没改：diff 必须是 0（防止把「同内容」误报成变化）。
  const baselineDiff = diffWorld(snap, store, world, table);
  assert.equal(baselineDiff.changes.length, 0, '未修改的世界不应有差异');
  t.diagnostic(`基线自检 diff: ${baselineDiff.comparedChunks} 个区块, 0 个变化`);

  // 3) 用手上的工具改方块：造一座 10×10×4 的橡木房子，再收掉 48 格小麦。
  const houseEdits = buildHouse();
  const harvest = harvestWheat(world, 48);
  const harvestedOne = harvest.wheat[0];
  const keptOne = harvest.wheat[60];
  t0 = performance.now();
  writeEdits(world, 'minecraft:overworld', [...houseEdits, ...harvest.edits]);
  t.diagnostic(`改方块: 造房 ${houseEdits.length} 块 + 收麦 ${harvest.edits.length} 块, ${(performance.now() - t0).toFixed(1)} ms`);

  // 4) diff：快照 vs 世界。
  t0 = performance.now();
  const diff = diffWorld(snap, store, world, table);
  const diffMs = performance.now() - t0;
  t.diagnostic(`diff: ${diff.comparedChunks} 个区块比对, ${diff.changedChunks} 个有变化, ${diff.changes.length} 个方块变化, ${diffMs.toFixed(1)} ms`);
  assert.equal(diff.changes.length, 448, '应是 400 块房子 + 48 格小麦');
  assert.equal(diff.warnings.length, 0);

  // 5) 聚类成操作：建筑 400、农田 48。
  const ops = clusterChanges(diff.changes, table);
  for (const op of ops) t.diagnostic(`操作 ${op.id}: ${op.name} (${op.changes.length} 块, 类别 ${op.categoryLabel})`);
  assert.equal(ops.length, 2, ops.map((o) => o.name).join(' / '));
  const building = ops.find((o) => o.category === 1);
  const farming = ops.find((o) => o.category === 2);
  assert.ok(building && farming);
  assert.equal(building.name, '建造 · 橡木木板为主 · 400 块');
  assert.equal(farming.name, '农田 · 小麦 · 48 块');

  // 6) 只回滚建筑。
  const backupRoot = path.join(root, 'timemachine', 'backups');
  t0 = performance.now();
  const result = rollbackOperations(world, [building], table, { backupRoot });
  const rollbackMs = performance.now() - t0;
  t.diagnostic(`回滚建筑: writes=${result.writes} conflicts=${result.conflicts} blocks=${result.blocksWritten} regions=${result.regionsTouched} backup=${result.backup?.id} (${rollbackMs.toFixed(1)} ms)`);
  assert.equal(result.ok, true, result.errors.join('; '));
  assert.equal(result.writes, 400);
  assert.equal(result.blocksWritten, 400);
  assert.equal(result.conflicts, 0);

  // 7) 读回验证：房子没了，农田保持「收过 48 格」的状态。
  const houseCounts = countStates(world, 'minecraft:overworld', 6, 6);
  const farmCounts = countStates(world, 'minecraft:overworld', 7, 6);
  t.diagnostic(`回滚后 chunk(6,6): planks=${houseCounts.get('minecraft:oak_planks') ?? 0} dirt=${houseCounts.get('minecraft:dirt')} grass=${houseCounts.get('minecraft:grass_block')}`);
  t.diagnostic(`回滚后 chunk(7,6): farmland=${farmCounts.get('minecraft:farmland')} wheat=${farmCounts.get('minecraft:wheat')}`);
  assert.equal(houseCounts.get('minecraft:oak_planks') ?? 0, 0, '房子（木板）应全部消失');
  assert.equal(houseCounts.get('minecraft:chest') ?? 0, 0);
  assert.equal(farmCounts.get('minecraft:farmland'), 96, '耕地 96 格没被回滚');
  assert.equal(farmCounts.get('minecraft:wheat'), 48, '小麦保持被收掉 48 格后的 48 格');

  const reader = new WorldReader(world, table);
  try {
    assert.equal(table.nameOf(reader.getBlock('minecraft:overworld', 100, -60, 100)), 'minecraft:air', '房子第一块应没了');
    assert.equal(table.nameOf(reader.getBlock('minecraft:overworld', 109, -57, 109)), 'minecraft:air', '房子最后一块应没了');
    assert.equal(table.nameOf(reader.getBlock('minecraft:overworld', 112, -61, 100)), 'minecraft:farmland', '农田耕地还在');
    assert.equal(table.nameOf(reader.getBlock('minecraft:overworld', harvestedOne.x, harvestedOne.y, harvestedOne.z)), 'minecraft:air', '被收掉的小麦仍为空');
    assert.equal(table.nameOf(reader.getBlock('minecraft:overworld', keptOne.x, keptOne.y, keptOne.z)), 'minecraft:wheat', '没被收的小麦还在');
  } finally {
    reader.close();
  }

  // 8) 撤销上次回滚：用备份覆盖回去，房子和 96 格小麦都回来。
  const undo = undoLastRollback(world, backupRoot);
  t.diagnostic(`撤销: backup=${undo.backup} files=${undo.files}`);
  assert.equal(undo.ok, true, undo.errors.join('; '));
  const restoredHouse = countStates(world, 'minecraft:overworld', 6, 6);
  const restoredFarm = countStates(world, 'minecraft:overworld', 7, 6);
  assert.equal(restoredHouse.get('minecraft:oak_planks'), 400);
  assert.equal(restoredFarm.get('minecraft:wheat'), 48, '撤销只回滚「回滚」本身，收麦保持不变');

  t.diagnostic(`端到端通过；工作目录: ${root}`);
});
