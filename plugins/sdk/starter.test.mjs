import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { FakeTipcl, loadParams } from '../../windos/samples/host-tests/fake-tipcl.mjs';

const starter = fileURLToPath(new URL('../examples/hello-ui/', import.meta.url));

for (const avalonia of [true, false]) {
  test((avalonia ? 'Avalonia' : 'WPF') + ': toolbar greeting, reload and disposal', async t => {
    const home = await mkdtemp(join(tmpdir(), 'tipcl-hello-ui-'));
    const host = new FakeTipcl({ home, avalonia });
    t.after(async () => {
      await host.stop();
      await rm(home, { recursive: true, force: true });
    });
    host.handlers['ui.actions.register'] = () => null;
    host.handlers['ui.actions.unregister'] = () => null;
    await host.hello;
    const params = await loadParams(starter, { home });
    assert.deepEqual(params.manifest.permissions, ['ui']);
    const plugin = params.id;
    const slot = 'plugins.toolbar';

    // Load the same ID twice: the Node host must dispose the previous registration.
    for (let i = 0; i < 2; i++) {
      const report = await host.request('plugin.load', params);
      assert.equal(report.ok, true, report.error);
      assert.equal(host.callsOf('ui.actions.unregister').length, i);
      assert.equal(host.callsOf('ui.actions.register').length, i + 1);
      assert.deepEqual(host.callsOf('ui.actions.register')[i].params, {
        plugin, action: { id: 'greet', slot, label: '打招呼' },
      });
      const since = host.calls.length;
      if (avalonia) {
        host.notify('event', {
          topic: 'ui.action', plugins: [plugin],
          data: { type: 'ui.action', action: 'greet', slot, context: { slot } },
        });
      } else {
        host.notify('action.invoke', { plugin, id: 'greet', context: { slot } });
      }
      const call = await host.waitForCall('ui.toast', p => p.plugin === plugin, { since });
      assert.deepEqual(call.params, { plugin, text: '你好，TipCL！', kind: 'success' });
    }

    await host.request('plugin.unload', { id: plugin });
    assert.equal(host.callsOf('ui.actions.unregister', p => p.plugin === plugin && p.id === 'greet').length, 2);
    assert.equal(host.callsOf('ui.toast').length, 2);
  });
}
