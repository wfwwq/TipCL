# 其他启动器和基岩版世界（Avalonia）

这组入口属于 Avalonia 主程序。Windows WPF 独立实现未增加这些窗口；原有三端完整客户端 ZIP、Modrinth、CurseForge 导入入口照常保留，见 [完整客户端 ZIP](FULL-CLIENT-IMPORT.md)。

## 从 PCL / HMCL 接入

打开「实例库 → 从其他启动器导入」，或在首次使用向导里选择「查找已有游戏」。自动发现使用常见本地目录和启动器配置；便携版可点「手动选择」选择启动器目录、`.minecraft`、`versions` 或某个具体版本。版本列表以真实的 Java 版本 JSON（含继承链）为准，不执行安装器，也不迁移启动器账号。深度扫描只在你选择范围后进行。自动扫描和深度扫描分别限制为 12,000 和 100,000 个目录，最多展示 512 个实例。

检查版本、资源目录和实际运行目录。PCL 的逐版本隔离、HMCL 的整合包/自定义目录及部分继承设置可以自动识别；有冲突或缺少依据时要手动核对。接入的客户端和模组之后可运行代码，请只使用可信来源。

- **完整实例接入**：只在 TipCL 数据目录登记选中的版本和运行目录，不搬动原文件。不共用 TipCL 的全局模组和依赖缓存，不使用原目录里的 TipCL 启动钩子。之后打开游戏以及修改模组、存档，使用的都是原目录中的数据，另一启动器也能看到。请勿同时打开。升级、补全和卸载版本请回原启动器操作。「移除关联」只移除 TipCL 引用。
- **仅复制内容**：把勾选的模组或 Java 世界从来源复制到 TipCL 管理的目标版本。不同版本/加载器需确认；同名模组跳过，同名世界另存。复制不带入原世界的会话锁和 TipCL 内部记录，拒绝链接及活动世界。复制前请退出游戏。
- **独立客户端或标准包**：需要完全独立的客户端副本时，把完整客户端打包后用「导入整合包」。该入口与外部接入不同，不把客户端 ZIP 当成单个世界。

## 基岩世界

「从其他启动器导入 → 基岩版存档」、存档管理或拖入 `.mcworld` 支持选择世界目录和单个世界的压缩包。原格式复制与转换是两项不同操作：

1. **复制到基岩版**：选择目标 `minecraftWorlds`，保留原格式数据，不需要 Java 或转换组件。不会把 LevelDB 塞进 Java 的 `saves`。同名时另存新目录。
2. **转换到 Java 版**：先安装 Java 版 **1.21.10**，并安装系统级 Java 17+（建议 21）。下载独立的 TipCL 可选转换组件包 `TipCL-bedrock-converter-1.21.0.zip` 并核对 SHA-256，把整个 `tools` 文件夹解压到启动器数据目录，或由管理员放在程序目录下。转换器使用 `tools/bedrock-converter/chunker-cli-1.21.0.jar`。选择目标，阅读限制并勾选确认后才能转换。缺少组件、校验失败、找不到受支持的系统 Java 或未安装匹配的目标版本时不会启动转换。

转换器接受基岩 1.12.0 至 1.21.123 间的部分正式版；具体格式仍需通过 CLI 识别。它在本机保存临时副本，不上传存档，不从网络自动补下载，不启动 Minecraft。只向 CLI 提供 `level.dat` 和 LevelDB 数据文件，不提供包内的脚本、命令行或 Chunker 自定义配置。大世界需要足够的临时空间；源世界上限 64 GiB 和 200,000 个条目，子进程堆上限 1,536 MiB，四小时超时。原存档保持原样。生成结果以新目录写入，检查 `level.dat`、Anvil 区域、坐标和数据版本 4556 后才发布；不支持或无法校验的区域会阻止导入。取消或出错会清理暂存目录。

**这不是无损转换。** 支持的地形、维度、方块和物品会尽量转换；少数方块可能丢失或替换。此版本的 Chunker 支持本地玩家的部分物品，不承诺保留物品组件、末影箱、其他玩家、账号对应、结构、命令/红石行为或附加包。多数实体不会转移，画和物品展示框有部分支持。每个输出目录里的 `tipcl-conversion-report.json` 记录各维度的输出区块数、本地背包条目数和映射警告数；这些是输出检查，不是源与目标完全一致的证明。请保留原档。

## Reproduce and verify the optional local component

- [Microsoft Learn overview](https://learn.microsoft.com/en-us/minecraft/creator/documents/chunkeroverview?view=minecraft-bedrock-stable) identifies the third-party project. [Pinned Chunker source](https://github.com/HiveGamesOSS/Chunker/tree/50aaf6d82e8b68929279161b790d95fdddfe0a40) and [release 1.21.0](https://github.com/HiveGamesOSS/Chunker/releases/tag/1.21.0) govern the adapter. No converter binary is stored in this repository.
- `python3 tools/stage-bedrock-converter.py --output <empty-directory>` downloads the exact official JAR at build time only. Supply `--jar <cached-file>` to stage offline and `--archive <zip-file>` to create the optional component ZIP. Ship the entire generated `tools/bedrock-converter/` including its MIT, Apache and native license notices. The embedded SHA-256 pin is `63148e587f5ee5a2ca7ebae1079b235c82ae4d1eff8f7a8a8a3398332513dda6`; adjacent `engine.json` is informational and cannot grant trust.
- The adapter runs only an OS-installed Java from `/usr/lib/jvm`, `/Library/Java/JavaVirtualMachines`, or recognized vendors under Windows Program Files. A PATH entry, a game-bundled JVM, a launcher preference or a world file cannot nominate a worker. Linux was exercised with OpenJDK 21; macOS and Windows require on-device validation.
- Ordinary offline tests: `dotnet test tests/TipCL.Tests/TipCL.Tests.csproj --filter "FullyQualifiedName~LauncherImport|FullyQualifiedName~FullClient"`. The real CLI test is opt-in. Set `TIPCL_CHUNKER_TEST_JAR` to the pinned JAR and `TIPCL_CHUNKER_TEST_WORLD` to the upstream [BEDROCK_R20_80.zip test world](https://github.com/HiveGamesOSS/Chunker/blob/50aaf6d82e8b68929279161b790d95fdddfe0a40/cli/src/test/resources/integration/worlds/BEDROCK_R20_80.zip) (SHA-256 `7ea33be4ce3881c6256a379d48d1c4f6b575d645c46e861f0ea5ba73dd8acea3`). Tests never fetch files or run a game.
