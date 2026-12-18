<div align="center">

<img src="windos/docs/icon.png" width="140" alt="TipCL" />

# TipCL

**AI 原生的 Minecraft 启动器**

一句话装模组、诊断崩溃卡顿、备份存档、开房联机——说出来就行

<sub>An AI-native Minecraft launcher for Windows, Linux and macOS</sub>

<br/>

<img src="https://img.shields.io/badge/Windows-7%20%2F%208.1%20%2F%2010%20%2F%2011-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows" />
<img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET Framework 4.8" />
<img src="https://img.shields.io/badge/UI-WPF-6CB33E?style=flat-square" alt="WPF" />
<img src="https://img.shields.io/badge/Linux-Avalonia-FCC624?style=flat-square&logo=linux&logoColor=black" alt="Linux (Avalonia)" />
<img src="https://img.shields.io/badge/MCP-Server-000000?style=flat-square" alt="MCP Server" />
<img src="https://img.shields.io/badge/%E8%AF%AD%E8%A8%80-%E4%B8%AD%E6%96%87%20%7C%20English-F4A93B?style=flat-square" alt="中文 | English" />
<img src="https://img.shields.io/github/v/release/wfwwq/TipCL?style=flat-square&label=Release" alt="Release" />
<img src="https://img.shields.io/badge/license-MIT-2EA44F?style=flat-square" alt="MIT" />
<a href="https://github.com/wfwwq/TipCL/actions/workflows/ci-windows.yml"><img src="https://github.com/wfwwq/TipCL/actions/workflows/ci-windows.yml/badge.svg" alt="CI" /></a>

[界面预览](#-界面预览) · [AI 助手](#-ai-助手) · [功能](#-功能) · [自定义布局](#-自定义布局) · [下载与构建](#-下载与构建) · [MCP Server](#-mcp-server) · [手机同步](#-手机同步) · [扩展系统](#-扩展系统) · [更新机制](#-更新机制) · [安全说明](#️-安全说明) · [社区建议](#-社区建议) · [致谢](#-致谢) · [许可证](#-许可证)

</div>

---

> 本仓库有两个实现：**Windows 桌面版**（在 `windos/`，就是这份 README 介绍的这个）与 **Linux / Avalonia 移植**（在仓库根 `src/`，当前主线）；两者的分工与目录约定见[`docs/AUDIT-NOTES.md`](docs/AUDIT-NOTES.md)。
>
> macOS 预览版从 Linux 主线移植，构建、测试、扩展网页（WKWebView）与出包已在 macOS CI 上跑通，签名/公证与真机点选仍缺；见 [`docs/MACOS.md`](docs/MACOS.md)。

> 审计与核对笔记(两版逐条核对、实现差异表、平台口径、目录与仓库结构、扩展契约、开发者启动参数)已迁至 [`docs/AUDIT-NOTES.md`](docs/AUDIT-NOTES.md)。

> **此分支默认只安装基础功能。** 账号、安装与启动、实例、模组与整合包、基础 AI 与崩溃诊断、普通存档备份和恢复无需扩展。本分支的九个官方扩展分别打包。到 **扩展 → 扩展市场** 按需安装，在 **已安装** 中启用。可即时刷新的扩展无需重启；其余以「需重启」提示为准。[安装与升级说明](docs/extensions/README.md)

## 📸 界面预览

<div align="center">
<img src="windos/docs/ui-audit/hero/launch-light.png" width="640" alt="启动页（浅色主题）" />
</div>

| 下载 | 实例库 | 扩展（旧版界面） |
|:--:|:--:|:--:|
| <img src="windos/docs/ui-audit/hero/download-light.png" width="250" /> | <img src="windos/docs/ui-audit/hero/library-light.png" width="250" /> | <img src="windos/docs/ui-audit/hero/plugins-light.png" width="250" /> |
| **设置** | **启动(深色主题)** | **启动(深色主题 + 实例切换浮层)** |
| <img src="windos/docs/ui-audit/hero/settings-light.png" width="250" /> | <img src="windos/docs/ui-audit/hero/launch-dark.png" width="250" /> | <img src="windos/docs/ui-audit/hero/pop-dark.png" width="250" /> |

> 以上是浅色 / 深色主题下的实际界面，原图在 `windos/docs/ui-audit/hero/`。

## 🤖 AI 助手

TipCL 的 AI 不只是聊天框，它能直接操作启动器：查实例、装东西、改设置、读日志。涉及写入的操作会先征得你同意。

内置 AI 免配置开箱即用:网关有两条线路(国际出口走 Cloudflare 线路,大陆出口走直连线路),启动时按你的**出口 IP 归属**自动择优,当前走的那条在**设置 → AI 助手**里能看到;想固定某一条,可在 `config.json` 里写 `ai_route`(`cf` / `direct` / `auto`)。内置地址与令牌在源码和二进制里都是混淆存放的,不出现明文。

| 你可以这样说 | 它会做什么 |
|---|---|
| “给 1.20.1 Fabric 装上钠和小地图” | 搜索 Modrinth / CurseForge，匹配版本和前置，一起装好 |
| “游戏闪退了” | 读崩溃报告和日志，定位冲突模组，给出一键修复 |
| “好卡” | 看硬件、内存和模组数量，建议优化模组，自动调内存和 GC（Linux 版调的是该实例的内存与 GC，也可以在实例详情 → 设置里手动改） |
| “备份一下我的生存存档” | 打包备份，之后可以随时回滚（回滚前会先备份当前状态） |
| “开个房和朋友联机” | 启动内置 Terracotta，把房间号发给你 |
| “把这张图设成皮肤” | 附上图片即可，支持离线账号 |
| 截图报错界面 | 模型支持视觉时直接看图分析 |
| “把这个整合包升到 1.21” | 逐个查模组有没有目标版本，列出可升级 / 缺失 / 替代建议，确认后复制成新实例再升级，不动原实例（**仅 Linux 版**） |
| 点「启动」 | 启动前 AI 预检 Java、前置模组、加载器和内存，发现问题给出「交给 AI 一键修复」（**仅 Linux 版**，设置里可关） |
| “这个服务器延迟多少” | 查延迟、在线人数和版本，增删游戏内「多人游戏」列表（**仅 Linux 版**） |
| “我的电脑适合什么光影” | 按显卡和内存分低 / 中 / 高配推荐光影和资源包（**仅 Linux 版**） |
| “导出诊断报告” | 把排查过程、日志片段、模组清单和硬件摘要导出成一份报告，自动打码账号令牌和用户名（**仅 Linux 版**） |
| “给我做一个 1.20.1 Fabric 的轻量科技包” | 按主题出候选清单（候选来自 Modrinth 与 CurseForge，每项带理由、前置、冲突提示），确认后建实例、后台整批安装（任务卡逐项显示进度）、预检，最后导出 mrpack 或 CurseForge 整合包；导出前做分发许可检查，禁止分发的模组会拒绝导出，来源不明的 jar 默认不打包（**仅 Linux 版**） |
| “把钻石剑的配方改便宜点” | 安装开发工具扩展后可生成数据包、资源包，装了 KubeJS 时也能写脚本；按 MC 版本对照 `pack_format` 并校验格式，引用的物品 / 方块 ID 命名空间既不是 minecraft 也不是已装模组时会提醒，写完提示你 `/reload` 或 F3+T，没生效时从日志里找加载错误（**仅 Linux 版**） |
| 自己写模组 | 安装开发工具扩展后可使用模组工坊和测试工具（Avalonia 版）。MCP 扩展不向外部客户端提供写操作。 |

- **看图**：自动判断当前模型是否支持多模态，支持选择、粘贴、拖入图片，也可以在设置里手动指定。
- **长期记忆**：跨对话记住你常玩的版本、硬件和偏好，记录保存在本地 `ai_memory.md`，可随时查看和删除。
- **按需加载工具**：只在话题相关时才加载对应工具，省 token，也更准。
- **对外开放**：MCP 连接作为单独的可选扩展提供，详见[接入指南](docs/MCP接入指南.md)。

## ✨ 功能

| | |
|---|---|
| 🎮 **版本安装** | 原版、Forge、NeoForge、Fabric、Quilt、OptiFine，自动选择镜像源 |
| 🧩 **模组与整合包** | Modrinth / CurseForge 搜索安装，mrpack 与 CurseForge 包导入导出，以及[完整客户端 ZIP 导入](docs/FULL-CLIENT-IMPORT.md) |
| 🗂️ **实例与存档** | 多实例隔离、存档管理与备份回滚、Java 自动检测 |
| 👤 **账号** | 微软正版、外置登录（authlib-injector）、离线皮肤 |
| 🌐 **联机** | 内置 Terracotta 局域网联机 |
| 📱 **手机同步** | 可选扩展，需要兼容的手机端服务（见下） |
| 🤖 **AI 助手** | 崩溃诊断、卡顿优化、看图、长期记忆，见[上文](#-ai-助手) |
| 🔌 **扩展系统** | 在同一扩展市场浏览官方功能包和第三方扩展；兼容原有市场索引、界面、启动钩子和 AI 工具接口。见[下文](#-扩展系统) |
| 🏠 **仪表盘首页** | 默认呈现启动横幅、启动配置、快捷入口和新闻；安装布局编辑器后可添加卡片、拖拽和导入导出方案 |
| 🎨 **外观** | 浅色 / 深色主题，中英双语界面 |

> Win7 / 8.1 同样可用：图标用内置字体渲染、图片走纯托管解码，不依赖系统里不存在的新组件（扩展的 Web 界面在 Win7 / 8.1 上会自动改用浏览器打开）。

## 🧱 自定义布局

本分支需先安装并启用 **布局编辑器**。

1.2.0 起窗口长什么样可以自己做主(**布局 v2**):页签顺序、每个页面的区块顺序 / 显隐 / 跨列 / 位置、左右分栏比例、自建区块,全都是一份可读可写的 JSON 文档(`%TIPCL_HOME%\ui_layout_v2.json`),改一下即时保存、没有「保存」按钮 —— 在页面空白处**右键 →「自定义布局...」**即可进入编辑态,拖拽换序、按格缩放;页面支持 **stack / grid / canvas** 三种模式(grid 最高 12 列网格),整机布局可以导出成方案、再导入回来,也可以让 AI 直接排版(每次应用前先存一份「AI 备份 <时间>」方案)。

- 📖 [布局使用指南](docs/布局使用指南.md)—— 完整手册:三个入口、编辑手势、三种模式、分栏比例、整机方案导入导出、自建区块、AI 排版与回退、本版的坑
- ⚡ [布局快速上手](docs/布局快速上手.md)—— 30 秒版 + 手势速查表 + 9 条 FAQ

## 📦 下载与构建

**直接使用**：从下一个版本起，[Releases](https://github.com/wfwwq/TipCL/releases) 会同时提供 `TipCL-wpf.zip`，解压后双击 `TipCL.exe`。**解压目录里的 `official-runtime/` 必须和 exe 放在一起**，那是 38 份随包校验的官方默认规则；只拷 exe 会让 `--composition doctor` 报 38 项 missing。当前线上 `v1.4.0` 的 `TipCL.exe` 是策略机制之前的旧二进制，不含这 38 份文件，不能用来验证组合与插件化能力；需要新行为请按下面的自建步骤生成配对包。运行只需要系统自带的 .NET Framework 4.8。

**自己编译**：需要 .NET SDK 8 和 Python 3.9+。下列命令构建配对的轻量主程序和独立扩展包。

```bat
git clone https://github.com/wfwwq/TipCL.git
cd TipCL
python tools/package-extensions.py wpf
```

构建完跑单元测试（Windows / Linux 上都能跑）：

```bat
dotnet test windos/tests/TipCL.Tests
```

产物在 `windos/src/TipCL/bin/Release/net48/TipCL.exe`，依赖已通过 Costura 打进单个 exe；但官方规则是 exe 旁边的 `official-runtime/`，所以发布时要打成配对压缩包：

```bat
python tools/package-runtime.py windos/src/TipCL/bin/Release/net48/TipCL.exe --wpf-zip dist/TipCL-wpf.zip
```

该命令会把 38 份策略与 exe 一起压入并逐个校验。每次 push 和 PR 都会由 CI 自动构建并跑测试。

**Linux 直接使用**：在同一个 [Releases](https://github.com/wfwwq/TipCL/releases) 下载 `TipCL-linux-x64.AppImage` 或 `tipcl_<版本>_amd64.deb`（x64）：

| 资产 | 安装 / 运行 |
|---|---|
| `TipCL-linux-x64.AppImage` | `chmod +x TipCL-linux-x64.AppImage && ./TipCL-linux-x64.AppImage` |
| `tipcl_<版本>_amd64.deb` | `sudo apt install ./tipcl_<版本>_amd64.deb`（或 `sudo dpkg -i`） |

两个都是**自包含单文件**，机器上不需要装 .NET。数据目录是 `~/.tipcl`，可以用环境变量 `TIPCL_HOME` 指到别处。自更新走 [`update-linux.json`](update-linux.json)：AppImage 能就地替换自己（文件得可写），`.deb` 安装的形态只下载、装好后提示你手动安装。

自己编译 Linux / macOS 的 Avalonia 版：

```bat
python3 tools/package-extensions.py avalonia
```

打包成 AppImage / `.deb` 要 Linux 环境，脚本是 `tools/package.sh` 与 `tools/deb.sh`；1.4.0 发行流程见[发布说明](docs/releases/v1.4.0.md)。

## 🔗 MCP Server

安装并启用 **MCP 连接** 后，在设置里手动开启本机服务。本分支默认不监听端口，不执行旧配置中的外部命令。服务只在本次会话有效，仅允许经确认的只读列表查询。也可按次授权读取指定 HTTPS 服务上的列表。详见[外部工具接入指南](docs/MCP接入指南.md)。

## 📱 手机同步

安装并启用 **手机同步** 后，在设置中输入兼容手机端服务显示的局域网地址和配对码，或使用已授权的 USB 连接。不会自动扫描局域网。AI 只能在本次配对后逐次请求查看存档总数和总大小，不能发起传输。请先确认两端游戏版本兼容；重要存档请先做独立备份。

## 🔌 扩展系统

打开 **扩展 → 扩展市场**，在同一个列表里浏览官方和第三方扩展。点击任意卡片查看详情、来源和权限；返回列表会保留搜索条件。这里的扩展为启动器增加功能，不是装进 Minecraft 的模组。

- **官方扩展**：只有内置目录中的包带「官方」标记。已发布的 v1.4.0 有六个；本预览分支另加分时壁纸、实例图标和简洁布局，需配套的预览启动器。在线版可直接从卡片安装；离线时请解压同一次构建的扩展包，在详情中点「连接离线目录」，选择其中的 `catalog-wpf.json`（传统 Windows 版）或 `catalog-avalonia.json`（Windows 自包含版、Linux、macOS）。也可以点「从文件安装」选择单个 `.tipclx`。安装后需手动启用。禁用和卸载会保留配置与存档。详见[安装、诊断和构建说明](docs/extensions/README.md)。
- **第三方扩展**：在「扩展 → ⋯ → 扩展设置」配置市场索引，或从 zip 安装。只安装可信来源：Node 扩展可以访问本机文件、网络和程序；旧版 .NET/WPF 扩展仅支持 Windows 桌面版。
- **开发与兼容**：`tipcl-plugin.json`、`plugins.json`、原有目录、接口和扩展 ID 无需迁移。启用「开发工具」并重启后，可在「扩展 → ⋯ → 开发者」链接开发目录。参见[界面 API](docs/plugins/扩展界面API.md)、[宿主 API v2](docs/plugins/扩展API-v2-能力契约.md) 和[示例](plugins/examples/ui-ext-demo/README.md)。

## 🔄 更新机制

传统 Windows 桌面版（WPF）通过 [update.json](update.json) 获取已核验的 1.4.0 版 TipCL.exe。旧版 Avalonia 在多个系统上共用 [update-linux.json](update-linux.json)，为避免把 Linux AppImage 推送到其他系统，该清单保持 1.3.0。Windows 自包含版、Linux 和 macOS 请从 [1.4.0 发行页](https://github.com/wfwwq/TipCL/releases/tag/v1.4.0) 手动下载对应平台的文件。

## 🛡️ 安全说明

exe 没有代码签名，首次运行 Windows 可能弹出 SmartScreen 提示，点「更多信息 → 仍要运行」即可。个别杀软会对未签名的单文件程序报启发式误报，源码完全公开，也可以自己编译。

- Windows 的 `TipCL.exe` 与 `TipCL-wpf.zip` 发布时各附同名 `.sha256`（zip 的哈希文件名为 `TipCL-wpf.zip.sha256`）；旧发行页使用汇总的 `SHA256SUMS`。先执行 `Get-FileHash .\TipCL.exe -Algorithm SHA256`，将结果与同一发行版附件核对。自动更新清单只在发行版资产验证后切换。
- Linux 的 AppImage 与 `.deb` 自 v1.3 起每个 Release 都带同名 `.sha256` 附件（格式同 Windows：一行 64 位十六进制），下载后 `sha256sum TipCL-linux-x64.AppImage` 比对即可；v1.2.0 及更早的 Linux 包没有附件，SHA-256 见 Actions 日志。
- Linux 版的微软账号令牌优先存进系统密钥环（GNOME Keyring / KWallet，经 `secret-tool`）；没有密钥环时存到数据目录下权限 600 的 `secrets.json`，`accounts.json` 也收紧到 600。设 `TIPCL_SECRET_STORE=file` 可强制只用文件。

## 💬 社区建议

来自 [LINUX DO](https://linux.do) 等社区的每一条建议都会在这里登记，并标出处理状态；也欢迎直接 [提 Issue](https://github.com/wfwwq/TipCL/issues/new/choose)。

状态说明：✅ 已完成 · 🚧 开发中 · 📋 已采纳待排期 · ⏸️ 暂不考虑（附原因）。目前还没有登记条目 —— 你的建议就是第一条。

## 🙏 致谢

- QQ `368****168`:帮忙测试了正版（微软）验证
- xbly666:发现并且反馈了图标的 bug
- 界面图标字形来自 [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)(MIT)，打包为内置字体 TipCL Icons

## 📄 许可证

[MIT](LICENSE)

---

<div align="center"><sub>Made with ❤️ for Minecraft players · 感谢 <a href="https://linux.do">LINUX DO</a> 社区的支持</sub></div>
