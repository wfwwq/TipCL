// 插件宿主层的会话服务：世界登记、快照、操作（diff 聚类）、预览、回滚、撤销。
//
// 所有重活都在 lib/ 的纯逻辑层里；这里只管：
//   · 把「世界目录」变成稳定的 worldId，并把登记信息落到 ctx.paths.data/worlds.json；
//   · 每个世界一份内容寻址快照库（<data>/snapshots/<worldId>）和备份目录（<data>/backups/<worldId>）；
//   · 用世界文件的 size+mtime 指纹缓存 diff 结果，保证预览里的 op id 与真正回滚时一致；
//   · 预览令牌（一次性、10 分钟过期），让「先预览再写」成为硬约束，而不是界面上的礼貌。

import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import {
  BlockStateTable, SnapshotStore, enumerateWorldFiles,
  diffWorld, clusterChanges, planRollback, WorldReader,
  rollbackOperations, undoLastRollback, listBackups,
  CATEGORY_LABELS, chineseName,
} from '../index.mjs';

const PREVIEW_TTL_MS = 10 * 60 * 1000;
const MAX_CONFLICTS = 5000;

export class ServiceError extends Error {
  constructor(status, code, message) {
    super(message);
    this.name = 'ServiceError';
    this.status = status;
    this.code = code;
  }
}

function sha1(text) {
  return crypto.createHash('sha1').update(text).digest('hex');
}

function randomToken() {
  return crypto.randomBytes(12).toString('hex');
}

function normalizeDir(dir) {
  return path.resolve(String(dir)).replace(/[\\/]+$/, '');
}

/** 世界目录的稳定 id：同一路径大小写不同也指向同一个世界。 */
export function worldIdOf(worldDir) {
  return `w-${sha1(normalizeDir(worldDir).toLowerCase()).slice(0, 12)}`;
}

export class TimeMachineService {
  /**
   * @param {string} dataDir ctx.paths.data
   * @param {{logger?: any}} [opts]
   */
  constructor(dataDir, opts = {}) {
    this.dataDir = path.resolve(dataDir);
    this.logger = opts.logger ?? console;
    this.table = new BlockStateTable();
    this.registryPath = path.join(this.dataDir, 'worlds.json');
    this.inflightPath = path.join(this.dataDir, 'inflight.json');
    fs.mkdirSync(this.dataDir, { recursive: true });
    this.registry = this.#loadRegistry();
    /** @type {Map<string, {stamp: string, full: object[], diff: object, manifest: object}>} */
    this.cache = new Map();
    /** @type {Map<string, {worldId: string, sessionId: string, operationIds: string[], stamp: string, expiresAt: number}>} */
    this.tokens = new Map();
    /** @type {string|null} 最近打开的世界 */
    this.activeWorldId = this.registry.activeWorldId ?? null;
    /** 进度 / 生命周期回调：index.mjs 接到 tasks 服务（没有就退化成 toast/日志）。 */
    this.onProgress = () => {};
    this.hooks = { begin: () => {}, end: () => {} };
    this.capabilities = { tasks: false, worlds: false, launcher: true };
  }

  // ── 登记 ──────────────────────────────────────────────────────────────

  #loadRegistry() {
    try {
      const raw = JSON.parse(fs.readFileSync(this.registryPath, 'utf8'));
      if (raw && typeof raw === 'object' && raw.worlds && typeof raw.worlds === 'object') {
        return { version: 1, activeWorldId: raw.activeWorldId ?? null, worlds: raw.worlds };
      }
    } catch { /* 第一次运行或文件坏了：重建 */ }
    return { version: 1, activeWorldId: null, worlds: {} };
  }

  #saveRegistry() {
    const tmp = `${this.registryPath}.tmp`;
    fs.writeFileSync(tmp, `${JSON.stringify(this.registry, null, 1)}\n`);
    fs.renameSync(tmp, this.registryPath);
  }

  get worlds() {
    return Object.values(this.registry.worlds);
  }

  findWorld(ref) {
    if (!ref) return null;
    const text = String(ref);
    if (this.registry.worlds[text]) return this.registry.worlds[text];
    const byPath = this.worlds.find((w) => w.path.toLowerCase() === normalizeDir(text).toLowerCase());
    if (byPath) return byPath;
    return this.worlds.find((w) => w.name === text) ?? null;
  }

  lastWorld() {
    return this.activeWorldId ? this.registry.worlds[this.activeWorldId] ?? null : (this.worlds[0] ?? null);
  }

  /**
   * 登记 / 重新打开一个世界目录。
   * @param {{worldDir: string, instance?: string, version?: string, world?: string, gameDir?: string}} input
   */
  openWorld(input) {
    const dir = normalizeDir(input?.worldDir ?? '');
    if (!dir || !fs.existsSync(dir) || !fs.statSync(dir).isDirectory()) {
      throw new ServiceError(400, 'world_not_found', `存档目录不存在：${dir || '(空)'}`);
    }
    if (!fs.existsSync(path.join(dir, 'level.dat'))) {
      throw new ServiceError(400, 'not_a_world', `目录里没有 level.dat，不像一个存档：${dir}`);
    }
    const id = worldIdOf(dir);
    const now = Math.floor(Date.now() / 1000);
    const prev = this.registry.worlds[id];
    const entry = {
      id,
      path: dir,
      name: path.basename(dir),
      instance: input?.instance ?? prev?.instance ?? '',
      version: input?.version ?? prev?.version ?? '',
      world: input?.world ?? prev?.world ?? '',
      gameDir: input?.gameDir ?? prev?.gameDir ?? '',
      createdAt: prev?.createdAt ?? now,
      lastOpenedAt: now,
    };
    this.registry.worlds[id] = entry;
    this.registry.activeWorldId = id;
    this.activeWorldId = id;
    this.#saveRegistry();
    this.#store(id); // 确保快照目录存在
    return entry;
  }

  #world(worldId) {
    const world = this.registry.worlds[String(worldId)] ?? null;
    if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${worldId}`);
    return world;
  }

  #store(worldId) {
    return new SnapshotStore(path.join(this.dataDir, 'snapshots', worldId));
  }

  #backupRoot(worldId) {
    return path.join(this.dataDir, 'backups', worldId);
  }

  storeFor(worldId) {
    return this.#store(worldId);
  }

  // ── 快照 ──────────────────────────────────────────────────────────────

  sessionSummary(manifest, latestId = null) {
    const files = Object.values(manifest.files ?? {});
    return {
      id: manifest.id,
      label: manifest.label ?? '',
      world: manifest.world ?? '',
      level_name: manifest.level_name ?? '',
      game_version: manifest.game_version ?? '',
      data_version: manifest.data_version ?? 0,
      created_at: manifest.created_at ?? 0,
      created_at_ms: manifest.created_at_ms ?? (manifest.created_at ?? 0) * 1000,
      file_count: files.length,
      size_bytes: files.reduce((n, f) => n + (f.size ?? 0), 0),
      is_latest: manifest.id === latestId,
    };
  }

  sessions(worldId) {
    const list = this.#store(worldId).listManifests();
    const latestId = list[0]?.id ?? null;
    return list.map((m) => this.sessionSummary(m, latestId));
  }

  takeSnapshot(worldId, opts = {}) {
    const world = this.#world(worldId);
    if (!fs.existsSync(world.path)) throw new ServiceError(409, 'world_missing', `存档目录已经不在了：${world.path}`);
    const store = this.#store(worldId);
    const previous = store.latest();
    const id = `s-${Date.now().toString(36)}-${randomToken().slice(0, 4)}`;
    const started = Date.now();
    this.hooks.begin('snapshot', { worldId, worldName: world.name, sessionId: id });
    try {
      const manifest = store.takeSnapshot(world.path, {
        id,
        previous,
        worldName: world.name,
        onProgress: (rel, done, total) => this.onProgress('snapshot', { rel, done, total }),
      });
      if (opts.label) manifest.label = String(opts.label);
      store.saveManifest(manifest);
      this.cache.delete(`${worldId}|${id}`);
      this.logger.info?.(`快照完成：${world.name} ${id}（${Object.keys(manifest.files).length} 个文件，${Date.now() - started}ms）`);
      const out = { manifest, session: this.sessionSummary(manifest, id), sessions: this.sessions(worldId) };
      this.hooks.end('snapshot', { ok: true, ...out, ms: Date.now() - started });
      return out;
    } catch (err) {
      this.hooks.end('snapshot', { ok: false, error: err, ms: Date.now() - started });
      throw err;
    }
  }

  // ── diff / 操作 ───────────────────────────────────────────────────────

  /** 世界文件指纹：region/level.dat 的 size + mtime。任何写入都会变。 */
  #fingerprint(worldDir) {
    const parts = [];
    for (const rel of enumerateWorldFiles(worldDir)) {
      try {
        const st = fs.statSync(path.join(worldDir, ...rel.split('/')));
        parts.push(`${rel}:${st.size}:${Math.floor(st.mtimeMs)}`);
      } catch {
        parts.push(`${rel}:missing`);
      }
    }
    return sha1(parts.join('|'));
  }

  operationSummary(op) {
    return {
      id: op.id,
      name: op.name,
      category: op.category,
      categoryLabel: op.categoryLabel ?? CATEGORY_LABELS[op.category] ?? '其它',
      blockCount: op.blockCount ?? op.changes.length,
      placed: op.placed ?? 0,
      removed: op.removed ?? 0,
      dimension: op.dimension,
      topBlocks: (op.topBlocks ?? []).map((b) => ({
        name: b.name,
        zh: chineseName(b.name) ?? b.name,
        count: b.count,
      })),
      bounds: op.changes.length
        ? [op.minX, op.minY, op.minZ, op.maxX, op.maxY, op.maxZ]
        : null,
      sample: op.changes.slice(0, 3).map((c) => ({
        x: c.x, y: c.y, z: c.z,
        before: this.table.get(c.before),
        after: this.table.get(c.after),
      })),
    };
  }

  /**
   * 计算（并缓存）某个会话相对当前世界的操作。
   * 缓存键带世界指纹：世界变了就重算，保证预览里的 id 不会指到别的东西。
   */
  operations(worldId, sessionId) {
    const world = this.#world(worldId);
    const store = this.#store(worldId);
    const manifest = store.getManifest(sessionId);
    if (!manifest) throw new ServiceError(404, 'session_not_found', `没有这个快照会话：${sessionId}`);
    if (!fs.existsSync(world.path)) throw new ServiceError(409, 'world_missing', `存档目录已经不在了：${world.path}`);

    const stamp = this.#fingerprint(world.path);
    const key = `${worldId}|${sessionId}`;
    const hit = this.cache.get(key);
    if (hit && hit.stamp === stamp) return hit;

    const diff = diffWorld(manifest, store, world.path, this.table);
    const full = clusterChanges(diff.changes, this.table);
    const entry = { stamp, full, diff: summarizeDiff(diff), manifest };
    this.cache.set(key, entry);
    while (this.cache.size > 24) this.cache.delete(this.cache.keys().next().value);
    return entry;
  }

  operationsView(worldId, sessionId) {
    const entry = this.operations(worldId, sessionId);
    return {
      session: this.sessionSummary(entry.manifest, this.sessions(worldId)[0]?.id ?? null),
      operations: entry.full.map((op) => this.operationSummary(op)),
      diff: entry.diff,
      undoAvailable: this.undoAvailable(worldId),
    };
  }

  #select(worldId, sessionId, operationIds) {
    const entry = this.operations(worldId, sessionId);
    const wanted = new Set((operationIds ?? []).map(String));
    const selected = entry.full.filter((op) => wanted.has(op.id));
    if (!selected.length) {
      throw new ServiceError(400, 'no_operations', '没有选中任何操作（operationIds 为空或都不存在）');
    }
    if (selected.length !== wanted.size) {
      const found = new Set(selected.map((op) => op.id));
      const missing = [...wanted].filter((id) => !found.has(id));
      throw new ServiceError(409, 'operations_changed', `这些操作已经不存在了，请刷新差异后重试：${missing.join(', ')}`);
    }
    return { entry, selected };
  }

  // ── 预览 ──────────────────────────────────────────────────────────────

  preview(worldId, sessionId, operationIds) {
    const { entry, selected } = this.#select(worldId, sessionId, operationIds);
    const world = this.#world(worldId);
    const head = new WorldReader(world.path, this.table);
    let plan;
    try {
      plan = planRollback(selected, head, 'skip', MAX_CONFLICTS);
    } finally {
      head.close();
    }
    const token = randomToken();
    const expiresAt = Date.now() + PREVIEW_TTL_MS;
    this.tokens.set(token, {
      worldId: String(worldId),
      sessionId: String(sessionId),
      operationIds: selected.map((op) => op.id),
      stamp: entry.stamp,
      expiresAt,
    });
    this.#pruneTokens();
    return {
      token,
      expiresAt,
      operationIds: selected.map((op) => op.id),
      operations: selected.map((op) => this.operationSummary(op)),
      writes: plan.writes.length,
      conflicts: plan.conflicts.length,
      alreadyDone: plan.alreadyDone,
      affectedChunks: plan.affectedChunks,
      conflictMode: plan.conflictMode,
      backupRoot: this.#backupRoot(worldId),
      samples: plan.writes.slice(0, 8).map((w) => ({
        x: w.change.x, y: w.change.y, z: w.change.z,
        from: this.table.get(w.change.after),
        to: this.table.get(w.change.before),
      })),
      conflictSamples: plan.conflicts.slice(0, 8).map((c) => ({
        x: c.change.x, y: c.change.y, z: c.change.z,
        expected: this.table.get(c.change.after),
        head: this.table.get(c.headState),
      })),
    };
  }

  #pruneTokens() {
    const now = Date.now();
    for (const [token, t] of this.tokens) if (t.expiresAt <= now) this.tokens.delete(token);
  }

  // ── 回滚 / 撤销 ───────────────────────────────────────────────────────

  undoAvailable(worldId) {
    return fs.existsSync(path.join(this.#backupRoot(worldId), 'undo.json'));
  }

  lastBackup(worldId) {
    const list = listBackups(this.#backupRoot(worldId));
    return list[0] ?? null;
  }

  /**
   * 执行回滚。必须持有本服务签发、未过期、且没被用过的预览令牌。
   * @param {string} worldId @param {string} sessionId @param {string[]} operationIds
   * @param {{token: string, confirm: boolean}} opts
   */
  rollback(worldId, sessionId, operationIds, opts = {}) {
    if (opts.confirm !== true) {
      throw new ServiceError(400, 'confirm_required',
        '写操作需要 confirm:true。先用 /api/timemachine/preview 预览，确认要写回的方块数后再调用。');
    }
    const token = String(opts.token ?? '');
    const grant = this.tokens.get(token);
    if (!grant) throw new ServiceError(400, 'preview_required', '缺少或过期的预览令牌，请重新预览');
    if (grant.expiresAt <= Date.now()) {
      this.tokens.delete(token);
      throw new ServiceError(400, 'preview_expired', '预览已过期，请重新预览');
    }
    if (grant.worldId !== String(worldId) || grant.sessionId !== String(sessionId)) {
      throw new ServiceError(400, 'preview_mismatch', '预览令牌不是这个会话的');
    }
    const wanted = (operationIds ?? []).map(String).sort();
    if (wanted.join(',') !== [...grant.operationIds].sort().join(',')) {
      throw new ServiceError(400, 'preview_mismatch', '勾选的操作和预览时不一致，请重新预览');
    }
    // 一次性：先删掉，避免双击 / 重放
    this.tokens.delete(token);

    const world = this.#world(worldId);
    const entry = this.operations(worldId, sessionId);
    if (entry.stamp !== grant.stamp) {
      throw new ServiceError(409, 'stale_preview', '预览之后存档又被改过，请刷新差异重新预览');
    }
    const { selected } = this.#select(worldId, sessionId, operationIds);

    this.#writeJournal({ kind: 'rollback', worldId, sessionId, operationIds: selected.map((op) => op.id), at: Date.now() });
    this.hooks.begin('rollback', { worldId, sessionId, operations: selected.length, blockCount: selected.reduce((n, op) => n + op.changes.length, 0) });
    try {
      const result = rollbackOperations(world.path, selected, this.table, {
        backupRoot: this.#backupRoot(worldId),
        conflictMode: 'skip',
        onProgress: (file, done, total) => this.onProgress('rollback', { file, done, total }),
      });
      this.cache.delete(`${worldId}|${sessionId}`);
      const out = {
        result: {
          ok: result.ok,
          writes: result.writes,
          conflicts: result.conflicts,
          alreadyDone: result.alreadyDone,
          blocksWritten: result.blocksWritten,
          blockEntitiesWritten: result.blockEntitiesWritten,
          regionsTouched: result.regionsTouched,
          backup: result.backup ? { id: result.backup.id, bytes: result.backup.bytes, created_at: result.backup.created_at } : null,
          errors: result.errors,
        },
        undoAvailable: this.undoAvailable(worldId),
      };
      this.hooks.end('rollback', { ok: result.ok, ...out });
      return out;
    } catch (err) {
      this.hooks.end('rollback', { ok: false, error: err });
      throw err;
    } finally {
      this.#clearJournal();
    }
  }

  undo(worldId) {
    const world = this.#world(worldId);
    if (!this.undoAvailable(worldId)) throw new ServiceError(409, 'nothing_to_undo', '没有可撤销的回滚');
    const result = undoLastRollback(world.path, this.#backupRoot(worldId));
    this.cache.clear();
    if (!result.ok) throw new ServiceError(409, 'undo_failed', result.errors.join('；') || '撤销失败');
    return { result, undoAvailable: this.undoAvailable(worldId) };
  }

  // ── 中断记录（app.ready 对账用）───────────────────────────────────────

  #writeJournal(entry) {
    try {
      fs.writeFileSync(this.inflightPath, `${JSON.stringify(entry, null, 1)}\n`);
    } catch (err) {
      this.logger.warn?.(`写中断记录失败：${err.message}`);
    }
  }

  #clearJournal() {
    try { fs.unlinkSync(this.inflightPath); } catch { /* 已经没了 */ }
  }

  /** 读并清掉上次没写完的回滚记录；返回记录或 null。 */
  takeInflight() {
    try {
      const text = fs.readFileSync(this.inflightPath, 'utf8');
      fs.unlinkSync(this.inflightPath);
      return JSON.parse(text);
    } catch {
      return null;
    }
  }

  // ── 汇总 ──────────────────────────────────────────────────────────────

  state() {
    const worlds = this.worlds
      .slice()
      .sort((a, b) => (b.lastOpenedAt ?? 0) - (a.lastOpenedAt ?? 0))
      .map((w) => ({
        ...w,
        existing: fs.existsSync(w.path),
        sessions: fs.existsSync(path.join(this.dataDir, 'snapshots', w.id)) ? this.sessions(w.id) : [],
        undoAvailable: this.undoAvailable(w.id),
        lastBackup: (() => {
          const b = this.lastBackup(w.id);
          return b ? { id: b.id, created_at: b.created_at, bytes: b.bytes } : null;
        })(),
      }));
    return {
      worlds,
      activeWorldId: this.activeWorldId,
      capabilities: this.capabilities,
      previewTtlMs: PREVIEW_TTL_MS,
    };
  }
}

function summarizeDiff(diff) {
  return {
    changes: diff.changes.length,
    changedChunks: diff.changedChunks,
    comparedChunks: diff.comparedChunks,
    newChunks: diff.newChunks,
    deletedChunks: diff.deletedChunks,
    hasLz4: diff.hasLz4,
    warnings: diff.warnings,
  };
}
