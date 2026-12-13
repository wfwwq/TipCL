# TipCL 扩展开发指南

这份指南带你给启动器的**扩展页**加一个「打招呼」按钮。点击它，TipCL 会显示「你好，TipCL！」。不需要安装 Minecraft、登录账号、申请市场条目或配置 API 密钥。

[本地 SDK](../../plugins/sdk/README.md) · [完整示例](../../plugins/examples/hello-ui/) · [界面 API](../plugins/扩展界面API.md) · [声明式扩展](provider-sdk.md)

## 先选一种扩展

| 你想做什么 | 推荐入口 |
| --- | --- |
| 做一组文字卡片、替换启动页资讯或选用内置搜索策略 | [声明式扩展](provider-sdk.md)：ZIP 内只有 `tipcl-plugin.json`，不运行脚本。启用后还要由用户选用。 |
| 响应按钮、增加设置项或给 AI 添加工具 | **Node 扩展**：用下面的 SDK 起步。Avalonia 和传统 Windows WPF 都有 Node 宿主，接口有差异。 |
| 维护已有的 Windows 原生扩展 | [WPF .NET SDK](../../windos/src/TipCL/Core/Plugins/Sdk/PluginSdk.cs)：`runtime: "dotnet"`，需声明 `assembly` 和 `entryType`，不适用于 Avalonia。 |
| 参与维护官方功能包 | [官方扩展包](README.md)：`.tipclx` 与特定主程序、平台和校验目录配套。社区 ZIP 改后缀不能变成官方包。 |

> **安全提示**：Node 扩展能以当前用户的身份读写文件、联网和运行程序。清单权限限制的是 TipCL 提供的接口，不是操作系统沙箱。即使示例只声明 `ui`，宿主也会计入 `system`。只启用你信任且核对过的代码。

## 1. 跑通第一个按钮

下载或克隆本仓库，准备支持扩展的 TipCL 1.4.0+ 桌面版、Node.js 22+ 和 Python 3.9+。命令都在仓库根目录执行；Windows 可把 `python3` 换成 `py -3`。示例没有 npm 依赖。

```sh
node --test plugins/sdk/starter.test.mjs
python3 plugins/sdk/tipcl.py pack plugins/examples/hello-ui
```

第一条命令用两套 Node 宿主脚本测试示例，模拟启动器一侧的响应。它不会启动桌面窗口，仍需手动检查界面。第二条命令生成 `dist/hello-ui-0.1.0.zip`。

1. 打开 **扩展 → 从文件安装**，选择上面的 ZIP，核对名称「问候示例」、版本和权限。
2. 在 **扩展 → 已安装** 找到示例，确认已启用。若显示「需重启」，先重启启动器。
3. 点击扩展页顶部的 **打招呼**。看到「你好，TipCL！」就说明注册、点击和提示都已接通。停用后确认按钮消失，再启用时应只有一个按钮。

无需先安装「开发工具」扩展。它只在你要通过 **扩展 → ⋯ → 开发者** 链接开发目录等场景下才需要。

## 2. 改成你的扩展

```sh
python3 plugins/sdk/tipcl.py init my-greeting
```

打开新建的 `my-greeting/`。如果已经按 SDK 说明创建了同名项目，直接使用它即可。其中的 `tipcl-plugin.d.ts` 给编辑器提供类型提示，运行时由启动器注入 `ctx`。下面两份文件就能组成一个可安装的扩展。

**`tipcl-plugin.json`**：名称可以翻译，ID 是识别安装、配置和更新的稳定标识。下面的 ID 仅作示范，发布前换成自己的唯一 ID。

```json
{
  "id": "my-greeting",
  "name": "我的问候",
  "version": "0.1.0",
  "runtime": "node",
  "main": "index.mjs",
  "engines": { "tipcl": ">=1.4.0", "node": ">=22" },
  "permissions": ["ui"]
}
```

**`index.mjs`**：`apply` 在加载时执行，不是点击时执行。给按钮另传回调，才会在用户点击时显示提示。

```js
/** @param {import('./tipcl-plugin').PluginContext} ctx */
export async function apply(ctx) {
  await ctx.ui.button(
    { id: 'greet', slot: 'plugins.toolbar', label: '打招呼' },
    () => ctx.ui.toast('嗨，今天玩哪个实例？', 'success')
  );
}
```

```sh
python3 plugins/sdk/tipcl.py pack my-greeting
```

安装 `dist/my-greeting-0.1.0.zip`，先停用原示例，避免两个同名按钮混淆。点击新按钮，提示应变为「嗨，今天玩哪个实例？」。

- **清单**：Node 扩展的 `id` 用 2–64 位小写字母、数字、短横线、下划线或点，以字母或数字开头，不要连续用点或以点结尾。避开 `host` 和官方 `tipcl.` 前缀。`version` 用三段语义版本，`main` 指向包内相对路径。声明式扩展的规则更严格，不能套用此模板。
- **打包**：这个工具只打包 ZIP 根目录的 `tipcl-plugin.json` 和 `index.mjs`。同名产物不会被覆盖。再次试验可移走旧 ZIP，发布更新则保留 ID、递增版本号。
- **多文件项目**：自行建一个干净的打包目录，根部放清单和入口，按导入路径放入所需模块与资源。例如入口中有 `import { greet } from "./lib/greet.mjs"`，就要在 ZIP 内保留 `lib/greet.mjs`。只压缩目录中的运行文件，不要打包凭据、个人配置或开发缓存。

## 3. 按需使用 API

| 功能 | 入口 | 清单权限或限制 |
| --- | --- | --- |
| 按钮、提示、确认框 | `ctx.ui.button`、`ctx.ui.toast`、`ctx.ui.confirm` | `ui`；同一扩展内按钮 ID 不得重复 |
| 原生设置项和配置页 | `ctx.settings.section`、`ctx.settings.page`、`ctx.settings.onChange` | 读写本扩展的设置，无需额外权限。见[设置示例](../../plugins/examples/ui-ext-demo/index.mjs) |
| 启动器操作 | `ctx.launcher.call` | `launcher`；方法范围和是否需要确认以宿主为准 |
| AI 工具、预设 | `ctx.tools.register`、`ctx.presets.register` | 分别使用 `ai.tools`、`ai.presets` |
| 会话、模型、本扩展的凭据 | `ctx.get('sessions')`、`ctx.get('llm')`、`ctx.get('credentials')` | 分别使用 `ai.sessions`、`ai.llm`、`credentials`；模型调用可能消耗用户额度 |
| 长任务、存档发现 | `ctx.tasks.start`、`ctx.worlds.list` | 分别使用 `tasks`、`worlds`。见 [Avalonia 宿主 API v2](../plugins/扩展API-v2-能力契约.md)，不要在 WPF 清单里照搬 |
| 窗口浮层 | `ctx.ui.overlay` | `ui.overlay`，仅按 WPF 能力设计。Avalonia 不提供该浮层和旧式 AI 视图标签 |

**查接口时先看目标客户端。** [Avalonia 类型定义](../../src/TipCL.Core/Resources/plugin-host/tipcl-plugin.d.ts)与 [WPF 类型定义](../../windos/src/TipCL/Resources/plugin-host/tipcl-plugin.d.ts)并不相同。Avalonia 可用 `await ctx.capabilities()` 查看宿主支持的方法，它不会授予权限。涉及平台差异时，对照两端的[清单校验（Avalonia）](../../src/TipCL.Core/Plugins/PluginManifest.cs)和[清单校验（WPF）](../../windos/src/TipCL/Core/Plugins/PluginManifest.cs)，不要把类型提示当成实际授权。

## 4. 调试、停用与更新

- **按钮没出现**：先看 **扩展 → 已安装 → 扩展卡片 ⋯ → 查看日志**。检查 Node 版本、入口路径、`apply` 导出、`ui` 授权和按钮 ID。用 `ctx.logger.info('loaded', ctx.id)` 确认入口是否运行，不要记录凭据或用户存档内容。
- **按钮重复或残留**：`await ctx.ui.button(...)` 返回一个撤销函数，正常停用时宿主也会清理注册。自己创建的计时器、监听器要用 `ctx.effect` 登记清理逻辑。例如，创建 `timer` 后，在 `apply` 中写 `ctx.effect(() => () => clearInterval(timer))`。
- **代码改过却没生效**：重新打包、安装并复核授权。Avalonia 的 Node「重载」只重启仍在运行、独占宿主进程且内容未变的已审核扩展，并受忙碌状态等限制。WPF 的 Node、.NET 扩展和开发目录不支持这种热重载；按界面提示重启。
- **需要 npm 依赖**：Avalonia 的 `install.npm` 只接受符合限制的锁文件和官方 npm 源，不能依赖安装脚本。具体见[安装与重载限制](README.md)。本地 ZIP 能安装并不代表已上架市场。

发布给其他玩家前，至少在目标客户端做一次「全新安装 → 启用 → 触发功能 → 停用 → 重新启用 → 更新 → 卸载」。如果只测过模拟宿主，就注明还没做桌面实测。
