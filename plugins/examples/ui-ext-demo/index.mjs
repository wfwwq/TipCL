// 界面扩展演示插件（PLUGIN-UI-EXT，2026-12-05）。文档：docs/plugins/插件界面扩展API.md
//
// 同时用到三项能力：
//   1. 按钮挂载点：运行时注册（launch.actions + titlebar）、update 改角标、layout 专用按钮、manifest 静态按钮；
//   2. 设置页「插件设置」分区：ctx.settings.section()，值由宿主持久化，onChange 实时生效；
//   3. 独立设置界面：ctx.settings.page()，插件卡片 ⋯ → 插件设置 打开（插件停用后该项自动隐藏）。

const DEFAULTS = { greeting: '你好', mode: 'toast', times: 1, showBadge: true, icon: '★', debug: false };

export async function apply(ctx) {
  let count = 0;
  let settings = { ...DEFAULTS };

  const debug = (msg) => {
    if (settings.debug) ctx.logger.info(`[debug] ${msg}`);
  };

  async function say(where) {
    const text = `${settings.greeting}（来自 ${where}）`;
    for (let i = 0; i < Math.max(1, Number(settings.times) || 1); i++) {
      if (settings.mode === 'log') ctx.logger.info(text);
      else await ctx.ui.toast(text, 'info');
    }
  }

  // 一个按钮只挂一个位置：计数按钮在启动页和标题栏各注册一个，角标一起更新
  const COUNTERS = [
    { id: 'counter-launch', slot: 'launch.actions' },
    { id: 'counter-title', slot: 'titlebar' },
  ];

  async function refreshBadge() {
    const patch = {
      icon: settings.icon || '★',
      badge: settings.showBadge && count > 0 ? String(count) : '',
      label: `点了 ${count} 次`,
    };
    for (const c of COUNTERS) await ctx.ui.actions.update(c.id, patch);
  }

  // ── 2 / 3：设置（先注册，按钮回调里要读值） ──
  ctx.settings.section({
    id: 'general',
    title: '界面扩展演示',
    description: '改动会立即保存，并通过 onChange 通知插件',
    order: 100,
    fields: [
      { key: 'greeting', type: 'text', label: '问候语', default: DEFAULTS.greeting, maxLength: 40 },
      {
        key: 'mode',
        type: 'select',
        label: '点击后',
        default: DEFAULTS.mode,
        options: [
          { value: 'toast', label: '弹提示' },
          { value: 'log', label: '只写日志' },
        ],
      },
      { key: 'times', type: 'slider', label: '重复次数', min: 1, max: 5, step: 1, default: DEFAULTS.times },
      { key: 'showBadge', type: 'switch', label: '按钮显示计数角标', default: DEFAULTS.showBadge },
      { key: 'token', type: 'password', label: '示例令牌', description: '存进系统凭据库，界面不回显' },
      {
        key: 'reset',
        type: 'button',
        label: '计数',
        buttonText: '清零',
        onClick: async () => {
          count = 0;
          await refreshBadge();
          await ctx.ui.toast('计数已清零', 'success');
        },
      },
    ],
  });

  ctx.settings.page({
    title: '界面扩展演示 · 设置',
    description: '这一页由启动器原生渲染（不是网页）',
    width: 520,
    height: 420,
    sections: [
      { title: '外观', fields: [{ key: 'icon', type: 'text', label: '计数按钮图标', default: DEFAULTS.icon, maxLength: 2 }] },
      { title: '高级', fields: [{ key: 'debug', type: 'switch', label: '调试日志', default: DEFAULTS.debug }] },
    ],
  });

  settings = { ...DEFAULTS, ...(await ctx.settings.get()) };
  ctx.settings.onChange(async (e) => {
    settings = { ...DEFAULTS, ...e.values };
    debug(`设置变化（${e.source}）：${Object.keys(e.changes).join(', ')}`);
    if ('icon' in e.changes || 'showBadge' in e.changes) await refreshBadge();
  });

  // ── 1：按钮挂载点 ──
  for (const c of COUNTERS) {
    ctx.ui.actions.register({
      id: c.id,
      slot: c.slot,
      label: '点我',
      icon: settings.icon,
      tooltip: '演示：点击计数，角标随之更新',
      order: 50,
      onClick: async (context) => {
        count++;
        debug(`${c.id} @ ${context.slot} instance=${context.instance ?? ''}`);
        await refreshBadge();
        await say(context.slot);
      },
    });
  }

  // 每个挂载点各放一个，方便肉眼核对位置；context 里带该位置的上下文
  const spots = ['library.toolbar', 'instance.toolbar', 'plugins.toolbar', 'settings.toolbar', 'saves.toolbar', 'saves.world.row', 'menu.library.card', 'menu.plugins.card'];
  for (const slot of spots) {
    ctx.ui.button({ id: `here-${slot}`, slot, label: '演示', icon: '✦', tooltip: `挂在 ${slot}`, order: 300 }, async (context) => {
      const extra = Object.entries(context).filter(([k]) => k !== 'slot').map(([k, v]) => `${k}=${v}`).join(' ');
      await ctx.ui.toast(`${slot}${extra ? '：' + extra : ''}`, 'info');
    });
  }

  // 只出现在布局编辑器「添加 → 插件按钮」里
  ctx.ui.button({ id: 'layout-only', slot: 'layout', label: '布局按钮', icon: '◆', tooltip: '拖进自定义布局后才会出现' }, (context) =>
    say(`布局 ${context.page ?? ''}`),
  );

  // manifest 里的静态按钮走 ui.action
  ctx.ui.onAction(async (e) => {
    if (e.action === 'static-hello') await say('静态按钮');
  });

  ctx.logger.info('界面扩展演示已启用');
}
