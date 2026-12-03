# 插件宿主 API（Linux：launcher / events / ui / tools / hooks / plugin / attachments / llm / credentials / ai.chats / presets）

> 2026-11-30 / 分支 `feat/plugin-host-api`（基点 `feat/plugin-runtime-node`，PR #15）
> 目标：把 Node 宿主（`host.mjs`）里 `ctx.*` 已经会发的那批请求，接到 Linux 侧真正有的能力上。
> 没有 Linux 对应物的方法如实回错误码，不回「成功」也不回 `-32601` 以外的东西。
>
> 2026-11-30 续（分支 `feat/plugin-host-ai`）：补上 AI 与凭据一组 —— `llm.*` / `credentials.*` /
> `ai.chats.*` / `presets.*`，以及 `host.hello` 的 `theme`。

## 一、方法清单（每个方法的契约）

分发入口：`TipCL.Core/Plugins/PluginHostApi.Handle(plugin, method, params)`。
错误码定义见 `PluginRpcException`：数字码走协议层（`-32601`），字符串码走宿主 API
（`invalid_args` / `permission_denied` / `unsupported` / `unsupported_method` / `conflict` / `launcher_error`）。

### launcher.call

| 项 | 值 |
|---|---|
| 权限 | `launcher` |
| 入参 | `{method: string, kwargs?: object, args?: any[]}`（位置参数按形参名转成关键字参数，再与 kwargs 合并，kwargs 优先） |
| 白名单 | `list_instances` / `get_instance` / `create_instance` / `delete_instance` / `launch_game` / `list_versions` / `scan_official_versions` / `list_loader_versions` / `mods_list` |
| 错误 | 不在白名单 → `unsupported_method`；后端没接上 → `unsupported_method`；后端自己的异常 → `launcher_error`；参数错 → `invalid_args`；没权限 → `permission_denied` |

白名单 → Linux `IApi`（`src/TipCL.App/Common/Api.cs`）的映射：

| 插件方法 | IApi 方法 | 参数 |
|---|---|---|
| `list_instances` | `get_instances` | — |
| `get_instance` | `get_instances` | 按 `name` 过滤；找不到 → `invalid_args` |
| `create_instance` | `create_instance` | `name` |
| `delete_instance` | `delete_instance` | `instance` = `name` |
| `launch_game` | `launch_game` | `instance`, `version`；返回 `{task_id}` |
| `list_versions` | `get_installed_versions` | `instance` |
| `scan_official_versions` | `scan_official_versions` | — |
| `list_loader_versions` | `list_loader_versions` | `mc_version`（兼容 `mc`）, `loader` |
| `mods_list` | `get_installed_mod_entries` | `instance`, `version` |

注意：Linux 的 IApi 没有 `list_instances` / `get_instance` / `list_versions` / `mods_list` 这四个名字
（对应能力叫 `get_instances` / `get_installed_versions` / `get_installed_mod_entries`）。
白名单按插件契约（宿主脚本里写的那套名字）冻结，映射放在 App 的 `PluginLauncherBackend`。

### events.subscribe / events.unsubscribe

| 项 | 值 |
|---|---|
| 权限 | 逐主题：`theme.changed` / `plugins.changed` 公开；`ai.*` 要 `ai.sessions`；其余要 `launcher`（与 `host.mjs` 的 `permittedTopic` 同一套规则，投递时再过滤一次） |
| 入参 | `{topics: string[]}`（也接受单个 `topic`） |
| 返回 | `null` |
| 错误 | 缺 topics → `invalid_args`；明确主题没权限 → `permission_denied`（通配主题不查权限，投递时过滤 —— 和 Windows 版同口径） |

Linux 侧真实喂进去的主题：

| 主题 | 数据 | 来源 |
|---|---|---|
| `task.added` | `{id,title}` | `TaskStore.Added` |
| `task.progress` | `{id,title,status,progress,indeterminate,speed}` | `TaskStore.Updated`（未完成时） |
| `task.finished` | `{id,title,success,message}` | `TaskStore.Updated` 里第一次 `Finished` |
| `instances.changed` | `{added,removed,instances}` | `IApi` 的 `ui_changed` 事件 + 实例名快照比对（只报真增删） |
| `game.started` / `game.exited` | `{instance,version,pid}` | `InProcessApi` 的 `game_started` / `game_exited` |
| `game.crash` | `{taskId,message}` | `InProcessApi` 的 `crash` |
| `game.log` | `{instance,line}` | `LaunchCore` 的游戏 stdout/stderr（只在有订阅者时推送） |
| `plugins.changed` | `{id}` | App 门面的 `PluginRuntime.Changed` |
| `theme.changed` | `{mode,colors:{accent}}` | `ThemeService.VisualsChanged` |
| `hook.failed` | `{plugin,hook,error,data}` | 插件钩子失败（详见 hooks） |

### ui.*

| 方法 | 权限 | 入参 | 返回 / 行为 |
|---|---|---|---|
| `ui.toast` | `ui` | `{text, kind?}`，kind ∈ info/success/warning/error | `null`；真的走 `ToastHost`（右上角浮层） |
| `ui.confirm` | `ui` | `{title?,text?,ok?,cancel?}` | `bool`；真的走 `Dlg.Confirm`，无窗口 → `false` |
| `ui.prompt` | `ui` | `{title?,text?,placeholder?,default?}` | `string\u007cnull`；真的走 `Dlg.Prompt`，取消 / 无窗口 → `null` |
| `ui.openPage` | `ui` | `{page}` | 在 `PluginRuntime.UiContributions()` 里找本插件的 page 贡献 → `PluginRuntime.Dispatch` → 浏览器；找不到 → `invalid_args` |
| `ui.openExternal` | `ui` | `{url}` | 只允许 http/https（否则 `invalid_args`），走 `ShellOpen.Url` |
| `ui.overlayUpdate` | `ui.overlay` | — | `unsupported`（Linux 没有浮层宿主） |
| `ui.actions.register` | `ui` | `{action:{id,slot,label?,icon?,order?}}` | `null`；详见下节 |
| `ui.actions.unregister` | `ui` | `{id}` | `null`（幂等） |

### ui.actions.register / ui.actions.unregister（v2 §1.1 动作槽）

| 项 | 值 |
|---|---|
| 权限 | `ui` |
| 支持的 slot | `saves.world.row`（存档管理的每个世界行，按钮紧挨内置「时光机」） |
| 返回 | `null` |
| 错误 | 缺 `action` / `action.id` / `action.slot` → `invalid_args`；slot 不在支持表里 → `invalid_args`；本插件内 id 已存在（运行时注册或 manifest 声明都算）→ `conflict`；没权限 → `permission_denied` |

- **声明方式与合并**：manifest 的 `contributes.actions` 与运行时 `ui.actions.register` 等价。界面读取
  `PluginHost.ActionsForSlot(slot)`，把三份来源合并：manifest 静态声明、`ui.actions.register`
  （`PluginActions` 注册表）、以及老的 `ui.register {kind:"action", spec:{slot,...}}`（`_uiRuntime`）。
  按 `order` 升序（缺省 100，同 order 再按插件 id / 动作 id），按钮文案用 `label`，没有就用 action id。
- **启用门槛**：只渲染「`plugins.json` 里 Enabled 且状态不是 `error`」的插件；manifest 声明还要求
  manifest（或 `plugins.json` 的授权表）里有 `ui` 权限 —— 没权限的静态动作不渲染。
- **卸载语义**：`ui.actions.unregister` 只撤回运行时注册；manifest 声明随插件启停。插件停用、崩溃、
  卸载或 Node 宿主整体退出时，`PluginHost.OnRuntimeState` / `PluginRuntime.ShutdownHost` 会清掉它的
  运行时动作，世界行上不留死按钮。
- **点击回调**：宿主发定向通知（`credentials.updated` 同一条 `event` 通道，`topic="ui.action"`，
  只发给拥有这个按钮的插件），不等待插件返回：

  ```jsonc
  { "topic": "ui.action", "data": { "type": "ui.action", "action": "open",
      "slot": "saves.world.row", "context": { "instance": "…", "version": "fabric-…",
      "gameDir": "…", "world": "新的世界", "worldDir": "…\\saves\\新的世界" } },
    "plugins": ["插件 id"] }
  ```

  插件侧用 `ctx.ui.onAction(({action, slot, context}) => …)`（Node 宿主里它就是
  `ctx.events.on('ui.action')`，不额外要求 launcher 权限）；老的
  `ctx.ui.action(spec, handler)` 也接到了这条通知上（handler 收到 `context`）。
  `gameDir` 由 `list_saves` 给的 `worldDir` 反推（`worldDir = <gameDir>/saves/<world>`），
  隔离版本与共享存档两种布局都对。
- **图标**：`icon` 会被接收并原样保留在 spec 里，但 Linux 现有的 Chip 按钮没有图标位，界面暂不绘制。
- 测试：`tests/TipCL.Tests/Core/PluginActionTests.cs`（假宿主 + 真 PluginHost + 真 Node 端到端）、
  `tests/TipCL.Tests/App/SavesPluginActionTests.cs`（世界行渲染 / 排序 / 点击发通知 / 停用后消失）。

### tools.register / tools.unregister

| 项 | 值 |
|---|---|
| 权限 | `ai.tools` |
| 入参 | `{tool: {name, description?, parameters?, inputSchema?, timeoutMs?, label?, sideEffect?, affectedPaths?}}` |
| 返回 | `null` |
| 错误 | 名字非法 / 缺 tool → `invalid_args`；和内置工具或别的插件撞名 → `conflict`；sideEffect 非法值 → `invalid_args` |

- 注册后出现在 `Tools.SelectToolSchemas(...)` 的结果里（插件工具常驻，不受关键词影响），
  名字冲突在注册时就拒（`PluginTools.Taken`）。
- 模型调用 → `ToolRunner.ExecuteAsync` 认出插件工具 → `PluginTools.Execute` → 宿主 `tool.execute`
  （`{plugin,name,callId,chatId,args,messageText}`）；取消（用户点停止）→ 向宿主发 `tool.cancel`
  通知，插件侧 `exec.signal` 收到 abort。
- 没声明 `sideEffect` 的插件工具按「写操作」处理（`write_local`/medium，默认档位要用户确认）；
  Windows 版是没声明就放行 —— Linux 不照抄这条，避免插件绕过确认。
- 结果里的图片：Linux 侧还没有「把图片作为视觉输入」的链路，回一行说明而不是假装模型看到了图。

### hooks.register / hooks.unregister

| 项 | 值 |
|---|---|
| 权限 | 启动链钩子要 `launcher` |
| 入参 | `{hook, priority?}` |
| 返回 | `null` |
| 支持 | `launch.before` / `launch.after` / `game.exit` |
| 不支持 | `ai.tool.before` / `ai.tool.after` / `ai.turn.before` → `unsupported`（Linux 的 AI 执行链还没接插件钩子的调用点，接受注册却永不触发就是假装成功） |
| 错误 | 未知钩子 / 缺 hook → `invalid_args`；没权限 → `permission_denied` |

启动链的挂点（`src/TipCL.App/Common/Launch/LaunchCore.cs`）：

| 钩子 | 时机 | 数据 | 可改什么 |
|---|---|---|---|
| `launch.before` | 启动命令组装完、进程拉起前 | `{instance,version,javaPath,jvmArgs,gameArgs,env,account}` | `javaPath` / `jvmArgs` / `gameArgs` / `env`（完整环境，null 值 = 删除） |
| `launch.after` | 进程起来拿到 pid 后（后台跑） | `{instance,version,pid}` | 不看返回值 |
| `game.exit` | 进程退出、崩溃分析后（后台跑） | `{instance,version,code,crashed}` | 不看返回值 |

钩子失败（超时 10s / 抛错）：游戏照常启动（数据原样），插件日志记一行，并广播 `hook.failed`
（需要 `launcher` 权限的插件才收得到）。Node 宿主会在插件钩子抛错时补发一条
`hook.failed` 通知（`host-plugin.mjs` 加了一行，见「偏离参考版」）。

### plugin.reload / plugin.info

| 方法 | 入参 | 行为 / 返回 |
|---|---|---|
| `plugin.reload` | — | `null`（立即返回，后台真重载：`plugin.unload` → `plugin.load`） |
| `plugin.info` | — | `{id,name,version,author,description,runtime,dir,dataDir,state,running,permissions,tools,hooks}` |

### attachments.save

| 项 | 值 |
|---|---|
| 权限 | `ai.tools` |
| 入参 | `{images: [{data(base64/data-url), mediaType?, name?}]}`，一次最多 20 个 |
| 返回 | `[{id,path,mediaType,name,size}]`，落盘在 `<plugin-data>/<id>/attachments/att_xxx.ext` |
| 上限 | 单张 20MB；空 / 非 base64 / 超限 → `invalid_args` |

### llm.providers / llm.models

| 项 | 值 |
|---|---|
| 权限 | `ai.llm` |
| `llm.providers` 入参 | — |
| 返回 | `[{id:"tipcl", name, mode:"builtin"\|"custom", baseUrl, model, hasKey, models:[{id,name}]}]` |
| `llm.models` 入参 | `{provider?}`（只认 `tipcl` / 空） |
| 返回 | `[{id,name}]`：配置里的主/备用模型在前，再合并端点 `/models` 的结果 |
| 错误 | 没权限 → `permission_denied`；未知供应商 / 端点拉取失败且配置里也没有模型 → `llm_error` |

供应商只有一个 `tipcl` = 用户当前的 AI 设置（`Config.CONFIG` 的 `ai_mode` / `ai_base_url` /
`ai_api_key` / `ai_model`）。**任何密钥字段都不返回**：`hasKey` 只给布尔；`baseUrl` 在内置网关档是空串
（不泄露内部网关地址）；错误消息统一过 `Redact`，上游报文回显的 key 会被替换成 `***`。

### llm.stream / llm.abort

| 项 | 值 |
|---|---|
| 权限 | `ai.llm` |
| 入参 | `{requestId?, provider?, model?, system?, messages:[{role,content}], maxTokens?, temperature?, reasoningEffort?, tools?}`；`content` 可为字符串或片段数组（text / image / tool-call / tool-result） |
| 返回 | `{text, reasoning, finish:{kind:"stop"\|"length"\|"tool-calls"\|"aborted"\|"error", error?}, usage?, toolCalls?}` |
| 通知 | 过程中发 `llm.chunk`：`{requestId, plugin, chunk:{type:"text-delta"\|"reasoning-delta"\|"tool-call"\|"finish", ...}}` |
| `llm.abort` 入参 | `{requestId}`；只中止本插件自己的这个 requestId，未知 id 静默 |
| 错误 | 没权限 → `permission_denied`；requestId 重复 / 参数形状不对 → `invalid_args`；供应商/端点/模型未配置 → `llm_error`（此时一个 chunk 都不发） |

实现直接复用 `TipCL.Core.Launcher.Ai.Client.ChatStream`（SSE 装配、`<think>` 拆分、工具调用累计、
内置线路换线都是既有那一份），不另造 HTTP。开流前的配置错误抛 `llm_error`；流中途的失败按 Windows
版载荷回 `finish.kind:"error"` + `error`（已经吐出的增量保留）。abort 走 `HttpCancel`，会真正关闭
响应流与连接。

### credentials.resolve / set / status

| 项 | 值 |
|---|---|
| 权限 | `credentials` |
| `resolve` 入参 | `{name}` → `{value} \| null`（`config:` 前缀的名字一律 null） |
| `set` 入参 | `{name, value}`；`value` 为 null / 空串 = 删除 |
| `status` 返回 | `{name: {configured}}`：manifest `contributes.credentials` 声明的名字 + 已存的名字 |
| 错误 | 名非法（空 / >128 / 控制字符 / `config:`）→ `invalid_args`；写盘失败 → `error` |

存储（`TipCL.Core/Plugins/SecretStore.cs`）：
- 优先 `secret-tool`（libsecret）：值只经 **stdin** 传进去，命令行参数只有 service / 插件 id / 凭据名；
- 没有 `secret-tool` 或某次 keyring 写失败 → 退回 `<plugin-data>/<id>/secrets.json`；
- 文件权限 `0600`、目录 `0700`，写入走「同目录临时文件 → rename」的原子替换；
- 文件里另存一份只有名字的索引（`names`），供 `status` / libsecret 模式判断；
- 本文件没有任何日志调用，值不进异常消息；`credentials.set` 成功后只向本插件发
  `credentials.updated {name, configured}`。

### ai.chats.create / list / events / send / cancel / open / state

| 方法 | 入参 | 返回 | 权限 |
|---|---|---|---|
| `ai.chats.create` | `{preset?, title?, view?, prompt?, open?:true, images?}` | `{chatId, send?}` | `ai.sessions`（open 需要 `ui`，没有就只建不开） |
| `ai.chats.list` | — | `[{chatId,title,preset,view,updatedAt,running,active}]` | `ai.sessions` |
| `ai.chats.events` | `{chatId, from?}` | `{seq, events:[{seq,type,data,at}]}` | `ai.sessions` |
| `ai.chats.send` | `{chatId, text, mode:"auto"\|"queue"\|"steer", images?}` | `{ok, mode, error?, message?, queued?}` | `ai.sessions` |
| `ai.chats.cancel` | `{chatId}` | `{ok}`（没在跑 `{ok:false,error:"not_running"}`） | `ai.sessions` |
| `ai.chats.open` | `{chatId, view?}` | `null`（真的切到 AI 页并装载对话） | `ai.sessions` + `ui` |
| `ai.chats.state` | `{chatId}` | `{running, seq}` | `ai.sessions` |

- 对话存档就是界面的那一份 `$TIPCL_HOME/ai_chats.json`（`Store`），不另存一套；`open=false` 时
  不抢 `active_id`。
- 回合引擎复用 `AiAgent`（工具循环 / 压缩 / 会话事件日志），App 通过 `Sessions.RunnerFactory`
  注入真实 `ToolRunner`；Core 单测/无界面时用「工具不可用」的空后端，纯文本对话照常。
- 事件名/载荷照 Windows `PluginAgentBridge`：`turn/start`、`user/message`、`assistant/delta`、
  `assistant/reasoning`、`assistant/message`、`tool/start`、`tool/result`、`turn/end`；每对话一个
  递增 `seq` 的 2000 条环形缓冲，同时以 `ai.event {chatId,event}` 广播给有 `ai.sessions` 的插件。
- 并发：同一时间只跑一个插件回合。同对话再发：`auto` 在 Linux 侧按 `queue`（没有 steer），
  `queue` 排队，`steer` 如实回 `unsupported`；跑别的对话时 `busy`。
- `ai.chats.open` 走 `IPluginUiBackend.OpenChat` → `PluginChatFocus` → `MainWindow.ShowPluginChat`
  → `AiPage.OpenPluginChat`（载入存档、切换 `active_id`、重画历史）。

### presets.register / unregister / list

| 项 | 值 |
|---|---|
| 权限 | `register` / `unregister` 要 `ai.presets`；`list` 不查权限（与 Windows 一致） |
| `register` 入参 | `{preset:{id, name?, description?, systemPrompt? \| systemPromptFile?, replaceSystemPrompt?, includeRuntimeContext?, tools?:{include?,exclude?,builtin?} \| [...], maxRounds?, view?, order?}}` → `{id:"plugin:<插件>/<id>"}` |
| `unregister` 入参 | `{id}`（短 id 也认） |
| `list` 返回 | `[{id, plugin, name, description, order, view}]` |
| 错误 | 缺 preset / id 非法 / `systemPromptFile` 越出插件目录 → `invalid_args`；没权限 → `permission_denied` |

注册表 `TipCL.Core/Launcher/Ai/AiPresets.cs`：内存 + `$TIPCL_HOME/ai_presets.json` 持久化；
manifest `contributes.agentPresets` 在插件加载时登记、卸载/崩溃时撤回。影响面：
- `AiData.SystemPrompt(preset)`：`replaceSystemPrompt` 整段替换，否则追加到默认提示词之后；
- `AiAgent.SystemMessage(instance, version, preset)`：`includeRuntimeContext:false` 时不带实例状态 /
  权限档位 / 长期记忆（`builtin:true` 仍保留权限档位那一句）；
- `AiAgent.Preset` + `AiPresets.FilterTools`：工具白/黑名单按名字过滤（Linux 的 schema 不带来源，
  不区分插件工具/内置工具，见「没做到」）。

### host.hello 的 theme

`host.hello` 的回复新增 `theme:{mode:"dark"\|"light", colors:{accent:"#RRGGBB"}}`。
App 在 `PluginHostBridge.Init` 里注入 `PluginRuntime.HelloTheme`（读 `Ui.IsDark` +
`ThemeService.CurrentColor`）；之后主题变化仍走 `theme.changed`（`host.mjs` 会把 hello 的主题
作为初始值，随后用事件覆盖）。没注入时（Core 单测/无界面）不回 `theme`，宿主用自己的默认值。

### 明确不做（继续 `-32601`）

本层不认识的方法 —— `PluginHostApi.Handle` 抛 `PluginRpcException.MethodNotFound`（`-32601`）。
额外模型供应商（Windows 的 `plugins.json.providers`）Linux 侧没有注册表，`llm.*` 只提供 `tipcl`；
显式传别的 provider 回 `llm_error`。

## 二、改动的接缝（接口签名）

Core 新增（`src/TipCL.Core/Plugins/`）：

```csharp
public interface IPluginLauncherBackend {
    bool Supports(string method);
    object Call(string method, PyDict args);
}

public interface IPluginUiBackend {
    void Toast(string plugin, string text, string kind);
    bool Confirm(string plugin, PyDict payload);
    string Prompt(string plugin, PyDict payload);
    void OpenExternal(string plugin, string url);
    void OpenPage(string plugin, string page);
}

public interface IPluginHostApiHost {
    PluginDirs Dirs { get; }
    PluginManifest RequireManifest(string plugin);
    void RequirePermission(PluginManifest m, string permission);
    bool IsRunning(string plugin);
    string StateOf(string plugin);
    void SubscribeTopic(string plugin, string topic);
    void UnsubscribeTopic(string plugin, string topic);
    void EmitToPlugins(string topic, object data, IList<string> plugins);
    PyDict ReloadPlugin(string plugin);
    void LogPlugin(string plugin, string level, string text);
    Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin);
    Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook);
}

public sealed class PluginHostApi {
    PluginHostApi(IPluginHostApiHost host);
    IPluginLauncherBackend Launcher { get; set; }
    IPluginUiBackend Ui { get; set; }
    object Handle(string plugin, string method, PyDict prm);
    static readonly string[] LauncherMethods;
    static PyDict MergeArgs(string method, PyDict prm);
}
```

`PluginRuntime` 实现 `IPluginHostApiHost`，新增公开成员：
`Api`（`PluginHostApi`）、`Publish(topic, data, only = null)`、`AnySubscriber(topic)`、
`SubscriptionsOf(plugin)`、`EmitToPlugins(...)`、`CreateToolExecutor`、`CreateHookHandler`、
`NotifyAction(plugin, actionId, slot, context)`（v2 §1.1 的 ui.action 定向通知），
以及把 `RequireManifest` / `RequirePermission` 从 private 提到 public。

App 新增：
`src/TipCL.App/Common/Plugins/PluginLauncherBackend.cs`（`IPluginLauncherBackend` → `IApi`）、
`PluginUiBackend.cs`（`IPluginUiBackend` → Toast/Dlg/ShellOpen/Dispatch）、
`PluginHostBridge.cs`（事件桥 + `Init()` 注入后端）。

其它文件的小改动：
`PluginHost`（钩子失败落日志+广播、插件非 running 时清工具/钩子/动作注册、`ActionsForSlot` /
`DispatchAction` / `Publish` / `AnySubscriber`）、
`Tools.SelectToolSchemas`（追加插件工具 schema）、`ToolMeta.Get`（插件工具兜底）、
`ToolRunner`（未知工具判据改 `ToolMeta.Get`、插件工具执行分支）、
`LaunchCore`（三个钩子 + `game.log`）、`App.axaml.cs`（启动时 `PluginHostBridge.Init()`）、
`SavesDialog`（世界行渲染动作槽按钮并订阅 `PluginRuntime.Changed`）。

App 门面 `src/TipCL.App/Common/Plugins/PluginRuntime.cs` 新增 `ActionsForSlot` / `DispatchAction`
（动作槽按钮唯一入口；测试出口 `ActionSink`）。

## 三、偏离参考版（都写在代码注释里）

1. `host-plugin.mjs` 的 `invokeHook` 加了一行 `rpc.notify('hook.failed', …)`：宿主自己 catch 掉了
   插件钩子的异常，只留一条 error 日志，C# 侧从返回值分不出「返回 null」和「抛错」。这行是 Linux 侧
   能广播 `hook.failed` 的唯一可靠来源。Windows 宿主收到这条通知会把它当未知请求（宿主自己 catch）。
2. `plugin.load` 的 `granted` 现在传**生效权限**（manifest 声明 + plugins.json 显式授予）：
   宿主侧 `plugin.can()` 用它做过 `permittedTopic` 过滤，只传 plugins.json 那一份会让 C# 放行的事件
   在宿主里被二次丢掉。与 `RequirePermission` 的口径统一。
3. 未声明 `sideEffect` 的插件工具按写操作处理（见 tools 一节）。
4. `tools.unregister` / `hooks.unregister` 幂等返回 `null`（Windows 同样不报错）。

## 四、测试

`tests/TipCL.Tests/Core/PluginHostApiTests.cs`（37 条）与
`tests/TipCL.Tests/App/PluginHostApiAppTests.cs`（11 条）：

- 每个 handler 正向 + 错误/权限（假宿主 + 假后端，不起进程）；
- `/bin/sh` 假宿主：`events.subscribe` → `Publish` → 宿主真的收到 `event` 通知（含 `plugins` 收件表）；
- 真 Node 端到端（机器有 Node 22+ 才跑，否则 return）：
  sample 插件 `apply` 里 `ctx.ui.toast` + 注册工具 `e2e_ping` + 注册 `launch.before` 钩子 →
  断言宿主回调到了、C# 侧真的执行（`ToolRunner` 回 `pong:你好`、`LaunchHooks.Before` 的命令末尾多出
  `--from-plugin`）、`plugin.reload` 真的重载（apply 再跑一遍）、`Stop` 后注册被清掉；
  另一条：工具取消 → `tool.cancel` → 插件 `signal.aborted`（写标记文件）；
  另一条：钩子抛错 → 命令原样 + 插件日志 + `hook.failed` 广播到插件（写标记文件）；
- App 侧：launcher 白名单 9 个方法的映射、`get_instance` 过滤/缺名、后端异常包成 `launcher_error`；
  无头真界面：Toast 进 `OverlayLayer`、确认框点「继续」返 true / 点「取消」返 false、输入框回填、
  `openExternal` 走 `ShellOpen`、`openPage` 走页面贡献分发、未知页面 `invalid_args`；
  事件桥：`game_started/exited/crash`、任务三态、实例增删、主题变化真的产出对应主题。

结果见本轮汇报。

### 2026-11-30 续（AI 与凭据）

`tests/TipCL.Tests/Core/PluginHostAiTests.cs`（31 条）与
`tests/TipCL.Tests/App/PluginHostAiAppTests.cs`（1 条）：

- `llm.providers`：不返回任何密钥字段、`hasKey` 正确、内置档不暴露网关地址；没权限 `permission_denied`。
- `llm.models`：配置主/备用模型在前、端点结果去重合并；端点 500 时回配置；完全拿不到 → `llm_error`。
- `llm.stream`：本地假 OpenAI 兼容服务（`HttpListener`，SSE）验证**真增量**（两个 text-delta）、
  `<think>` → reasoning-delta、tool_calls → `tool-call` + `finish.kind=tool-calls`；上游 401 报文里
  故意回显 key，断言返回与日志里都没有明文。
- `llm.abort`：第一段增量到达后 abort，8 秒内返回 `finish.kind=aborted`，服务端看到连接断开
  （`Aborted=true`），`ActiveCount` 归零。
- `credentials`：文件后端 0600（组/其他不可读）、`resolve` 回同值、`status` 正确、日志与 config.json
  无明文、删除后文件消失；libsecret 路径用假 `secret-tool` runner 验证「值只进 keyring、文件只留名字
  索引」，keyring 写失败时退回文件；名非法/没权限的错误码。
- `ai.chats`：create 写进界面同一份 `Store` 且不改 `active_id`；list/events/state；send 真跑一个
  `AiAgent` 回合（假 OpenAI 服务），消息回写 `ai_chats.json`，事件含 turn/start、user/message、
  assistant/delta、assistant/message、turn/end；cancel 后 `turn/end.reason=cancelled`；
  empty/not_found/busy/queue/steer 的返回；open 调 `IPluginUiBackend.OpenChat`，没 ui 权限拒绝。
- `presets`：注册/列表/反注册、持久化后重读、id/文件路径校验、没权限；`AiData.SystemPrompt(preset)`
  的替换/追加；真回合发出的 system 消息里带预设提示词；`builtin:true` 保留内置工具、插件工具只认
  白名单，`builtin:false` 只留白名单（`PresetFiltersPluginToolsButKeepsBuiltins`）。
- `host.hello`：注入 theme 时回复带 `mode/colors.accent`；没注入时不回（宿主用默认）。
- 真 Node 端到端：sample 插件在 `apply` 里 `ctx.llm.stream` 拿到增量、`credentials.set/resolve`
  拿回同一个值、`sessions.create/send` 建会话并发消息、轮询到 `turn/end`，断言存档里有助手回复。
- App：`PluginUiBackend.OpenChat` → `PluginChatFocus` → `MainWindow.ShowPluginChat` → `AiPage`
  真的切到 AI 页、`active_id` 指向目标对话、历史条数与气泡数正确。

## 五、没做到（如实）

1. `ui.overlayUpdate`：Linux 没有浮层宿主 → `unsupported`。
2. 插件网页视图仍只在系统浏览器打开（`Dispatch` 的网页承载还是「openInBrowser」这一档）。
3. `ai.tool.before/after`、`ai.turn.before`：注册回 `unsupported`（AI 执行链未接插件钩子）。
4. `llm.*` / `credentials.*` / `ai.chats.*` / `presets.*` 已接上；额外供应商仍不支持（见上）。
5. `tool.execute` 的 `messageText` 传空串（`ToolRunner` 没有这条数据；ChatId 同理，AiAgent 目前也没设）。
6. 图片类工具结果 / `attachments.save` 的附件还不能作为视觉输入回给模型。
7. 权限确认 UI 仍不存在：manifest 声明即视为已授予（沿用第一阶段口径）。
8. `host.hello` 已带 `theme`。
9. 没有「应用启动自动加载已启用插件」——入口仍是 `PluginHost.Start`（上一支的遗留，不在本支范围）。
10. `ai.chats` 的事件缓冲只在内存（与 Windows 版同一口径）：进程重启后 `events` 从 0 开始；
    对话本身仍在 `ai_chats.json` 里。
11. 插件回合不会实时合并进已打开的 AI 页（页面没有订阅 `ai.event`）；`ai.chats.open` 或重新进页
    会从存档装载。界面的回合与插件回合之间也没有跨组件互斥锁（各自只保证自己不并发）。
12. `ai.chats.send(mode:"steer")` 回 `unsupported`：Linux 的 `AiAgent` 没有中途插话入口；`auto` 在
    同对话正在跑时按 `queue` 处理并如实回 `mode:"queue"`。
  插件卸载/崩溃时 `PluginRuntime` 会 `AbortAll` 该插件所有在跑的 `llm.stream`（当前只有代码，未单独写
  用例；中止路径由 `llm.abort` 用例覆盖）。
13. 预设的工具白/黑名单已按 Windows 口径区分（`builtin:true` 保留内置工具、插件工具走白名单；
    `builtin:false` 只留白名单）；但 Linux 的插件工具表没有 `presetOnly` 标记，带 `presetOnly` 的
    工具仍然在所有对话里可见。
14. 额外模型供应商（`plugins.json.providers`）没有 Linux 实现；`llm.*` 只有 `tipcl`。
15. 插件回合里 `ask_user` 没有接结构化选择回调（`ToolRunner.AskUser` 为空）；写操作确认接的是
    `ui.confirm` 的确认框，用户拒绝即不执行。
16. 本机没有 `secret-tool`，「优先 libsecret」这条路径是用假 runner 验的（命令形状与 stdin 传值
    按 `secret-tool` 的契约实现）；真机装了 libsecret 后走同一条代码。
