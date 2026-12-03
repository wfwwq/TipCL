// 方块级 diff + 操作聚类。
//
// diff：基线快照（或其内容块）与当前世界/另一份快照逐区块比较，只比较两边都存在的区块；
// 只在新世界一侧出现的区块算「新生成」，不参与回滚（与 C# WorldDiff 一致）。
//
// 聚类：把一次 diff 的方块变化聚成「操作」（C# ChangeClusterer 的 JS 版）：
//   1. 同维度 3D 连通分量（4×4×4 空间哈希 + 并查集，默认间隙 2 格）；
//   2. 分量内按类别再拆，够大且占比够高的子分量独立成操作；
//   3. 小于 8 块的碎片并进 6 格内最近的大操作，附近没有就归「零散改动」；
//   4. 伙伴方块（门/床/高花/大箱子/活塞/下界门）拉回同一操作；
//   5. 填统计（类别、主方块、放置/移除）并起中文名。

import fs from 'node:fs';
import path from 'node:path';
import { RegionFile, parseRegionName } from './region.mjs';
import { readNbt, writeNbt } from './nbt.mjs';
import { decodeChunk } from './chunk.mjs';
import { enumerateWorldFiles, dimensionFromDir } from './snapshot.mjs';
import { BlockCategory, applyStats, classify, nameOperation, representative } from './naming.mjs';

const FULL_STATUSES = new Set(['minecraft:full', 'full']);

function arraysEqual(a, b) {
  if (a === b) return true;
  if (!a || !b || a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) if (a[i] !== b[i]) return false;
  return true;
}

function relDirOf(rel) {
  const i = rel.lastIndexOf('/');
  return i < 0 ? '' : rel.slice(0, i);
}

/** 清单/世界里的 .mcc 所在目录集合（用来判断快速路径能不能用）。 */
function mccDirsOf(files) {
  const dirs = new Set();
  for (const rel of files.keys()) if (rel.endsWith('.mcc')) dirs.add(relDirOf(rel));
  return dirs;
}

/** 快照对象与 .mcc 对象不在同一目录，按清单里的相对路径找外置区块。 */
function externalResolver(files, regionRel) {
  const dir = relDirOf(regionRel);
  return (chunkX, chunkZ) => {
    const key = dir ? `${dir}/c.${chunkX}.${chunkZ}.mcc` : `c.${chunkX}.${chunkZ}.mcc`;
    return files.get(key) ?? null;
  };
}

/** region 相对路径 → { dimension, regionX, regionZ }；认不出维度返回 null。 */
export function parseRegionRel(rel) {
  const dir = relDirOf(rel);
  let parent = dir;
  if (dir === 'region') parent = '';
  else if (dir.endsWith('/region')) parent = dir.slice(0, -'/region'.length);
  const dimension = dimensionFromDir(parent);
  if (!dimension) return null;
  const { x, z } = parseRegionName(rel);
  return { dimension, regionX: x, regionZ: z };
}

function stateAt(section, index, air) {
  if (!section) return air;
  const pi = section.blocks[index];
  return pi < section.paletteIds.length ? section.paletteIds[pi] : air;
}

function compareChunk(baseRoot, headRoot, dimension, chunkX, chunkZ, table) {
  const base = decodeChunk(baseRoot, table);
  const head = decodeChunk(headRoot, table);
  if (!FULL_STATUSES.has(head.status)) return null;

  const changes = [];
  const ys = new Set([...base.sections.keys(), ...head.sections.keys()]);
  const sorted = [...ys].sort((a, b) => a - b);
  for (const sy of sorted) {
    const bs = base.sections.get(sy);
    const hs = head.sections.get(sy);
    if (bs && hs && arraysEqual(bs.paletteIds, hs.paletteIds) && arraysEqual(bs.blocks, hs.blocks)) continue;
    for (let i = 0; i < 4096; i++) {
      const before = stateAt(bs, i, table.air);
      const after = stateAt(hs, i, table.air);
      if (before === after) continue;
      changes.push({
        dimension,
        x: chunkX * 16 + (i & 15),
        y: sy * 16 + ((i >> 8) & 15),
        z: chunkZ * 16 + ((i >> 4) & 15),
        before,
        after,
        beBefore: null,
        beAfter: null,
      });
    }
  }

  const index = new Map();
  for (const c of changes) index.set(`${c.x},${c.y},${c.z}`, c);
  const beKeys = new Set([...base.blockEntities.keys(), ...head.blockEntities.keys()]);
  for (const key of beKeys) {
    const bb = base.blockEntities.get(key) ?? null;
    const bh = head.blockEntities.get(key) ?? null;
    const same = bb && bh ? writeNbt(bb).equals(writeNbt(bh)) : bb === bh;
    if (same) continue;
    const [x, y, z] = key.split(',').map(Number);
    let hit = index.get(key);
    if (!hit) {
      const state = head.getBlock(x & 15, y, z & 15);
      hit = { dimension, x, y, z, before: state, after: state, beBefore: null, beAfter: null };
      changes.push(hit);
      index.set(key, hit);
    }
    hit.beBefore = bb ? bb.clone() : null;
    hit.beAfter = bh ? bh.clone() : null;
  }

  return changes.length > 0 ? changes : null;
}

/**
 * 通用 diff：baseFiles / headFiles 都是 Map<相对路径, 绝对路径|object 路径>。
 * @returns {{changes: object[], newChunks: number, deletedChunks: number, comparedChunks: number,
 *   changedChunks: number, hasLz4: boolean, warnings: string[]}}
 */
export function diffFileSets(baseFiles, headFiles, table, opts = {}) {
  const result = {
    changes: [], newChunks: 0, deletedChunks: 0, comparedChunks: 0, changedChunks: 0,
    hasLz4: false, warnings: [],
  };
  const rels = new Set();
  for (const rel of baseFiles.keys()) if (rel.endsWith('.mca')) rels.add(rel);
  for (const rel of headFiles.keys()) if (rel.endsWith('.mca')) rels.add(rel);
  const sorted = [...rels].sort();
  const baseMccDirs = mccDirsOf(baseFiles);
  const headMccDirs = mccDirsOf(headFiles);

  let done = 0;
  for (const rel of sorted) {
    done += 1;
    opts.onProgress?.(rel, done, sorted.length);
    const basePath = baseFiles.get(rel) ?? null;
    const headPath = headFiles.get(rel) ?? null;
    const baseExists = Boolean(basePath && fs.existsSync(basePath));
    const headExists = Boolean(headPath && fs.existsSync(headPath));
    if (!baseExists && !headExists) continue;
    const parsed = parseRegionRel(rel);
    if (!parsed) continue;

    if (baseExists && headExists) {
      try {
        const sameBytes = fs.statSync(basePath).size === fs.statSync(headPath).size
          && fs.readFileSync(basePath).equals(fs.readFileSync(headPath));
        // 有外置 .mcc 时不能只看 .mca：外置区块内容可能单独变过。
        if (sameBytes && !baseMccDirs.has(relDirOf(rel)) && !headMccDirs.has(relDirOf(rel))) continue;
      } catch {
        // 读不了就老老实实逐区块比
      }
    }

    let baseRegion = null;
    let headRegion = null;
    try {
      baseRegion = baseExists
        ? RegionFile.open(basePath, { externalPath: externalResolver(baseFiles, rel) })
        : null;
      headRegion = headExists
        ? RegionFile.open(headPath, { externalPath: externalResolver(headFiles, rel) })
        : null;
      if (baseRegion?.hasLz4() || headRegion?.hasLz4()) result.hasLz4 = true;
      for (let lz = 0; lz < 32; lz++) {
        for (let lx = 0; lx < 32; lx++) {
          const hasBase = baseRegion?.hasChunk(lx, lz) ?? false;
          const hasHead = headRegion?.hasChunk(lx, lz) ?? false;
          if (!hasBase && !hasHead) continue;
          if (!hasBase) { result.newChunks += 1; continue; }
          if (!hasHead) { result.deletedChunks += 1; continue; }
          result.comparedChunks += 1;
          const baseRaw = baseRegion.readChunkRaw(lx, lz);
          const headRaw = headRegion.readChunkRaw(lx, lz);
          if (!baseRaw || !headRaw) continue;
          if (baseRaw.equals(headRaw)) continue;
          const found = compareChunk(
            readNbt(baseRaw), readNbt(headRaw), parsed.dimension,
            parsed.regionX * 32 + lx, parsed.regionZ * 32 + lz, table,
          );
          if (!found) continue;
          result.changedChunks += 1;
          result.changes.push(...found);
        }
      }
    } catch (err) {
      result.warnings.push(`${rel}: ${err.message}`);
    } finally {
      baseRegion?.close();
      headRegion?.close();
    }
  }

  result.changes.sort((a, b) => (a.dimension < b.dimension ? -1 : a.dimension > b.dimension ? 1 : 0)
    || (a.y - b.y) || (a.z - b.z) || (a.x - b.x));
  return result;
}

/** 快照清单 → 内容块路径表。 */
export function manifestFiles(manifest, store) {
  const map = new Map();
  for (const [rel, info] of Object.entries(manifest.files ?? {})) {
    map.set(rel, store.resolveObjectPath(info.sha));
  }
  return map;
}

/** 快照 vs 当前世界。 */
export function diffWorld(baseManifest, store, worldDir, table, opts = {}) {
  const base = manifestFiles(baseManifest, store);
  const head = new Map();
  for (const rel of enumerateWorldFiles(worldDir)) {
    head.set(rel, path.join(worldDir, ...rel.split('/')));
  }
  return diffFileSets(base, head, table, opts);
}

/** 快照 vs 快照。 */
export function diffManifests(baseManifest, headManifest, store, table, opts = {}) {
  return diffFileSets(manifestFiles(baseManifest, store), manifestFiles(headManifest, store), table, opts);
}

// ————— 聚类 —————

class UnionFind {
  constructor(n) {
    this.parent = new Int32Array(n);
    this.rank = new Int32Array(n);
    for (let i = 0; i < n; i++) this.parent[i] = i;
  }

  find(x) {
    let p = this.parent[x];
    while (p !== x) {
      this.parent[x] = this.parent[p];
      x = p;
      p = this.parent[x];
    }
    return x;
  }

  union(a, b) {
    let ra = this.find(a);
    let rb = this.find(b);
    if (ra === rb) return;
    if (this.rank[ra] < this.rank[rb]) { const t = ra; ra = rb; rb = t; }
    this.parent[rb] = ra;
    if (this.rank[ra] === this.rank[rb]) this.rank[ra] += 1;
  }
}

function floorDiv(v, d) {
  return Math.floor(v / d);
}

function chebyshev(a, b) {
  return Math.max(Math.abs(a.x - b.x), Math.abs(a.y - b.y), Math.abs(a.z - b.z));
}

function near(a, b, gap) {
  return Math.abs(a.x - b.x) <= gap && Math.abs(a.y - b.y) <= gap && Math.abs(a.z - b.z) <= gap;
}

function cellKey(dim, x, y, z) {
  return `${dim}|${x}|${y}|${z}`;
}

function makeOp(dimension, changes, name = '') {
  return { id: '', name, dimension, changes };
}

function mergeSmallOps(ops, options, dimIds) {
  const mergeMin = Math.max(0, options.mergeMinBlocks);
  const radius = Math.max(0, options.mergeRadius);
  const big = [];
  const small = [];
  for (const op of ops) (op.changes.length >= mergeMin ? big : small).push(op);
  if (small.length === 0) return ops;
  if (big.length === 0) {
    const byDim = new Map();
    for (const op of small) {
      const d = op.dimension;
      if (!byDim.has(d)) byDim.set(d, makeOp(d, [], '零散改动'));
      byDim.get(d).changes.push(...op.changes);
    }
    return [...byDim.values()];
  }

  const cell = Math.max(1, radius);
  const index = new Map();
  for (let oi = 0; oi < big.length; oi++) {
    const dim = dimIds.get(big[oi].dimension);
    for (let ci = 0; ci < big[oi].changes.length; ci++) {
      const c = big[oi].changes[ci];
      const key = cellKey(dim, floorDiv(c.x, cell), floorDiv(c.y, cell), floorDiv(c.z, cell));
      if (!index.has(key)) index.set(key, []);
      index.get(key).push({ op: oi, change: ci });
    }
  }

  const scatter = new Map();
  for (const op of small) {
    const best = new Map();
    for (const s of op.changes) {
      const dim = dimIds.get(s.dimension);
      const cx = floorDiv(s.x, cell);
      const cy = floorDiv(s.y, cell);
      const cz = floorDiv(s.z, cell);
      for (let ox = -1; ox <= 1; ox++) {
        for (let oy = -1; oy <= 1; oy++) {
          for (let oz = -1; oz <= 1; oz++) {
            const refs = index.get(cellKey(dim, cx + ox, cy + oy, cz + oz));
            if (!refs) continue;
            for (const ref of refs) {
              const b = big[ref.op].changes[ref.change];
              const dist = chebyshev(s, b);
              if (dist > radius) continue;
              if (!best.has(ref.op) || dist < best.get(ref.op)) best.set(ref.op, dist);
            }
          }
        }
      }
    }
    let target = -1;
    let bestDist = Infinity;
    for (const [oi, dist] of best) {
      if (target < 0 || dist < bestDist
        || (dist === bestDist && (big[oi].changes.length > big[target].changes.length
          || (big[oi].changes.length === big[target].changes.length && oi < target)))) {
        target = oi;
        bestDist = dist;
      }
    }
    if (target >= 0) {
      big[target].changes.push(...op.changes);
      continue;
    }
    const d = op.dimension;
    if (!scatter.has(d)) scatter.set(d, makeOp(d, [], '零散改动'));
    scatter.get(d).changes.push(...op.changes);
  }
  return [...big, ...scatter.values()];
}

const TALL_PLANTS = new Set([
  'minecraft:large_fern', 'minecraft:sunflower', 'minecraft:lilac',
  'minecraft:rose_bush', 'minecraft:peony', 'minecraft:tall_seagrass', 'minecraft:tall_dry_grass',
]);

function isTallPlant(name) {
  return name.includes('_tall_') || TALL_PLANTS.has(name);
}

function prop(table, id, key) {
  return table.propOf(id, key);
}

function facingVector(facing) {
  switch (facing) {
    case 'north': return [0, 0, -1];
    case 'south': return [0, 0, 1];
    case 'east': return [1, 0, 0];
    case 'west': return [-1, 0, 0];
    case 'up': return [0, 1, 0];
    case 'down': return [0, -1, 0];
    default: return [0, 0, 0];
  }
}

const DIRECTIONS = [
  ['north', 0, 0, -1], ['south', 0, 0, 1], ['east', 1, 0, 0],
  ['west', -1, 0, 0], ['up', 0, 1, 0], ['down', 0, -1, 0],
];
const HORIZONTAL = [['east', 1, 0], ['west', -1, 0], ['south', 0, 1], ['north', 0, -1]];

/** 伙伴方块拉回同一操作：门上下半、床两头、高花、大箱子、活塞、整片下界门。 */
function repairPartnerOperations(ops, table) {
  if (ops.length === 0) return ops;
  const air = table.air;
  const all = [];
  const owner = [];
  const dims = [];
  const dimIds = new Map();
  const pos = new Map();
  for (let oi = 0; oi < ops.length; oi++) {
    for (const c of ops[oi].changes) {
      let dim = dimIds.get(c.dimension);
      if (dim === undefined) { dim = dimIds.size; dimIds.set(c.dimension, dim); }
      pos.set(cellKey(dim, c.x, c.y, c.z), all.length);
      all.push(c);
      owner.push(oi);
      dims.push(dim);
    }
  }
  if (all.length < 2) return ops;

  const lookup = (dim, x, y, z) => pos.get(cellKey(dim, x, y, z)) ?? -1;
  const sameName = (idx, name) => table.nameOf(representative(all[idx], air)) === name;
  const partners = new UnionFind(all.length);
  const buffer = [];

  const addPartner = (i) => {
    buffer.length = 0;
    const c = all[i];
    const rep = representative(c, air);
    const name = table.nameOf(rep);
    const props = table.propertiesOf(rep);

    if (name.endsWith('_door')) {
      const half = prop(table, rep, 'half');
      if (half !== 'lower' && half !== 'upper') return;
      const ny = half === 'lower' ? c.y + 1 : c.y - 1;
      const j = lookup(dims[i], c.x, ny, c.z);
      if (j >= 0 && sameName(j, name) && prop(table, representative(all[j], air), 'half') === (half === 'lower' ? 'upper' : 'lower')) buffer.push(j);
      return;
    }
    if (name.endsWith('_bed')) {
      const part = prop(table, rep, 'part');
      if (part !== 'head' && part !== 'foot') return;
      const want = part === 'head' ? 'foot' : 'head';
      for (const [, dx, dz] of HORIZONTAL) {
        const j = lookup(dims[i], c.x + dx, c.y, c.z + dz);
        if (j >= 0 && sameName(j, name) && prop(table, representative(all[j], air), 'part') === want) buffer.push(j);
      }
      return;
    }
    if (isTallPlant(name)) {
      const half = prop(table, rep, 'half');
      if (half !== 'lower' && half !== 'upper') return;
      const ny = half === 'lower' ? c.y + 1 : c.y - 1;
      const j = lookup(dims[i], c.x, ny, c.z);
      if (j >= 0 && sameName(j, name) && prop(table, representative(all[j], air), 'half') === (half === 'lower' ? 'upper' : 'lower')) buffer.push(j);
      return;
    }
    if (name === 'minecraft:chest' || name === 'minecraft:trapped_chest') {
      const type = prop(table, rep, 'type');
      if (type !== 'left' && type !== 'right') return;
      const want = type === 'left' ? 'right' : 'left';
      for (const [, dx, dz] of HORIZONTAL) {
        const j = lookup(dims[i], c.x + dx, c.y, c.z + dz);
        if (j >= 0 && sameName(j, name) && prop(table, representative(all[j], air), 'type') === want) buffer.push(j);
      }
      return;
    }
    if (name === 'minecraft:piston_head') {
      const facing = prop(table, rep, 'facing');
      if (!facing) return;
      const [dx, dy, dz] = facingVector(facing);
      const j = lookup(dims[i], c.x - dx, c.y - dy, c.z - dz);
      if (j < 0) return;
      const base = table.nameOf(representative(all[j], air));
      if (base === 'minecraft:piston' || base === 'minecraft:sticky_piston') buffer.push(j);
      return;
    }
    if (name === 'minecraft:piston' || name === 'minecraft:sticky_piston') {
      for (const [dir, dx, dy, dz] of DIRECTIONS) {
        const j = lookup(dims[i], c.x + dx, c.y + dy, c.z + dz);
        if (j < 0) continue;
        if (table.nameOf(representative(all[j], air)) !== 'minecraft:piston_head') continue;
        if (prop(table, representative(all[j], air), 'facing') === dir) buffer.push(j);
      }
      return;
    }
    if (name === 'minecraft:nether_portal') {
      for (let dx = -1; dx <= 1; dx++) {
        for (let dy = -1; dy <= 1; dy++) {
          for (let dz = -1; dz <= 1; dz++) {
            if (dx === 0 && dy === 0 && dz === 0) continue;
            const j = lookup(dims[i], c.x + dx, c.y + dy, c.z + dz);
            if (j >= 0 && table.nameOf(representative(all[j], air)) === 'minecraft:nether_portal') buffer.push(j);
          }
        }
      }
    }
  };

  for (let i = 0; i < all.length; i++) {
    addPartner(i);
    for (const j of buffer) if (j !== i) partners.union(i, j);
  }

  const groups = new Map();
  for (let i = 0; i < all.length; i++) {
    const root = partners.find(i);
    if (!groups.has(root)) groups.set(root, []);
    groups.get(root).push(i);
  }

  const opUnion = new UnionFind(ops.length);
  const movedTo = new Map();
  const isScatter = (oi) => ops[oi].name === '零散改动';
  for (const group of groups.values()) {
    if (group.length < 2) continue;
    const groupOps = new Set(group.map((i) => owner[i]));
    if (groupOps.size < 2) continue;
    let target = -1;
    for (const oi of groupOps) {
      if (isScatter(oi)) continue;
      if (target < 0) target = oi;
      else opUnion.union(target, oi);
    }
    if (target < 0) continue;
    for (const i of group) if (isScatter(owner[i])) movedTo.set(i, target);
  }

  const byRoot = new Map();
  const result = [];
  for (let oi = 0; oi < ops.length; oi++) {
    const root = opUnion.find(oi);
    if (!byRoot.has(root)) {
      const merged = makeOp(ops[oi].dimension, [], ops[oi].name);
      byRoot.set(root, merged);
      result.push(merged);
    } else if (!byRoot.get(root).name) {
      byRoot.get(root).name = ops[oi].name;
    }
  }
  let cursor = 0;
  for (let oi = 0; oi < ops.length; oi++) {
    const root = opUnion.find(oi);
    for (const c of ops[oi].changes) {
      const targetOp = movedTo.get(cursor++);
      if (targetOp !== undefined) byRoot.get(opUnion.find(targetOp)).changes.push(c);
      else byRoot.get(root).changes.push(c);
    }
  }
  return result.filter((op) => op.changes.length > 0);
}

/**
 * 把方块变化聚成操作。返回带 id / name / category / topBlocks 的操作列表。
 * options: { clusterGap=2, splitMinBlocks=30, splitMinRatio=0.15, mergeMinBlocks=8, mergeRadius=6 }
 */
export function clusterChanges(changes, table, options = {}) {
  const opts = {
    clusterGap: 2,
    splitMinBlocks: 30,
    splitMinRatio: 0.15,
    mergeMinBlocks: 8,
    mergeRadius: 6,
    ...options,
  };
  const air = table.air;
  const list = changes.filter((c) => c.before !== c.after || c.beBefore || c.beAfter);
  if (list.length === 0) return [];

  const n = list.length;
  const dimIds = new Map();
  const dimOf = new Int32Array(n);
  const catOf = new Int32Array(n);
  for (let i = 0; i < n; i++) {
    const c = list[i];
    let dim = dimIds.get(c.dimension);
    if (dim === undefined) { dim = dimIds.size; dimIds.set(c.dimension, dim); }
    dimOf[i] = dim;
    catOf[i] = classify(table, representative(c, air));
  }

  const buckets = new Map();
  for (let i = 0; i < n; i++) {
    const c = list[i];
    const key = cellKey(dimOf[i], c.x >> 2, c.y >> 2, c.z >> 2);
    if (!buckets.has(key)) buckets.set(key, []);
    buckets.get(key).push(i);
  }

  const gap = Math.max(0, opts.clusterGap);
  const range = Math.max(1, Math.ceil((gap + 3) / 4));
  const parent = new UnionFind(n);
  const sub = new UnionFind(n);
  for (let i = 0; i < n; i++) {
    const a = list[i];
    const cx = a.x >> 2;
    const cy = a.y >> 2;
    const cz = a.z >> 2;
    for (let ox = -range; ox <= range; ox++) {
      for (let oy = -range; oy <= range; oy++) {
        for (let oz = -range; oz <= range; oz++) {
          const bucket = buckets.get(cellKey(dimOf[i], cx + ox, cy + oy, cz + oz));
          if (!bucket) continue;
          for (const j of bucket) {
            if (j <= i) continue;
            if (!near(a, list[j], gap)) continue;
            parent.union(i, j);
            if (catOf[i] === catOf[j]) sub.union(i, j);
          }
        }
      }
    }
  }

  const parentGroups = new Map();
  for (let i = 0; i < n; i++) {
    const root = parent.find(i);
    if (!parentGroups.has(root)) parentGroups.set(root, []);
    parentGroups.get(root).push(i);
  }

  const splitMin = Math.max(0, opts.splitMinBlocks);
  const splitRatio = Math.min(1, Math.max(0, opts.splitMinRatio));
  let ops = [];
  for (const group of parentGroups.values()) {
    if (group.length < splitMin || group.length === 1) {
      const indices = group;
      ops.push(makeOp(list[indices[0]].dimension, indices.map((i) => list[i])));
      continue;
    }
    const subGroups = new Map();
    for (const i of group) {
      const root = sub.find(i);
      if (!subGroups.has(root)) subGroups.set(root, []);
      subGroups.get(root).push(i);
    }
    const rest = [];
    const kept = [];
    for (const sg of subGroups.values()) {
      if (sg.length >= splitMin && sg.length >= splitRatio * group.length) kept.push(sg);
      else rest.push(...sg);
    }
    for (const sg of kept) ops.push(makeOp(list[sg[0]].dimension, sg.map((i) => list[i])));
    if (rest.length > 0) ops.push(makeOp(list[rest[0]].dimension, rest.map((i) => list[i])));
  }

  ops = mergeSmallOps(ops, opts, dimIds);
  ops = repairPartnerOperations(ops, table);

  const result = [];
  for (const op of ops) {
    if (op.changes.length === 0) continue;
    applyStats(op, table);
    op.categoryLabel = CATEGORY_LABEL[op.category];
    op.id = `op-${result.length + 1}`;
    op.name = nameOperation(op, table);
    result.push(op);
  }
  return result;
}

const CATEGORY_LABEL = {
  [BlockCategory.Other]: '其它',
  [BlockCategory.Building]: '建筑',
  [BlockCategory.Farming]: '农业',
  [BlockCategory.Redstone]: '红石',
  [BlockCategory.Terrain]: '地形',
  [BlockCategory.Decor]: '装饰',
};
