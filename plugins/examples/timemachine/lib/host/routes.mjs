// 插件页面 / 外部调用共用的 JSON API（ctx.connection.fetch.register）。
//
// 页面不需要任何宿主 RPC：同一份 API 也是验收脚本和（将来的）启动器内嵌页面能直接调的。
// 写操作只有一条路：/preview 拿令牌 → /rollback 带 confirm:true + 令牌。

import { ServiceError } from './service.mjs';

const BASE = '/api/timemachine';

function json(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' },
  });
}

function failure(err) {
  const status = err instanceof ServiceError ? err.status : 500;
  const code = err instanceof ServiceError ? err.code : 'internal_error';
  if (!(err instanceof ServiceError)) console.error('[timemachine] api failed', err);
  return json({ error: { code, message: String(err?.message ?? err) } }, status);
}

async function body(req) {
  try {
    return await req.json();
  } catch {
    throw new ServiceError(400, 'bad_json', '请求体必须是 JSON');
  }
}

/**
 * @param {import('../../index.mjs').Ctx} ctx
 * @param {import('./service.mjs').TimeMachineService} service
 */
export function registerRoutes(ctx, service) {
  const routes = [
    ['/state', 'GET', async () => service.state()],

    ['/open', 'POST', async (req) => {
      const b = await body(req);
      const world = service.openWorld(b);
      return { world, sessions: service.sessions(world.id), state: service.state() };
    }],

    ['/snapshot', 'POST', async (req) => {
      const b = await body(req);
      const world = service.findWorld(b.worldId);
      if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${b.worldId ?? '(空)'}`);
      const out = service.takeSnapshot(world.id, { label: b.label });
      return { world: { ...world, sessions: out.sessions }, ...out };
    }],

    ['/operations', 'POST', async (req) => {
      const b = await body(req);
      const world = service.findWorld(b.worldId);
      if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${b.worldId ?? '(空)'}`);
      const sessionId = b.sessionId || service.sessions(world.id)[0]?.id;
      if (!sessionId) throw new ServiceError(404, 'session_not_found', '这个世界还没有快照，先新建一个快照');
      return service.operationsView(world.id, sessionId);
    }],

    ['/preview', 'POST', async (req) => {
      const b = await body(req);
      const world = service.findWorld(b.worldId);
      if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${b.worldId ?? '(空)'}`);
      const sessionId = b.sessionId || service.sessions(world.id)[0]?.id;
      if (!sessionId) throw new ServiceError(404, 'session_not_found', '这个世界还没有快照');
      return service.preview(world.id, sessionId, b.operationIds);
    }],

    ['/rollback', 'POST', async (req) => {
      const b = await body(req);
      const world = service.findWorld(b.worldId);
      if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${b.worldId ?? '(空)'}`);
      return service.rollback(world.id, b.sessionId, b.operationIds, {
        token: b.token ?? b.previewToken,
        confirm: b.confirm === true,
      });
    }],

    ['/undo', 'POST', async (req) => {
      const b = await body(req);
      const world = service.findWorld(b.worldId);
      if (!world) throw new ServiceError(404, 'world_not_found', `没有登记过这个世界：${b.worldId ?? '(空)'}`);
      return service.undo(world.id);
    }],
  ];

  for (const [suffix, method, handler] of routes) {
    ctx.connection.fetch.register({
      path: `${BASE}${suffix}`,
      methods: [method],
      async fetch(req) {
        try {
          return json(await handler(req));
        } catch (err) {
          return failure(err);
        }
      },
    });
  }
}

export { BASE };
