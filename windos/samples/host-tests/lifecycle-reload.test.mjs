import assert from 'node:assert/strict';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { setTimeout as sleep } from 'node:timers/promises';
import { FakeTipcl, loadParams } from './fake-tipcl.mjs';

const ID = 'lifecycle-probe';
const ROUTE = '/api/' + ID;
const SOURCE = `
export function apply(ctx, config) {
  const generation = config.generation.get();
  ctx.events.on('fixture.' + generation, () => ctx.logger.info('event:' + generation));
  ctx.effect(() => {
    const id = setInterval(() => ctx.logger.info('timer:' + generation), 10);
    return () => clearInterval(id);
  }, 'fixture timer');
  ctx.connection.fetch.register({ path: '${ROUTE}', fetch: () => new Response(generation) });
  ctx.connection.fetch.register({ path: '${ROUTE}/stream', fetch: (req) => {
    req.signal.addEventListener('abort', () => ctx.logger.info('closed:' + generation), { once: true });
    return new Response(new ReadableStream({ start(c) { c.enqueue(new TextEncoder().encode(': opened\\n\\n')); } }),
      { headers: { 'content-type': 'text/event-stream' } });
  } });
  if (generation === 'old') ctx.effect(() => () => ctx.launcher.call('fixture.cleanup'), 'fixture cleanup');
}
`;

async function withHost(hostDir, run) {
  const home = await mkdtemp(join(tmpdir(), 'tipcl-lifecycle-'));
  await writeFile(join(home, 'tipcl-plugin.json'), JSON.stringify({
    id: ID, name: ID, version: '1.0.0', runtime: 'node', main: 'index.mjs', permissions: ['launcher'],
  }));
  await writeFile(join(home, 'index.mjs'), SOURCE);
  const t = new FakeTipcl({ home, hostDir });
  try {
    await t.hello;
    await run(t, (generation) => loadParams(home, { home, config: { generation } }));
  } finally {
    await t.stop();
    await rm(home, { recursive: true, force: true });
  }
}

for (const [platform, hostDir] of [
  ['WPF', undefined],
  ['Avalonia', fileURLToPath(new URL('../../../src/TipCL.Core/Resources/plugin-host/', import.meta.url))],
]) {
  test(platform + ': disable closes active routes and page events before cleanup; re-enable leaves only current effects', async () => {
    await withHost(hostDir, async (t, params) => {
      const gate = Promise.withResolvers();
      const launcherCall = t.handlers['launcher.call'];
      t.handlers['launcher.call'] = (p) => p.method === 'fixture.cleanup' ? gate.promise : launcherCall(p);
      const logs = (word) => (p) => p.plugin === ID && p.text === word;
      const old = await params('old');
      const fresh = await params('new');
      assert.equal((await t.request('plugin.load', old)).ok, true);
      await t.waitForCall('log', logs('timer:old'));
      assert.equal((await t.http(ROUTE)).text, 'old');
      const stream = await t.sse(ROUTE + '/stream');
      const eventsUrl = '/__tipcl/events?k=' + old.pageToken + '&topics=fixture.old';
      const page = await t.sse(eventsUrl);
      assert.equal(stream.status, 200);
      assert.equal(page.status, 200);
      const stopping = t.request('plugin.unload', { id: ID });
      try {
        await t.waitForCall('launcher.call', (p) => p.method === 'fixture.cleanup');
        assert.equal((await t.http(ROUTE)).status, 404);
        assert.equal((await t.http('/__tipcl/view/' + ID + '/main?k=' + old.pageToken)).status, 403);
        const reopening = await t.sse(eventsUrl);
        reopening.close();
        assert.equal(reopening.status, 403);
        await t.waitForCall('log', logs('closed:old'));
        await stream.until(() => false, 500);
        await page.until(() => false, 500);
        assert.ok(stream.ended && page.ended);
      } finally {
        stream.close();
        page.close();
        gate.resolve();
        await stopping;
      }
      assert.equal((await t.http(ROUTE)).status, 404);
      const since = t.calls.length;
      await Promise.all([t.request('plugin.load', old), t.request('plugin.unload', { id: ID }), t.request('plugin.load', fresh)]);
      assert.equal((await t.http(ROUTE)).text, 'new');
      t.notify('event', { plugin: ID, topic: 'fixture.old' });
      t.notify('event', { plugin: ID, topic: 'fixture.new' });
      await t.waitForCall('log', logs('event:new'), { since });
      await t.waitForCall('log', logs('timer:new'), { since });
      const current = t.calls.length;
      await sleep(40);
      assert.equal(t.calls.slice(current).filter((c) => c.method === 'log' && logs('timer:old')(c.params)).length, 0);
      assert.equal(t.callsOf('log', logs('event:old')).length, 0);
      const newStream = await t.sse(ROUTE + '/stream');
      try {
        assert.equal((await t.request('plugin.load', await params('replacement'))).ok, true);
        assert.equal((await t.http(ROUTE)).text, 'replacement');
        await newStream.until(() => false, 500);
        assert.ok(newStream.ended);
      } finally {
        newStream.close();
      }
    });
  });

  test(platform + ': failed subscriptions of an unloaded generation are not retried after re-enable', async () => {
    await withHost(hostDir, async (t, params) => {
      const batch = Promise.withResolvers();
      const subscribe = t.handlers['events.subscribe'];
      t.handlers['events.subscribe'] = (p) =>
        p.topics.length > 1 && p.topics.includes('fixture.waiting') ? batch.promise : subscribe(p);
      try {
        assert.equal((await t.request('plugin.load', await params('waiting'))).ok, true);
        await t.waitForCall('events.subscribe', (p) => p.topics.includes('fixture.waiting'));
        // Match the launcher's disable path, which clears the plugin's own effective subscriptions.
        delete t.subscriptions[ID];
        await t.request('plugin.unload', { id: ID });
        assert.equal((await t.request('plugin.load', await params('new'))).ok, true);
        const since = t.calls.length;
        batch.reject(new Error('subscription batch refused'));
        await t.request('host.ping');
        await sleep(40);
        assert.equal(t.calls.slice(since).filter((c) => c.method === 'events.subscribe' && c.params.topics.includes('fixture.waiting')).length, 0);
        assert.deepEqual([...t.subscriptions[ID]].sort(), ['fixture.new', 'theme.changed']);
      } finally {
        batch.resolve();
      }
    });
  });
}
