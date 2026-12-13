# TipCL Node 扩展 SDK

用一个按钮走通创建、打包、安装和点击。示例只声明 `ui`，不需要 npm、编译器或开发者工具扩展。完整权限、调试方式和桌面端差异见[扩展开发指南](../../docs/extensions/develop.md)。

## 创建并安装

准备 Python 3.9+、Node.js 22+ 和 TipCL 1.4.0+。下载完整仓库，在仓库根目录执行（Windows 可将 `python3` 换成 `py -3`）：

```sh
python3 plugins/sdk/tipcl.py init my-greeting
python3 plugins/sdk/tipcl.py pack my-greeting
```

1. 在 TipCL 的「扩展 → 从文件安装」选择 `dist/my-greeting-0.1.0.zip`，核对终端输出的 SHA-256。只安装自己审查过的代码。
2. 确认权限并启用。宿主会自动补上 `system`；权限列表不是操作系统沙箱。
3. 在扩展页工具栏点击「打招呼」，应看到「你好，TipCL！」。入口由启动器调用，不要直接用 Node 运行 `index.mjs`。

## 改成自己的扩展

- `tipcl-plugin.json`：改显示名、说明和版本。项目 ID 用 2 到 64 位小写字母、数字、点、下划线或连字符，首位是字母或数字。工具避开 `host`、`tipcl.` 前缀、连续点及末尾点。
- `index.mjs`：改 `apply(ctx)` 中的标签和点击回调。按钮会随扩展卸载自动注销。
- `tipcl-plugin.d.ts`：创建时复制[仓库中的 Avalonia 类型声明](../../src/TipCL.Core/Resources/plugin-host/tipcl-plugin.d.ts)，供编辑器通过 JSDoc 提示。只面向旧版 WPF 时可换成 [WPF 声明](../../windos/src/TipCL/Resources/plugin-host/tipcl-plugin.d.ts)。类型提示不代表宿主授予了权限。

`pack` 只收录根目录的清单和 `index.mjs`，不执行扩展，不打包类型声明、依赖、资源或其他源文件。需要多文件时请按开发指南自行准备 ZIP。打包器只接受三段数字版本号，不覆盖已有 ZIP；修改后请递增版本号或移走旧包。创建和打包均不会替你安装或启用扩展。

## 验证仓库示例

```sh
node --test plugins/sdk/starter.test.mjs
python3 plugins/sdk/tipcl.py pack plugins/examples/hello-ui
```

第一条命令用仓库里的 Avalonia 和 WPF 两份 Node 宿主加载[原始示例](../examples/hello-ui/index.mjs)，检查注册、点击、重新加载和卸载。测试模拟启动器侧消息，不启动图形界面，也不读取你的新项目。第二条命令生成 `dist/hello-ui-0.1.0.zip`。
