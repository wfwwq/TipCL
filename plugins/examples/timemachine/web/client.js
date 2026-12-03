// 时光机插件页面：会话列表 → 操作（按类别着色）→ 勾选 → 预览 → 回滚 → 撤销。
//
// 页面只同源 fetch 自己的 /api/timemachine/*；没有第三方库、没有 CDN、没有远程字体。
// 宿主提示用 tipcl.ui.toast，失败时退回到页脚状态行（宿主没有 UI 后端时也能看见结果）。

const CATEGORY_COLORS = {
  0: '#8f8f9a',
  1: '#d9a441',
  2: '#5fb96f',
  3: '#e0555b',
  4: '#a0785a',
  5: '#a78bfa',
};

const CATEGORY_NAMES = {
  0: '其它', 1: '建筑', 2: '农业', 3: '红石', 4: '地形', 5: '装饰',
};

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = String(value);
    else if (key === 'dataset') Object.assign(node.dataset, value);
    else if (key === 'style') node.style.cssText = value;
    else if (key.startsWith('on') && typeof value === 'function') node.addEventListener(key.slice(2).toLowerCase(), value);
    else if (value === true) node.setAttribute(key, '');
    else node.setAttribute(key, String(value));
  }
  for (const child of children.flat()) {
    if (child === null || child === undefined || child === false) continue;
    node.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return node;
}

function formatTime(ms) {
  if (!ms) return '—';
  try {
    return new Date(ms).toLocaleString('zh-CN', { hour12: false });
  } catch {
    return new Date(ms).toISOString();
  }
}

function formatBytes(n) {
  if (!n) return '0 B';
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1024 / 1024).toFixed(2)} MB`;
}

class TimeMachineView {
  #result = null;

  constructor(root, tipcl, props) {
    this.root = root;
    this.tipcl = tipcl;
    this.props = props ?? {};
    this.alive = true;
    this.state = null;
    this.worldId = null;
    this.sessionId = null;
    this.ops = null;
    this.selected = new Set();
    this.preview = null;
    this.previewKey = '';
    this.busy = false;
    this.#result = null;
    this.#buildShell();
  }

  #buildShell() {
    this.statusEl = el('span', { class: 'tm-status-text', text: '正在载入…' });
    this.worldEl = el('div', { class: 'tm-world' });
    this.sessionListEl = el('div', { class: 'tm-session-list' });
    this.mainEl = el('div', { class: 'tm-main' });

    const snapshotBtn = el('button', { class: 'tm-btn tm-btn-primary', dataset: { act: 'snapshot' }, text: '新建快照' });
    const refreshBtn = el('button', { class: 'tm-btn', dataset: { act: 'refresh' }, text: '刷新' });
    this.snapshotBtn = snapshotBtn;
    this.refreshBtn = refreshBtn;

    this.root.replaceChildren(
      el('div', { class: 'tm-app' },
        el('header', { class: 'tm-head' },
          el('div', { class: 'tm-title' },
            el('span', { class: 'tm-logo', text: '◷' }),
            el('span', { text: '时光机' }),
            el('span', { class: 'tm-sub', text: '按操作回滚 · 写前备份 · 可撤销' }),
          ),
          this.worldEl,
          el('div', { class: 'tm-head-actions' }, snapshotBtn, refreshBtn),
        ),
        el('div', { class: 'tm-cols' },
          el('aside', { class: 'tm-side' },
            el('div', { class: 'tm-side-title', text: '快照会话' }),
            this.sessionListEl,
          ),
          this.mainEl,
        ),
        el('footer', { class: 'tm-foot' }, el('span', { class: 'tm-dot-live' }), this.statusEl),
      ),
    );

    this.root.addEventListener('click', (ev) => this.#onClick(ev));
    this.root.addEventListener('change', (ev) => this.#onChange(ev));
    this.root.addEventListener('keydown', (ev) => {
      if (ev.key === 'Enter' && ev.target?.dataset?.act) this.#onClick(ev);
    });
  }

  async start() {
    await this.refreshState();
  }

  dispose() {
    this.alive = false;
  }

  // ── API ──────────────────────────────────────────────────────────────

  async #api(method, suffix, body) {
    const res = await fetch(`/api/timemachine${suffix}`, {
      method,
      headers: body === undefined ? {} : { 'content-type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    let data = null;
    try { data = await res.json(); } catch { /* 非 JSON */ }
    if (!res.ok || data?.error) {
      const err = new Error(data?.error?.message ?? `${res.status} ${res.statusText}`);
      err.code = data?.error?.code ?? `http_${res.status}`;
      throw err;
    }
    return data;
  }

  async toast(text, kind = 'info') {
    this.#status(text, kind === 'error' ? 'error' : 'ok');
    try { await this.tipcl.ui.toast(text, kind); } catch { /* 没有 UI 后端：状态行已经显示了 */ }
  }

  #status(text, kind = '') {
    if (!this.alive) return;
    this.statusEl.textContent = text;
    this.statusEl.dataset.kind = kind;
  }

  #setBusy(busy, text) {
    this.busy = busy;
    if (text) this.#status(text);
    if (this.snapshotBtn) this.snapshotBtn.disabled = busy;
    if (this.refreshBtn) this.refreshBtn.disabled = busy;
    this.#renderMain();
    this.#renderWorld();
  }

  // ── 数据 ─────────────────────────────────────────────────────────────

  async refreshState() {
    this.#setBusy(true, '正在读取世界与快照…');
    try {
      const state = await this.#api('GET', '/state');
      if (!this.alive) return;
      this.state = state;
      const wanted = this.#wantedWorld(state);
      this.worldId = wanted?.id ?? null;
      const world = this.#world();
      const sessions = world?.sessions ?? [];
      if (this.sessionId && !sessions.some((s) => s.id === this.sessionId)) this.sessionId = null;
      if (!this.sessionId && sessions.length) this.sessionId = sessions[0].id;
      this.#renderWorld();
      this.#renderSessions();
      if (this.sessionId) await this.loadOperations();
      else {
        this.ops = null;
        this.#renderMain();
        this.#status(world ? '这个存档还没有快照，点「新建快照」开始。' : '还没有打开任何存档。');
      }
    } catch (err) {
      this.#status(`读取失败：${err.message}`, 'error');
    } finally {
      this.#setBusy(false);
    }
  }

  #wantedWorld(state) {
    const id = this.props.worldId || this.worldId;
    return state.worlds.find((w) => w.id === id) ?? state.worlds.find((w) => w.id === state.activeWorldId) ?? state.worlds[0] ?? null;
  }

  #world() {
    return this.state?.worlds?.find((w) => w.id === this.worldId) ?? null;
  }

  async loadOperations() {
    const world = this.#world();
    if (!world || !this.sessionId) return;
    this.#setBusy(true, '正在计算方块差异…');
    try {
      const data = await this.#api('POST', '/operations', { worldId: world.id, sessionId: this.sessionId });
      if (!this.alive) return;
      this.ops = data;
      this.selected.clear();
      this.preview = null;
      this.previewKey = '';
      this.#renderSessions();
      this.#renderMain();
      this.#status(`差异：${data.operations.length} 个操作，${data.diff.changes} 块，改动 ${data.diff.changedChunks} 个区块`);
    } catch (err) {
      this.#status(`计算差异失败：${err.message}`, 'error');
    } finally {
      this.#setBusy(false);
    }
  }

  // ── 渲染 ─────────────────────────────────────────────────────────────

  #renderWorld() {
    const world = this.#world();
    if (!world) {
      this.worldEl.replaceChildren(el('span', { class: 'tm-muted', text: '未打开存档' }));
      return;
    }
    const parts = [world.name];
    if (world.version) parts.push(world.version);
    if (!world.existing) parts.push('（目录已不在）');
    this.worldEl.replaceChildren(
      el('span', { class: 'tm-world-name', text: parts.join(' · ') }),
      el('span', { class: 'tm-world-path', text: world.path, title: world.path }),
    );
  }

  #renderSessions() {
    const world = this.#world();
    const sessions = world?.sessions ?? [];
    this.sessionListEl.replaceChildren();
    if (!sessions.length) {
      this.sessionListEl.append(el('div', { class: 'tm-empty-small', text: '还没有快照。' }));
      return;
    }
    for (const s of sessions) {
      const active = s.id === this.sessionId;
      this.sessionListEl.append(el('button', {
        class: `tm-session${active ? ' is-active' : ''}`,
        dataset: { session: s.id },
        onclick: () => this.#selectSession(s.id),
      },
        el('span', { class: 'tm-session-time', text: formatTime(s.created_at_ms) }),
        el('span', { class: 'tm-session-meta', text: `${s.game_version || '未知版本'} · ${s.file_count} 个文件 · ${formatBytes(s.size_bytes)}` }),
        el('span', { class: 'tm-session-label', text: s.label || s.level_name || s.world || s.id }),
        s.is_latest ? el('span', { class: 'tm-badge', text: '最新' }) : null,
      ));
    }
  }

  #renderMain() {
    this.mainEl.replaceChildren();
    const world = this.#world();
    if (!world) {
      this.mainEl.append(el('div', { class: 'tm-empty' },
        el('div', { class: 'tm-empty-title', text: '从存档管理里的世界行打开时光机' }),
        el('div', { class: 'tm-empty-text', text: '在世界行点「时光机（插件）」，插件会登记世界目录并在这里列出快照会话。' }),
        el('div', { class: 'tm-empty-text', text: `也可以直接调用 API：POST /api/timemachine/open  { "worldDir": "…" }` }),
      ));
      return;
    }
    if (!this.sessionId) {
      this.mainEl.append(el('div', { class: 'tm-empty' },
        el('div', { class: 'tm-empty-title', text: '这个存档还没有快照' }),
        el('div', { class: 'tm-empty-text', text: '先点右上角「新建快照」记录当前状态；之后游戏里改动方块，再回来查看操作并选择性回滚。' }),
      ));
      return;
    }
    if (!this.ops) {
      this.mainEl.append(el('div', { class: 'tm-empty', text: '正在计算差异…' }));
      return;
    }

    const session = this.ops.session;
    const ops = this.ops.operations;
    const selectedCount = this.selected.size;
    const selectedBlocks = ops.filter((op) => this.selected.has(op.id)).reduce((n, op) => n + op.blockCount, 0);

    const head = el('div', { class: 'tm-session-head' },
      el('div', { class: 'tm-session-title', text: session.label || formatTime(session.created_at_ms) }),
      el('div', { class: 'tm-session-sub', text: `快照 ${session.id} · ${session.game_version || '未知版本'} · 数据版本 ${session.data_version || '?'} · ${formatTime(session.created_at_ms)}` }),
      el('div', { class: 'tm-diff', text: `当前世界相对这个快照：${this.ops.diff.changes} 块变化，${ops.length} 个操作，${this.ops.diff.changedChunks} 个区块${this.ops.diff.hasLz4 ? '（含 LZ4 区块）' : ''}` }),
    );

    const opList = el('div', { class: 'tm-ops' });
    if (!ops.length) {
      opList.append(el('div', { class: 'tm-empty-small', text: '当前世界和这个快照没有方块差异。' }));
    }
    for (const op of ops) {
      const checked = this.selected.has(op.id);
      const color = CATEGORY_COLORS[op.category] ?? CATEGORY_COLORS[0];
      opList.append(el('label', { class: `tm-op${checked ? ' is-checked' : ''}` },
        el('input', { type: 'checkbox', dataset: { op: op.id }, checked }),
        el('span', { class: 'tm-op-dot', style: `background:${color}` }),
        el('span', { class: 'tm-op-main' },
          el('span', { class: 'tm-op-name', text: op.name }),
          el('span', { class: 'tm-op-meta', text: `${CATEGORY_NAMES[op.category] ?? op.categoryLabel} · 放置 ${op.placed} / 移除 ${op.removed}${op.topBlocks?.[0] ? ` · 最多 ${op.topBlocks[0].zh} ${op.topBlocks[0].count}` : ''}` }),
        ),
        el('span', { class: 'tm-op-count', text: `${op.blockCount} 块` }),
      ));
    }

    const selectAll = el('button', { class: 'tm-btn tm-btn-small', dataset: { act: 'select-all' }, text: '全选' });
    const clearSel = el('button', { class: 'tm-btn tm-btn-small', dataset: { act: 'clear' }, text: '清空' });
    const previewBtn = el('button', { class: 'tm-btn tm-btn-small', dataset: { act: 'preview' }, text: '预览回滚', disabled: selectedCount === 0 || this.busy });
    const rollbackBtn = el('button', { class: 'tm-btn tm-btn-danger', dataset: { act: 'rollback' }, text: `执行回滚${selectedCount ? `（${selectedBlocks} 块）` : ''}`, disabled: this.busy || !this.preview || this.previewKey !== [...this.selected].sort().join(',') });
    const undoBtn = el('button', { class: 'tm-btn', dataset: { act: 'undo' }, text: '撤销上次回滚', disabled: this.busy || !this.ops.undoAvailable });

    const toolbar = el('div', { class: 'tm-toolbar' },
      el('div', { class: 'tm-toolbar-left' }, selectAll, clearSel, el('span', { class: 'tm-selected', text: `已选 ${selectedCount} 个操作 / ${selectedBlocks} 块` })),
      el('div', { class: 'tm-toolbar-right' }, undoBtn, previewBtn, rollbackBtn),
    );

    const previewBox = this.preview ? this.#renderPreview(this.preview) : el('div', { class: 'tm-hint', text: '勾选操作 → 先预览（不写盘）→ 确认后再执行回滚。回滚前会自动整档备份，之后可以撤销。' });
    const resultBox = this.#result ? this.#renderResult(this.#result) : null;

    this.mainEl.append(head, opList, toolbar, previewBox, ...(resultBox ? [resultBox] : []));
  }

  #renderPreview(p) {
    const lines = [
      `将写回 ${p.writes} 块 · 冲突 ${p.conflicts} · 已完成 ${p.alreadyDone} · 影响 ${p.affectedChunks} 个区块`,
      `备份目录：${p.backupRoot}`,
    ];
    for (const s of p.samples.slice(0, 5)) lines.push(`(${s.x}, ${s.y}, ${s.z})  ${s.from} → ${s.to}`);
    if (p.conflicts) {
      lines.push(`注意：${p.conflicts} 块在预览时已被改动，回滚会默认跳过（不强制覆盖）。`);
      for (const c of p.conflictSamples.slice(0, 3)) lines.push(`冲突 (${c.x}, ${c.y}, ${c.z})  期望 ${c.expected}，当前 ${c.head}`);
    }
    return el('div', { class: 'tm-preview' },
      el('div', { class: 'tm-preview-title', text: `预览（令牌 ${p.token.slice(0, 8)}…，10 分钟内有效）` }),
      ...lines.map((t) => el('div', { class: 'tm-preview-line', text: t })),
    );
  }

  #renderResult(r) {
    return el('div', { class: `tm-result ${r.ok ? 'is-ok' : 'is-error'}` },
      el('div', { class: 'tm-result-title', text: r.ok ? '操作完成' : '操作结束（有错误）' }),
      ...r.lines.map((t) => el('div', { class: 'tm-result-line', text: t })),
    );
  }

  // ── 交互 ─────────────────────────────────────────────────────────────

  #selectSession(id) {
    if (this.busy || id === this.sessionId) return;
    this.sessionId = id;
    this.selected.clear();
    this.preview = null;
    this.previewKey = '';
    this.#result = null;
    this.#renderSessions();
    void this.loadOperations();
  }

  #onChange(ev) {
    const input = ev.target;
    if (input?.dataset?.op) {
      if (input.checked) this.selected.add(input.dataset.op);
      else this.selected.delete(input.dataset.op);
      this.preview = null;
      this.previewKey = '';
      this.#result = null;
      this.#renderMain();
    }
  }

  #onClick(ev) {
    const target = ev.target.closest?.('[data-act]') ?? ev.target.closest?.('[data-session]');
    if (!target) return;
    if (target.dataset.session) { this.#selectSession(target.dataset.session); return; }
    const act = target.dataset.act;
    if (act === 'snapshot') void this.snapshot();
    else if (act === 'refresh') void this.refreshState();
    else if (act === 'select-all') { for (const op of this.ops?.operations ?? []) this.selected.add(op.id); this.preview = null; this.previewKey = ''; this.#renderMain(); }
    else if (act === 'clear') { this.selected.clear(); this.preview = null; this.previewKey = ''; this.#renderMain(); }
    else if (act === 'preview') void this.doPreview();
    else if (act === 'rollback') void this.doRollback();
    else if (act === 'undo') void this.doUndo();
  }

  async snapshot() {
    const world = this.#world();
    if (!world || this.busy) return;
    this.#setBusy(true, '正在拍快照…');
    try {
      const out = await this.#api('POST', '/snapshot', { worldId: world.id, label: '' });
      if (!this.alive) return;
      this.sessionId = out.session.id;
      this.#result = null;
      await this.#reloadWorld();
      this.#status(`快照完成：${out.session.id}（${out.session.file_count} 个文件，${formatBytes(out.session.size_bytes)}）`);
      await this.loadOperations();
    } catch (err) {
      this.#status(`快照失败：${err.message}`, 'error');
    } finally {
      this.#setBusy(false);
    }
  }

  async #reloadWorld() {
    const state = await this.#api('GET', '/state');
    if (!this.alive) return;
    this.state = state;
    this.#renderWorld();
    this.#renderSessions();
  }

  async doPreview() {
    const world = this.#world();
    const ids = [...this.selected];
    if (!world || !ids.length || this.busy) return;
    this.#setBusy(true, '正在生成回滚预览…');
    try {
      const p = await this.#api('POST', '/preview', { worldId: world.id, sessionId: this.sessionId, operationIds: ids });
      if (!this.alive) return;
      this.preview = p;
      this.previewKey = ids.slice().sort().join(',');
      this.#result = null;
      this.#renderMain();
      this.#status(`预览：写回 ${p.writes} 块，冲突 ${p.conflicts}。确认无误后点「执行回滚」。`);
    } catch (err) {
      this.#status(`预览失败：${err.message}`, 'error');
    } finally {
      this.#setBusy(false);
    }
  }

  async doRollback() {
    const world = this.#world();
    const p = this.preview;
    if (!world || !p || this.busy) return;
    const ids = [...this.selected];
    if (this.previewKey !== ids.slice().sort().join(',')) {
      this.#status('勾选已经变了，请重新预览', 'error');
      return;
    }
    const ok = typeof window.confirm === 'function'
      ? window.confirm(`回滚 ${p.operations.length} 个操作，写回 ${p.writes} 块？\n\n写前会整档备份到：\n${p.backupRoot}`)
      : true;
    if (!ok) return;
    this.#setBusy(true, '正在回滚并备份存档…');
    try {
      const out = await this.#api('POST', '/rollback', {
        worldId: world.id,
        sessionId: this.sessionId,
        operationIds: ids,
        token: p.token,
        confirm: true,
      });
      if (!this.alive) return;
      const r = out.result;
      this.#result = {
        ok: r.ok,
        lines: [
          `写回 ${r.blocksWritten} 块，跳过已完成 ${r.alreadyDone}，冲突 ${r.conflicts}，涉及 ${r.regionsTouched} 个区域文件`,
          `备份：${r.backup?.id ?? '（没有写入，未备份）'}`,
          ...(r.errors?.length ? [`错误：${r.errors.join('；')}`] : []),
          out.undoAvailable ? '可以用「撤销上次回滚」恢复这次回滚前的整档状态。' : '',
        ].filter(Boolean),
      };
      this.preview = null;
      this.previewKey = '';
      this.selected.clear();
      await this.#reloadWorld();
      await this.loadOperations();
      await this.toast(r.ok ? `回滚完成：写回 ${r.blocksWritten} 块` : '回滚结束，但有错误', r.ok ? 'success' : 'error');
    } catch (err) {
      this.#status(`回滚失败：${err.message}`, 'error');
      this.#result = { ok: false, lines: [err.message] };
      this.#renderMain();
    } finally {
      this.#setBusy(false);
    }
  }

  async doUndo() {
    const world = this.#world();
    if (!world || this.busy) return;
    const ok = typeof window.confirm === 'function'
      ? window.confirm('撤销上次回滚？会用回滚前的整档备份覆盖回去（备份之后新建的文件不会被删除）。')
      : true;
    if (!ok) return;
    this.#setBusy(true, '正在撤销上次回滚…');
    try {
      const out = await this.#api('POST', '/undo', { worldId: world.id });
      if (!this.alive) return;
      this.#result = {
        ok: out.result.ok,
        lines: [`恢复 ${out.result.files} 个文件`, `备份：${out.result.backup ?? '—'}`, ...(out.result.errors ?? [])],
      };
      this.preview = null;
      this.previewKey = '';
      this.selected.clear();
      await this.#reloadWorld();
      await this.loadOperations();
      await this.toast('已撤销上次回滚', 'success');
    } catch (err) {
      this.#status(`撤销失败：${err.message}`, 'error');
      this.#result = { ok: false, lines: [err.message] };
      this.#renderMain();
    } finally {
      this.#setBusy(false);
    }
  }
}

const CSS = `
.tm-app{height:100%;display:flex;flex-direction:column;background:var(--tipcl-bg,#1b1b1f);color:var(--tipcl-fg,#ececf1);font:14px/1.5 var(--tipcl-font,system-ui,"Microsoft YaHei UI",sans-serif);}
.tm-head{display:flex;align-items:center;gap:16px;padding:14px 18px;border-bottom:1px solid var(--tipcl-border,#3a3a42);background:var(--tipcl-card,#26262c);}
.tm-title{display:flex;align-items:baseline;gap:8px;font-weight:650;font-size:16px;}
.tm-logo{color:var(--tipcl-accent,#4f8cff);font-size:18px;}
.tm-sub{font-size:12px;font-weight:400;color:var(--tipcl-muted,#9a9aa6);}
.tm-world{flex:1;min-width:0;display:flex;flex-direction:column;align-items:flex-end;}
.tm-world-name{font-size:13px;}
.tm-world-path{font-size:11px;color:var(--tipcl-muted,#9a9aa6);max-width:52vw;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;direction:rtl;text-align:left;}
.tm-head-actions{display:flex;gap:8px;}
.tm-cols{flex:1;min-height:0;display:flex;}
.tm-side{width:300px;flex:none;border-right:1px solid var(--tipcl-border,#3a3a42);display:flex;flex-direction:column;min-height:0;background:var(--tipcl-card,#26262c);}
.tm-side-title{padding:12px 14px 6px;font-size:12px;letter-spacing:.04em;color:var(--tipcl-muted,#9a9aa6);}
.tm-session-list{overflow:auto;padding:4px 8px 12px;display:flex;flex-direction:column;gap:4px;}
.tm-session{display:flex;flex-direction:column;gap:2px;text-align:left;background:transparent;border:1px solid transparent;border-radius:8px;padding:8px 10px;color:inherit;cursor:pointer;font:inherit;}
.tm-session:hover{background:rgba(255,255,255,.05);}
.tm-session.is-active{background:rgba(79,140,255,.16);border-color:rgba(79,140,255,.5);}
.tm-session-time{font-weight:600;font-size:13px;}
.tm-session-meta{font-size:11px;color:var(--tipcl-muted,#9a9aa6);}
.tm-session-label{font-size:11px;color:var(--tipcl-muted,#9a9aa6);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;}
.tm-badge{align-self:flex-start;margin-top:2px;font-size:10px;padding:0 6px;border-radius:999px;background:rgba(79,140,255,.2);color:var(--tipcl-accent,#4f8cff);}
.tm-main{flex:1;min-width:0;overflow:auto;padding:18px 20px 28px;display:flex;flex-direction:column;gap:14px;}
.tm-session-head{display:flex;flex-direction:column;gap:4px;}
.tm-session-title{font-size:17px;font-weight:650;}
.tm-session-sub{font-size:12px;color:var(--tipcl-muted,#9a9aa6);}
.tm-diff{font-size:12px;color:var(--tipcl-muted,#9a9aa6);}
.tm-ops{display:flex;flex-direction:column;gap:6px;}
.tm-op{display:flex;align-items:center;gap:10px;padding:10px 12px;border:1px solid var(--tipcl-border,#3a3a42);border-radius:9px;background:var(--tipcl-card,#26262c);cursor:pointer;}
.tm-op.is-checked{border-color:var(--tipcl-accent,#4f8cff);background:rgba(79,140,255,.08);}
.tm-op input{accent-color:var(--tipcl-accent,#4f8cff);}
.tm-op-dot{width:9px;height:9px;border-radius:50%;flex:none;}
.tm-op-main{flex:1;min-width:0;display:flex;flex-direction:column;}
.tm-op-name{font-weight:600;}
.tm-op-meta{font-size:11px;color:var(--tipcl-muted,#9a9aa6);}
.tm-op-count{font-variant-numeric:tabular-nums;font-size:12px;color:var(--tipcl-muted,#9a9aa6);}
.tm-toolbar{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;padding-top:4px;}
.tm-toolbar-left,.tm-toolbar-right{display:flex;align-items:center;gap:8px;}
.tm-selected{font-size:12px;color:var(--tipcl-muted,#9a9aa6);}
.tm-btn{font:inherit;font-size:13px;padding:6px 12px;border-radius:7px;border:1px solid var(--tipcl-border,#3a3a42);background:var(--tipcl-card,#26262c);color:inherit;cursor:pointer;}
.tm-btn:hover:not(:disabled){border-color:var(--tipcl-accent,#4f8cff);}
.tm-btn:disabled{opacity:.45;cursor:not-allowed;}
.tm-btn-primary{background:var(--tipcl-accent,#4f8cff);border-color:transparent;color:#fff;}
.tm-btn-danger{background:rgba(224,85,91,.14);border-color:rgba(224,85,91,.6);color:#ff9a9e;}
.tm-btn-small{padding:5px 10px;font-size:12px;}
.tm-hint{font-size:12px;color:var(--tipcl-muted,#9a9aa6);border:1px dashed var(--tipcl-border,#3a3a42);border-radius:8px;padding:10px 12px;}
.tm-preview{border:1px solid rgba(79,140,255,.45);background:rgba(79,140,255,.07);border-radius:9px;padding:10px 12px;display:flex;flex-direction:column;gap:3px;}
.tm-preview-title{font-weight:600;font-size:13px;}
.tm-preview-line{font-size:12px;color:var(--tipcl-muted,#c8c8d0);font-variant-numeric:tabular-nums;}
.tm-result{border-radius:9px;padding:10px 12px;display:flex;flex-direction:column;gap:3px;border:1px solid var(--tipcl-border,#3a3a42);}
.tm-result.is-ok{border-color:rgba(95,185,111,.55);background:rgba(95,185,111,.08);}
.tm-result.is-error{border-color:rgba(224,85,91,.55);background:rgba(224,85,91,.08);}
.tm-result-title{font-weight:600;font-size:13px;}
.tm-result-line{font-size:12px;color:var(--tipcl-muted,#c8c8d0);}
.tm-empty,.tm-empty-small{color:var(--tipcl-muted,#9a9aa6);font-size:12.5px;}
.tm-empty{display:flex;flex-direction:column;gap:8px;padding:24px;border:1px dashed var(--tipcl-border,#3a3a42);border-radius:10px;}
.tm-empty-title{font-size:15px;font-weight:600;color:var(--tipcl-fg,#ececf1);}
.tm-empty-text{line-height:1.6;}
.tm-empty-small{padding:10px 6px;}
.tm-foot{display:flex;align-items:center;gap:8px;padding:8px 18px;border-top:1px solid var(--tipcl-border,#3a3a42);background:var(--tipcl-card,#26262c);font-size:11.5px;color:var(--tipcl-muted,#9a9aa6);min-height:30px;}
.tm-dot-live{width:7px;height:7px;border-radius:50%;background:var(--tipcl-accent,#4f8cff);flex:none;}
.tm-status-text[data-kind="error"]{color:var(--tipcl-danger,#e5484d);}
.tm-status-text[data-kind="ok"]{color:#8fd39a;}
@media (max-width:860px){.tm-cols{flex-direction:column;}.tm-side{width:auto;border-right:0;border-bottom:1px solid var(--tipcl-border,#3a3a42);max-height:34vh;}.tm-world{display:none;}}
`;

export function apply(ui, tipcl) {
  ui.css(CSS);
  ui.view('main', (elRoot, props, api) => {
    const view = new TimeMachineView(elRoot, api ?? tipcl, props);
    void view.start();
    return () => view.dispose();
  });
}

export default { apply };
