# Node 插件运行时（Linux 第一阶段：运行时内核）

> 2026-11-30 / 分支 `feat/plugin-runtime-node`
> 目标：让 `runtime:"node"` 的插件在 Linux 上真的跑起来（不含插件网页 UI）。

## 做了什么

| 文件 | 内容 |
|---|---|
| `src/TipCL.Core/Resources/plugin-host/*` | 从 `windos/src/TipCL/Resources/plugin-host/` 复制 12 个平台无关脚本（明文，不含 `.gz`）：`host.mjs` / `host-console.mjs` / `host-loader.mjs` / `host-rpc.mjs` / `host-tools.mjs` / `host-plugin.mjs` / `host-sessions.mjs` / `host-util.mjs` / `host-web.mjs` / `sdk.js` / `sdk-events-worker.js` / `tipcl-plugin.d.ts` |
| `src/TipCL.Core/TipCL.Core.csproj` | 内嵌为 `TipCL.Core.plugin-host.%(Filename)%(Extension)`（与 locales 同一种写法） |
| `src/TipCL.Core/Plugins/NodeRuntime.cs` | Linux 版：`Locate`（`TIPCL_NODE` → PATH → `runtime/node`，`ProbeVersion` 要求 major ≥ 22）、`Download`（npmmirror / nodejs.org 的 `latest-v22.x`，SHASUMS256 校验 sha256，`node-vX-linux-<arch>.tar.gz`，系统 `tar -xzf` 解压）、`ExtractHost`（内嵌脚本按内容哈希释放到 `runtime/plugin-host`，支持 `TIPCL_PLUGIN_HOST_DIR`） |
| `src/TipCL.Core/Plugins/JsonRpcPeer.cs` | NDJSON 双向 JSON-RPC：请求/响应/通知、读线程 + 线程池处理、超时/取消、garbage 回调；未知方法错误码 `-32601` |
| `src/TipCL.Core/Plugins/NodeHostProcess.cs` | node 子进程：`ArgumentList` 传参、stdout 走协议、stderr 按 `[plugin-id]` 分流、退出只报一次、`host.shutdown` 优雅退出；`RestartPolicy`（30 秒 3 次） |
| `src/TipCL.Core/Plugins/PluginRuntime.cs` | 懒启动 `node host.mjs`；`Start` → `plugin.load`；`Stop` → `plugin.unload`；宿主退出 → 插件标 error 并按策略延迟 1 秒重载；宿主 API 最小集（hello/ping/log/config/ui/event）；缺失 Node 时下载便携版 |
| `src/TipCL.Core/Plugins/PluginHost.cs` | `runtime:"node"` → `PluginRuntime`；`.NET` → 「Linux 版暂不支持 .NET 插件（WPF）」；error 状态可被 `Discover/Info` 读回；UI 贡献合并运行时 `ui.register`；日志写入串行化 |
| `src/TipCL.App/**`（5 个页面 + 门面） | 同名 `PluginRuntime` 门面加别名避免与 Core 类歧义；更新「没有插件运行时」的过期文案 |
| `tests/TipCL.Tests/Core/PluginRuntimeTests.cs` | 13 条新用例（见下） |

## 语义

- `PluginHost.Start(id)`：Node 插件 → 宿主子进程真的加载；失败返回 `{ok:false,error}` 并把插件标 `error`。
- `PluginHost.Stop(id)`：先 `plugin.unload`（插件 effect 被 dispose），再落盘 `enabled=false`（`Info` 因此显示 `disabled`，沿用 Linux 既有契约）。
- 宿主崩溃：该宿主上的插件标 `error`；30 秒内第 4 次崩溃放弃自动重启（`HostError` 写明原因），手动 `Start` 会重置策略。
- 没有 Node 22+ 时 `Start` 会下载便携版到 `runtime/node`；下载失败如实返回错误，不假装成功。
- `.NET` 插件：`NoRuntimeReason` 返回「Linux 版暂不支持 .NET 插件（WPF）」。

## 测试

`dotnet test tests/TipCL.Tests --filter "FullyQualifiedName~Plugin"` → **58 通过 / 0 失败**（连跑 8 次稳定）。

- `NodeRuntimeTests`：SHASUMS 选择、平台名、宿主脚本释放（12 个文件 + 哈希命中）、`tar` 布局 + npm 符号链接、`Locate` 顺序与 <22 闸门、`RestartPolicy` 窗口。
- 假宿主（`/bin/sh`，不依赖 Node）：RPC 往返、`[plugin-id]` stderr 分流、退出码只回调一次、load/unload、崩溃 4 次后策略放弃。
- 真 Node：`PluginHost.Start` → 插件 `ctx.logger.info` 落日志、`ui.register` 进 `UiContributions()`、`Stop` 后 effect dispose；插件 `process.exit(1)` → 状态 error、策略停止。机器没有 Node 22+ 时 `return`（xunit 2.x 没有 Skip），CI 不会红。
- 旧用例语义变更（已点名）：`PluginHostTests.StartNodePluginFailsWithDegradedError` → `NodePluginReportsRunnable_DotNetReportsNoRuntime`；`PluginUiTests.NodePlugin_StartReportsNoRuntime` → `NodePlugin_EnableReportsRunnable`。这两条原来断言「Node 插件永远不能跑」。

## 没做（如实）

1. **插件网页界面**：`host-web.mjs` 会起本地 HTTP 服务并给出页面 URL，但应用内没有 CEF/WebKitGTK 承载；页面仍在浏览器打开。
2. **宿主 API 的其余部分**：`llm.*`（模型调用）、`credentials.*`（凭据存储）、`ai.chats.*`（会话）、`tools.register`、`hooks.register`、`launcher.call`、`ui.toast/confirm/prompt/openPage`、`plugin.reload` 等。它们要么需要 Linux 侧还没有的 AI/凭据/工具宿主，要么需要 UI 交互；不能假装成功，所以未实现的方法统一回 `-32601`。
3. **`npm install`**：`install.npm` 的插件依赖还没装（`manifest.NpmInstall` 被读取但没有执行）。
4. **secret 配置项**：没有 `SecretStore`，`config.set` 对 secret 项直接回 `unsupported`，不把密钥明文写进 `plugins.json`。
5. **UI 接线**：已安装页的启用开关仍只落盘（禁用会卸载），不会自动 `Start`；应用启动也不会自动加载已启用插件。第一阶段的入口是 `PluginHost.Start/Stop`。
6. **权限确认流程**：第一阶段把 manifest 里声明的权限视为已授予（`PluginRuntime.RequirePermission` 注释写明），没有「启用前逐项确认」的界面流程。

## 真机证据

见本轮汇报（`node v24.22.3` 系统 Node 启动真插件；另用 `NodeRuntime.Download` 实下 `node-v22.20.0-linux-x64.tar.gz` 并把 `Locate` 指到便携版验证）。
