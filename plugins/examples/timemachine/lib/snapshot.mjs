// 内容寻址快照：level.dat + 各维度 region/*.mca（外加外置区块 .mcc）。
//
// 目录布局（与 C# SnapshotStore 一致，方便两套实现读同一份数据）：
//   <root>/objects/<sha 前两位>/<sha>.mca   内容块
//   <root>/sessions/<id>.json              快照清单
// 清单记录世界内相对路径（正斜杠）→ { sha, size, mtime }。拍新快照时，size+mtime 与
// 上一份清单相同且对象还在的文件直接沿用 sha；内容没变的文件不会复制第二份。

import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { readNbtGzip } from './nbt.mjs';

const DIMENSION_BY_DIR = new Map([
  ['', 'minecraft:overworld'],
  ['region', 'minecraft:overworld'],
  ['DIM-1', 'minecraft:the_nether'],
  ['DIM1', 'minecraft:the_end'],
  ['dimensions/minecraft/overworld', 'minecraft:overworld'],
  ['dimensions/minecraft/the_nether', 'minecraft:the_nether'],
  ['dimensions/minecraft/the_end', 'minecraft:the_end'],
]);

/** 存档内相对目录 → 维度标识；认不出返回 null。 */
export function dimensionFromDir(dir) {
  const d = (dir ?? '').replaceAll('\\', '/').replace(/^\/+|\/+$/g, '');
  if (DIMENSION_BY_DIR.has(d)) return DIMENSION_BY_DIR.get(d);
  if (d.startsWith('dimensions/')) {
    const tail = d.slice('dimensions/'.length);
    if (!tail) return null;
    const parts = tail.split('/');
    if (parts.length === 2) return `${parts[0]}:${parts[1]}`;
  }
  return null;
}

/** 维度标识 → 26.x 的 dimensions/<ns>/<name> 相对目录。 */
export function modernDirOf(dimension) {
  const dim = dimension || 'minecraft:overworld';
  const i = dim.indexOf(':');
  return `dimensions/${i >= 0 ? dim.slice(0, i) : 'minecraft'}/${i >= 0 ? dim.slice(i + 1) : dim}`;
}

/** 维度在存档里的 region 目录（先探测 26.x 的 dimensions 布局，再退回经典布局）。 */
export function regionDirOf(worldDir, dimension) {
  const modern = path.join(worldDir, ...modernDirOf(dimension).split('/'), 'region');
  if (fs.existsSync(modern)) return modern;
  const dim = dimension || 'minecraft:overworld';
  if (dim === 'minecraft:the_nether') return path.join(worldDir, 'DIM-1', 'region');
  if (dim === 'minecraft:the_end') return path.join(worldDir, 'DIM1', 'region');
  if (dim === 'minecraft:overworld') return path.join(worldDir, 'region');
  return modern;
}

export function regionDirs(worldDir) {
  const dirs = [
    path.join(worldDir, 'region'),
    path.join(worldDir, 'DIM-1', 'region'),
    path.join(worldDir, 'DIM1', 'region'),
  ];
  const dims = path.join(worldDir, 'dimensions');
  if (fs.existsSync(dims)) {
    for (const ns of fs.readdirSync(dims, { withFileTypes: true })) {
      if (!ns.isDirectory()) continue;
      for (const name of fs.readdirSync(path.join(dims, ns.name), { withFileTypes: true })) {
        if (!name.isDirectory()) continue;
        dirs.push(path.join(dims, ns.name, name.name, 'region'));
      }
    }
  }
  return dirs;
}

/** 要进快照的文件（世界内相对路径，正斜杠），按序数排序。 */
export function enumerateWorldFiles(worldDir) {
  const files = [];
  if (fs.existsSync(path.join(worldDir, 'level.dat'))) files.push('level.dat');
  for (const dir of regionDirs(worldDir)) {
    if (!fs.existsSync(dir)) continue;
    const relDir = toPosix(path.relative(worldDir, dir));
    if (relDir.toLowerCase() === 'tipcl' || relDir.toLowerCase().startsWith('tipcl/')) continue;
    for (const name of fs.readdirSync(dir)) {
      if (!name.endsWith('.mca') && !name.endsWith('.mcc')) continue;
      files.push(relDir ? `${relDir}/${name}` : name);
    }
  }
  files.sort();
  return files;
}

export function toPosix(p) {
  return p.replaceAll('\\', '/');
}

export function sha256File(filePath) {
  const hash = crypto.createHash('sha256');
  hash.update(fs.readFileSync(filePath));
  return hash.digest('hex');
}

function atomicCopy(src, dest) {
  fs.mkdirSync(path.dirname(dest), { recursive: true });
  const tmp = `${dest}.tmp-${process.pid}-${crypto.randomUUID().slice(0, 8)}`;
  fs.copyFileSync(src, tmp);
  try {
    fs.renameSync(tmp, dest);
  } catch (err) {
    try { fs.unlinkSync(tmp); } catch { /* 忽略 */ }
    if (!fs.existsSync(dest)) throw err;
  }
}

/** 读 level.dat 的 DataVersion / Version.Name / LevelName；失败返回空值。 */
export function readLevelDat(worldDir) {
  const out = { dataVersion: 0, versionName: '', levelName: '' };
  const p = path.join(worldDir, 'level.dat');
  if (!fs.existsSync(p)) return out;
  try {
    const root = readNbtGzip(fs.readFileSync(p));
    const data = root.getCompound('Data') ?? root;
    out.dataVersion = data.getInt('DataVersion', 0);
    out.versionName = data.getCompound('Version')?.getString('Name', '') ?? '';
    out.levelName = data.getString('LevelName', '');
  } catch {
    // level.dat 坏了不该让快照失败：版本字段留空。
  }
  return out;
}

export class SnapshotStore {
  #root;

  constructor(rootDir) {
    this.#root = path.resolve(rootDir);
    fs.mkdirSync(this.objectsDir, { recursive: true });
    fs.mkdirSync(this.manifestsDir, { recursive: true });
  }

  get root() { return this.#root; }
  get objectsDir() { return path.join(this.#root, 'objects'); }
  get manifestsDir() { return path.join(this.#root, 'sessions'); }

  objectPath(sha) {
    if (!sha || sha.length < 2) return path.join(this.objectsDir, 'invalid');
    return path.join(this.objectsDir, sha.slice(0, 2), `${sha}.mca`);
  }

  resolveObjectPath(sha) {
    const p = this.objectPath(sha);
    return fs.existsSync(p) ? p : null;
  }

  manifestPath(id) {
    return path.join(this.manifestsDir, `${id}.json`);
  }

  /**
   * 拍一次快照。
   * @param {string} worldDir
   * @param {object} opts { id, worldName, previous, forceRehash, onProgress }
   * @returns {object} manifest
   */
  takeSnapshot(worldDir, opts = {}) {
    const root = path.resolve(worldDir);
    if (!fs.existsSync(root)) throw new Error(`世界目录不存在: ${root}`);
    const level = readLevelDat(root);
    const id = opts.id || `s-${Date.now()}`;
    const previous = opts.previous ?? null;
    const forceRehash = opts.forceRehash === true;
    const files = enumerateWorldFiles(root);
    const manifest = {
      id,
      world: opts.worldName ?? path.basename(root),
      world_path: root,
      game_version: level.versionName,
      data_version: level.dataVersion,
      level_name: level.levelName,
      created_at: Math.floor(Date.now() / 1000),
      created_at_ms: Date.now(),
      files: {},
    };

    let done = 0;
    for (const rel of files) {
      const abs = path.join(root, ...rel.split('/'));
      const stat = fs.statSync(abs);
      const mtime = Math.floor(stat.mtimeMs / 1000);
      const prev = previous?.files?.[rel];
      const canReuse = !forceRehash && prev && prev.size === stat.size && prev.mtime === mtime
        && prev.sha && fs.existsSync(this.objectPath(prev.sha));
      const sha = canReuse ? prev.sha : sha256File(abs);
      const obj = this.objectPath(sha);
      if (!fs.existsSync(obj)) atomicCopy(abs, obj);
      manifest.files[rel] = { sha, size: stat.size, mtime };
      done += 1;
      opts.onProgress?.(rel, done, files.length);
    }

    this.saveManifest(manifest);
    return manifest;
  }

  saveManifest(manifest) {
    fs.mkdirSync(this.manifestsDir, { recursive: true });
    const dest = this.manifestPath(manifest.id);
    const tmp = `${dest}.tmp`;
    fs.writeFileSync(tmp, `${JSON.stringify(manifest, null, 1)}\n`);
    fs.renameSync(tmp, dest);
  }

  getManifest(id) {
    const p = this.manifestPath(id);
    if (!fs.existsSync(p)) return null;
    try { return JSON.parse(fs.readFileSync(p, 'utf8')); } catch { return null; }
  }

  listManifests() {
    if (!fs.existsSync(this.manifestsDir)) return [];
    const list = [];
    for (const name of fs.readdirSync(this.manifestsDir)) {
      if (!name.endsWith('.json')) continue;
      const m = this.getManifest(name.slice(0, -'.json'.length));
      if (m?.id) list.push(m);
    }
    list.sort((a, b) => (b.created_at_ms ?? (b.created_at ?? 0) * 1000) - (a.created_at_ms ?? (a.created_at ?? 0) * 1000));
    return list;
  }

  latest() {
    return this.listManifests()[0] ?? null;
  }

  /** 只保留被这些清单引用的对象，返回释放的字节数。 */
  collectGarbage(keepIds = []) {
    const keep = new Set(keepIds);
    const referenced = new Set();
    for (const m of this.listManifests()) {
      if (keep.size > 0 && !keep.has(m.id)) continue;
      for (const f of Object.values(m.files ?? {})) referenced.add(f.sha);
    }
    let freed = 0;
    if (!fs.existsSync(this.objectsDir)) return 0;
    for (const dir of fs.readdirSync(this.objectsDir, { withFileTypes: true })) {
      if (!dir.isDirectory()) continue;
      const dirPath = path.join(this.objectsDir, dir.name);
      for (const name of fs.readdirSync(dirPath)) {
        if (!name.endsWith('.mca')) continue;
        const sha = name.slice(0, -'.mca'.length);
        if (referenced.has(sha)) continue;
        const p = path.join(dirPath, name);
        try { freed += fs.statSync(p).size; fs.unlinkSync(p); } catch { /* 忽略 */ }
      }
    }
    return freed;
  }
}
