import assert from 'node:assert/strict';
import { test } from 'node:test';

for (const [backend, modulePath] of [
  ['WPF', '../../src/TipCL/Resources/plugin-host/host-plugin.mjs'],
  ['Avalonia', '../../../src/TipCL.Core/Resources/plugin-host/host-plugin.mjs'],
]) {
  const { LoadedPlugin, createContext } = await import(modulePath);
  function fixture(granted = []) {
    const host = { home: '.', toolCalls: new Map(), rpc: { request: async () => null }, web: { closePlugin() {} }, log() {} };
    const plugin = new LoadedPlugin(host, { id: 'probe', dir: '.', pageToken: 'test', granted });
    return { host, plugin, ctx: createContext(plugin, plugin.scope) };
  }

  test(backend + ': unloading cancels active tools before async cleanup and rejects late calls', async () => {
    const { host, plugin, ctx } = fixture();
    const other = new AbortController();
    host.toolCalls.set('other', { plugin: {}, abort: other });
    let signal, cancelledAtCleanup, resume, calls = 0;
    const gate = new Promise(resolve => { resume = resolve; });
    ctx.tools.register({ name: 'work', execute(_, exec) {
      if (++calls > 1) return 'unexpected call';
      signal = exec.signal;
      return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason), { once: true }));
    } });
    ctx.effect(() => async () => { cancelledAtCleanup = signal.aborted; await gate; });
    const running = plugin.executeTool({ name: 'work', callId: 'active' });
    const unloading = plugin.unload();
    const late = plugin.executeTool({ name: 'work', callId: 'late' });
    resume();
    await unloading;
    const result = await running;
    assert.equal(cancelledAtCleanup, true);
    assert.equal(calls, 1);
    assert.equal(result.isError, true);
    assert.match(result.content[0].text, /cancelled: extension unloaded/);
    assert.equal((await late).isError, true);
    assert.equal(other.signal.aborted, false);
    assert.deepEqual([...host.toolCalls.keys()], ['other']);
  });

  test(backend + ': an invocation waiting for session history does not start after unloading', async () => {
    const { host, plugin, ctx } = fixture(['ai.sessions']);
    let resume, ran = false;
    host.mirror = { backfill: () => new Promise(resolve => { resume = resolve; }) };
    ctx.tools.register({ name: 'work', execute() { ran = true; return 'unexpected call'; } });
    const pending = plugin.executeTool({ name: 'work', callId: 'pending', chatId: 'local' });
    await plugin.unload();
    resume();
    const result = await pending;
    assert.equal(ran, false);
    assert.equal(result.isError, true);
    assert.match(result.content[0].text, /cancelled: extension unloaded/);
    assert.equal(host.toolCalls.size, 0);
  });
}
