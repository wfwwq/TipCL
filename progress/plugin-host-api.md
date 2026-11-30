# 插件宿主 API（Linux：launcher / events / ui / tools / hooks / plugin / attachments）

> 2026-11-30 / 分支 `feat/plugin-host-api`（基点 `feat/plugin-runtime-node`，PR #15）
> 目标：把 Node 宿主（`host.mjs`）里 `ctx.*` 已经会发的那批请求，接到 Linux 侧真正有的能力上。
> 没有 Linux 对应物的方法如实回错误码，不回「成功」也不回 `-32601` 以外的东西。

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

### 明确不做（继续 `-32601`）

`llm.*` / `credentials.*` / `ai.chats.*` / `presets.*`，以及本层不认识的方法 ——
`PluginHostApi.Handle` 抛 `PluginRpcException.MethodNotFound`（`-32601`）。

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
`SubscriptionsOf(plugin)`、`EmitToPlugins(...)`、`CreateToolExecutor`、`CreateHookHandler`，
以及把 `RequireManifest` / `RequirePermission` 从 private 提到 public。

App 新增：
`src/TipCL.App/Common/Plugins/PluginLauncherBackend.cs`（`IPluginLauncherBackend` → `IApi`）、
`PluginUiBackend.cs`（`IPluginUiBackend` → Toast/Dlg/ShellOpen/Dispatch）、
`PluginHostBridge.cs`（事件桥 + `Init()` 注入后端）。

其它文件的小改动：
`PluginHost`（钩子失败落日志+广播、插件非 running 时清工具/钩子注册、`Publish`/`AnySubscriber`）、
`Tools.SelectToolSchemas`（追加插件工具 schema）、`ToolMeta.Get`（插件工具兜底）、
`ToolRunner`（未知工具判据改 `ToolMeta.Get`、插件工具执行分支）、
`LaunchCore`（三个钩子 + `game.log`）、`App.axaml.cs`（启动时 `PluginHostBridge.Init()`）。

App 门面 `src/TipCL.App/Common/Plugins/PluginRuntime.cs` **没有改动**。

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

## 五、没做到（如实）

1. `ui.overlayUpdate`：Linux 没有浮层宿主 → `unsupported`。
2. 插件网页视图仍只在系统浏览器打开（`Dispatch` 的网页承载还是「openInBrowser」这一档）。
3. `ai.tool.before/after`、`ai.turn.before`：注册回 `unsupported`（AI 执行链未接插件钩子）。
4. `llm.*` / `credentials.*` / `ai.chats.*` / `presets.*`：`-32601`，留给下一支。
5. `tool.execute` 的 `messageText` 传空串（`ToolRunner` 没有这条数据；ChatId 同理，AiAgent 目前也没设）。
6. 图片类工具结果 / `attachments.save` 的附件还不能作为视觉输入回给模型。
7. 权限确认 UI 仍不存在：manifest 声明即视为已授予（沿用第一阶段口径）。
8. `host.hello` 还没带 `theme`：宿主启动时的视图主题用默认深色值，主题改一次之后才会被 `theme.changed` 更新。
9. 没有「应用启动自动加载已启用插件」——入口仍是 `PluginHost.Start`（上一支的遗留，不在本支范围）。
