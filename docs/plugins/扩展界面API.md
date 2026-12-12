# 扩展界面 API（PLUGIN-UI-EXT）

> 本文介绍 TipCL 扩展系统里的第三方扩展，不适用于 Minecraft 模组。清单 `tipcl-plugin.json`、目录 `plugins/` 与 `plugin-data/`、接口和 ID 保持兼容。官方扩展包的安装和校验见[官方扩展说明](../extensions/README.md)。

> 日期：2026-12-05　适用：Windows 版（WPF，`windos/`）与 Linux / macOS 版（Avalonia，`src/`），两版同一份契约。
> 类型定义：`tipcl-plugin.d.ts`（`ButtonSpec` / `SettingsService` 等）。示例扩展：`plugins/examples/ui-ext-demo/`。

本文档覆盖三项能力：

1. **按钮挂载点**：扩展在启动器的任意预留位置加按钮（运行时增删改、点击回调、可拖进自定义布局）。
2. **扩展设置**：扩展声明一份设置 schema，宿主在启动器「设置 → 扩展设置」里原生渲染并持久化，扩展用 `get / set / onChange` 读写。
3. **独立设置界面**：扩展卡片 `⋯` 菜单里的「扩展设置」，由宿主原生渲染（不是 webui）。

---

## 1. 按钮挂载点

### 1.1 权限

需要 manifest `permissions` 含 `ui`（与其他 `ctx.ui.*` 相同，没有新增权限）。

### 1.2 挂载点（slot）一览

| slot | 位置 | 点击时 context 附带 |
|---|---|---|
| `titlebar` | 标题栏右侧（AI 按钮左边，只显示图标） | — |
| `launch.actions` | 启动页「启动」按钮一行 | `instance`、`version` |
| `library.toolbar` | 实例库顶部工具条 | `instance` |
| `library.card` | 实例库当前实例卡片 | `instance` |
| `menu.library.card` | 实例卡片右键 / `⋯` 菜单 | `instance` |
| `instance.toolbar` | 实例详情页顶部 | `instance`、`version` |
| `download.toolbar` | 下载页顶部 | — |
| `plugins.toolbar` | 扩展页顶部 | `tab` |
| `menu.plugins.card` | 扩展卡片 `⋯` 菜单 | `plugin` |
| `settings.toolbar` | 设置页顶部 | `section` |
| `saves.toolbar` | 存档管理对话框顶部 | `instance`、`version` |
| `saves.world.row` | 存档管理的每个世界行 | `instance`、`version`、`world`、`worldDir` 等 |
| `layout` | 不出现在固定位置，只能被用户在布局编辑器里拖进页面 | `page` |

另有 `ai.input`、`menu.world`、`tray` 是保留名：可以注册，当前版本不显示。

两版差异（2026-12-05）：

- Linux / macOS 版暂无 `library.card`（实例库没有与 Windows 对应的单卡片位置），注册不报错，只是不显示；
- Linux / macOS 版的 `settings.toolbar` 在设置页左侧导航「扩展设置」下方，Windows 版在设置页顶部。

规则：

- **未知 slot 会被拒**（`invalid_args`）；某个版本暂时没有这个位置时照样能注册，只是不显示。
- 一个按钮只挂一个位置；要在多处出现就用不同 `id` 各注册一个（见示例扩展的 `counter-launch` / `counter-title`）。
- 所有非菜单类按钮都会出现在布局编辑器「添加 → 扩展按钮」里，可以被拖进自定义布局（块 id `plugin:<扩展>:button:<按钮>`）。
- 扩展停用 / 卸载时按钮自动消失；扩展重新启用后按钮恢复。

### 1.3 静态声明（manifest）

```json
{
  "permissions": ["ui"],
  "contributes": {
    "actions": [
      { "id": "hello", "slot": "launch.actions", "label": "打招呼", "icon": "👋", "tooltip": "示例按钮", "order": 50 }
    ]
  }
}
```

静态按钮被点击时，宿主定向发 `ui.action` 事件，用 `ctx.ui.onAction` 接收。

### 1.4 运行时 API

```js
// 注册（id 在本扩展内唯一，重复 → conflict）；返回值既可 await 也可直接 .dispose()
const reg = ctx.ui.actions.register({
  id: 'count',
  slot: 'launch.actions',
  label: '点我',
  icon: '★',
  tooltip: '点击计数',
  order: 10,
  onClick: async (context) => {
    // context.slot = 被点的位置；其余字段见 1.2 表
    await ctx.ui.toast(`在 ${context.slot} 被点了`);
  },
});

// 改外观：只能改 label / icon / tooltip / order / enabled / visible / badge（id、slot 不能改）
await ctx.ui.actions.update('count', { badge: '3', label: '点了 3 次' });

// 简写：等价于 register({ ...spec, onClick })
ctx.ui.button({ id: 'x', slot: 'layout', label: '布局专用' }, () => ctx.ui.toast('hi'));

// 撤销
reg.dispose();            // 或 await ctx.ui.actions.unregister('count')
```

`ButtonSpec` 字段：

| 字段 | 类型 | 说明 |
|---|---|---|
| `id` | string | 必填，本扩展内唯一 |
| `slot` | string | 必填，见 1.2；一个按钮一个位置，未知位置会被拒 |
| `label` | string | 文字；`titlebar` 只显示图标，文字进 ToolTip |
| `icon` | string | 单个字形字符，或扩展目录内的图片相对路径 |
| `tooltip` | string | 悬停说明 |
| `order` | number | 默认 100，越小越靠前 |
| `enabled` | boolean | `false` = 显示但不可点 |
| `visible` | boolean | `false` = 暂时隐藏 |
| `badge` | string | 角标文字（如计数） |
| `onClick` | function | 点击回调，留在扩展进程里，不发给宿主 |

### 1.5 隔离

- 点击回调在扩展进程里执行，抛异常只会写扩展日志，不会影响启动器。
- 宿主不等待回调返回（不阻塞界面）。

---

## 2. 扩展设置（设置页「扩展设置」）

### 2.1 权限

不需要额外权限：扩展只能读写**自己**的设置值。

### 2.2 注册分区

```js
ctx.settings.section({
  id: 'general',
  title: '演示扩展',
  description: '这些设置保存在启动器里，扩展重启后仍在',
  order: 10,
  fields: [
    { key: 'greeting', type: 'text', label: '问候语', default: '你好', maxLength: 40 },
    { key: 'enabled', type: 'switch', label: '启用按钮', default: true },
    { key: 'times', type: 'slider', label: '重复次数', min: 1, max: 5, step: 1, default: 1 },
    { key: 'mode', type: 'select', label: '模式', options: [{ value: 'toast', label: '弹提示' }, { value: 'log', label: '写日志' }], default: 'toast' },
    { key: 'token', type: 'password', label: '令牌' },
    { key: 'reset', type: 'button', label: '计数', buttonText: '清零', onClick: () => ctx.settings.set('count', 0) },
  ],
});
```

- 设置页左侧导航的「扩展设置」**只在至少一个运行中扩展注册了分区时出现**；扩展停用后它的分区随之消失。
- 也可以在 manifest 里静态声明：`contributes.settingsSections: [ { id, title, fields } ]`。

### 2.3 字段类型

| type | 控件 | 常用属性 |
|---|---|---|
| `switch`（别名 `boolean`） | 开关 | `default` |
| `text`（别名 `string`） | 单行输入 | `placeholder`、`maxLength` |
| `password` | 密码框 | 值存到系统凭据库（SecretStore），界面只显示占位，不回显明文 |
| `textarea` | 多行输入 | `maxLength` |
| `number`（别名 `integer`） | 数字框 | `min`、`max`、`integer` |
| `slider` | 滑块 | `min`、`max`、`step` |
| `select`（别名 `dropdown` / `enum`） | 下拉 | `options`：`['a','b']` 或 `[{value,label}]` |
| `button` | 按钮 | `buttonText`、`onClick` |
| `label` | 只读说明文字 | `label`、`description`（不需要 `key`） |

通用属性：`label`、`description`、`default`、`disabled`。除 `label` 外都必须有 `key`。

### 2.4 读写与订阅

```js
const all = await ctx.settings.get();          // 全部值（含默认值）
const g = await ctx.settings.get('greeting');  // 单个
const cached = ctx.settings.values();          // 最近一次已知值（同步）

await ctx.settings.set('greeting', '嗨');       // 单个
await ctx.settings.set({ times: 3, mode: 'log' }); // 批量

const off = ctx.settings.onChange((e) => {
  // e.source: 'ui'（用户在设置界面改的）| 'plugin'（扩展自己 set 的）
  // e.changes: 这次改了哪些；e.values: 改后的全部值
});
ctx.settings.onChange('greeting', (e) => { /* 只关心一个键 */ });
ctx.settings.onButton('reset', (e) => { /* 等价于字段上的 onClick */ });
```

- 值由宿主持久化（`plugins.json` 里该扩展记录的 `settings`；`password` 进凭据库 `settings:<key>`），扩展重启、启动器重启后仍在。
- 用户在界面里保存时，宿主只接受已声明的字段；`disabled` 字段不能被界面修改；`password` 留占位表示不修改。
- schema 不合法（缺 `key`、未知 `type`、`min > max` 等）时 `section()` 直接抛 `invalid_params`。

---

## 3. 独立设置界面（扩展卡片 `⋯ → 扩展设置`）

```js
ctx.settings.page({
  title: '演示扩展设置',
  description: '这一页由启动器原生渲染',
  width: 520,
  height: 480,
  sections: [
    { title: '外观', fields: [ { key: 'icon', type: 'text', label: '按钮图标', default: '★' } ] },
    { title: '高级', fields: [ { key: 'debug', type: 'switch', label: '调试日志', default: false } ] },
  ],
});
```

- 每个扩展只能有一个设置页面（重复调用即覆盖）。
- `⋯` 菜单里的「扩展设置」**只在扩展正在运行且注册了设置页面时出现**；否则整项隐藏（不显示灰项）。
- 与「配置」的区别：
  - **配置**：扩展声明的配置项（manifest `config` / `credentials`，或扩展自带的设置视图）。
  - **扩展设置**：扩展提供的设置页面（本节 API，宿主原生渲染）。
- 读写方式与第 2 节完全相同（同一份值），设置页面里的字段与分区字段可以共用 `key`。

---

## 4. 网页端（扩展 webui）

扩展自己的网页视图可以通过 `tipcl.settings` 读写同一份值：

```js
const v = await tipcl.settings.get('greeting');
await tipcl.settings.set('greeting', '早');
tipcl.settings.onChange((e) => console.log(e.changes));
```

## 5. .NET 扩展

Windows 版的 .NET 扩展（`IPluginContext`）提供对应能力，参数结构与 JS 版相同（spec 用字典 / 匿名对象传）：

- `ctx.Ui.RegisterAction(spec, onClick)` / `ctx.Ui.UpdateAction(id, patch)`：按钮挂载点，返回值 `Dispose()` 即撤销；
- `ctx.Settings.RegisterSection(spec)` / `RegisterPage(spec)`：设置分区 / 独立设置界面；
- `ctx.Settings.Get()` / `Get(key)` / `Set(key, value)` / `Set(values)` / `OnChange(handler)` / `OnButton(key, handler)`。

Linux / macOS 版目前只支持 Node 扩展。

## 6. 事件（宿主 → 扩展，定向）

| 主题 | 何时 | data |
|---|---|---|
| `ui.action` | 按钮被点 | `{ action, slot, context }` |
| `settings.changed` | 设置值变化 | `{ key?, value?, changes, values, source }` |
| `settings.button` | 设置里的 `button` 字段被点 | `{ key, section, values }` |

SDK 已经把它们包装成 `onClick` / `onChange` / `onButton`，一般不需要直接订阅。
