// 回滚执行：三方比对（Head / before / after）→ 写前整档备份 → 只写选中操作的方块
// → 撤销上次回滚（用备份覆盖回去）。
//
// 与 C# 参考实现（RollbackPlanner / RollbackApplier）一致：
//   * Head 已经是 after → 写回 before；
//   * Head 已经是 before → 跳过（AlreadyDone）；
//   * 其它情况算冲突，默认 skip（conflictMode='force' 时强制写）；
//   * 写之前再读一次 Head 复核，发现漂移就整体中止；
//   * 每个受影响的 region 重新紧凑排扇区并原子替换；
//   * 写完把 isLightOn 置 0，让游戏重算光照。
//
// 备份是整个存档目录的拷贝（跳过游戏锁着的 session.lock），不依赖 zip。

import fs from 'node:fs';
import path from 'node:path';
import { RegionFile } from './region.mjs';
import { NbtInt, readNbt, writeNbt } from './nbt.mjs';
import { decodeChunk, encodeChunk, markLightDirty } from './chunk.mjs';
import { readLevelDat, regionDirOf } from './snapshot.mjs';

export class ChunkMissingError extends Error {}

function sameBe(a, b) {
  if (a === b) return true;
  if (!a || !b) return false;
  return writeNbt(a).equals(writeNbt(b));
}

function beChanged(change) {
  return !sameBe(change.beBefore ?? null, change.beAfter ?? null);
}

/** 按绝对坐标读当前世界（带 region / chunk 缓存）。 */
export class WorldReader {
  #worldDir;
  #table;
  #regions = new Map();
  #chunks = new Map();

  constructor(worldDir, table) {
    this.#worldDir = worldDir;
    this.#table = table;
  }

  #chunkFile(dimension, cx, cz) {
    const dir = regionDirOf(this.#worldDir, dimension);
    return path.join(dir, `r.${cx >> 5}.${cz >> 5}.mca`);
  }

  #region(dimension, cx, cz) {
    const file = this.#chunkFile(dimension, cx, cz);
    if (!this.#regions.has(file)) {
      if (!fs.existsSync(file)) this.#regions.set(file, null);
      else this.#regions.set(file, RegionFile.open(file));
    }
    return this.#regions.get(file);
  }

  #chunk(dimension, cx, cz) {
    const key = `${dimension}|${cx}|${cz}`;
    if (this.#chunks.has(key)) return this.#chunks.get(key);
    const region = this.#region(dimension, cx, cz);
    if (!region) throw new ChunkMissingError(`区域文件不存在: ${this.#chunkFile(dimension, cx, cz)}`);
    const lx = cx & 31;
    const lz = cz & 31;
    if (!region.hasChunk(lx, lz)) {
      this.#chunks.set(key, null);
      return null;
    }
    const raw = region.readChunkRaw(lx, lz);
    if (!raw) { this.#chunks.set(key, null); return null; }
    const chunk = decodeChunk(readNbt(raw), this.#table);
    this.#chunks.set(key, chunk);
    return chunk;
  }

  getBlock(dimension, x, y, z) {
    const chunk = this.#chunk(dimension, x >> 4, z >> 4);
    if (!chunk) throw new ChunkMissingError(`区块不存在: ${dimension} ${x >> 4},${z >> 4}`);
    return chunk.getBlock(x & 15, y, z & 15);
  }

  getBlockEntity(dimension, x, y, z) {
    const chunk = this.#chunk(dimension, x >> 4, z >> 4);
    if (!chunk) throw new ChunkMissingError(`区块不存在: ${dimension} ${x >> 4},${z >> 4}`);
    return chunk.getBlockEntity(x, y, z);
  }

  close() {
    for (const region of this.#regions.values()) region?.close();
    this.#regions.clear();
    this.#chunks.clear();
  }
}

/**
 * 生成回滚计划（不写盘）。
 * @returns {{writes: object[], conflicts: object[], alreadyDone: number, affectedChunks: number, conflictMode: string}}
 */
export function planRollback(operations, head, conflictMode = 'skip', maxConflicts = 5000) {
  const mode = String(conflictMode).toLowerCase() === 'force' ? 'force' : 'skip';
  const plan = { writes: [], conflicts: [], alreadyDone: 0, affectedChunks: 0, conflictMode: mode };
  const chunks = new Set();
  const force = mode === 'force';

  for (const op of operations) {
    for (const c of op.changes) {
      if (c.before === c.after && !beChanged(c)) continue;
      let headState = -1;
      let headBe = null;
      let missing = false;
      try {
        headState = head.getBlock(c.dimension, c.x, c.y, c.z);
      } catch (err) {
        if (!(err instanceof ChunkMissingError)) throw err;
        missing = true;
      }
      if (!missing && beChanged(c)) {
        try {
          headBe = head.getBlockEntity(c.dimension, c.x, c.y, c.z);
        } catch (err) {
          if (!(err instanceof ChunkMissingError)) throw err;
          missing = true;
          headState = -1;
          headBe = null;
        }
      }

      if (!missing && headState === c.after && (!beChanged(c) || sameBe(headBe, c.beAfter ?? null))) {
        plan.writes.push({ change: c, headState, writeBe: beChanged(c) });
        chunks.add(`${c.dimension}|${c.x >> 4}|${c.z >> 4}`);
        continue;
      }
      if (!missing && headState === c.before && (!beChanged(c) || sameBe(headBe, c.beBefore ?? null))) {
        plan.alreadyDone += 1;
        continue;
      }
      if (force) {
        plan.writes.push({ change: c, headState: missing ? -1 : headState, writeBe: beChanged(c) });
        if (!missing) chunks.add(`${c.dimension}|${c.x >> 4}|${c.z >> 4}`);
        continue;
      }
      if (plan.conflicts.length >= maxConflicts) continue;
      plan.conflicts.push({ change: c, headState: missing ? -1 : headState, headBe });
    }
  }
  plan.affectedChunks = chunks.size;
  return plan;
}

/** 递归列出目录下的文件（世界内相对路径，正斜杠）。 */
function walkFiles(root, rel = '') {
  const out = [];
  for (const entry of fs.readdirSync(path.join(root, rel), { withFileTypes: true })) {
    const relPath = rel ? `${rel}/${entry.name}` : entry.name;
    if (entry.isDirectory()) out.push(...walkFiles(root, relPath));
    else if (entry.isFile()) out.push(relPath);
  }
  return out;
}

/** 整档备份：整个存档目录（跳过 session.lock）+ meta.json。 */
export function backupWorld(worldDir, backupRoot, meta = {}) {
  const id = `backup-${new Date().toISOString().replace(/[:.]/g, '-')}`;
  const dir = path.join(backupRoot, id);
  const files = walkFiles(worldDir).filter((rel) => rel !== 'session.lock');
  let bytes = 0;
  for (const rel of files) {
    const src = path.join(worldDir, ...rel.split('/'));
    const dest = path.join(dir, 'world', ...rel.split('/'));
    fs.mkdirSync(path.dirname(dest), { recursive: true });
    fs.copyFileSync(src, dest);
    bytes += fs.statSync(src).size;
  }
  const level = readLevelDat(worldDir);
  const info = {
    id,
    created_at: Math.floor(Date.now() / 1000),
    world_path: path.resolve(worldDir),
    data_version: level.dataVersion,
    game_version: level.versionName,
    files,
    bytes,
    ...meta,
  };
  fs.writeFileSync(path.join(dir, 'meta.json'), `${JSON.stringify(info, null, 1)}\n`);
  return info;
}

export function listBackups(backupRoot) {
  if (!fs.existsSync(backupRoot)) return [];
  const list = [];
  for (const name of fs.readdirSync(backupRoot)) {
    const meta = path.join(backupRoot, name, 'meta.json');
    if (!fs.existsSync(meta)) continue;
    try { list.push(JSON.parse(fs.readFileSync(meta, 'utf8'))); } catch { /* 忽略坏备份 */ }
  }
  list.sort((a, b) => (b.created_at ?? 0) - (a.created_at ?? 0));
  return list;
}

/**
 * 执行回滚。写前自动整档备份，并记一个 undo 指针。
 * @returns 结果对象（含 backup、writes、conflicts、blocksWritten、errors …）
 */
export function rollbackOperations(worldDir, operations, table, opts = {}) {
  const backupRoot = opts.backupRoot ?? path.join(worldDir, '..', 'timemachine-backups');
  const result = {
    ok: true,
    writes: 0,
    conflicts: 0,
    alreadyDone: 0,
    blocksWritten: 0,
    blockEntitiesWritten: 0,
    regionsTouched: 0,
    backup: null,
    errors: [],
  };

  const head = new WorldReader(worldDir, table);
  let plan;
  try {
    plan = planRollback(operations, head, opts.conflictMode ?? 'skip', opts.maxConflicts ?? 5000);
    result.writes = plan.writes.length;
    result.conflicts = plan.conflicts.length;
    result.alreadyDone = plan.alreadyDone;
    if (plan.writes.length === 0) return result;
  } finally {
    head.close();
  }

  // 写之前用新的 reader 再读一次（不复用计划阶段的缓存），发现漂移就整体中止。
  if (opts.verifyHead !== false) {
    const verify = new WorldReader(worldDir, table);
    let drifted = 0;
    try {
      for (const w of plan.writes) {
        try {
          if (verify.getBlock(w.change.dimension, w.change.x, w.change.y, w.change.z) !== w.headState) drifted += 1;
        } catch {
          drifted += 1;
        }
      }
    } finally {
      verify.close();
    }
    if (drifted > 0) {
      result.ok = false;
      result.errors.push(`写回前复核发现 ${drifted} 处状态已改变，已中止（请重新生成回滚计划）`);
      return result;
    }
  }

  result.backup = backupWorld(worldDir, backupRoot, {
    kind: 'rollback',
    operations: operations.map((op) => ({ id: op.id, name: op.name, blocks: op.changes.length })),
    plannedWrites: plan.writes.length,
  });

  const groups = new Map();
  for (const w of plan.writes) {
    const c = w.change;
    const key = `${c.dimension}|${c.x >> 9}|${c.z >> 9}`;
    if (!groups.has(key)) groups.set(key, { dimension: c.dimension, rx: c.x >> 9, rz: c.z >> 9, writes: [] });
    groups.get(key).writes.push(w);
  }

  let done = 0;
  for (const group of groups.values()) {
    done += 1;
    const file = path.join(regionDirOf(worldDir, group.dimension), `r.${group.rx}.${group.rz}.mca`);
    if (!fs.existsSync(file)) {
      result.errors.push(`区域文件不存在: ${file}`);
      continue;
    }
    try {
      const region = RegionFile.open(file);
      try {
        const byChunk = new Map();
        for (const w of group.writes) {
          const key = `${w.change.x >> 4}|${w.change.z >> 4}`;
          if (!byChunk.has(key)) byChunk.set(key, []);
          byChunk.get(key).push(w);
        }
        for (const [key, writes] of byChunk) {
          const [cx, cz] = key.split('|').map(Number);
          const lx = cx & 31;
          const lz = cz & 31;
          if (!region.hasChunk(lx, lz)) {
            result.errors.push(`区块不存在，跳过: ${group.dimension} ${cx},${cz}`);
            continue;
          }
          const raw = region.readChunkRaw(lx, lz);
          if (!raw) {
            result.errors.push(`区块读不出来: ${group.dimension} ${cx},${cz}`);
            continue;
          }
          const chunk = decodeChunk(readNbt(raw), table);
          for (const w of writes) {
            const c = w.change;
            chunk.setBlock(c.x & 15, c.y, c.z & 15, c.before);
            result.blocksWritten += 1;
            if (w.writeBe) {
              const tag = c.beBefore ? c.beBefore.clone() : null;
              if (tag) {
                tag.set('x', new NbtInt(c.x));
                tag.set('y', new NbtInt(c.y));
                tag.set('z', new NbtInt(c.z));
              }
              chunk.setBlockEntity(c.x, c.y, c.z, tag);
              result.blockEntitiesWritten += 1;
            }
          }
          markLightDirty(chunk.root);
          encodeChunk(chunk, table);
          let compression = region.compressionType(lx, lz);
          if (compression === 0 || (compression & 0x7f) === 4) compression = 2;
          region.setChunk(lx, lz, writeNbt(chunk.root), compression);
        }
        region.save();
        result.regionsTouched += 1;
      } finally {
        region.close();
      }
    } catch (err) {
      result.errors.push(`${path.basename(file)}: ${err.message}`);
    }
    opts.onProgress?.(path.basename(file), done, groups.size);
  }

  result.ok = result.errors.length === 0;
  const undoPath = path.join(backupRoot, 'undo.json');
  fs.mkdirSync(backupRoot, { recursive: true });
  fs.writeFileSync(undoPath, `${JSON.stringify({
    backup: result.backup.id,
    at: Math.floor(Date.now() / 1000),
    operations: operations.map((op) => op.id),
  }, null, 1)}\n`);
  return result;
}

/** 撤销上次回滚：把最近一次回滚的整档备份覆盖回去。 */
export function undoLastRollback(worldDir, backupRoot) {
  const undoPath = path.join(backupRoot, 'undo.json');
  const result = { ok: true, backup: null, files: 0, errors: [] };
  if (!fs.existsSync(undoPath)) {
    result.ok = false;
    result.errors.push('没有可撤销的回滚记录');
    return result;
  }
  const pointer = JSON.parse(fs.readFileSync(undoPath, 'utf8'));
  const dir = path.join(backupRoot, pointer.backup);
  const metaPath = path.join(dir, 'meta.json');
  if (!fs.existsSync(metaPath)) {
    result.ok = false;
    result.errors.push(`备份丢失: ${dir}`);
    return result;
  }
  const meta = JSON.parse(fs.readFileSync(metaPath, 'utf8'));
  result.backup = meta.id;
  for (const rel of meta.files) {
    const src = path.join(dir, 'world', ...rel.split('/'));
    const dest = path.join(worldDir, ...rel.split('/'));
    if (!fs.existsSync(src)) {
      result.errors.push(`备份里缺少文件: ${rel}`);
      continue;
    }
    fs.mkdirSync(path.dirname(dest), { recursive: true });
    fs.copyFileSync(src, dest);
    result.files += 1;
  }
  meta.undone_at = Math.floor(Date.now() / 1000);
  fs.writeFileSync(metaPath, `${JSON.stringify(meta, null, 1)}\n`);
  try { fs.unlinkSync(undoPath); } catch { /* 已经没了 */ }
  result.ok = result.errors.length === 0;
  return result;
}
