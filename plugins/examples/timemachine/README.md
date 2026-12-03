# 时光机插件（Node，无第三方依赖）

`plugins/examples/timemachine/` 是一个完整的 TipCL Node 插件：启动器世界行的「时光机（插件）」按钮、
自己的页面、快照会话、方块级 diff、按操作选择性回滚、写前整档备份、撤销、三个 AI 工具。
存档读写与算法在 `lib/`（上一版纯逻辑引擎），宿主接线在 `index.mjs` + `lib/host/`，页面在 `web/`。

```
tipcl-plugin.json       清单：动作槽、页面、权限（ui / launcher / ai.tools / tasks / worlds）
index.mjs               apply(ctx)：动作点击、game.exited / app.ready、任务进度、三个 AI 工具
lib/                    纯逻辑层：NBT / region / LZ4 / 区块 / 快照 / diff / 命名 / 回滚 / 改方块
lib/host/service.mjs    世界登记、快照会话、diff 缓存、预览令牌、回滚、撤销、中断记录
lib/host/routes.mjs     /api/timemachine/*（ctx.connection.fetch.register）
web/client.js           页面视图（vanilla JS，无 CDN/远程资源）
e2e/run.mjs             真宿主端到端验收（见下）
```

## 宿主能力

| 能力 | 用法 |
|---|---|
| 世界行入口 | manifest `contributes.actions`（id `open`，slot `saves.world.row`）+ `ctx.ui.onAction` |
| 页面 | `ctx.ui.page({id:'main', view:'main'})`，`ui.openPage` 失败时退回 `ui.openExternal(viewUrl)` |
| 长任务进度 | `ctx.tasks.start/progress/finish`：快照按文件、回滚按区域文件报进度 |
| 存档发现 | `worlds.list({instance, version})`：`game.exited` 时找刚退出的世界，不再猜版本隔离目录 |
| 启动对账 | `app.ready`：清掉上次没写完的回滚记录（`<data>/inflight.json`） |
| AI 工具 | `tm_list_sessions` / `tm_preview_rollback` / `tm_rollback_operations` |

写操作只有一条路：先 `tm_preview_rollback`（或页面「预览回滚」）拿一次性令牌，再带
`confirm:true` 执行；令牌 10 分钟过期、只能用一个，且预览后存档被改过会拒绝。写前用
`backupWorld` 整档备份，`undoLastRollback` 撤销。

## 页面 / JSON API

页面只同源调用自己的接口；接口也可以被脚本/AI 直接调用：

| 方法 | 路径 | 作用 |
|---|---|---|
| GET | `/api/timemachine/state` | 已登记世界、快照会话、undo 可用性、宿主能力探测 |
| POST | `/api/timemachine/open` | `{worldDir, instance?, version?, world?}` 登记世界 |
| POST | `/api/timemachine/snapshot` | `{worldId, label?}` 拍快照 |
| POST | `/api/timemachine/operations` | `{worldId, sessionId}` → 操作列表 + diff 统计 |
| POST | `/api/timemachine/preview` | `{worldId, sessionId, operationIds}` → 写回计划 + 一次性 token |
| POST | `/api/timemachine/rollback` | 同上 + `token` + `confirm:true` |
| POST | `/api/timemachine/undo` | `{worldId}` 撤销上次回滚 |

## 验收

```bash
cd plugins/examples/timemachine
node --test                 # 纯逻辑层单测（真实 LZ4 存档用例找不到会 skip）
node e2e/run.mjs            # 真 Node 宿主 + 真插件 + 真实 26.3 LZ4 存档副本
TM_E2E_KEEP=1 node e2e/run.mjs    # 保留临时目录（存档副本、备份、日志）
TM_E2E_SERVE=1 node e2e/run.mjs   # 跑完后保持宿主运行并打印页面 URL
```

`e2e/run.mjs` 会启动 `src/TipCL.Core/Resources/plugin-host/host.mjs`（私有 `TIPCL_HOME`），
加载本插件，按协议代答 C# 宿主侧，然后在 `tm3` 存档副本上走：

动作点击 → 页面 URL → 快照 → 建房 100 块 + 收 24 株小麦 → diff 聚成
`建造 · 橡木木板为主 · 100 块` / `农田 · 小麦 · 24 块` → 预览 → 拒绝无 `confirm` 的回滚 →
只回滚建造（房子没了、农田保持收割、原建筑不动）→ 撤销（房子回来）→ 三个 AI 工具 →
`game.exited` 自动快照 → `app.ready` 清理中断记录。

真实 LZ4 存档默认 `~/.capy/work/tm-lz4/saves/tm3`，用 `TM_LZ4_SAVE` 覆盖；原档只读，脚本只动副本。
`node --test` 的真实存档默认是 `~/.capy/work/tm-inst2/saves/tm2`（另有 LZ4 的 tm3 用例）。

## 数据布局

```
<ctx.paths.data>/worlds.json                    世界登记（id / 路径 / 实例 / 最近打开）
<ctx.paths.data>/snapshots/<worldId>/objects/…  内容寻址快照块
<ctx.paths.data>/snapshots/<worldId>/sessions/… 快照清单
<ctx.paths.data>/backups/<worldId>/backup-*/    回滚前整档备份（跳过 session.lock）
<ctx.paths.data>/backups/<worldId>/undo.json    最近一次回滚指针
<ctx.paths.data>/inflight.json                  回滚进行中标记（app.ready 对账用）
```

快照只收 `level.dat` + 各维度 `region/*.mca`（含 `.mcc`）；`data/`、`players/`、`tipcl/` 不进快照。

## 格式校准（真实 26.3 存档）

- `DataVersion = 5023`，`level.dat` 为 gzip NBT，根下只有 `Data`，`Data.Version.Name = "26.3"`。
- 主世界在 `dimensions/minecraft/overworld/region/`，section Y 覆盖 -4..19（-64..319，24 个）。
- `sections[].block_states.palette` 两种写法混用：字符串（`"minecraft:oak_planks"`）和 26.x 复合
  （`{"": "minecraft:bedrock"}` / `{"id":"minecraft:wheat","properties":{...}}`）；解码器两种都认，
  编码器按 section 保留原写法。
- `data` 是 long 数组，位宽 `max(4, ceil(log2(palette 项数)))`，每个 long 内不跨值。
- `block_entities` 在区块根下（绝对坐标）；`isLightOn` 回滚后置 0 让游戏重算光照。
- **LZ4（压缩类型 4）**：Minecraft 用的是 lz4-java 的 `LZ4Block` 块流，不是通用 LZ4 帧：
  每块 21 字节头（`"LZ4Block"` + token 0x10 原始 / 0x20 LZ4 + int32 压缩长度 + int32 原始长度 +
  XXHash32 校验低 28 位），最后跟一个零长度块。`lib/lz4.mjs` 按这个格式解压；tm3 的 900 个区块全部可读。
- 回滚写回时区域文件重排扇区并原子替换；原来 LZ4 的区块按参考实现改写为 zlib（类型 2），
  避免我们还没有 LZ4 压缩器的问题。

## 已知宿主缺口（不假装已实现）

- Node 宿主的 `tools.register` 目前只转发 name/description/parameters/timeoutMs/label，
  **丢掉 `sideEffect`/`affectedPaths`**；C# 侧会把未声明副作用的插件工具按写操作处理，
  所以三个工具都会走“每次确认”（保守但可用）。插件仍然在工具对象里声明
  `sideEffect: 'read' | 'write_local'`，宿主补上转发后立即生效。
- 主线 `PluginUiBackend.OpenPage` 按 id 先命中 manifest 静态页（没有 `url`），
  `Dispatch` 返回 null → `unsupported`。插件因此在 `ui.openPage` 失败时退回
  `ui.openExternal(ctx.ui.viewUrl('main'))`；Linux 本来就是浏览器承载插件页，这条路等价可用。
  manifest 与运行时 `ui.page` 都声明同一个页面，是为了同时满足“静态贡献可列出”和“运行时有 URL”；
  如果宿主把两份都列出来，需要按 `plugin:id` 去重。
- 回滚是同步写盘，用户点任务取消不会中断当前区域文件写入；宿主会把任务标成失败，
  插件在本次写入结束后收尾。没有做“可中断”的假进度条。

## 与 C# 参考实现的关系

行为对齐 `src/TipCL.Core/Launcher/Rollback/`：diff 只比较两边都有的区块、Head 不是
`minecraft:full` 时跳过、聚类参数（间隙 2 / 拆分类别 30 块或 15% / 碎片 8 块 / 合并半径 6）、
命名模板、回滚前整档备份、`isLightOn = 0`。差别在存储细节：备份是目录拷贝而不是 zip，
快照清单多了 `level_name` / `created_at_ms` 两个字段（C# 读清单时会忽略）。
