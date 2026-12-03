// 时光机插件验收脚本：跑真正的 Node 插件宿主（src/TipCL.Core/Resources/plugin-host/host.mjs），
// 用一份真实 26.3 LZ4 存档走完整流程：
//
//   世界行动作 → 打开页面 → 快照 → 改方块（建房 + 收小麦）→ diff/操作 →
//   预览 → 回滚只建房 → 验证农田不变、房子没了 → 撤销 → 工具调用 → 退出自动快照 → app.ready 对账
//
// 宿主进程是真的，插件是 plugins/examples/timemachine 本身，存档是原档的临时副本。
// 启动器的 C# 侧由本脚本按协议代答（host.hello / ui.register / ui.action / tasks.* / worlds.* /
// events.subscribe / ui.openPage …），行为照着 src/TipCL.Core/Plugins/PluginHostApi.cs 与
// PluginRuntime.NotifyAction 的线上协议来，不额外“帮忙”。
//
//   node e2e/run.mjs
//   TM_LZ4_SAVE=… node e2e/run.mjs
//   TM_E2E_KEEP=1 node e2e/run.mjs     # 保留临时目录（含存档副本、备份、日志）
//   TM_E2E_SERVE=1 node e2e/run.mjs    # 跑完流程后不退出，打印页面 URL 供人工/浏览器查看

import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { enumerateWorldFiles, readBlock, writeBlocks } from '../lib/index.mjs';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const PLUGIN_DIR = path.resolve(HERE, '..');
const REPO_ROOT = path.resolve(PLUGIN_DIR, '..', '..', '..');
const HOST_DIR = path.join(REPO_ROOT, 'src', 'TipCL.Core', 'Resources', 'plugin-host');
const SAVE_DIR = process.env.TM_LZ4_SAVE
  ? path.resolve(process.env.TM_LZ4_SAVE)
  : path.join(os.homedir(), '.capy', 'work', 'tm-lz4', 'saves', 'tm3');
const PLUGIN_ID = 'timemachine';

const log = (...args) => console.log('•', ...args);
const ok = (text) => console.log('✔', text);

if (!fs.existsSync(path.join(SAVE_DIR, 'level.dat'))) {
  console.error(`找不到真实 LZ4 存档：${SAVE_DIR}\n用 TM_LZ4_SAVE 指定一个含 level.dat 的存档目录。`);
  process.exit(2);
}
if (!fs.existsSync(path.join(HOST_DIR, 'host.mjs'))) {
  console.error(`找不到插件宿主：${HOST_DIR}`);
  process.exit(2);
}

const tmpRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'tm17b-e2e-'));
const home = path.join(tmpRoot, 'home');
const pluginHome = path.join(home, 'plugins', PLUGIN_ID);
const hostHome = path.join(tmpRoot, 'host');
const dataDir = path.join(home, 'plugin-data', PLUGIN_ID);
const logFile = path.join(home, 'plugin-logs', `${PLUGIN_ID}.log`);
const instanceDir = path.join(tmpRoot, 'instance');
const worldCopy = path.join(instanceDir, 'saves', 'tm3');

function copyTree(from, to, skip = []) {
  fs.mkdirSync(to, { recursive: true });
  for (const entry of fs.readdirSync(from, { withFileTypes: true })) {
    if (skip.includes(entry.name)) continue;
    const src = path.join(from, entry.name);
    const dest = path.join(to, entry.name);
    if (entry.isDirectory()) copyTree(src, dest);
    else fs.copyFileSync(src, dest);
  }
}

log(`临时目录 ${tmpRoot}`);
log(`复制存档 ${SAVE_DIR} → ${worldCopy}`);
copyTree(SAVE_DIR, worldCopy, ['session.lock']);
fs.mkdirSync(instanceDir, { recursive: true });
copyTree(path.join(PLUGIN_DIR, 'lib'), path.join(pluginHome, 'lib'));
copyTree(path.join(PLUGIN_DIR, 'web'), path.join(pluginHome, 'web'));
for (const name of ['index.mjs', 'package.json', 'tipcl-plugin.json']) {
  fs.copyFileSync(path.join(PLUGIN_DIR, name), path.join(pluginHome, name));
}
copyTree(HOST_DIR, hostHome);
fs.mkdirSync(dataDir, { recursive: true });
fs.mkdirSync(path.dirname(logFile), { recursive: true });

const manifest = JSON.parse(fs.readFileSync(path.join(PLUGIN_DIR, 'tipcl-plugin.json'), 'utf8'));
assert.equal(manifest.id, PLUGIN_ID);
assert.equal(manifest.runtime, 'node');
assert.equal(manifest.main, 'index.mjs');
assert.equal(manifest.client, 'web/client.js');
assert.ok(manifest.permissions.includes('tasks') && manifest.permissions.includes('worlds'), 'manifest 应声明 tasks/worlds');
assert.deepEqual(manifest.contributes.actions, [
  { id: 'open', slot: 'saves.world.row', label: '时光机（插件）', icon: 'history', order: 100 },
]);
assert.equal(manifest.contributes.pages[0].view, 'main');
ok('manifest 基本形状、动作槽与页面声明');

// ── 假 C# 宿主（只实现插件真正会调的方法）────────────────────────────────

const calls = [];
const waiters = [];
let taskSeq = 0;
const pending = new Map();
let nextId = 1;
let stderr = '';
let stdout = '';
let child;

function record(method, params) {
  const call = { method, params, at: Date.now() };
  calls.push(call);
  for (let i = waiters.length - 1; i >= 0; i--) {
    const w = waiters[i];
    if (w.method === method && w.predicate(params)) {
      waiters.splice(i, 1);
      w.resolve(call);
    }
  }
  return call;
}

function waitForCall(method, predicate = () => true, timeoutMs = 10_000) {
  const hit = calls.find((c) => c.method === method && predicate(c.params));
  if (hit) return Promise.resolve(hit);
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      const i = waiters.indexOf(waiter);
      if (i >= 0) waiters.splice(i, 1);
      reject(new Error(`等待宿主调用 ${method} 超时`));
    }, timeoutMs);
    const waiter = {
      method, predicate,
      resolve(value) { clearTimeout(timer); resolve(value); },
    };
    waiters.push(waiter);
  });
}

function send(msg) {
  if (!child || child.exitCode !== null) return;
  child.stdin.write(`${JSON.stringify(msg)}\n`);
}

function request(method, params) {
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    send({ id, method, params: params ?? {} });
  });
}

function notify(method, params) {
  send({ method, params: params ?? {} });
}

function respond(id, result) {
  send({ id, result: result === undefined ? null : result });
}

function respondError(id, code, message) {
  send({ id, error: { code, message } });
}

async function onHostRequest(msg) {
  const { method, params } = msg;
  record(method, params);
  switch (method) {
    case 'host.hello':
      respond(msg.id, { lang: 'zh-CN', home, tipclVersion: '0.0.0-e2e', theme: { mode: 'dark', colors: {}, font: '' } });
      return;
    case 'log':
      return respond(msg.id, null);
    case 'ui.register':
    case 'ui.unregister':
    case 'ui.actions.register':
    case 'ui.actions.unregister':
    case 'events.subscribe':
    case 'events.unsubscribe':
    case 'tools.register':
    case 'tools.unregister':
    case 'hooks.register':
    case 'hooks.unregister':
    case 'ui.toast':
    case 'ui.confirm':
    case 'ui.prompt':
      return respond(msg.id, null);
    case 'tasks.start': {
      const id = `plugin:timemachine:${++taskSeq}`;
      return respond(msg.id, { taskId: id });
    }
    case 'tasks.progress':
    case 'tasks.finish':
    case 'tasks.cancel':
      return respond(msg.id, null);
    case 'worlds.list':
      return respond(msg.id, [{
        name: 'tm3',
        worldDir: worldCopy,
        gameDir: instanceDir,
        levelName: 'tm3',
        dataVersion: 5023,
        sizeBytes: 0,
        lastWriteMs: Date.now(),
        locked: false,
        running: false,
      }]);
    case 'worlds.info':
      return respond(msg.id, {
        name: params?.world ?? 'tm3', worldDir: worldCopy, gameDir: instanceDir,
        levelName: 'tm3', dataVersion: 5023, sizeBytes: 0, lastWriteMs: Date.now(), locked: false, running: false,
      });
    case 'worlds.state':
      return respond(msg.id, { locked: false, running: false });
    case 'ui.openPage':
      // 主线 C# 的 OpenPage 按 id 会命中 manifest 静态页（spec 没有 url），Dispatch 返回 null → unsupported。
      return respondError(msg.id, 'unsupported', 'Linux 版没有能承载插件页面的原生视图（页面分发没有给出可打开的目标）');
    case 'ui.openExternal':
      return respond(msg.id, null);
    case 'launcher.call': {
      if (params?.method === 'get_instances') {
        return respond(msg.id, [{ name: 'tmtest', path: instanceDir, is_root: false, versions: ['26.3'] }]);
      }
      return respondError(msg.id, 'unsupported_method', `e2e 没接 launcher 方法：${params?.method}`);
    }
    case 'config.get':
      return respond(msg.id, {});
    case 'config.set':
      return respond(msg.id, null);
    default:
      return respondError(msg.id, 'method_not_found', `e2e 不认识的宿主方法：${method}`);
  }
}

function onLine(line) {
  stdout += `${line}\n`;
  let msg;
  try { msg = JSON.parse(line); } catch { return; }
  if (msg.method !== undefined && msg.id !== undefined && msg.id !== null) {
    void onHostRequest(msg).catch((err) => respondError(msg.id, 'e2e_error', String(err?.message ?? err)));
    return;
  }
  if (msg.method === undefined && msg.id !== undefined && msg.id !== null) {
    const p = pending.get(msg.id);
    if (!p) return;
    pending.delete(msg.id);
    if (msg.error) p.reject(Object.assign(new Error(msg.error.message), { code: msg.error.code }));
    else p.resolve(msg.result);
  }
}

async function startHost() {
  child = spawn(process.execPath, [path.join(hostHome, 'host.mjs')], {
    cwd: tmpRoot,
    env: {
      ...process.env,
      TIPCL_HOME: home,
      TIPCL_HOST_TOKEN: 'e2e-host-token',
      TIPCL_HOST_PORT: '0',
      TIPCL_VERSION: '0.0.0-e2e',
      TIPCL_LANG: 'zh-CN',
    },
    stdio: ['pipe', 'pipe', 'pipe'],
    windowsHide: true,
  });
  child.stdout.setEncoding('utf8');
  child.stderr.setEncoding('utf8');
  let buffer = '';
  child.stdout.on('data', (chunk) => {
    buffer += chunk;
    let nl;
    while ((nl = buffer.indexOf('\n')) >= 0) {
      const line = buffer.slice(0, nl).replace(/\r$/, '');
      buffer = buffer.slice(nl + 1);
      if (line.trim()) onLine(line);
    }
  });
  child.stderr.on('data', (chunk) => { stderr += chunk; });
  child.on('exit', (code) => { if (code !== 0) console.error(`[host 退出码 ${code}]`); });
  await waitForCall('host.hello', () => true, 15_000);
}

async function stopHost() {
  if (!child || child.exitCode !== null) return;
  try { await request('host.shutdown', {}); } catch { /* 已经关了 */ }
  await new Promise((resolve) => {
    const timer = setTimeout(() => { child.kill(); resolve(); }, 5000);
    child.once('exit', () => { clearTimeout(timer); resolve(); });
  });
}

let base;
let pageToken;

async function http(method, suffix, body) {
  const res = await fetch(`${base}/api/timemachine${suffix}`, {
    method,
    headers: body === undefined ? {} : { 'content-type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  let json = null;
  try { json = JSON.parse(text); } catch { /* 非 JSON */ }
  return { status: res.status, json, text, contentType: res.headers.get('content-type') ?? '' };
}

function apiData(res, what) {
  assert.ok(res.json, `${what}: 响应不是 JSON：${res.text.slice(0, 200)}`);
  return res.json;
}

function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }

async function waitForState(predicate, what, timeoutMs = 15_000) {
  const deadline = Date.now() + timeoutMs;
  let last = null;
  while (Date.now() < deadline) {
    const res = await http('GET', '/state');
    last = apiData(res, 'state');
    if (predicate(last)) return last;
    await sleep(120);
  }
  throw new Error(`等待状态超时：${what}\n最后一次：${JSON.stringify(last)}`);
}

// ── 流程 ─────────────────────────────────────────────────────────────────

let exitCode = 1;
try {
  await startHost();
  ok('插件宿主进程启动，host.hello 已应答');

  const load = await request('plugin.load', {
    id: PLUGIN_ID,
    dir: pluginHome,
    dataDir,
    main: ['index.mjs'],
    client: 'web/client.js',
    manifest,
    config: {},
    granted: [...manifest.permissions, 'system'],
    dev: true,
    cacheDir: path.join(dataDir, '.cache'),
    logFile,
  });
  assert.equal(load.ok, true, `plugin.load 失败：${JSON.stringify(load)}`);
  assert.ok(load.webPort > 0, '宿主没有报 webPort');
  assert.ok(load.pageToken, '宿主没有发 pageToken');
  assert.equal(load.warnings, undefined, `plugin.load 有警告：${JSON.stringify(load.warnings)}`);
  base = `http://127.0.0.1:${load.webPort}`;
  pageToken = load.pageToken;
  ok(`插件加载成功：web http://127.0.0.1:${load.webPort}，pageToken ${String(pageToken).slice(0, 8)}…`);

  const pageReg = calls.find((c) => c.method === 'ui.register' && c.params?.kind === 'page' && c.params?.spec?.id === 'main');
  assert.ok(pageReg, '没有注册 page main');
  assert.equal(pageReg.params.spec.view, 'main');
  assert.match(pageReg.params.spec.url, /\/__tipcl\/view\/timemachine\/main\?k=/);
  ok('ui.register page:main（view=main，带 view URL）');

  const toolRegs = calls.filter((c) => c.method === 'tools.register');
  const toolNames = toolRegs.map((c) => c.params?.tool?.name).sort();
  assert.deepEqual(toolNames, ['tm_list_sessions', 'tm_preview_rollback', 'tm_rollback_operations']);
  const noSideEffect = toolRegs.filter((c) => c.params?.tool?.sideEffect === undefined).length;
  log(`tools.register 3 个；宿主转发时丢掉了 sideEffect 的数量：${noSideEffect}/3（已知宿主缺口，C# PluginTools 会按写操作处理）`);
  ok('三个 AI 工具注册');

  const subs = await waitForCall('events.subscribe', (p) => (p?.topics ?? []).includes('game.exited') && (p?.topics ?? []).includes('app.ready'));
  assert.ok(subs, '没有订阅 game.exited / app.ready');
  await waitForCall('events.subscribe', (p) => (p?.topics ?? []).includes('ui.action'));
  ok(`事件订阅：${calls.filter((c) => c.method === 'events.subscribe').flatMap((c) => c.params.topics).sort().join(', ')}`);

  // 世界行动作 → 打开页面。主线 ui.openPage 对 manifest 页会 unsupported，插件应退回 viewUrl。
  notify('event', {
    topic: 'ui.action',
    plugin: PLUGIN_ID,
    data: {
      type: 'ui.action',
      action: 'open',
      slot: 'saves.world.row',
      context: { instance: 'tmtest', version: '26.3', gameDir: instanceDir, world: 'tm3', worldDir: worldCopy },
    },
  });
  await waitForCall('ui.openPage', (p) => p?.page === 'main');
  const external = await waitForCall('ui.openExternal', (p) => String(p?.url ?? '').includes('/__tipcl/view/timemachine/main'));
  const viewUrl = external.params.url;
  ok(`世界行动作：ui.openPage 被拒（主线已知）→ ui.openExternal ${viewUrl.replace(pageToken, '<token>')}`);

  const viewRes = await fetch(viewUrl);
  assert.equal(viewRes.status, 200);
  const viewHtml = await viewRes.text();
  assert.match(viewHtml, /window\.__TIPCL_BOOT__/);
  assert.match(viewHtml, /"view":"main"/);
  assert.match(viewHtml, /"client":"\/__tipcl\/plugin\/timemachine\/web\/client\.js"/);
  const clientRes = await fetch(`${base}/__tipcl/plugin/timemachine/web/client.js`);
  assert.equal(clientRes.status, 200);
  const clientJs = await clientRes.text();
  assert.match(clientJs, /export function apply/);
  assert.ok(!/https?:\/\//.test(clientJs), '页面脚本不应引用任何远程地址');
  ok('页面 shell 200、boot JSON 指向 web/client.js；client.js 200 且无远程依赖');

  const state0 = apiData(await http('GET', '/state'), 'state');
  assert.equal(state0.worlds.length, 1);
  const world = state0.worlds[0];
  assert.equal(world.path, path.resolve(worldCopy));
  assert.equal(world.sessions.length, 0);
  assert.equal(state0.activeWorldId, world.id);
  assert.equal(state0.capabilities.tasks, true, '主线宿主应提供 tasks 服务');
  assert.equal(state0.capabilities.worlds, true, '主线宿主应提供 worlds 服务');
  ok(`状态接口：世界「${world.name}」已登记，会话 0，宿主能力 tasks/worlds=true`);

  // 快照
  const copyFiles = enumerateWorldFiles(worldCopy);
  const snap = apiData(await http('POST', '/snapshot', { worldId: world.id, label: '验收基线' }), 'snapshot');
  assert.equal(snap.session.file_count, copyFiles.length, `快照文件数应为 ${copyFiles.length}（level.dat + ${copyFiles.length - 1} 个 region），实际 ${snap.session.file_count}`);
  assert.equal(snap.session.data_version, 5023);
  assert.equal(snap.session.game_version, '26.3');
  assert.equal(snap.sessions.length, 1);
  const sessionId = snap.session.id;
  const snapTask = await waitForCall('tasks.start', (p) => String(p?.title ?? '').includes('快照'), 5000);
  await waitForCall('tasks.finish', (p) => p?.success === true && String(p?.message ?? '').includes('快照完成'), 5000);
  await waitForCall('tasks.progress', (p) => String(p?.detail ?? '').includes('dimensions/minecraft/overworld/region/r.'), 5000);
  ok(`快照 ${sessionId}：${snap.session.file_count} 个文件，DataVersion=${snap.session.data_version}，版本 ${snap.session.game_version}；tasks.start → ${snapTask.params.title}，按文件报进度`);

  // 用引擎直接写方块，模拟游戏里的改动：盖 5×4×5=100 块橡木木板，收掉 24 株小麦。
  const house = [];
  for (let x = 36; x <= 40; x++) for (let y = -60; y <= -57; y++) for (let z = 4; z <= 8; z++) house.push({ x, y, z, state: 'minecraft:oak_planks' });
  assert.equal(house.length, 100);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 38, -59, 6), 'minecraft:air', '建房位置应先是空气');
  const wheat = [];
  for (let x = 20; x <= 24; x++) {
    for (let z = 5; z <= 9; z++) {
      const state = readBlock(worldCopy, 'minecraft:overworld', x, -60, z);
      if (state && state.startsWith('minecraft:wheat')) wheat.push({ x, y: -60, z, state: 'minecraft:air' });
    }
  }
  assert.equal(wheat.length, 24, `应找到 24 株小麦，实际 ${wheat.length}`);
  writeBlocks(worldCopy, 'minecraft:overworld', [...house, ...wheat]);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 38, -59, 6), 'minecraft:oak_planks');
  ok('改方块：新建 100 块橡木木板房子，收掉 24 株小麦');

  // diff → 操作
  const opsRes = apiData(await http('POST', '/operations', { worldId: world.id, sessionId }), 'operations');
  assert.equal(opsRes.operations.length, 2, `应聚成 2 个操作，实际 ${opsRes.operations.length}：${JSON.stringify(opsRes.operations.map((o) => o.name))}`);
  const building = opsRes.operations.find((o) => o.name.startsWith('建造'));
  const farming = opsRes.operations.find((o) => o.name.startsWith('农田'));
  assert.ok(building, '没有识别出建造操作');
  assert.ok(farming, '没有识别出农田操作');
  assert.equal(building.name, '建造 · 橡木木板为主 · 100 块');
  assert.equal(building.blockCount, 100);
  assert.equal(building.category, 1);
  assert.equal(farming.name, '农田 · 小麦 · 24 块');
  assert.equal(farming.blockCount, 24);
  assert.equal(farming.category, 2);
  assert.equal(opsRes.diff.changes, 124);
  assert.equal(opsRes.diff.hasLz4, true);
  ok(`操作聚类：${building.id} ${building.name} / ${farming.id} ${farming.name}（LZ4 区块，diff ${opsRes.diff.changes} 块）`);

  // 工具 1：列会话（此时应能看到两个操作）
  const listTool = await request('tool.execute', { plugin: PLUGIN_ID, name: 'tm_list_sessions', args: { world: world.id }, callId: 'tool-list', messageText: '' });
  assert.equal(listTool.isError, false, JSON.stringify(listTool));
  const listText = listTool.content?.[0]?.text ?? '';
  assert.match(listText, /建造 · 橡木木板为主 · 100 块/);
  assert.match(listText, /农田 · 小麦 · 24 块/);
  assert.match(listText, new RegExp(sessionId));
  ok(`tool.execute tm_list_sessions：列出会话与两个操作`);

  // 预览 → 不带确认的回滚必须拒绝且不写盘
  const preview = apiData(await http('POST', '/preview', { worldId: world.id, sessionId, operationIds: [building.id] }), 'preview');
  assert.equal(preview.writes, 100);
  assert.equal(preview.conflicts, 0);
  assert.equal(preview.affectedChunks, 1);
  assert.equal(preview.operationIds.length, 1);
  ok(`预览建造操作：写回 ${preview.writes} 块，冲突 ${preview.conflicts}，影响 ${preview.affectedChunks} 区块，token ${preview.token.slice(0, 8)}…`);

  const backupsDir = path.join(dataDir, 'backups', world.id);
  const backupsBefore = fs.existsSync(backupsDir) ? fs.readdirSync(backupsDir).filter((n) => n.startsWith('backup-')).length : 0;
  const refused = await http('POST', '/rollback', { worldId: world.id, sessionId, operationIds: [building.id], token: preview.token, confirm: false });
  assert.equal(refused.status, 400);
  assert.equal(refused.json?.error?.code, 'confirm_required');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 38, -59, 6), 'minecraft:oak_planks', '拒绝的回滚不应写盘');
  const backupsAfterRefusal = fs.existsSync(backupsDir) ? fs.readdirSync(backupsDir).filter((n) => n.startsWith('backup-')).length : 0;
  assert.equal(backupsAfterRefusal, backupsBefore, '拒绝的回滚不应产生备份');
  ok('confirm:false → 400 confirm_required，未写盘、未备份');

  // 真正回滚：只回滚建造
  const rollback = apiData(await http('POST', '/rollback', {
    worldId: world.id, sessionId, operationIds: [building.id], token: preview.token, confirm: true,
  }), 'rollback');
  assert.equal(rollback.result.ok, true, JSON.stringify(rollback.result.errors));
  assert.equal(rollback.result.blocksWritten, 100);
  assert.equal(rollback.result.conflicts, 0);
  assert.equal(rollback.result.regionsTouched, 1);
  assert.ok(rollback.result.backup?.id);
  assert.equal(rollback.undoAvailable, true);
  await waitForCall('tasks.finish', (p) => p?.success === true && String(p?.message ?? '').includes('回滚完成'), 5000);
  const rollbackProgress = await waitForCall('tasks.progress', (p) => String(p?.detail ?? '').includes('r.0.0.mca'), 5000);
  assert.ok(rollbackProgress.params.done >= 1 && rollbackProgress.params.total >= 1, `回滚进度数字不对：${JSON.stringify(rollbackProgress.params)}`);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 38, -59, 6), 'minecraft:air', '房子应已消失');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 36, -60, 4), 'minecraft:air');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 20, -60, 5), 'minecraft:air', '小麦应保持已收割');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 6, -60, 6), 'minecraft:gold_block', '原有金块不应被动');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 0, -60, 0), 'minecraft:oak_planks', '原有木板房不应被动');
  ok(`回滚建造：写回 ${rollback.result.blocksWritten} 块，备份 ${rollback.result.backup.id}；房子没了、农田保持收割、原建筑未动`);

  const opsAfter = apiData(await http('POST', '/operations', { worldId: world.id, sessionId }), 'operations-after');
  assert.equal(opsAfter.operations.length, 1, `回滚后应只剩农田操作，实际：${JSON.stringify(opsAfter.operations.map((o) => o.name))}`);
  assert.equal(opsAfter.operations[0].name, '农田 · 小麦 · 24 块');
  ok('重新 diff：只剩农田操作（24 块）');

  // 撤销 → 房子回来（备份时农田已被收割，所以小麦仍是空气）
  const undo = apiData(await http('POST', '/undo', { worldId: world.id }), 'undo');
  assert.equal(undo.result.ok, true);
  assert.ok(undo.result.files >= copyFiles.length, `撤销应恢复整档备份里的文件，实际 ${undo.result.files}`);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 38, -59, 6), 'minecraft:oak_planks', '撤销应恢复房子');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 20, -60, 5), 'minecraft:air', '撤销后小麦仍是收割状态');
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 6, -60, 6), 'minecraft:gold_block');
  assert.equal(undo.undoAvailable, false);
  ok(`撤销：恢复 ${undo.result.files} 个文件，房子回来，农田保持收割`);

  // 工具 2/3：预览 + 不带 confirm 的写工具
  // 撤销把回滚前的整档备份盖了回来：房子又在了，所以这里重新出现两个操作。
  const opsForTool = apiData(await http('POST', '/operations', { worldId: world.id, sessionId }), 'operations-tool');
  assert.equal(opsForTool.operations.length, 2, `撤销后应恢复建房操作，实际：${JSON.stringify(opsForTool.operations.map((o) => o.name))}`);
  const farmOp = opsForTool.operations.find((o) => o.name.startsWith('农田'));
  assert.ok(farmOp, '撤销后没有农田操作');
  const previewTool = await request('tool.execute', {
    plugin: PLUGIN_ID, name: 'tm_preview_rollback', args: { world: world.id, sessionId, operationIds: [farmOp.id] }, callId: 'tool-preview', messageText: '',
  });
  assert.equal(previewTool.isError, false, JSON.stringify(previewTool));
  const previewText = previewTool.content?.[0]?.text ?? '';
  const tokenMatch = /previewToken：([0-9a-f]{24})/.exec(previewText);
  assert.ok(tokenMatch, `预览工具没给 token：${previewText}`);
  assert.match(previewText, /将写回 24 块/);
  ok('tool.execute tm_preview_rollback：写回 24 块，返回一次性 token');

  const backupsBeforeTool = fs.existsSync(backupsDir) ? fs.readdirSync(backupsDir).filter((n) => n.startsWith('backup-')).length : 0;
  const rollbackToolRefused = await request('tool.execute', {
    plugin: PLUGIN_ID, name: 'tm_rollback_operations',
    args: { world: world.id, sessionId, operationIds: [farmOp.id], previewToken: tokenMatch[1] },
    callId: 'tool-rollback-refused', messageText: '',
  });
  assert.equal(rollbackToolRefused.isError, false, JSON.stringify(rollbackToolRefused));
  assert.match(rollbackToolRefused.content?.[0]?.text ?? '', /拒绝执行/);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 20, -60, 5), 'minecraft:air', '未确认的工具回滚不应写盘');
  const backupsAfterTool = fs.existsSync(backupsDir) ? fs.readdirSync(backupsDir).filter((n) => n.startsWith('backup-')).length : 0;
  assert.equal(backupsAfterTool, backupsBeforeTool, '未确认的工具回滚不应备份');
  ok('tool.execute tm_rollback_operations 不带 confirm：明确拒绝，未写盘、未备份');

  const rollbackTool = await request('tool.execute', {
    plugin: PLUGIN_ID, name: 'tm_rollback_operations',
    args: { world: world.id, sessionId, operationIds: [farmOp.id], previewToken: tokenMatch[1], confirm: true },
    callId: 'tool-rollback', messageText: '',
  });
  assert.equal(rollbackTool.isError, false, JSON.stringify(rollbackTool));
  assert.match(rollbackTool.content?.[0]?.text ?? '', /回滚完成/);
  assert.match(readBlock(worldCopy, 'minecraft:overworld', 20, -60, 5) ?? '', /^minecraft:wheat/, '确认后农田应恢复');
  ok('tool.execute tm_rollback_operations confirm:true：写回 24 块，农田恢复');

  const undo2 = apiData(await http('POST', '/undo', { worldId: world.id }), 'undo-2');
  assert.equal(undo2.result.ok, true);
  assert.equal(readBlock(worldCopy, 'minecraft:overworld', 20, -60, 5), 'minecraft:air');
  ok('再次撤销：回到收割状态');

  // game.exited → 自动快照（事件只带 instance；插件用 launcher.call get_instances 找实例目录，
  // 再取 <实例>/saves 下最近改动的世界）
  notify('event', { topic: 'game.exited', plugin: PLUGIN_ID, data: { instance: 'tmtest', version: '26.3', pid: 4242 } });
  await waitForCall('worlds.list', (p) => p?.instance === 'tmtest', 15_000);
  assert.ok(!calls.some((c) => c.method === 'launcher.call' && c.params?.method === 'get_instances'), '有 worlds 服务时不应再猜实例目录');
  const stateAfterExit = await waitForState((s) => (s.worlds.find((w) => w.id === world.id)?.sessions.length ?? 0) >= 2, 'game.exited 自动快照');
  const sessionsAfterExit = stateAfterExit.worlds.find((w) => w.id === world.id).sessions;
  assert.equal(sessionsAfterExit.length, 2);
  assert.match(sessionsAfterExit[0].label, /退出时自动快照/);
  assert.equal(sessionsAfterExit[0].file_count, copyFiles.length);
  ok(`game.exited：worlds.list 找到 tm3 → 自动快照 ${sessionsAfterExit[0].id}`);

  // app.ready → 清理上次中断的回滚记录
  const inflight = path.join(dataDir, 'inflight.json');
  fs.writeFileSync(inflight, `${JSON.stringify({ kind: 'rollback', at: Date.now(), worldId: world.id }, null, 1)}\n`);
  notify('event', { topic: 'app.ready', plugin: PLUGIN_ID, data: { version: '0.0.0-e2e', home } });
  for (let i = 0; i < 100 && fs.existsSync(inflight); i++) await sleep(50);
  assert.equal(fs.existsSync(inflight), false, 'app.ready 没有清理中断记录');
  const cleanupLog = calls.find((c) => c.method === 'log' && String(c.params?.text ?? '').includes('上次回滚没有正常结束'));
  assert.ok(cleanupLog, 'app.ready 清理时没有留下日志');
  ok('app.ready：清理中断记录并写日志（任务条由宿主收尾）');

  // 页面 API 的 content-type 与错误形状
  const stateHead = await http('GET', '/state');
  assert.match(stateHead.contentType, /application\/json/);
  const missing = await http('POST', '/operations', { worldId: 'w-nope' });
  assert.equal(missing.status, 404);
  assert.equal(missing.json?.error?.code, 'world_not_found');
  ok('API content-type 与错误码（404 world_not_found）');

  ok(`插件日志：${logFile}（${fs.existsSync(logFile) ? fs.statSync(logFile).size : 0} 字节）`);
  const pluginLogs = fs.existsSync(logFile) ? fs.readFileSync(logFile, 'utf8').split(/\r?\n/).filter(Boolean).slice(-8) : [];
  for (const line of pluginLogs) console.log('  |', line);

  exitCode = 0;
  console.log('\n验收通过：动作入口 → 页面 → 快照 → 改方块 → diff → 预览 → 只回滚建造 → 撤销 → 工具 → 自动快照 → app.ready');
  if (process.env.TM_E2E_SERVE === '1') {
    console.log(`\n页面 URL：${viewUrl}`);
    console.log('（TM_E2E_SERVE=1：宿主保持运行，Ctrl+C 结束）');
    await new Promise(() => {});
  }
} catch (err) {
  console.error('\n验收失败：', err?.stack ?? err);
  if (stderr) {
    console.error('--- 宿主 stderr（末尾）---');
    for (const line of stderr.split(/\r?\n/).slice(-60)) console.error(line);
  }
  if (stdout) {
    console.error('--- 宿主 stdout（末尾）---');
    for (const line of stdout.split(/\r?\n/).slice(-40)) console.error(line);
  }
} finally {
  await stopHost().catch(() => {});
  if (process.env.TM_E2E_KEEP === '1') console.log(`\n保留临时目录：${tmpRoot}`);
  else fs.rmSync(tmpRoot, { recursive: true, force: true, maxRetries: 3 });
}

process.exit(exitCode);
