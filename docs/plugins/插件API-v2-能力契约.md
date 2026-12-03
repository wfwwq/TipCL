# 插件宿主 API v2：让插件能完整实现一套「时光机」

> 目标（用户定的验收标准）：**只靠插件系统提供的能力**，就能把启动器里的「时光机」整套做出来 ——
> 入口、界面、快照、diff、按操作选择性回滚、撤销、AI 工具、进度反馈，一样不缺。
> 本文是外部契约：C# 宿主、Node 宿主、界面三部分按本文对接；实现见 `src/TipCL.Core/Plugins/`
> 与 `src/TipCL.App/Common/Plugins/`，逐条测试见 `tests/TipCL.Tests/Core/PluginHostApiV2Tests.cs`。

## 0. 现状盘点：哪些已经够用

| 时光机需要 | 现有能力 | 结论 |
|---|---|---|
| 被启动器调起（世界行入口） | 只有 `ui.page`（浏览器） | **缺**：没有「往某个页面/行里加个按钮」的扩展点 |
<<<<<<< HEAD
| 自己的界面 | `ui.register` 注册页面 + `ctx.ui.viewUrl()` 拿宿主本地 URL + `ui.openPage` 在浏览器打开、`ui.toast/confirm/prompt` | 够用（Linux 没有内嵌 WebView，页面在浏览器里跑；页面带一次性 token） |
| 知道存档目录在哪 | `launcher.call('get_instance')` 只给实例元数据 | **缺**：世界目录/是否被占用要插件自己猜 |
=======
| 自己的界面 | `ui.page` 开浏览器、`ui.toast/confirm/prompt` | 够用（Linux 没有内嵌 WebView，页面在浏览器里跑） |
| 知道存档目录在哪 | `launcher.call('get_instance')` 只给实例元数据 | **已补**（v2）：`worlds.*` |
>>>>>>> tm/api-v2-tasks-worlds
| 读写存档文件 | Node 插件有本机文件权限 | 够用 |
| 会话结束后自动快照 | `events.subscribe('game.exited')`、`game.exit` 钩子 | 够用 |
| 长任务（备份/回滚几十万方块） | 只有 `ui.toast` | **已补**（v2）：`tasks.*` |
| AI 工具 | `tools.register` + 预置 schema | 够用 |
| 持久化自己的会话索引 | `ctx.paths.data`（plugin-data/<id>） | 够用 |
| 应用启动时做清理/对账 | 无 | **已补**（v2）：`app.ready` |

## 1. 新增能力（v2）

四条，全部按「没有它就实现不了时光机」倒推出来：

1. `ui.action` —— 动作槽：往界面里已有的位置（世界行）加一个按钮。
2. `tasks.*` —— 长任务：标题、进度、取消，显示在启动器自己的任务列表里。
3. `worlds.*` —— 世界发现：路径、锁状态、是否在跑，跨「版本隔离 / 26.x dimensions 布局」都算对。
4. `app.ready` 事件 —— 启动器 UI 起来之后广播一次。

### 1.1 ui.action（权限 `ui`）

**声明**（manifest 静态）：

```jsonc
{
  "contributes": {
    "actions": [
      { "id": "open", "slot": "saves.world.row", "label": "时光机", "icon": "Clock" }
    ]
  }
}
```

**运行时注册**（等价写法，便于动态生成）：

| 方法 | 入参 | 返回 | 错误 |
|---|---|---|---|
| `ui.actions.register` | `{action: {id, slot, label?, icon?, order?}}` | `null` | 缺 `action` / `action.id` / `action.slot` → `invalid_args`；slot 不认识 → `invalid_args`；本插件里 id 重复（manifest 已声明也算）→ `conflict`；没 `ui` 权限 → `permission_denied` |
| `ui.actions.unregister` | `{id}` | `null`（幂等） | 缺 `id` → `invalid_args`；没 `ui` 权限 → `permission_denied` |

- `label` 可省（界面回落到 action id），`order` 可省（缺省 100）。
- `ui.actions.unregister` 只撤回运行时注册；manifest 的静态声明跟着插件启停走，不单独撤。
- 老的 `ui.register {kind:"action", spec}` 仍然可用：spec 带 `slot` 时会进同一个世界行；
  `ctx.ui.action(spec, handler)` 的 handler 也接到了点击通知上（收到 `context`）。

**支持的 slot**（先只开这一个，多了没人用）：

| slot | 出现位置 | 点击时给插件的 context |
|---|---|---|
| `saves.world.row` | 存档管理的每个世界行（「时光机」按钮旁边） | `{instance, version, gameDir, world, worldDir}` |

`gameDir` 由 `list_saves` 返回的 `worldDir` 反推（`worldDir = <gameDir>/saves/<world>`），
隔离版本与共享存档两种布局都成立。

**点击回调**：宿主向插件发**定向**通知（`credentials.updated` 同一条 `event` 通道，
`topic="ui.action"`，只发给拥有这个按钮的插件；不要求 launcher 权限、不等待插件返回）：

```jsonc
{ "topic": "ui.action",
  "data": { "type": "ui.action", "action": "open", "slot": "saves.world.row",
            "context": { "instance": "…", "version": "fabric-…", "gameDir": "…",
                         "world": "新的世界", "worldDir": "…\\saves\\新的世界" } },
  "plugins": ["插件 id"] }
```

插件侧：`ctx.ui.onAction(({action, slot, context}) => …)`（Node 宿主里等价于
`ctx.events.on('ui.action', …)`）。插件要弹自己的界面就再调 `ctx.ui.openPage({page:'main'})`。

**界面行为**：世界行只渲染当前启用插件的 action，按 `order`（缺省 100，同值再按插件 id /
动作 id）排序；按钮文案用 `label`，没有 label 用 action id；插件停用/崩溃（状态 `error`）后按钮消失。
manifest 里的 action 同样要求插件有 `ui` 权限，否则不渲染。`icon` 会被接收，但 Linux 现有的
Chip 按钮没有图标位，暂不绘制。

### 1.2 tasks.*（权限 `tasks`）

| 方法 | 入参 | 返回 |
|---|---|---|
| `tasks.start` | `{title, detail?, indeterminate?, total?}` | `{taskId}` |
| `tasks.progress` | `{taskId, done?, total?, progress?, detail?}` | `null` |
| `tasks.finish` | `{taskId, success, message?}` | `null` |
| `tasks.cancel` | `{taskId}` | `null`（插件自己停，宿主只记状态） |

- 任务真的进启动器任务列表（`TaskStore`），和下载/安装任务并排显示；标题前缀用插件名，避免和内置任务混淆。
- `progress` 三种写法取一个：`progress` 0..1，或 `done` + `total`。
- 用户在任务列表点取消 → 宿主给插件发 `tasks.cancel {taskId}`；插件收到后应尽快停，再 `tasks.finish {success:false, message:"已取消"}`。
- 插件卸载/崩溃 → 它没结束的任务由宿主标成失败（「插件已退出」），不留永远转圈的条目。
- `taskId` 由宿主发（`plugin:<插件>:<n>`），插件不要自己编。

### 1.3 worlds.*（权限 `worlds`）

| 方法 | 入参 | 返回 |
|---|---|---|
| `worlds.list` | `{instance, version?}` | `[{name, worldDir, gameDir, levelName, dataVersion, sizeBytes, lastWriteMs, locked, running}]` |
| `worlds.info` | `{instance, version?, world}` | 单个，字段同上；找不到 → `invalid_args` |
| `worlds.state` | `{instance, version?, world}` | `{locked, running}` |

- `gameDir` 按版本隔离算（版本设置里勾了隔离就是 `versions/<id>`），`worldDir = <gameDir>/saves/<name>`。
- `locked` = `session.lock` 打不开；`running` = 启动器知道这个实例的游戏进程还活着。两者都是为了「别在游戏写存档时动它」。
- `levelName` / `dataVersion` 读 `level.dat`（读不出来给空串 / 0，不报错）。
- `sizeBytes` 是存档目录总大小（目录遍历，最多算 5 秒）。

### 1.4 app.ready 事件

主题 `app.ready`，数据 `{version, home}`，UI 起来后广播一次；不需要额外权限（和 `theme.changed` 同级公开）。
用途：插件启动时做对账（比如把上次没写完的回滚收尾）。

## 1.5 实现状态（2026-12-04）

本支（`tm/api-v2-tasks-worlds`）实现 §1.2 / §1.3 / §1.4，逐条测试见
`tests/TipCL.Tests/Core/PluginTasksWorldsTests.cs` 与 `tests/TipCL.Tests/App/PluginTasksAppTests.cs`。
§1.1 `ui.action` 不在本支范围（本支没有改动；Node 侧现有的 `ctx.ui.action` 仍走旧的 `ui.register('action')`）。

实现口径（契约没写死、这里定下来的细节）：

- **tasks**
  - `taskId` 严格是 `plugin:<插件id>:<n>`，`n` 按插件从 1 递增；宿主记活动任务表，插件不能用
    别的插件的 id。
  - `progress` 的 `progress` 与 `done/total` 互斥；只给 `detail` 也合法（只更新状态行）。
    `done > total` 按 `invalid_args` 拒绝。
  - 用户在任务列表取消 → 定向通知 `tasks.cancel {taskId}`（不需要插件先订阅 `task.*`；插件用
    `ctx.tasks.onCancel(fn)` 订阅这个主题，订阅要 `tasks` 权限）。任务在插件 `finish` 前保持进行中，
    期间界面显示「取消中…」。
  - 插件自己调 `tasks.cancel` → 任务当场标成「已取消」（插件已经自己停了，宿主只记状态）。
  - 插件卸载 / Node 宿主崩溃 / 应用退出 → 未结束任务标失败「插件已退出」。
  - 标题前缀用 manifest 的 `name`（`<name> · <title>`）；Node 侧入口是 `ctx.tasks.*`。
  - 任务列表后端由 App 启动桥注入；Core 单测/无界面宿主下 `tasks.*` 回 `unsupported`。
- **worlds**
  - 给了 `version` 按 `VersionSettings.GameDir` 算（隔离时 `<实例>/versions/<版本>`），没给就是实例根；
    `worldDir = <gameDir>/saves/<name>`。
  - `level.dat` 读 `Data.LevelName` / `Data.DataVersion`；gzip 与未压缩 NBT 都试，失败给 `""` / `0`。
  - `locked` 只在 `session.lock` 已存在时探测，绝不为了探测创建文件。
  - `running` 只看 `LaunchedGames` 里登记且存活的进程，实例级（同一实例开哪个版本都算 running）。
  - `sizeBytes` 整次 `worlds.list` 共享 5 秒预算，超时返回已统计的部分。
  - Node 侧入口是 `ctx.worlds.*`。
- **app.ready**
  - 数据 `{version, home}`；公开主题（与 `theme.changed` 同级，不需要权限）。
  - 发布点：App 启动、主窗口建好后 `PluginRuntime.LoadEnabled()` 拉完启动插件，紧接着
    `PluginHostBridge.AnnounceAppReady()` 广播；进程内只发一次。不放在 `PluginHostBridge.Init()`
    里，因为那时插件还没加载、广播无人订阅。
  - 启动之后才手动启用的插件收不到这一次广播（契约说的就是「启动器 UI 起来后广播一次」）。

## 2. 权限

| 权限 | 覆盖 |
|---|---|
| `ui` | `ui.toast/confirm/prompt/openPage/openExternal` **以及** `ui.actions.*`、动作槽点击 |
| `tasks` | `tasks.*` |
| `worlds` | `worlds.*` |

未声明就调用 → `permission_denied`，和现有方法一致。manifest 里 `permissions` 数组声明，
`plugins.json` 里显式授予才生效（现有规则不变）。

## 3. 参考实现（验收本身）

`plugins/examples/timemachine/`：一个只用上表能力的 Node 插件。

- `apply(ctx)`：注册动作槽、注册三个 AI 工具（`tm_list_sessions` / `tm_preview` / `tm_rollback`）、
  订阅 `game.exited` 拍快照、`app.ready` 清理上次中断的任务；
- 快照：把 `<worldDir>` 下 `level.dat` + 各维度 `region/*.mca` 按内容寻址存进 `ctx.paths.data`；
- diff：解析 region + NBT（JS 实现，`zlib` 解压），按方块变化聚成操作（类别 + 名字）；
- 回滚：按操作写回 selected chunks，写前整档备份，支持撤销上次回滚；
- 界面：`ui.page` 一个本地页面（Node 宿主自带的 HTTP server），列出会话/操作、勾选、预览、回滚，
  进度用 `tasks.*`，入口是世界行的「时光机（插件）」。

验收（`tools/plugins/tm-plugin-check`）：拿一份真实存档，插件跑「快照 → 改方块 → diff → 只回滚建房」，
用启动器自带的 `tipcl-tm` 工具交叉验证结果（同一份存档，两套实现算出的变化集合必须一致）。

## 4. 与 Windows 版的关系

`windos/` 是 WPF 版，插件能力更全（WebView2、原生工厂）。本文只覆盖 `src/`（Avalonia/Linux 目标）这一侧；
新增的四条在 Windows 版里要么已有等价物（`ui.page`/`ui.block`），要么留 TODO 不假装实现。
