# TipCL 时光机（WPF 版）· 使用与移植说明

> 适用：`windos/`（net48 WPF 版）· 2026-12-04 · 分支 `wpf/tm-docs`（= `wpf/tm-core` @198ca71 + 本文）
> 跨平台设计见 `docs/timemachine/`，跨平台实现见 `src/TipCL.Core/Launcher/Rollback/`。
>
> **状态：引擎已移植并通过测试；WPF 界面与启动挂接尚未落地。**
> 第 1 节是用户可见行为的约定——这些行为由引擎保证、跨平台版界面已经在用，但 WPF 版还没有把它们露出来的按钮；
> 第 2 节是 WPF 侧新增的文件、与跨平台版的差异；第 3 节是限制与未做项。
> 出处约定：`路径:行号` 均指本分支的实际文件。

---

## 1. 面向用户

### 1.1 现在能用到什么

**WPF 版目前没有时光机入口，这一节描述的行为在 WPF 上还点不到。** 三条证据：

- 存档管理的世界行只有「备份 / 导出 / 打开 / 装数据包 / 删除」五个按钮（`windos/src/TipCL/Pages/SavesDialog.cs:59-98`），没有「时光机」。
- 全仓库除引擎目录本身外，没有任何地方引用 `RollbackService` 或 `TimeMachine`（`windos/src/TipCL/**/*.cs` 内 grep，引擎目录 `Core/Launcher/Rollback/` 以外零命中）。
- 词表里没有一句时光机界面文案：`zh_CN.json` 中「时光机」「时间线」「自动识别」「精确记录」「撤销上次回滚」均为 0 条；本次只加了引擎产出的 63 条（操作名、备注、写回错误，见 §2.1）。

下面 1.2–1.8 是「界面接上以后用户会看到的行为」，口径与跨平台版一致。每条都能在引擎或跨平台版界面里找到出处。

### 1.2 入口与前提

- 入口沿用跨平台版：**版本管理 → 存档管理 → 世界行「时光机」**（`src/TipCL.App/Pages/Version/TimeMachine/TimeMachineDialog.cs:4`）。WPF 的对应位置就是 `SavesDialog.cs:59-98` 那一排世界行按钮，按钮还没加。
- 只在游戏退出后写存档：回滚前要抢世界的 `session.lock`，抢不到直接报「存档正被游戏占用（session.lock 锁不住），请先退出游戏」（`windos/src/TipCL/Core/Launcher/Rollback/RollbackService.cs:390-395`）。
- 数据是「启动前拍基线、退出后算 diff」：`BeginSession` 启动前给每个世界拍快照（`RollbackService.cs:59-115`），`EndSession` 退出后算 diff、过滤噪声、聚类成操作并落时间线（`RollbackService.cs:117-189`）。WPF 侧没有调用这两个入口——不挂启动流程，界面接上也不会有时间线。
- 开关与保留策略读 `config.json` 的 `timemachine.*`：`enabled`、`keep_sessions`（默认 20）、`keep_days`（默认 30）、`cluster_gap`、`split_min_blocks`、`ai_naming` 等（`RollbackTypes.cs:421-441`）。

### 1.3 时间线怎么读

时间线是两层：**会话 → 操作**。列表只读索引 `timeline.json`，每个会话的逐块明细单独存 `changes/<id>.json`，所以几千个会话也不会把几万条坐标读进内存（`TimelineStore.cs:1-3`）。

- **会话头**：时间范围、`N 个操作 · K 块`、来源标签；如果这一条是回滚，另外加一行「回滚」+ 备注（`TimeMachineDialog.cs:532-561`）。
- **操作行**：勾选框、类别色点、名字、条目数。名字由引擎生成：`建造 · 橡木木板为主 · 400 块`、`农田 · 耕地 · 192 块`、`拆除 · 12 块`；实体是 `实体 · 僵尸 · 3 只`，玩家数据是 `玩家数据 · 2 个文件`（`OperationNamer.cs:15-70`）。
- **条目数口径**：方块按块、实体按只、玩家数据按文件，三者相加才是操作的总条目数（`RollbackTypes.cs:246-248`）。
- **低置信**：`Confidence.Low` 的操作整行变灰；对账发现、日志没记到的变化单独一组「未记录的变化（对账发现，暂不支持回档）」，复选框禁用（`TimeMachineDialog.cs:522`、`:563-571`、`:615`）。
- **右侧俯视预览**：按操作包围盒取景，每列取最高的变化方块、按类别上色，红框标出将被回滚的范围；玩家数据没有空间位置，不画在地图上（`TimeMachineDialog.cs:447-505`、`App/Pages/Version/TimeMachine/TopDownPreview.cs`）。
- **大时间线的取舍**：打开时只预读 4 MB 以内的会话明细、总量预算 12 MB，超出的会话保留索引、点选时再读（`TimeMachineDialog.cs:418-445`）。

### 1.4 来源三档是什么意思

三档写在配置 `timemachine.source`，取值 `auto` / `snapshot` / `companion`，界面上叫「自动 / 自动识别 / 精确记录」（`src/TipCL.App/Pages/Version/TimeMachine/TimeMachineSource.cs:1-3`、`:47-62`）。

| 档位 | 含义 | 会话标签 |
|---|---|---|
| 自动 | 每个会话按它自己的实际来源显示；有可用的伴生日志就用日志，没有就退回快照 | 按实际来源 |
| 自动识别 | 一律按快照 diff 展示（快照来源就是启动前快照 vs 当前世界文件的逐方块比对） | 「自动识别」 |
| 精确记录 | 按伴生模组的日志展示，能到刻、能区分玩家 | 「精确记录」；日志不完整标「部分记录」 |

- 自动档的判定在 `SourceSelector.Select`：注入了模组且日志完整 → 日志；日志不完整 → 日志 + 快照对账补差；日志报错/版本不认识/没注入 → 快照；有日志但没有 Base 快照 → 外部会话（只读）（`Sources/SourceSelector.cs:42-100`）。
- 展示口径只影响「怎么显示」，不改存档、不改来源（`TimeMachineSource.cs:72-77`）。
- 「精确记录」标签会带玩家与开始时间，例如「精确记录 · Steve · 14:03」；「部分记录」是日志不完整（`TimeMachineSource.cs:79-103`）。
- 精确记录要求 Fabric + `runtime/companion/tipcl-companion-*.jar`，缺一个按钮就禁用并给出原因（`TimeMachineSource.cs:105-124`）。
- 日志来源下，实体和玩家数据仍由快照 diff 补成单独的操作（id 形如 `<session>#x1`），因为日志只记方块（`RollbackService.cs:277-288`）。
- **WPF 现状**：`CompanionInjector` / `JournalReader` 的代码在（`Core/Launcher/Rollback/Companion/`），但启动流程没有注入伴生模组、也没有 `runtime/companion` 分发，所以「精确记录」在 WPF 上实际不可用。

### 1.5 冲突怎么处理

回滚不是无脑覆盖，先做**三方比对**：当前世界的值（Head）、操作前（Before）、操作后（After）。

- Head 等于 After → 按计划写回 Before；
- Head 等于 Before → 已经是目标状态，跳过并计入 `AlreadyDone`；
- 两者都不是 → 冲突：这个位置在会话之后又被改过（`RollbackPlanner.cs:41-107`）。

默认策略是 `skip`：冲突格保留现在世界里的样子；`force` 时按 After 覆盖。界面口径是三选一「取消 / 强制写回 / 跳过冲突格（默认）」（`TimeMachineDialog.cs:900-930`）。冲突收集默认上限 5000 处（`RollbackPlanner.cs:20-30`）。

实体按区块 `Entities` 列表比，玩家数据按文件 sha 比，规则相同：Head 是 After 才写、是 Before 算已完成、否则冲突（`RollbackPlanner.cs:108-165`）。

写之前还会再读一次 Head 复核；发现漂移直接中止，要求重新生成计划（`RollbackApplier.cs:73-98`）。

### 1.6 回滚前会备份

`RollbackService.Apply` 的顺序是固定的：**先整档备份 → 再抢 `session.lock` → 最后才动 region**（`RollbackService.cs:379-395`）。顺序反过来会把 `session.lock` 自己锁住，备份的 zip 读不了它。

- 备份调用 `Saves.BackupSave`，是整档 zip，落在实例的 `backups/` 下，文件名形如 `世界名-20261204-193000.zip`（`windos/src/TipCL/Core/Launcher/Saves.cs:142`、`:176-215`）。
- 备份失败直接返回错误，一个区块都不写（`RollbackService.cs:385-389`）。
- 完成提示是「已备份，可在时间线里撤销」（`TimeMachineDialog.cs:967`）。

### 1.7 怎么撤销

**回滚本身也会被登记成一次会话**，所以撤销就是「再回滚一次」：

1. 写回前先拍一份 `before` 快照（`RollbackService.cs:400`）；
2. 写回后对这份快照算 diff，得到一次新会话，标 `IsRollback=true`、`RollbackOf=<被回滚的操作 id>`、备注「这次回滚自身，可撤销」（`RollbackService.cs:419-429`；字段定义 `RollbackTypes.cs:312-314`）；
3. 界面上「撤销上次回滚」= 找到最近一个 `IsRollback` 会话，把它的操作再回滚一次（`TimeMachineDialog.cs:980-996`）。

如果第 2 步失败（异常），引擎会在返回结果里留空 `UndoSessionId` 并写日志，这时只能靠备份 zip 恢复（`RollbackApplier.cs:28-30`、`RollbackService.cs:431-434`）。

### 1.8 实体 / 玩家数据 / 光照的边界

| 对象 | 回滚粒度 | 默认 | 出处 |
|---|---|---|---|
| 方块 | 逐方块 + 方块实体 NBT | 参与 | `RollbackPlanner.cs:41-107` |
| 实体 | 按区块的 `Entities` 列表整体替换；只替换 `Entities` 键，方块、光照等原样保留 | 参与；只动位置/运动的区块算自然变化，不回滚 | `EntityDiff.cs:1-5`、`:24-35`；`RollbackApplier.cs:204` |
| 玩家数据 | `playerdata/`、`advancements/`、`stats/`、`level.dat` 整文件复制（不是 NBT patch） | **不勾选**（会影响玩家本人背包/位置/进度） | `PlayerDataDiff.cs:1-4`、`:106`；`SnapshotStore.cs:218-225`；`RollbackTypes.cs:234-238` |
| 光照/高度图 | 写回区块后删掉每个 section 的 `SkyLight` / `BlockLight` 并置 `isLightOn=0`，让游戏重算 | 自动 | `Anvil/ChunkPostWrite.cs:1-30`、`:57-93`；调用点 `RollbackApplier.cs:168-175` |

补充边界：

- **新生成区块不参与回滚**：diff 只比较两边都存在的区块，只在新世界一侧出现的算新生成（`WorldDiff.cs:2`、`:121-125`）。
- **旧快照不支持实体/玩家数据**：`format=0` 的基线清单没有这些文件，整个 diff 跳过，避免把现有内容全当成「本次新增」（`SnapshotStore.cs:34-38`；`EntityDiff.cs:4-5`；`PlayerDataDiff.cs:3-4`）。
- **光照按方块名近似**：高度图重算依赖「这个方块挡不挡路」的判断，只能按方块名近似，列顶有 ±1 格误差（`Anvil/BlockShapes.cs:9`、`ChunkPostWrite.cs:25-30`）。
- **区块之外的模组数据不保证一致**：引擎只处理 region / entities / playerdata 这些文件（设计约束见 `docs/timemachine/方案总览.md` §6）。

---

## 2. 面向开发者

### 2.1 WPF 侧新增了哪些文件

核心引擎整体放在 `windos/src/TipCL/Core/Launcher/Rollback/`，共 **34 个 .cs**，命名空间 `TipCL.Core.Launcher.Rollback`：

| 目录/文件 | 作用 |
|---|---|
| `RollbackTypes.cs` | 数据模型：`BlockChange` / `EntityChange` / `PlayerDataChange` / `WorldOperation` / `SessionRecord` / `RollbackPlan` / `RollbackOptions` |
| `RollbackService.cs` | 门面：`BeginSession` / `EndSession` / `Analyze` / `Preview` / `Apply` / `Sessions` |
| `SnapshotStore.cs` | 内容寻址快照仓库（`backups/timemachine/<world-id>/`），只复制变化文件，带 GC 与保留策略 |
| `TimelineStore.cs` | 时间线持久化：索引 `timeline.json` + 明细 `changes/<id>.json` |
| `WorldDiff.cs` / `NoiseFilter.cs` | 方块级 diff；作物/树叶/流体/红石/草蔓延等自然变化规则 |
| `ChangeClusterer.cs` / `BlockCategories.cs` / `OperationNamer.cs` / `EntityClusterer.cs` | 聚类、类别表、中文命名 |
| `RollbackPlanner.cs` / `RollbackApplier.cs` / `ChunkRollback.cs` | 三方比对、写回、区块级兜底 |
| `HeadWorld.cs` / `EntityDiff.cs` / `PlayerDataDiff.cs` | 读当前世界、实体 diff、玩家数据 diff |
| `Sources/`（5 个） | `IOperationSource`、来源选择、快照来源、日志来源、对账 |
| `Companion/`（4 个） | 伴生模组注入判定、日志读取、操作切分、世界 id |
| `Nbt/`（2 个）/ `Anvil/`（6 个） | NBT 编解码、区域文件、区块编解码、LZ4、写后修补、方块形状 |
| `Net48Compat.cs` | net48 垫片，见 §2.3 |

另有：

- **9 个测试类**在 `windos/tests/TipCL.Tests/Core/TimeMachine/`：`NbtAnvilTests`、`Lz4Tests`、`Format26Tests`、`ClusterTests`、`SourceSelectionTests`、`ChunkPaletteStyleTests`、`ChunkPostWriteTests`、`EntityPlayerDataTests`、`TimeMachineFlowTests`，共 152 例（§2.4）。
- **词表**：`Resources/locales/zh_CN.json` 与 `en.json` 各 +63 条（0 条删除），`.gz` 已用 `windos/tools/pack-core-resources.ps1` 重新打包（提交 `039bda8`）。

**没有新增的**（同样是事实，别在别处找）：页面/对话框 0 个、启动挂接 0 处、AI/MCP 工具 0 个、命令行工具 0 个、伴生模组 jar 分发 0 处。

### 2.2 和跨平台版是不是同一套逻辑

**是同一套。** 提交 `a52e9bb` 把 `src/TipCL.Core/Launcher/Rollback/` 整体搬到 WPF，命名空间保持不变；跨平台版 33 个 `.cs` 与 WPF 侧同名文件一一对应，WPF 多一个 `Net48Compat.cs`（34 个）。

逐文件 diff 后，逻辑差异只有三类：

1. **BCL 垫片**：net48 没有的 API 用等价实现（§2.3）。
2. **用户可见文案走 `I18nCore.Tr`，且覆盖面比跨平台版大**：跨平台版只有 `OperationNamer` / `PlayerDataDiff` / `RollbackApplier` 三个文件用了 `I18nCore.Tr`；WPF 版扩到 10 个文件（新增 `ChangeClusterer`、`NoiseFilter`、`Companion/OperationSegmenter`、`Sources/CompanionLogSource`、`Sources/Reconciler`、`Sources/SnapshotDiffSource`），把 `建造 · {zh}为主 · {n} 块` 这类模板的 63 条 key 写进两份词表。
3. **5 个测试用 helper 从 internal 改 public**：`ChunkCodec.PackLongs`、`ChunkPostWrite.Pack`、`Lz4Block.XxHash32`、`BlockCategories.WildcardMatch`、`ChangeClusterer.RepairPartnerOperations`；仓库没有 `InternalsVisibleTo`，测试工程要直接调用。

数据格式完全兼容：快照仓库/时间线都落在实例的 `backups/timemachine/<world-id>/` 下（`RollbackService.cs:15`、`SnapshotStore.cs:1-7`），`timeline.json` + `changes/<id>.json` 的结构相同（`TimelineStore.cs:1-3`），方块状态表都叫 `states.idx`。

### 2.3 net48 的 zlib 实现

net48 没有 `System.IO.Compression.ZLibStream`（.NET 6+ 才有），所以 WPF 版在 `Net48Compat.cs:15-85` 自己实现了 RFC1950：

- 写：2 字节头 `CMF=0x78` / `FLG=0x9C` + raw deflate（`DeflateStream`）+ 大端 Adler-32；
- 读：校验压缩方法、头校验（`(CMF<<8|FLG) % 31 == 0`）、拒绝 FDICT，再解 raw deflate，最后比对 Adler-32；头/校验不合法抛 `InvalidDataException`。

调用点在 `Nbt/NbtIo.cs:101-113`（`ReadZlib` / `WriteZlib`）和 `Anvil/RegionFile.cs:348`、`:373`（区块压缩/解压）。跨平台版直接 `ZLibStream`；两边产物都是标准 zlib 流，但**互操作没有在测试里被证明**：`NbtAnvilTests.Nbt_Gzip_Zlib_AndRealLevelDat_RoundTrip`（`NbtAnvilTests.cs:86-99`）只做了 WPF 实现的自往返，那个真实 `level.dat` 分支写死了 `E:\.minecraft\probe\saves\tmtest\level.dat`，文件不存在就直接 return（本机不存在）。

### 2.4 测试覆盖

- 测试工程 `net8.0`，用 `ProjectReference` 引 `net48` 程序集（`windos/tests/TipCL.Tests/TipCL.Tests.csproj:5`、`:23`）。
- 时光机定向：`dotnet test --filter FullyQualifiedName~Core.TimeMachine` → **152 通过 / 0 失败 / 0 跳过**（实测）。
- 全量：`dotnet test windos/tests/TipCL.Tests/TipCL.Tests.csproj` → **1243 通过 / 0 失败 / 8 跳过 / 1251 总计**（29 s，实测）。8 条跳过是既有的 `LayoutCanvasTests` 与 `AiReplayRoutingTests`，与时光机无关。
- 覆盖到：NBT/Anvil 读写、LZ4 区块、26.3 两套维度布局与三种 palette 写法、方块聚类、来源判定、区块写后修补（光照/高度图）、实体与玩家数据 diff、端到端流程（夹具）。
- **没覆盖**：界面、启动挂接、AI 工具、伴生模组注入、真实存档 e2e。后四项在 WPF 侧也还没有实现（§3）。跨平台版的真机验收记录在 `docs/timemachine/实现进度.md` §1、§4。

### 2.5 构建与体积

构建命令（与仓库既有约定一致）：

```
dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1
```

实测（`-t:Rebuild` 全量重编）：**2 个警告 / 0 错误**，两个警告都是既有测试文件 `windos/tests/TipCL.Tests/BridgeMutationAndLaunchGuardTests.cs:34-35` 的 xUnit1031，与时光机无关；产物 `windos/src/TipCL/bin/Release/net48/TipCL.exe` = **6,085,632 B**。红线按 D-19 是 5,757,264 B，**超出 328,368 B**。决策记录见 `windos/DECISIONS.md` D-25。

---

## 3. 已知限制与未做项

1. **WPF 没有时光机界面**：没有页面/对话框、没有时间线、没有俯视预览、没有冲突弹窗、没有「撤销上次回滚」按钮，也没有「AI 助手」那一行输入框。
2. **没有启动挂接**：`BeginSession` / `EndSession` 没有调用方，所以即使界面接上，不挂启动流程也不会产生快照和会话。
3. **「精确记录」在 WPF 上不可用**：没有伴生模组注入，也没有 `runtime/companion` 的分发与探测。
4. **没有 AI / MCP 工具**：跨平台版有 5 个（`src/TipCL.Core/Launcher/Ai/TimeMachineTools.cs`），WPF 版没有对应文件。
5. **没有 CLI**：跨平台版的 `tools/timemachine`（`tipcl-tm`）没有等价物。
6. **冲突弹窗只数方块冲突**：跨平台版用 `plan.Conflicts.Count`，实体冲突（`EntityConflicts`）和文件冲突（`FileConflicts`）没有单独提示（`TimeMachineDialog.cs:900-930`）；WPF 接入时不要照抄这个口径。
7. **光照只能近似**：高度图重算按方块名判断挡不挡路，列顶有 ±1 格误差；真机只在区块结构级验证过，客户端黑块的目视确认没做（`Anvil/BlockShapes.cs:9`、`ChunkPostWrite.cs:25-30`、`docs/timemachine/实现进度.md` §6）。
8. **首拍大存档慢**：第一次要整份复制 region，之后只复制变化的文件，没有 reflink（`SnapshotStore.cs`；`docs/timemachine/实现进度.md` §6）。
9. **旧快照（format=0）不支持实体/玩家数据回滚**，只能回滚方块（§1.8）。
10. **新生成区块不回滚**（§1.8）。
11. **体积超线**：6,085,632 B，超 D-19 红线 328,368 B；本期没有做回收，也没有擅自改红线。
12. **测试是夹具级**：152 例都在测试工程里跑，没有在真实 WPF 存档上做过「回滚 → 进游戏验证」的 e2e。
13. **zlib 互操作未验证**：net48 的 zlib 是自实现，测试只覆盖自往返；读取真实 `level.dat` 的那条分支因为夹具路径（`E:\.minecraft\probe\saves\tmtest\level.dat`）不存在而没有执行，WPF 写出的 zlib 也没有和 .NET 8 的 `ZLibStream` 或游戏本体做过交叉验证（§2.3）。

---

## 4. 复现与自检

```powershell
# 构建（期望 0 错误；2 个既有 xUnit1031 警告；产物 6,085,632 B）
dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1

# 时光机定向测试（期望 152 通过 / 0 失败）
dotnet test windos/tests/TipCL.Tests/TipCL.Tests.csproj --filter "FullyQualifiedName~Core.TimeMachine"

# 全量测试（期望 1243 通过 / 0 失败 / 8 跳过 / 1251）
dotnet test windos/tests/TipCL.Tests/TipCL.Tests.csproj
```

把引擎目录排除后再查界面/启动侧，应当 0 条命中：

```powershell
Get-ChildItem -Recurse windos/src/TipCL -Filter *.cs |
  Select-String -Pattern 'RollbackService','TimeMachine' |
  Where-Object { $_.Path -notlike '*\Rollback\*' }
```

实测 0 条命中，就是本文 §1.1 与 §3 第 1–4 条说的事实。
