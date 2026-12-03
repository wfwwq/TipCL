// 时光机插件 · 宿主入口。
//
// 这里只做「宿主能力接线」：
//   · 世界行动作（ui.action 定向事件）→ 登记存档 → 打开插件页面；
//   · game.exited → 自动给刚退出的世界拍快照；
//   · app.ready → 清理上次中断的回滚记录（有 tasks 服务时顺便收掉残留任务）；
//   · 三个 AI 工具（列会话 / 预览回滚 / 执行回滚，写操作必须先预览再 confirm）；
//   · 页面 + JSON API（ctx.connection.fetch.register）。
//
// 主线宿主已有 ui.action / tasks.* / worlds.* / app.ready（契约 v2 §1.1–§1.4），直接走真 API；
// 对老宿主保留能力探测：没有 tasks 就退化成 ui.toast + 日志，绝不假装有进度条。

import fs from 'node:fs';
import path from 'node:path';
import { TimeMachineService } from './lib/host/service.mjs';
import { registerRoutes } from './lib/host/routes.mjs';

const ACTION_ID = 'open';
const PAGE_ID = 'main';

function serviceOf(ctx, name) {
  try {
    const s = ctx.get(name);
    return s && typeof s === 'object' ? s : null;
  } catch {
    return null;
  }
}

class Reporter {
  constructor(ctx) {
    this.ctx = ctx;
    this.tasks = serviceOf(ctx, 'tasks');
    this.canTasks = Boolean(this.tasks && typeof this.tasks.start === 'function');
    this.toastBroken = false;
    /** kind → Promise<taskId|null>（tasks.start 是异步的，进度/收尾必须排在它后面） */
    this.ready = new Map();
    this.ids = new Map();
    this.pendingProgress = new Map();
  }

  async toast(text, kind = 'info') {
    try {
      await this.ctx.ui.toast(text, kind);
    } catch (err) {
      if (!this.toastBroken) {
        this.toastBroken = true;
        this.ctx.logger.warn(`ui.toast 不可用（${err?.code ?? err?.message ?? err}），之后的提示只写日志`);
      }
      this.ctx.logger.info(`[提示] ${text}`);
    }
  }

  titleOf(kind, info) {
    if (kind === 'snapshot') return `时光机：快照 ${info.worldName ?? info.worldId ?? ''}`.trim();
    if (kind === 'rollback') return `时光机：回滚 ${info.operations ?? 0} 个操作（${info.blockCount ?? 0} 块）`;
    return `时光机：${kind}`;
  }

  async #startTask(kind, info) {
    const title = this.titleOf(kind, info);
    if (!this.canTasks) {
      await this.toast(`${title}…`);
      return null;
    }
    try {
      const r = await this.tasks.start({
        title,
        detail: kind === 'snapshot' ? '正在读存档文件…' : '正在写回方块…',
        indeterminate: true,
      });
      const id = r?.taskId ?? r?.id ?? null;
      if (!id) throw new Error('tasks.start 没有返回 taskId');
      this.ids.set(kind, id);
      this.ctx.logger.info(`任务已开始：${title}（${id}）`);
      return id;
    } catch (err) {
      this.ctx.logger.warn(`tasks.start 失败（${err?.code ?? err?.message ?? err}），改用提示条`);
      this.canTasks = false;
      await this.toast(`${title}…`);
      return null;
    }
  }

  begin(kind, info) {
    this.ready.set(kind, this.#startTask(kind, info));
  }

  progress(kind, p) {
    const detail = p.rel ?? p.file ?? '';
    const id = this.ids.get(kind);
    if (!id) {
      // tasks.start 还没回来：先把进度排着，等拿到 taskId 一起补报（快照可能只有几十毫秒）。
      const list = this.pendingProgress.get(kind) ?? [];
      list.push({ done: p.done, total: p.total, detail });
      if (list.length > 50) list.shift();
      this.pendingProgress.set(kind, list);
      return;
    }
    this.tasks.progress(id, { done: p.done, total: p.total, detail }).catch(() => {});
  }

  async end(kind, info) {
    const id = (await (this.ready.get(kind) ?? Promise.resolve(null))) ?? this.ids.get(kind);
    this.ready.delete(kind);
    const pending = this.pendingProgress.get(kind) ?? [];
    this.pendingProgress.delete(kind);
    if (id) {
      for (const p of pending) {
        try { await this.tasks.progress(id, p); } catch { /* 任务可能已被用户取消 */ }
      }
    }

    const ok = info.ok !== false;
    let message;
    if (kind === 'snapshot') {
      message = ok
        ? `快照完成：${info.session?.id ?? ''}（${info.session?.file_count ?? 0} 个文件）`
        : `快照失败：${info.error?.message ?? info.error ?? ''}`;
    } else if (kind === 'rollback') {
      message = ok
        ? `回滚完成：写回 ${info.result?.blocksWritten ?? 0} 块，备份 ${info.result?.backup?.id ?? '（无）'}`
        : `回滚失败：${info.error?.message ?? info.error ?? (info.result?.errors ?? []).join('；')}`;
    } else {
      message = ok ? `${kind} 完成` : `${kind} 失败`;
    }

    if (id) {
      try {
        await this.tasks.finish(id, { success: ok, message });
        this.ids.delete(kind);
        return;
      } catch (err) {
        this.ctx.logger.warn(`tasks.finish 失败（${err?.code ?? err?.message ?? err}），改为提示条：${message}`);
        this.ids.delete(kind);
      }
    }
    await this.toast(message, ok ? 'success' : 'error');
  }
}

function worldDirFromAction(payload) {
  const c = payload?.context ?? payload ?? {};
  for (const key of ['worldDir', 'world_path', 'savePath', 'path', 'dir']) {
    if (typeof c[key] === 'string' && c[key].trim()) return c[key].trim();
  }
  return null;
}

function newestWorldUnder(instancePath, wantedName) {
  const saves = path.join(instancePath, 'saves');
  if (!fs.existsSync(saves)) return null;
  const dirs = fs.readdirSync(saves, { withFileTypes: true })
    .filter((d) => d.isDirectory())
    .map((d) => path.join(saves, d.name))
    .filter((p) => fs.existsSync(path.join(p, 'level.dat')));
  if (wantedName) {
    const exact = dirs.find((p) => path.basename(p) === wantedName);
    if (exact) return exact;
  }
  const withTime = dirs.map((p) => ({ p, t: fs.statSync(p).mtimeMs })).sort((a, b) => b.t - a.t);
  return withTime[0]?.p ?? null;
}

export async function apply(ctx) {
  const reporter = new Reporter(ctx);
  const service = new TimeMachineService(ctx.paths.data, { logger: ctx.logger });
  service.capabilities = {
    tasks: reporter.canTasks,
    worlds: Boolean(serviceOf(ctx, 'worlds')),
    actionEvents: true,
    launcher: typeof ctx.launcher?.call === 'function',
  };
  service.hooks = {
    begin: (kind, info) => { void reporter.begin(kind, info); },
    end: (kind, info) => { void reporter.end(kind, info); },
  };
  service.onProgress = (kind, p) => reporter.progress(kind, p);

  // 页面（运行时注册才会带 url；manifest 里的 contributes.pages 是给界面列贡献用的静态声明）。
  ctx.ui.page({ id: PAGE_ID, label: '时光机', view: PAGE_ID, icon: 'history' });
  registerRoutes(ctx, service);

  async function openPage() {
    try {
      await ctx.ui.openPage(PAGE_ID);
      return 'openPage';
    } catch (err) {
      // 主线宿主按 id 找到的是 manifest 静态页（没有 url），分发给不出可打开目标；
      // Linux 本来就是用浏览器承载插件页，退回 viewUrl 是等价且真实可用的一条路。
      ctx.logger.warn(`ui.openPage 不可用（${err?.code ?? err?.message}），改用浏览器打开视图 URL`);
      try {
        await ctx.ui.openExternal(ctx.ui.viewUrl(PAGE_ID, 'page', PAGE_ID));
        return 'openExternal';
      } catch (err2) {
        ctx.logger.error(`ui.openExternal 也失败：${err2?.message ?? err2}`);
        await reporter.toast('时光机页面打不开：宿主没有可用的 UI 后端', 'error');
        return 'failed';
      }
    }
  }

  let lastActionAt = 0;
  async function onAction(payload) {
    if (!payload || payload.action !== ACTION_ID) return;
    if (Date.now() - lastActionAt < 800) return;
    lastActionAt = Date.now();
    const worldDir = worldDirFromAction(payload);
    if (!worldDir) {
      await reporter.toast('时光机：动作没有带存档目录（worldDir），无法确定要管理哪个世界', 'error');
      return;
    }
    try {
      const world = service.openWorld({
        worldDir,
        instance: payload.context?.instance,
        version: payload.context?.version,
        world: payload.context?.world,
        gameDir: payload.context?.gameDir,
      });
      ctx.logger.info(`世界行动作：${world.name}（${world.path}）`);
      const opened = await openPage();
      if (opened === 'failed') return;
    } catch (err) {
      ctx.logger.error(`打开时光机失败：${err?.stack ?? err}`);
      await reporter.toast(`时光机打不开这个存档：${err.message}`, 'error');
    }
  }

  // 主线宿主（v2 §1.1）用 ctx.ui.onAction 收世界行点击；老宿主只有事件通道，保留同一处理器。
  if (typeof ctx.ui.onAction === 'function') ctx.ui.onAction(onAction);
  else ctx.events.on('ui.action', onAction);

  // 用户在任务列表点取消：当前写盘是同步的，中断不了正在写的区域文件；
  // 宿主会把任务标成失败，这里只如实记一笔，等本次写入结束后收尾。
  if (typeof ctx.tasks?.onCancel === 'function') {
    ctx.tasks.onCancel((taskId, data) => {
      ctx.logger.warn(`用户取消了任务 ${taskId ?? data?.taskId ?? ''}；回滚写盘是同步的，会在本次写入结束后收尾`);
    });
  }

  async function resolveExitWorld(data) {
    const direct = data?.worldDir ?? data?.world_path ?? data?.savePath;
    if (typeof direct === 'string' && direct.trim()) return direct.trim();

    const worlds = serviceOf(ctx, 'worlds');
    if (worlds && typeof worlds.list === 'function' && data?.instance) {
      try {
        const list = await worlds.list({ instance: data.instance, version: data.version });
        const hit = (list ?? []).find((w) => w?.name === data.world)
          ?? (list ?? []).slice().sort((a, b) => (b?.lastWriteMs ?? 0) - (a?.lastWriteMs ?? 0))[0];
        if (hit?.worldDir) return hit.worldDir;
      } catch (err) {
        ctx.logger.warn(`worlds.list 不可用：${err?.message ?? err}`);
      }
    }

    // 契约里唯一现成的路径：launcher.call('get_instances') 给实例目录，存档在 <实例>/saves/<世界>。
    // 事件不带世界名时取最近改动的那个（游戏刚退出，它的 mtime 最新）。
    if (data?.instance && typeof ctx.launcher?.call === 'function') {
      try {
        const instances = await ctx.launcher.call('get_instances');
        const inst = (instances ?? []).find((x) => x?.name === data.instance);
        if (inst?.path) return newestWorldUnder(inst.path, data.world ?? null);
      } catch (err) {
        ctx.logger.warn(`get_instances 不可用（${err?.code ?? err?.message}），退出快照只能靠已登记的世界`);
      }
    }

    // 最后：已登记的世界里，优先名字对得上的，否则最近打开的那个。
    const known = service.findWorld(data?.world ?? '') ?? service.lastWorld();
    if (known && fs.existsSync(path.join(known.path, 'level.dat'))) return known.path;
    return null;
  }

  ctx.events.on('game.exited', async (data) => {
    try {
      const worldDir = await resolveExitWorld(data ?? {});
      if (!worldDir) {
        ctx.logger.warn('game.exited：没能确定存档目录，跳过自动快照');
        return;
      }
      const world = service.openWorld({ worldDir, instance: data?.instance, version: data?.version, world: data?.world });
      const out = service.takeSnapshot(world.id, { label: `退出时自动快照（${data?.instance ?? world.name}）` });
      ctx.logger.info(`game.exited → 自动快照 ${out.session.id}`);
    } catch (err) {
      ctx.logger.error(`game.exited 自动快照失败：${err?.stack ?? err}`);
      await reporter.toast(`退出后自动快照失败：${err.message}`, 'error');
    }
  });

  ctx.events.on('app.ready', async (data) => {
    const rec = service.takeInflight();
    if (!rec) return;
    const kindLabel = rec.kind === 'rollback' ? '回滚' : (rec.kind ?? '写操作');
    ctx.logger.warn(`app.ready：上次${kindLabel}没有正常结束（${new Date(rec.at ?? Date.now()).toISOString()}），已清理中断记录；存档没有自动改动`);
    // 任务条的生命周期归宿主：插件退出/崩溃时宿主会把没结束的任务标成失败，
    // 任务列表里用户点取消走 tasks.cancel 定向事件。插件这边能对账的只有自己的中断记录。
    ctx.logger.info('app.ready：只清理插件自己的中断记录（未结束的任务条由宿主负责收尾）');
  });

  // ── AI 工具 ───────────────────────────────────────────────────────────

  function toolWorld(args) {
    const world = args?.world ? service.findWorld(args.world) : service.lastWorld();
    if (!world) {
      return { error: '还没有登记过任何存档。先在启动器的存档管理里点世界行上的「时光机（插件）」，或调用 /api/timemachine/open 登记世界目录。' };
    }
    return { world };
  }

  function toolSession(world, args) {
    const sessions = service.sessions(world.id);
    if (!sessions.length) return { error: `世界「${world.name}」还没有快照会话，先拍一个快照。` };
    const id = args?.sessionId || sessions[0].id;
    const hit = sessions.find((s) => s.id === id);
    if (!hit) return { error: `没有这个快照会话：${id}（可用：${sessions.slice(0, 5).map((s) => s.id).join(', ')}）` };
    return { session: hit, sessions };
  }

  ctx.tools.register({
    name: 'tm_list_sessions',
    label: '时光机 · 会话与改动',
    description: '列出时光机已登记的世界、快照会话，以及最新会话相对当前存档的方块改动（按操作聚类，带 op id）。只读。',
    sideEffect: 'read',
    parameters: {
      type: 'object',
      properties: {
        world: { type: 'string', description: '世界 id / 名字 / 存档路径；省略时用最近打开的世界' },
        sessionId: { type: 'string', description: '要计算改动的快照 id；省略时用最新快照' },
      },
    },
    execute: async (args = {}) => {
      const { world, error } = toolWorld(args);
      if (error) return error;
      const sessions = service.sessions(world.id);
      const lines = [`世界：${world.name}（${world.path}）`, `快照会话：${sessions.length} 个`];
      for (const s of sessions.slice(0, 20)) {
        lines.push(`- ${s.id}  ${new Date(s.created_at_ms).toLocaleString('zh-CN')}  ${s.level_name || world.name} ${s.game_version}  文件 ${s.file_count}${s.label ? `  ${s.label}` : ''}`);
      }
      if (sessions.length > 20) lines.push(`… 还有 ${sessions.length - 20} 个`);
      if (!sessions.length) return `${lines.join('\n')}\n\n还没有快照。先拍快照再改方块，然后回来查看操作。`;
      const sessionId = args.sessionId || sessions[0].id;
      try {
        const view = service.operationsView(world.id, sessionId);
        lines.push('', `最新差异（${sessionId}）：${view.operations.length} 个操作，共 ${view.diff.changes} 块，改动 ${view.diff.changedChunks} 个区块`);
        for (const op of view.operations) {
          lines.push(`- [${op.id}] ${op.name}（${op.categoryLabel}，${op.blockCount} 块：放置 ${op.placed} / 移除 ${op.removed}）`);
        }
        lines.push('', '要回滚，先调用 tm_preview_rollback（传 operationIds），再用返回的 previewToken 调用 tm_rollback_operations 并 confirm:true。');
      } catch (err) {
        lines.push('', `计算差异失败：${err.message}`);
      }
      return lines.join('\n');
    },
  });

  ctx.tools.register({
    name: 'tm_preview_rollback',
    label: '时光机 · 预览回滚',
    description: '预览把选中的操作回滚到某个快照会写回哪些方块、有没有冲突，返回一次性 previewToken。不写盘。',
    sideEffect: 'read',
    parameters: {
      type: 'object',
      properties: {
        world: { type: 'string', description: '世界 id / 名字 / 存档路径；省略时用最近打开的世界' },
        sessionId: { type: 'string', description: '快照 id；省略时用最新快照' },
        operationIds: { type: 'array', items: { type: 'string' }, description: '要回滚的操作 id（来自 tm_list_sessions）；省略时表示全部操作' },
      },
    },
    execute: async (args = {}) => {
      const { world, error } = toolWorld(args);
      if (error) return error;
      const s = toolSession(world, args);
      if (s.error) return s.error;
      const ids = Array.isArray(args.operationIds) && args.operationIds.length
        ? args.operationIds
        : null;
      let selected = ids;
      if (!selected) {
        const view = service.operationsView(world.id, s.session.id);
        selected = view.operations.map((op) => op.id);
        if (!selected.length) return '当前存档和这个快照没有差异，没有可回滚的操作。';
      }
      const preview = service.preview(world.id, s.session.id, selected);
      const lines = [
        `预览：世界「${world.name}」← 快照 ${s.session.id}`,
        `操作：${preview.operations.map((op) => `${op.id} ${op.name}`).join('；')}`,
        `将写回 ${preview.writes} 块，冲突 ${preview.conflicts}，已完成 ${preview.alreadyDone}，影响 ${preview.affectedChunks} 个区块`,
        `回滚前会整档备份到：${preview.backupRoot}`,
        `previewToken：${preview.token}（10 分钟内有效，只能用一次）`,
      ];
      if (preview.samples.length) {
        lines.push('示例：');
        for (const x of preview.samples) lines.push(`- (${x.x},${x.y},${x.z}) ${x.from} → ${x.to}`);
      }
      if (preview.conflicts) lines.push('', `注意：有 ${preview.conflicts} 块在预览时已被改动（默认跳过，不强制覆盖）。`);
      lines.push('', '确认后调用 tm_rollback_operations，传 operationIds、previewToken 和 confirm:true。');
      return lines.join('\n');
    },
  });

  ctx.tools.register({
    name: 'tm_rollback_operations',
    label: '时光机 · 执行回滚',
    description: '执行回滚（写存档）。必须先用 tm_preview_rollback 拿到 previewToken，并显式传 confirm:true；写前会自动整档备份。',
    sideEffect: 'write_local',
    parameters: {
      type: 'object',
      properties: {
        world: { type: 'string', description: '世界 id / 名字 / 存档路径；省略时用最近打开的世界' },
        sessionId: { type: 'string', description: '快照 id；省略时用最新快照' },
        operationIds: { type: 'array', items: { type: 'string' }, description: '要回滚的操作 id（必须和预览时一致）' },
        previewToken: { type: 'string', description: 'tm_preview_rollback 返回的令牌' },
        confirm: { type: 'boolean', description: '必须显式为 true，表示用户已确认写盘' },
      },
      required: ['operationIds', 'previewToken', 'confirm'],
    },
    execute: async (args = {}) => {
      if (args.confirm !== true) {
        return '拒绝执行：这是写操作，需要用户确认。请先用 tm_preview_rollback 预览，再把 confirm 设为 true 重新调用。';
      }
      if (!args.previewToken) return '拒绝执行：缺少 previewToken，请先调用 tm_preview_rollback。';
      const { world, error } = toolWorld(args);
      if (error) return error;
      const s = toolSession(world, args);
      if (s.error) return s.error;
      try {
        const out = service.rollback(world.id, s.session.id, args.operationIds, {
          token: args.previewToken,
          confirm: true,
        });
        const r = out.result;
        return [
          r.ok ? '回滚完成。' : '回滚结束，但有错误。',
          `写回 ${r.blocksWritten} 块，跳过已完成 ${r.alreadyDone}，冲突 ${r.conflicts}，涉及 ${r.regionsTouched} 个区域文件`,
          `备份：${r.backup?.id ?? '（没有写入，未备份）'}`,
          ...(r.errors.length ? [`错误：${r.errors.join('；')}`] : []),
          `撤销入口：${out.undoAvailable ? '可用（页面上的「撤销上次回滚」，或调用 /api/timemachine/undo）' : '不可用'}`,
        ].join('\n');
      } catch (err) {
        return `回滚失败：${err.message}`;
      }
    },
  });
}
