import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  NbtCompound, NbtInt, NbtString, writeNbt, writeNbtGzip,
} from '../lib/nbt.mjs';
import {
  SnapshotStore, dimensionFromDir, enumerateWorldFiles, readLevelDat, regionDirOf,
} from '../lib/snapshot.mjs';
import { RegionFile } from '../lib/region.mjs';

function tempDir(tag) {
  return fs.mkdtempSync(path.join(os.tmpdir(), `tipcl-tm-${tag}-`));
}

function writeChunk(file, label, compression = 2) {
  const root = new NbtCompound();
  root.set('DataVersion', new NbtInt(5023));
  root.set('Status', new NbtString('minecraft:full'));
  root.set('label', new NbtString(label));
  const region = RegionFile.open(file);
  region.setChunk(0, 0, writeNbt(root), compression);
  region.save();
  region.close();
}

function makeWorld(tag) {
  const world = path.join(tempDir(tag), '世界');
  fs.mkdirSync(path.join(world, 'region'), { recursive: true });
  fs.mkdirSync(path.join(world, 'DIM1', 'region'), { recursive: true });
  fs.mkdirSync(path.join(world, 'dimensions', 'minecraft', 'the_nether', 'region'), { recursive: true });
  fs.mkdirSync(path.join(world, 'data'), { recursive: true });
  fs.writeFileSync(path.join(world, 'data', 'ignored.dat'), 'x');

  const level = new NbtCompound();
  const data = new NbtCompound();
  data.set('DataVersion', new NbtInt(5023));
  data.set('LevelName', new NbtString('测试世界'));
  const version = new NbtCompound();
  version.set('Name', new NbtString('26.3'));
  data.set('Version', version);
  level.set('Data', data);
  fs.writeFileSync(path.join(world, 'level.dat'), writeNbtGzip(level));

  writeChunk(path.join(world, 'region', 'r.0.0.mca'), 'overworld');
  fs.writeFileSync(path.join(world, 'region', 'c.0.0.mcc'), 'external');
  writeChunk(path.join(world, 'DIM1', 'region', 'r.0.0.mca'), 'end');
  writeChunk(path.join(world, 'dimensions', 'minecraft', 'the_nether', 'region', 'r.-1.0.mca'), 'nether');
  return world;
}

test('snapshot：枚举 level.dat 与各维度 region，跳过 data/', () => {
  const world = makeWorld('snap-enum');
  const files = enumerateWorldFiles(world);
  assert.deepEqual(files, [
    'DIM1/region/r.0.0.mca',
    'dimensions/minecraft/the_nether/region/r.-1.0.mca',
    'level.dat',
    'region/c.0.0.mcc',
    'region/r.0.0.mca',
  ]);
  assert.equal(regionDirOf(world, 'minecraft:the_nether'),
    path.join(world, 'dimensions', 'minecraft', 'the_nether', 'region'));
  assert.equal(dimensionFromDir('DIM1'), 'minecraft:the_end');
  assert.equal(dimensionFromDir('dimensions/minecraft/overworld'), 'minecraft:overworld');
  assert.equal(dimensionFromDir('dimensions/terralith/overworld'), 'terralith:overworld');
  assert.equal(dimensionFromDir('nope'), null);

  const level = readLevelDat(world);
  assert.equal(level.dataVersion, 5023);
  assert.equal(level.versionName, '26.3');
  assert.equal(level.levelName, '测试世界');
});

test('snapshot：内容寻址、清单字段、第二次快照复用 sha 且不重复复制', () => {
  const world = makeWorld('snap-store');
  const store = new SnapshotStore(path.join(path.dirname(world), 'timemachine'));
  const first = store.takeSnapshot(world, { id: 's-1', worldName: '测试世界' });
  assert.equal(first.id, 's-1');
  assert.equal(first.data_version, 5023);
  assert.equal(first.game_version, '26.3');
  assert.equal(Object.keys(first.files).length, 5);
  for (const [rel, info] of Object.entries(first.files)) {
    assert.match(info.sha, /^[0-9a-f]{64}$/);
    assert.ok(fs.existsSync(store.objectPath(info.sha)), `${rel} 的内容块应存在`);
    assert.equal(store.objectPath(info.sha).endsWith('.mca'), true);
  }
  const objectsAfterFirst = countObjects(store);

  const second = store.takeSnapshot(world, { id: 's-2', worldName: '测试世界', previous: first });
  assert.equal(countObjects(store), objectsAfterFirst, '没变的内容不应复制第二份');
  for (const rel of Object.keys(first.files)) {
    assert.equal(second.files[rel].sha, first.files[rel].sha, `${rel} 应复用 sha`);
  }

  assert.equal(store.getManifest('s-1').id, 's-1');
  assert.equal(store.listManifests().length, 2);
  assert.equal(store.latest().id, 's-2');
});

test('snapshot：文件变了才产生新内容块；forceRehash 能发现同大小同 mtime 的改动', () => {
  const world = makeWorld('snap-change');
  const store = new SnapshotStore(path.join(path.dirname(world), 'timemachine'));
  const first = store.takeSnapshot(world, { id: 'a' });
  const rel = 'region/r.0.0.mca';
  const file = path.join(world, 'region', 'r.0.0.mca');
  const stat = fs.statSync(file);

  // 同大小、同 mtime，内容不同：普通模式按 C# 的加速策略会沿用 sha。
  writeChunk(file, 'CHANGED!');
  const sameSizeMtime = fs.statSync(file);
  assert.equal(sameSizeMtime.size, stat.size);
  fs.utimesSync(file, stat.atime, stat.mtime);

  const reused = store.takeSnapshot(world, { id: 'b', previous: first });
  assert.equal(reused.files[rel].sha, first.files[rel].sha, '默认按 size+mtime 复用');

  const rehashed = store.takeSnapshot(world, { id: 'c', previous: first, forceRehash: true });
  assert.notEqual(rehashed.files[rel].sha, first.files[rel].sha, 'forceRehash 应重新算 sha');

  const bigger = Buffer.concat([fs.readFileSync(file), Buffer.alloc(4096)]);
  fs.writeFileSync(file, bigger);
  const changed = store.takeSnapshot(world, { id: 'd', previous: rehashed });
  assert.notEqual(changed.files[rel].sha, rehashed.files[rel].sha);
});

test('snapshot：回收只保留被清单引用的内容块', () => {
  const world = makeWorld('snap-gc');
  const store = new SnapshotStore(path.join(path.dirname(world), 'timemachine'));
  const first = store.takeSnapshot(world, { id: 'keep' });
  writeChunk(path.join(world, 'region', 'r.0.0.mca'), 'new content');
  store.takeSnapshot(world, { id: 'drop' });
  const released = store.collectGarbage(['keep']);
  assert.ok(released > 0);
  for (const info of Object.values(first.files)) {
    assert.ok(fs.existsSync(store.objectPath(info.sha)), '保留的清单引用的对象不能删');
  }
});

function countObjects(store) {
  let n = 0;
  for (const dir of fs.readdirSync(store.objectsDir, { withFileTypes: true })) {
    if (!dir.isDirectory()) continue;
    n += fs.readdirSync(path.join(store.objectsDir, dir.name)).length;
  }
  return n;
}
