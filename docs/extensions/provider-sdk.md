# 用声明式扩展替换默认内容

这套接口面向支持组合功能的 TipCL 桌面构建。**安装、授权、选用是三个不同的步骤。**
一个扩展可以提供多个选项，用户可以只选其中一个。扩展不能自己切换默认项。
示例不包含脚本，不需要 Node，也不是官方可执行扩展包 `.tipclx`。

## 两分钟试用

1. 查看 [阅读角清单](../../plugins/examples/reading-desk/tipcl-plugin.json)。从仓库根目录打包：

   ```sh
   cd plugins/examples/reading-desk
   python3 -m zipfile -c ../reading-desk.zip tipcl-plugin.json
   ```

2. 在 **扩展系统 → 从文件安装** 中选择生成的 ZIP，核对名称、来源和权限。安装后保持禁用。
3. 在 **已安装** 中启用「阅读角」，确认 `slot.launch.news` 和 `service.news`。首次启用只会提供选项。
4. 选 **选用 · 启动页资讯**，回到启动页查看实例库和下载入口。仅替换这个位置，不改变新闻加载策略。
5. 选 **选用 · 新闻加载方式** 才会让新闻服务只用缓存；没缓存时不会为此联网。两个选项可分开恢复。
6. **阅读角 → ⋯ → 配置**，取消「显示下载页入口」并保存。宿主重新绑定视图，只保留实例库入口。
7. 点击对应的 **恢复默认** 清除选择。也可以直接禁用或卸载，宿主会撤销该扩展的全部注册。若未先恢复默认，原来明确选过的版本可能在重新授权并启用后再次生效。

示例在本地导入即可，不需要发布到市场。共享主目录时请用安装它的版本管理扩展；Avalonia 与旧版 WPF 不相互承认安装授权。

## 清单契约

ZIP 根目录只放一个 UTF-8 编码的 `tipcl-plugin.json`，最大 64 KiB；不打包文件夹、链接、图片、依赖或可执行文件。不使用开发链接。字段和类型见 [声明文件](../../src/TipCL.Core/Resources/plugin-host/tipcl-plugin.d.ts) 中的 `DeclarativeManifest`。

- `runtime` 固定为 `declarative`。使用 2–54 位小写字母、数字、点、下划线或短横线作为 `id`，以字母或数字开头和结尾。不能使用 `host`、连续点或 `tipcl.` 前缀。宿主生成 `community.<id>` 身份，不能在清单中自定来源、注册名或官方标记。
- `version` 为稳定三段版本，例如 `1.0.0`。可加 `name`、`author`、`description` 和 `engines.tipcl`。不接受重复 JSON 键、未知字段、入口脚本、WebView、安装命令或二进制模块。
- `contributes.providers` 包含 1–8 个不同的选项。每个选项须有 `capability`；`permissions` 必须与这些键一一对应，不可多报、少报或添加 `system`。没有默认实现的界面不会自动激活替换项。
- 可为每个选项添加 `"requires": ["service.news@1.0.0"]`。最多 6 个不同的能力依赖，必须精确匹配版本，不接受范围、自依赖或循环。缺失依赖不会触发自动安装。
- 偏好通过宿主选择保存。示例选项的完整版本引用是 `community.reading-desk@1.0.0`。更新安装后需重新授权；改动已审核的文件不能通过「重载」生效。安全模式不注册替换项。

| 能力 | 声明内容 |
| --- | --- |
| `page.launch`、`page.library`、`page.instance`、`page.download`、`page.ai`、`page.multiplayer`、`page.tasks` | 用纯文本卡片展示替代页。不能替换账户、设置、扩展管理、权限弹窗。 |
| `slot.launch.news`、`slot.download.sources` | 只更换指定区域的卡片。 |
| `service.news` | `"policy": "cacheOnly"`；不提供自定义地址。 |
| `service.download.search` | `"policy": "modrinth"` 或 `"policy": "curseforge"`，只控制自动搜索的内置来源，不向扩展传递搜索词。 |

页面和区域都需要 `title`、`cards`。每项 1–8 张卡片，至少一张无条件显示。标题最长 64 个字符，卡片正文 `text` 最长 320 个字符。可选的 `route` 只能是表中七个页面去掉 `page.` 后的标识。渲染和导航完全由宿主处理，纯文本不能嵌入链接操作、输入框或命令。

可声明最多 8 个布尔配置项。例：`"config": {"showDownloads": {"type":"boolean","label":"显示下载页入口","default":true}}`。在某张卡片上设置 `"when":"showDownloads"`，仅在该值为真时显示。不能把配置键当表达式、文件名或密钥。

## 现有 Node 扩展

只需要视图或内置策略时，优先使用上面的纯数据格式。**Node 扩展仍然拥有完整电脑权限，可以读写文件、联网、运行程序。独立进程不是安全沙箱。**

Avalonia 可为受信任、已安装并逐项批准的 Node 扩展读取同样的静态 `contributes.providers`。需本机已有兼容 Node（22+），使用独立进程；不能用开发链接、安装脚本、跨扩展对象依赖。即便作者漏写，宿主也会要求 `system` 权限。只有声明并获准的能力才能通过以下只读接口查询。普通 Node 扩展不需要更改。

```ts
// 仅适用于已经声明并获准提供 service.download.search 的扩展
const status = await ctx.composition?.describe("service.download.search");
// capability, provider, version, hostVersion (当前生效的能力版本或 null), selected
```

该接口不能选择提供方、替换授权、枚举其他扩展或提交动态界面。提供项在宿主验证加载完成后才注册；进程退出、停用和卸载都会撤销。旧版 WPF 仅接受上述声明式替换，不把旧的 Node 或 .NET 扩展当作具备同等核验的提供方。
