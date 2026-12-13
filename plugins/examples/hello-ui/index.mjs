// @ts-check
/** @param {import('../../../src/TipCL.Core/Resources/plugin-host/tipcl-plugin').PluginContext} ctx */
export async function apply(ctx) {
  await ctx.ui.button(
    { id: 'greet', slot: 'plugins.toolbar', label: '打招呼' },
    () => ctx.ui.toast('你好，TipCL！', 'success'),
  );
}
