# 官方扩展包

## 给玩家

启动器默认不装官方扩展。账号、版本安装与启动、实例、模组和整合包管理、基础 AI 助手、崩溃诊断、普通存档备份与恢复都在主程序里。

1. 打开 **扩展 → 扩展市场**。可按名称、作者、标签或 ID 搜索，按分类和兼容性筛选，选择更新优先、名称排序或已安装优先。分类旁的数字会随搜索和兼容性筛选变化。只有启动器内置目录中的六个包带「官方」标记，断网时也能看到。第三方扩展即使使用相同的名字，也不会获得这一标记。
2. 点击卡片或用键盘选中后按 Enter 打开详情。第三方扩展的权限来自索引预览，安装时仍需核对实际清单。点 **返回** 或按 Esc 可回到原来的搜索结果。安装官方包前，在详情和 **包信息** 中核对来源 `wfwwq/TipCL`、版本、宿主 API、平台、能力和 SHA-256。安装方式取决于启动器的构建来源：
   - **已配套发布的发行版或在线预览版**：点 **下载并安装**。只在点击时访问对应的 GitHub 发行版资产或官方预览分支，不从可配置的第三方市场或其镜像取官方包。
   - **离线安装或预览文件暂未上架**：从**生成该启动器的同一轮构建、同一目标**获取扩展包。GitHub Actions 打包的启动器上可点 **获取离线目录** 打开构建记录。登录 GitHub，下载 `tipcl-extensions-<目标>` 产物，解压外层 ZIP，保留里面的 `.tipclx` 原样。在官方包的详情中点 **连接离线目录**，选解压目录内的 `catalog-wpf.json` 或 `catalog-avalonia.json`。只需连接一次，再分别点想用的包的 **安装**。连接目录本身不会安装任何东西。如果构建产物已过期，请换用新构建的整套文件。
   - **单个文件**：用 **从文件安装** 或将 `.tipclx` 拖到扩展页。也可将原名文件放在启动器旁边的 `extensions/`，然后在详情中点 **安装**。放入目录不会自动安装。
3. 点 **启用**，重启。**禁用** 或 **卸载** 后也请重启。已经运行的界面、后台任务和会话不会被热拔除。
4. **需要修复** 表示包不匹配、损坏或入口加载失败。重新安装与当前启动器匹配的包。如果是新构建，重新确认启用。不要覆盖原来的数据目录。

| 使用的启动器 | 选择的 Actions 产物 | 目录文件 |
|---|---|---|
| Windows 桌面版（WPF / `TipCL.exe`） | `tipcl-extensions-windows-wpf` | `catalog-wpf.json` |
| Windows Avalonia 版（`TipCL.App.exe`） | `tipcl-extensions-win-x64` 或 `tipcl-extensions-win-arm64` | `catalog-avalonia.json` |
| Linux | `tipcl-extensions-linux-x64` | `catalog-avalonia.json` |
| macOS | `tipcl-extensions-macos` | `catalog-avalonia.json` |

如果你用的是 `TipCL 1.4.0 candidate` 工作流中的预发布主程序，请在**同一次构建**中选择 `rc140-wpf` 或 `rc140-avalonia`，不要混用上表的常规 CI 产物。

离线目录优先，其次是启动器旁的扩展文件；本地文件损坏、目录过期或目录中缺包时不会自动联网替换。**断开离线目录** 只移除目录关联，不会卸载包，也不会删除下载文件。若要使用更新的目录，先断开旧目录再连接。

| 包 | 内容 | 安装后入口 |
|---|---|---|
| `tipcl.timemachine` | 细粒度回档、变化预览、伴生记录 | 存档管理；普通 zip 备份与恢复不依赖此包 |
| `tipcl.layout` | 深度布局编辑、方案和自建组件 | 页面右键、设置中的布局选项 |
| `tipcl.wallpaper` | 动态壁纸、场景资源和时段配置 | 设置中的壁纸选项 |
| `tipcl.devtools` | 扩展开发面板、日志、开发目录；Avalonia 版还提供模组开发和工坊 | 扩展 → ⋯ → 开发者 |
| `tipcl.mcp` | 逐次确认的本机只读 MCP 服务和一次性 HTTPS 列表读取，连接与授权说明见[指南](../MCP接入指南.md) | 设置中的 MCP 开关 |
| `tipcl.phone-sync` | 与已配对的手机端同步存档，需要兼容的手机服务。AI 仅能在逐次确认后读取默认目录的存档总数和总大小 | 设置中的手机同步 |

扩展包不会自动下载、安装或注入外部 JAR。伴生模组是单独的 Java 项目，不随启动器分发。如需精确记录，请在对应游戏目录的 mods 中自行安装兼容的 Fabric 1.21.1 伴生模组。没有可用日志时使用快照。

**升级不重置原来的设置。** 首次进入本分支也不会因旧配置而自动启用任何官方包。缺包时，相关入口不显示，普通启动与存档功能仍然可用。卸载只删除本机该包的文件、授权标记和生成的缓存；旧配置、玩家文件、存档、配对信息、自定义场景和布局等都保留。**已安装** 与 **扩展市场** 继续管理原来的第三方扩展，不改动 `plugins/`、`plugins.json`、`plugin-data/` 和 `tipcl-plugin.json`。

## 离线诊断和部署

可用 `TIPCL_HOME` 隔离测试数据。示例为 Avalonia 编译产物；已打包程序直接将命令前缀换成对应可执行文件。Windows 图形应用可通过进程重定向捕获标准输出和退出码。

```sh
app=src/TipCL.App/bin/Release/net8.0/TipCL.App.dll
dotnet "$app" --extensions list
dotnet "$app" --extensions market
dotnet "$app" --extensions connect dist/extensions/avalonia/catalog-avalonia.json
dotnet "$app" --extensions install tipcl.layout
dotnet "$app" --extensions disconnect
dotnet "$app" --extensions enable tipcl.layout
dotnet "$app" --extensions doctor
dotnet "$app" --extensions disable tipcl.layout
dotnet "$app" --extensions uninstall tipcl.layout
```

`market` 不联网，列出当前构建支持的官方包、下载源和本地目录状态。`connect` 只记录已校验的本地目录文件路径；`install ID` 使用已连接或邻近的本地包，无本地来源时才可能按编译时指定的地址下载。仍可用 `install FILE.tipclx` 直接安装单个文件。

`list` 和 `doctor` 均输出 JSON Lines，每个扩展一行。前者不加载扩展；后者对已启用包检查程序集与声明的入口类型，不调用入口。退出码：成功 `0`，校验或操作失败 `1`，参数错误 `2`。诊断信息仅供本机查看，分享前请检查路径中是否有个人信息。

## 社区扩展：Avalonia 版（Windows 自包含版、Linux、macOS）

- 在扩展市场选社区扩展，也可以从本机安装。安装前查看实际清单、包哈希、权限和依赖；校验 SHA-256 只能说明内容与所选索引一致，不代表社区代码可信。安装、更新、回退后均为停用状态，按依赖顺序逐个检查权限并启用。旧版已有的授权记录保留；只复制到目录、未确认过的扩展不会自动运行。扩展直接使用本机 Node，**仅启用可信来源**。独立进程用于隔离故障，不提供操作系统权限沙箱。
- “版本与运行管理”可固定版本、查看依赖、停用依赖项和回退。最多保留最近三份历史快照；默认只回退代码，可另选恢复数据与配置。由启动器管理的密钥不随快照回退。开发目录链接需要启用开发者工具，不会复制或删除原目录。
- 需要 Node 22+。启动器不会在启动或安装扩展时自动下载 Node。需要时可在该管理界面确认安装兼容版本，仅从 `nodejs.org` 获取并按该站发布的 SHA-256 校验，失败时保留已有版本。配置 `install.npm` 的社区扩展需要 npm v2/v3 锁文件中的 `packages` 清单，仅支持来自 `registry.npmjs.org`、绑定 SHA-512 的普通依赖。不执行 npm 脚本、任意命令或 `migrate` 脚本；依赖本地链接、安装脚本或非标准镜像的包需作者重新打包。
- 扩展可用 `await ctx.capabilities()` 查询本机支持的 SDK、方法及宿主模式。它不授予权限；启动器调用仍需 `launcher` 权限。写入、删除、安装和启动逐次询问；不可读取密钥、任意路径、JVM 参数和启动命令，等待或取消任务只限该扩展经此接口发起的任务。版本设置可读隔离模式、隐藏状态、内存大小，只能改后两项。
- 传统 Windows WPF 版仍使用原社区扩展运行时。两类启动器的六个官方包均通过上面的独立校验流程，不使用社区索引、Node 或 npm。

## 从源码构建

需要 .NET 8 SDK 和 Python 3.9+。启动器项目不引用扩展项目。单独用 `dotnet build` 可以开发、测试主程序；全新检出没有校验目录，不会接受未知扩展。要生成可安装的官方包与配对的主程序：

```sh
python3 tools/package-extensions.py avalonia
python3 tools/package-extensions.py wpf
```

每条命令先编译相应平台的独立项目，生成 `dist/extensions/<target>/*.tipclx` 和 `catalog-<target>.json`，再将相同的目录字节与 SHA-256 清单嵌入最终的 Release 主程序。程序位于 `src/TipCL.App/bin/Release/net8.0/` 或 `windos/src/TipCL/bin/Release/net48/`。如需另做 `dotnet publish`，在同一检出里执行，不要在两步之间清空 `obj/Release`。修改扩展代码后要重新打包。测试项目直接引用各包以便独立测试，发行的主程序不包含这些程序集。

- `extensions/<id>/manifest.json` 声明版本、宿主 API、目标平台、能力和各宿主上允许的入口类型。归档只含清单、对应 DLL 及显式 `assets/`，不含整个构建目录或运行时。
- `shared/Extensions/` 同时编入 Avalonia Core 与 WPF；`shared/ExtensionUi/` 同时编入两个界面。
- 扩展包安装在 `<TIPCL_HOME>/extensions/<target>/`。先按宿主内置哈希校验，再解析归档；加载时基于相同的已验证内存字节，不从第三方扩展目录探测 DLL。启用标记绑定包哈希。安装使用同目录临时文件原子替换，校验失败不覆盖上一份包。**哈希绑定不是代码沙箱，也不能代替对主程序来源的信任。**
- 原扩展 API 中有 `launcher` 权限的扩展可调用 `await ctx.launcher.call("extension_capabilities")`，读取本次会话已启用的官方包 ID、版本、宿主 API 版本和能力标识。不暴露停用包、个人路径、配置、诊断或凭据，也不提供远程安装和启停接口。

### 官方分发边界

- 默认构建只查本地文件。对照 `catalog-<target>.json` 校验版本、宿主与目标信息；内置目录和引导程序内的哈希必须一致。外部目录必须逐字节等于内置目录，且不能添加新来源或下载地址。第三方索引继续使用原有的 schema 1 和扩展 ZIP，不接受它提供的同 ID 官方包。
- 正式打包流程通过对应的发行版标签传入 `--release-tag <tag>`。对应主程序只会从 `https://github.com/wfwwq/TipCL/releases/download/<tag>/<file>` 获取该版本的包，最多跟随一次 HTTPS 跳转至 GitHub 资产域名。普通分支推送不会创建发布或上传发行版资产。
- 预览分发使用与发行版标签互斥的编译选项 `--preview`。只有 `wfwwq/TipCL` 的 `refactor/optional-extensions` 分支 1.3.0 预览推送构建自动选择该渠道；主分支、PR、标签、手动触发和普通本地构建不自动启用。维护者需把同次构建的原始归档按 SHA-256 命名，放在 `wfwwq/TipCL-market` 的 `extension-previews` 分支 `sha256/<sha256>.tipclx`。仅从该仓库固定的 HTTPS raw 地址读取，不接收自定义域名或跳转。构建脚本本身不会上传任何文件或修改市场索引。未部署时请使用离线目录。
- `python3 tools/verify-extension-packs.py avalonia` 或 `python tools/verify-extension-packs.py wpf` 在对应平台验证六个包、目录、篡改拒绝、从市场按 ID 安装、独立授权和卸载保留数据。跨平台编译 WPF 时可加 `--artifacts-only` 仅检查文件，不代表原生运行通过。
