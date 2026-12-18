# 官方扩展包

若要切换页面和业务策略，见[桌面组合预览](composition-preview.md)。组合方案、声明式扩展与官方 `.tipclx` 包是不同的交付形式。

## 给玩家

启动器默认不装官方扩展。账号、版本安装与启动、实例、模组和整合包管理、基础 AI 助手、崩溃诊断、普通存档备份与恢复都在主程序里。

1. 打开 **扩展 → 扩展市场**。可按名称、作者、标签或 ID 搜索，按分类和兼容性筛选，选择推荐排序（默认更新优先）、名称排序或已安装优先。分类旁的数字会随搜索和兼容性筛选变化。只有启动器内置目录中的包带「官方」标记，断网时也能看到。第三方扩展即使使用相同的名字，也不会获得这一标记。
2. 点卡片上的 **安装**，核对来源后再确认。也可以点击卡片空白处或用键盘选中后按 Enter 打开详情。第三方扩展的权限来自索引预览，安装时仍需核对实际清单。点 **返回** 或按 Esc 可回到原来的搜索结果。安装官方包前，在详情和 **包信息** 中核对来源 `wfwwq/TipCL`、版本、宿主 API、平台、能力和 SHA-256。安装方式取决于启动器的构建来源：
   - **已配套发布的发行版或在线预览版**：点 **下载并安装**。只在点击时访问对应的 GitHub 发行版资产或官方预览分支，不从可配置的第三方市场或其镜像取官方包。
   - **离线安装或预览文件暂未上架**：从**生成该启动器的同一轮构建、同一目标**获取扩展包。GitHub Actions 打包的启动器上可点 **获取离线目录** 打开构建记录。登录 GitHub，下载 `tipcl-extensions-<目标>` 产物，解压外层 ZIP，保留里面的 `.tipclx` 原样。在官方包的详情中点 **连接离线目录**，选解压目录内的 `catalog-wpf.json` 或 `catalog-avalonia.json`。只需连接一次，再分别点想用的包的 **安装**。连接目录本身不会安装任何东西。如果构建产物已过期，请换用新构建的整套文件。
   - **单个文件**：用 **从文件安装** 或将 `.tipclx` 拖到扩展页。也可将原名文件放在启动器旁边的 `extensions/`，然后在详情中点 **安装**。放入目录不会自动安装。
3. 打开 **扩展 → 已安装**。这里只显示实际装过的官方包和本机社区扩展，不把市场里可下载的包算作已安装。部分包的确认框提供 **安装并启用**，其余包安装后需在此点 **启用**。启用后，对应功能会即时出现或标为 **需重启**。下表说明每个包的行为。
4. **需要修复** 表示包不匹配、损坏或入口加载失败。重新安装与当前启动器匹配的包。如果是新构建，重新确认启用。不要覆盖原来的数据目录。

| 使用的启动器 | 选择的 Actions 产物 | 目录文件 |
|---|---|---|
| Windows 桌面版（WPF / `TipCL.exe`） | `tipcl-extensions-windows-wpf` | `catalog-wpf.json` |
| Windows Avalonia 版（`TipCL.App.exe`） | `tipcl-extensions-win-x64` 或 `tipcl-extensions-win-arm64` | `catalog-avalonia.json` |
| Linux | `tipcl-extensions-linux-x64` | `catalog-avalonia.json` |
| macOS | `tipcl-extensions-macos` | `catalog-avalonia.json` |

**请按构建匹配扩展。** v1.4.0 最初的目录有 6 个包，后续 `catalog-2a957e2e-*.json` 有 9 个包（含分时壁纸、实例图标和简洁布局）。版本号相同也不能混用不同构建的主程序和扩展。使用新版简洁布局时，请一并更新配套的主程序。

离线目录优先，其次是启动器旁的扩展文件；本地文件损坏、目录过期或目录中缺包时不会自动联网替换。**断开离线目录** 只移除目录关联，不会卸载包，也不会删除下载文件。若要使用更新的目录，先断开旧目录再连接。

| 包 | 启用后的入口 | Avalonia（Windows / Linux / macOS） | Windows WPF |
|---|---|---|---|
| `tipcl.timed-wallpaper` 分时壁纸 | 设置 → 分时壁纸；选本机的日夜图片与时段，暂停恢复原背景 | 即时 | 即时 |
| `tipcl.instance-icons` [实例图标](instance-icons.md) | 实例库 → 实例操作 → 更换实例图标 | 即时 | 即时 |
| `tipcl.simple-layout` [简洁布局](compact-layout.md) | 窗口顶部的「完整 / 简洁」切换；首页卡片单独保存，不改布局方案 | 即时 | 即时 |
| `tipcl.wallpaper` 动态壁纸 | 设置中的场景资源和壁纸选项 | 即时 | 需重启（含视频与沉浸界面） |
| `tipcl.mcp` [只读 MCP](../MCP接入指南.md) | 设置 → MCP Server；启用扩展本身不会打开监听端口 | 空闲时即时 | 空闲时即时 |
| `tipcl.phone-sync` 手机同步 | 设置 → 手机同步；需兼容手机服务和用户确认配对 | 空闲时即时 | 空闲时即时 |
| `tipcl.timemachine` 高级时光机 | 存档管理；普通 ZIP 备份恢复不依赖此包 | 需重启 | 需重启 |
| `tipcl.layout` 深度布局编辑 | 页面右键、设置中的布局选项、方案和自建组件 | 需重启 | 需重启 |
| `tipcl.devtools` 开发工具 | 扩展 → ⋯ → 开发者；模组开发和工坊仅 Avalonia 版支持 | 需重启 | 需重启 |

**重载不是换一份 DLL。** 在「已安装」或详情页点 **重载**，主程序先重新验证相同安装包，再替换当前窗口里可撤销的界面、计时器或资源。禁用或卸载也会撤下这些控件。失败时尝试恢复原界面，不能安全恢复时会提示重启。命令行不会切换另一个正在运行的启动器的界面。MCP 服务正在监听、手机已连接、请求或传输未结束时，请先停止服务、断开连接或等待操作结束；不强行中断。没有可撤销入口的模块不会热拔除，移除后本次会话仍在使用的会显示「已移除，重启后生效」。

扩展包不会自动下载、安装或注入外部 JAR。伴生模组是单独的 Java 项目，不随启动器分发。如需精确记录，请在对应游戏目录的 mods 中自行安装兼容的 Fabric 1.21.1 伴生模组。没有可用日志时使用快照。

**升级不重置原来的设置。** 首次进入本分支也不会因旧配置而自动启用任何官方包。缺包时，相关入口不显示，普通启动与存档功能仍然可用。卸载只删除本机该包的文件、授权标记和生成的缓存；旧配置、玩家文件、存档、配对信息、自定义场景和布局等都保留。官方包不写入第三方扩展的 `plugins/`、`plugins.json` 或 `plugin-data/`。已识别的 v1.4.0 旧包更新前，会把旧字节存进对应宿主扩展目录的 `retained/`。需要恢复旧版时，使用与旧包匹配的启动器，选择该文件重新安装并确认启用。未知哈希不作为可信旧版，不会被用来运行或回退。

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

`list` 和 `doctor` 均输出 JSON Lines，每个扩展一行。前者只报告清单状态，不加载扩展，因此某行 `problem` 非空时仍返回 `0`；后者对已启用包检查程序集与声明的入口类型（不调用入口），发现问题返回 `1`。退出码：成功 `0`，校验或操作失败 `1`，参数错误 `2`。诊断信息仅供本机查看，分享前请检查路径中是否有个人信息。

## 社区扩展：Avalonia 版（Windows 自包含版、Linux、macOS）

- 在扩展市场选社区扩展，也可以从本机安装。安装前查看实际清单、包哈希、权限和依赖；校验 SHA-256 只能说明内容与所选索引一致，不代表社区代码可信。安装、更新、回退后均为停用状态，按依赖顺序逐个检查权限并启用。旧版已有的授权记录保留；只复制到目录、未确认过的扩展不会自动运行。扩展直接使用本机 Node，**仅启用可信来源**。独立进程用于隔离故障，不提供操作系统权限沙箱。
- “版本与运行管理”可固定版本、查看依赖、停用依赖项和回退。最多保留最近三份历史快照；默认只回退代码，可另选恢复数据与配置。由启动器管理的密钥不随快照回退。开发目录链接需要启用开发者工具，不会复制或删除原目录。
- 需要 Node 22+。启动器不会在启动或安装扩展时自动下载 Node。需要时可在该管理界面确认安装兼容版本，仅从 `nodejs.org` 获取并按该站发布的 SHA-256 校验，失败时保留已有版本。配置 `install.npm` 的社区扩展需要 npm v2/v3 锁文件中的 `packages` 清单，仅支持来自 `registry.npmjs.org`、绑定 SHA-512 的普通依赖。不执行 npm 脚本、任意命令或 `migrate` 脚本；依赖本地链接、安装脚本或非标准镜像的包需作者重新打包。
- 扩展可用 `await ctx.capabilities()` 查询本机支持的 SDK、方法及宿主模式。它不授予权限；启动器调用仍需 `launcher` 权限。写入、删除、安装和启动逐次询问；不可读取密钥、任意路径、JVM 参数和启动命令，等待或取消任务只限该扩展经此接口发起的任务。版本设置可读隔离模式、隐藏状态、内存大小，只能改后两项。
- **重载已审核的 Node 扩展**：扩展必须在运行，已核验的文件、清单、版本、权限与宿主模式均未改变，且独占一个宿主进程（独立模式，或共享模式下只有它在运行）。操作前结束相关任务，若有依赖或游戏操作请先安全退出。启动器关闭旧进程、注销旧贡献，再启动相同的已审核内容；失败只尝试一次原内容恢复。文件有改动时，重新安装并审核，不会把新代码当成旧代码执行。
- 传统 Windows WPF 社区运行时和开发目录不支持这种重载，WPF 开发目录的变化只会记录提示。WPF 不会把同一数据目录内 Avalonia 的审核记录当作本机授权。两类启动器的官方包均使用上面的独立校验流程，不使用社区索引、Node 或 npm。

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
- 正式打包流程通过对应的发行版标签传入 `--release-tag <tag>`。主程序优先从 `https://github.com/wfwwq/TipCL/releases/download/<tag>/<file>` 获取该版本的包，最多跟随一次 HTTPS 跳转至 GitHub 资产域名。普通分支推送不会创建发布或上传发行版资产。
- **扩展系统 → 更多（⋯）→ 扩展设置 → 加速镜像**：正式版可单独开启 TipCL-market 的 GitHub raw 或 CNB 备用源，默认均关闭。CNB 不是通用 GitHub 代理；须先同步 `wfwwq/TipCL-market` 的 `official/` 目录到公开 CNB 仓库的 `main` 分支，启用时填写 `组织/仓库`。两种源均读取 `official/<tag>/<file>`（1.4.0 的旧版 1.0.0 包在 `official/v1.4.0/legacy/`）。只有下载中断、超时、HTTP 404/408/429 或服务端错误才按设置次序尝试备用源；不接受镜像重定向，包大小和 SHA-256 必须与主程序内置值一致，校验失败即停止。
- 旧的 ZIP 镜像只代理官方 GitHub 索引已给出 SHA-256 的 TipCL-market 公开社区扩展 ZIP，不再提供索引或校验依据。自定义市场、离线目录、预览包、启动器更新和游戏资源不使用上述备用源。
- 预览分发使用与发行版标签互斥的编译选项 `--preview`。只有 `wfwwq/TipCL` 的 `refactor/desktop-ui-followups` 分支 1.4.0 预览推送构建自动选择该渠道；主分支、PR、标签、手动触发和普通本地构建不自动启用。维护者需把同次构建的原始归档按 SHA-256 命名，放在 `wfwwq/TipCL-market` 的 `extension-previews` 分支 `sha256/<sha256>.tipclx`。仅从该仓库固定的 HTTPS raw 地址读取，不接收自定义域名或跳转。构建脚本本身不会上传任何文件或修改市场索引。未部署时请使用离线目录。
- `python3 tools/verify-extension-packs.py avalonia` 或 `python tools/verify-extension-packs.py wpf` 在对应平台验证九个包、目录、篡改拒绝、从市场按 ID 安装、独立授权和卸载保留数据。跨平台编译 WPF 时可加 `--artifacts-only` 仅检查文件，不代表原生运行通过。
