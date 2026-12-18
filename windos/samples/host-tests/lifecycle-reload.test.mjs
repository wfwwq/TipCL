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


const SETTINGS_SOURCE = `
export async function apply(ctx) {
  function render(title) {
    return ctx.settings.section({
      id: 'general', title,
      fields: [{ type: 'button', key: 'apply', label: 'Apply', onClick: () => ctx.logger.info('clicked:' + title) }],
    });
  }
  const old = await render('original');
  let current;
  ctx.connection.fetch.register({
    path: '${ROUTE}/settings',
    fetch: async (req) => {
      switch (new URL(req.url).searchParams.get('action')) {
        case 'replace': current = await render('replacement'); break;
        case 'release-old': await old(); break;
        case 'release-current': await current(); break;
        case 'fail': {
          const rejected = render('reject');
          try { await rejected; } catch { await rejected.dispose(); return new Response('rejected'); }
          break;
        }
      }
      return new Response('ok');
    },
  });
}
`;

function settingsPeer(t) {
  const sections = new Map();
  t.handlers['settings.register'] = ({ kind, spec }) => {
    assert.equal(kind, 'settingsSection');
    if (spec.title === 'reject') throw new Error('schema rejected');
    sections.set(spec.id, spec.title);
    return {};
  };
  t.handlers['settings.unregister'] = ({ kind, id }) => {
    assert.equal(kind, 'settingsSection');
    sections.delete(id);
  };
  return sections;
}

async function withHost(hostDir, run, source = SOURCE) {
  const home = await mkdtemp(join(tmpdir(), 'tipcl-lifecycle-'));
  await writeFile(join(home, 'tipcl-plugin.json'), JSON.stringify({
    id: ID, name: ID, version: '1.0.0', runtime: 'node', main: 'index.mjs', permissions: ['launcher'],
  }));
  await writeFile(join(home, 'index.mjs'), source);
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

  test(platform + ': older settings handles cannot remove a replacement form or receive its button click', async () => {
    await withHost(hostDir, async (t, params) => {
      const sections = settingsPeer(t);
      assert.equal((await t.request('plugin.load', await params('settings'))).ok, true);
      assert.equal(sections.get('general'), 'original');
      const action = (name) => t.http(ROUTE + '/settings?action=' + name);
      assert.equal((await action('replace')).status, 200);
      assert.equal(sections.get('general'), 'replacement');

      const button = { key: 'apply', section: 'general' };
      if (platform === 'WPF') t.notify('plugin.settingsButton', { ...button, id: ID });
      else t.notify('event', { plugin: ID, topic: 'settings.button', data: button });
      await t.waitForCall('log', (p) => p.text === 'clicked:replacement' && p.plugin === ID);
      const originalClicks = t.callsOf('log', (p) => p.text === 'clicked:original' && p.plugin === ID).length;

      assert.equal((await action('release-old')).status, 200);
      assert.equal(sections.get('general'), 'replacement');
      assert.equal(originalClicks, 0);
      assert.equal((await action('release-current')).status, 200);
      assert.equal(sections.has('general'), false);
    }, SETTINGS_SOURCE);
  });

  test(platform + ': disposing a refused form does not withdraw the active one', async () => {
    await withHost(hostDir, async (t, params) => {
      const sections = settingsPeer(t);
      const load = await params('settings');
      assert.equal((await t.request('plugin.load', load)).ok, true);
      assert.equal((await t.http(ROUTE + '/settings?action=fail')).text, 'rejected');
      assert.equal(sections.get('general'), 'original');
      assert.equal((await t.request('plugin.unload', { id: ID })).ok, true);
      assert.equal(sections.has('general'), false);
      assert.equal((await t.request('plugin.load', load)).ok, true);
      assert.equal(sections.get('general'), 'original');
    }, SETTINGS_SOURCE);
  });
}
