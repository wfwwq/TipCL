# 时光机（Time Machine）实施计划

> 设计稿：[timemachine-design.md](timemachine-design.md)（v0.1，路线 A：纯启动器实现）
> 本文件是实施口径：分波次、文件边界、共享数据模型、验收命令。设计与实现冲突时以设计稿为准，本文件补充设计稿没写死的部分。

## 0. 环境与命令

- 仓库：`/workspace/TipCL`，工作分支 `feat/timemachine`（已推送 origin）。
- .NET SDK 8 已装在 `/usr/local/bin/dotnet`（`dotnet --version` = 8.0.428）。
- 构建：`dotnet build TipCL.Linux.sln -c Debug --nologo -v q`（0 error 才算过；warning 不强制清零，但新增文件不应引入新 warning）。
- 测试：`dotnet test tests/TipCL.Tests/TipCL.Tests.csproj -c Debug --nologo -v q --filter "FullyQualifiedName~Rollback"`；全量测试去掉 `--filter`。
- 测试必须离线、确定、不读真实用户目录（沿用 `tests/TipCL.Tests/TestIsolation.cs` / `GlobalStateCollection` 的口径，涉及进程级静态状态时挂 `[Collection("GlobalState")]`）。
- 不引第三方 NuGet 包；JSON 走 `PyJson` / `PyDict`，不要引 Newtonsoft/System.Text.Json 以外的包（System.Text.Json 已被测试工程使用，Core 侧优先 `PyJson`）。

## 1. 代码约定（照仓库现状）

- 注释与用户可见文案用**中文**；文件头写一段「这个文件干什么 / 与设计稿哪一节对应」的说明（照 `SaveBackups.cs`、`GameProcess.cs` 的写法）。
- 命名照 .NET 常规：类型/方法 PascalCase，私有字段 `_camel`（老文件有 `_snake`，新文件统一 `_camel`）。
- 不用 `#region`；不用 `var` 以外的花活；一行一个判断优先早返回。
- Core 层可移植性：只依赖 `System.*`（net8.0 子集），不要用 `System.IO.Compression.ZLibStream` 之外 net48 没有的类型；`Span`/`stackalloc` 可以用但不要作为公开 API 的一部分。
- 任何写盘操作必须：先写临时文件 → `Flush(true)`（fsync）→ 原子替换（`Utils.OsReplace` 或 `File.Move(..., overwrite: true)` 的跨平台封装）。
- 对外入口返回 `PyDict`/`List<object>`，与 `Saves`/`Worlds` 一致，方便 App 的 `InProcessApi` 和 AI 工具直接转发。

## 2. 共享数据模型（Wave 1 建立，后续波次只增不改）

文件：`src/TipCL.Core/Launcher/Rollback/RollbackTypes.cs`

```csharp
namespace TipCL.Core.Launcher.Rollback;

/// 一个维度。RegionRoot 是相对世界目录的 region 目录，例如 "region" / "DIM-1/region" /
/// "DIM1/region" / "dimensions/<ns>/<name>/region"。
public sealed class DimensionInfo { public string Id; public string RegionRoot; public string DisplayName; }

/// 一个方块坐标变化。Dim 是 DimensionInfo 在会话里的索引；Before/After 是 BlockStateTable 的 id。
/// Before == After 不会出现在结果里。整段缺失（1.18 前没 section）按 air 处理。
public readonly struct BlockChange
{
    public readonly int Dim;
    public readonly int X, Y, Z;
    public readonly int Before, After;
}

/// 方块实体变化（箱子内容、告示牌文字等）。Before/After 为 null 表示该坐标原来/现在没有方块实体。
public sealed class BlockEntityChange { public int Dim; public int X, Y, Z; public NbtCompound? Before; public NbtCompound? After; }
```

其余模型（`WorldSession`、`WorldOperation`、`RollbackPlan`、`ConflictInfo`、`BoundingBox`）在 Wave 3 落 `RollbackTypes.cs`，字段以设计稿 §3/§9.5/§11 为准；JSON 序列化用 `PyDict` 手工组装，不做反射序列化。

**会话存储格式（Wave 2 定稿）**：

```
<实例>/backups/timemachine/<世界目录名>/
  objects/<xx>/<sha256>.mca        # 内容寻址的 region 文件
  sessions/<sessionId>.json        # 会话清单：时间、DataVersion、基线文件表、操作摘要（不含逐方块数据）
  sessions/<sessionId>.changes.bin # 逐方块变化（二进制，见下），只有完整会话才有
  timeline.json                    # 会话索引（id、时间、操作数、方块数、是否有回滚记录）
```

`changes.bin` 记录格式（小端，自行实现 `BinaryWriter` 等价物；用 `BinaryWriter` 即可）：
`magic "TMCH" | version u16 | dimCount u16 | dims... | opCount u32 | per-op: blockCount u32, records... | beCount u32, be records...`。
每个 block record：`dim i16, x i32, y i16, z i32, before i32, after i32`。
每个 be record：`dim i16, x i32, y i16, z i32, beforeLen i32 (-1 表示 null), beforeBytes, afterLen, afterBytes`（NBT 为未压缩的大端字节）。

> 为什么不全塞 JSON：一次普通会话可能几十万条 BlockChange，PyJson 解析大数组会慢到不可用。

## 3. 分波次

### Wave 1 — M1 格式层（NBT / Region / Chunk / BlockState）

文件（只允许新建这些 + 测试）：

- `src/TipCL.Core/Launcher/Rollback/RollbackTypes.cs`（只放 §2 里 Wave 1 那部分）
- `src/TipCL.Core/Launcher/Rollback/Nbt/NbtTag.cs`
- `src/TipCL.Core/Launcher/Rollback/Nbt/NbtReader.cs`
- `src/TipCL.Core/Launcher/Rollback/Nbt/NbtWriter.cs`
- `src/TipCL.Core/Launcher/Rollback/Anvil/BlockState.cs`
- `src/TipCL.Core/Launcher/Rollback/Anvil/RegionFile.cs`
- `src/TipCL.Core/Launcher/Rollback/Anvil/ChunkCodec.cs`
- tests：`tests/TipCL.Tests/Core/Rollback/RollbackNbtTests.cs`、`RollbackRegionFileTests.cs`、`RollbackChunkCodecTests.cs`、`RollbackBlockStateTests.cs`

要求：

1. **NBT**：完整支持 0–12 类型；根为 TAG_Compound（`ReadRoot` 允许根是任意 tag，写回一致）。顺序保持（用 `List<KeyValuePair<string, NbtTag>>` 或带序字典）。字符串按 UTF-8 读写（Minecraft 用标准 UTF-8，不是 Java DataOutput 的 Modified UTF-8）。`NbtWriter` 写出的字节必须与读入字节完全一致（对同一棵树重写）。提供 `NbtTag.DeepEquals`。
2. **RegionFile**：读头表、时间戳、区块；压缩类型 1/2/3；`0x80` 外置 `.mcc` 读写；写回时紧凑排扇区、更新头表与时间戳、原压缩类型重压、临时文件 + fsync + 原子替换。不要把未修改的区块重新压缩（除写回时不可避免的重排）。对损坏文件抛 `InvalidDataException` 并带可读信息，不要静默截断。
3. **ChunkCodec**：解析/重建 `sections[].block_states`；`bits = max(4, ceil(log2(palette.Count)))`；值不跨 long；索引 `(y&15)*256 + (z&15)*16 + (x&15)`；palette 单值时无 `data`。提供按 section 读取 `int[]`（4096 格，值为 BlockStateTable id）和写回（重建 palette、按最小位宽重算 data）。**不要碰** `biomes`、`Heightmaps`、`block_entities` 的无关字段；读取 `block_entities` 到 `(x,y,z,NbtCompound)`。
4. **BlockState**：规范化字符串（Name + 按键名排序、`key=value` 用逗号连接、无属性不带方括号）；`BlockStateTable` 全局 intern（`GetId(string)`、`GetName(int)`、`Count`，线程安全），id 0 固定为 `minecraft:air`。提供 `Parse` 返回 (name, props) 方便噪声规则按属性判断。
5. **测试**：NBT 字节级往返（含嵌套 list/compound、long array、负数、空 compound、空 list、Unicode 字符串）；palette 边界 1/2/16/17/256（以及 3、4、5 位宽）；RegionFile 往返（原始字节一致或解压后 tag 一致二者取一，按你实现能保证的口径写测试）；`.mcc` 外置区块往返；BlockState 规范化（属性顺序不同 → 同一 id）。
6. 性能基线：单区块解码 1000 次 < 2s（测试里给宽松上限，防止 O(n²)）。

完成标准：`dotnet build` 0 error；`dotnet test --filter FullyQualifiedName~Rollback` 全绿；新增测试 ≥ 25 条。

### Wave 2 — M2/M3 快照 + diff + 噪声过滤

依赖 Wave 1 的 `Nbt`/`Anvil`/`RollbackTypes`。新增：

- `Rollback/SnapshotStore.cs`：内容寻址对象库、会话清单、保留策略（keep_sessions / keep_days，配置从 `Config.CONFIG` 读，键名见设计稿 §15）、引用计数清理、`size + mtime` 缓存（`timeline.json` 或单独的 `filecache.json` 记 `path → (size, mtime, sha)`）。
- `Rollback/WorldScan.cs`：世界目录 → 维度列表（主世界 / DIM-1 / DIM1 / `dimensions/*/*`），`level.dat` 读取（复用 `Sync.LevelDat`，DataVersion < 2860 直接标记不支持）。
- `Rollback/WorldDiff.cs`：Base 清单 vs 当前世界逐 region/区块/section diff；输出 `List<BlockChange>` + `List<BlockEntityChange>` + 「新生成区块」清单；按 region 并行（`Parallel.ForEach`，注意 NBT 解码线程安全）。
- `Rollback/NoiseFilter.cs` + `Resources/timemachine/noise_rules.json`（嵌入资源，照 locales 的 EmbeddedResource 写法）：规则表驱动，规则形如 `{ "id": "crop_growth", "kind": "same_name_props", "props": ["age","stage"], "names": ["*"] }`；支持 `same_name_props`、`name_swap`（dirt→grass_block）、`appear_disappear`（fire/snow）、`leaf_decay`。默认规则覆盖设计稿 §8 的 8 类。被过滤的 change 单独返回，不丢。
- 测试：合成一个 3 维度的世界（自己用 RegionFile/NBT 写），改若干方块后 diff 数量与坐标正确；噪声规则逐条；快照保留/去重/清理；mtime 缓存不发新对象。
- 会话生命周期（Core 侧）：`SnapshotStore.BeginSession(instance, world, version)` / `EndSession(...)` 只做「落清单 + 算 diff + 存 changes.bin」，不接 App（Wave 4 接）。

完成标准：build 0 error；Rollback 测试全绿；diff 在 200 个变化区块的合成数据上 < 3s。

### Wave 3 — M4/M5 聚类 + 命名 + 时间线 + 计划 + 写回

- `Rollback/ChangeClusterer.cs`：空间哈希 + 并查集（容差 2），类别拆分（阈值可配置），小碎片合并，伙伴修复（门/床/大箱子/活塞/高花/传送门）。类别表 `Resources/timemachine/block_categories.json`（支持 `*_planks` 通配与 `#minecraft:logs` 标签名，标签表内置一份常用原版标签）。
- `Rollback/OperationNamer.cs`：本地模板（设计稿 §10 三种），AI 命名留接口 `Func<PyDict, string?>` 由 Wave 4 注入，失败回落模板。
- `Rollback/TimelineStore.cs`：timeline.json 读写、会话/操作摘要、最近回滚记录（供 undo）、保留策略调用 SnapshotStore。
- `Rollback/RollbackPlanner.cs`：三方比对（§11.1），冲突三种处理（skip / force / cancel），预览数据（每个受影响区块的俯视高亮：x,z,color 类别，取每列最高变化方块），返回 `PyDict`。
- `Rollback/RollbackApplier.cs`：游戏未运行检查（`LaunchCore.IsRunning` 在 App 层，Core 侧注入 `Func<bool>` + `session.lock` 独占探测）、安全备份（`Saves.BackupSave`，名字带 `-before-rollback`）、逐 region 解码/改 section/palette 重算/方块实体写回/`isLightOn=0`/原压缩类型重压/原子替换；失败从备份恢复；回滚本身登记为特殊会话（`type: "rollback"`），支持 `undo_rollback`。
- `Rollback/RollbackService.cs`：门面（§4 表格里的方法名，返回 PyDict），供 InProcessApi / AI 工具 / UI 共用。

完成标准：build 0 error；Rollback 测试全绿；合成世界全流程用例：盖房子 + 农田 → 两个操作 → 只回滚房子 → 房子区域回到 Base、农田保持 Head；回滚后 undo 回到回滚前。

### Wave 4 — M6/M7 接线（App 启动链 / UI / AI 工具 / i18n）

- `src/TipCL.App/Common/Launch/LaunchCore.cs`：启动前（`new GameProcess` 之前）调 `RollbackService.BeginSessionAll(inst)`（只对最近玩过且 DataVersion ≥ 2860 的世界；`timemachine.enabled` 关则跳过），把快照进度写进启动日志；退出后（`finally` 里，进程已退出）后台调 `EndSessionAll`，有操作时 `api.RaiseEvent` 一条 `game_exited` 之外的提示事件（沿用现有事件名，不新造；没有合适的就只写日志）。
- `src/TipCL.App/Pages/Version/TimeMachine/TimeMachineDialog.cs`：照 §13 布局；时间线（会话 → 操作勾选）、预览（Canvas 画俯视）、回档所选 → 冲突对话框 → 确认 → 进度 → 完成；入口挂在 `SavesDialog` 每个世界行的「时光机」chip（`Name = "TimeMachineButton"`）。
- AI：新增 5 个工具（`list_world_sessions` / `list_operations` / `preview_rollback` / `rollback_operations` / `undo_rollback`）：
  - schema 加到 `Launcher/Ai/Tools.cs` 的 `SchemaChunks`（或单独的 `TimeMachineTools.cs` 的 `Schemas()`，照 `PerfSavesTools` 的接法）；
  - 执行分支加到 `ToolRunner`（照 `ToolRunner.PerfSaves.cs` 的 partial 写法）；
  - `AiToolTypes.cs` 补 `ToolMetaInfo`（side_effect：读 = `read`，写 = `write_local`）；
  - 写工具加进 `PerfSavesPreview` 或新建的 `TimeMachinePreview`（确认卡预览）；
  - 工具描述里写清楚「回滚前会自动备份」「游戏运行中不可用」。
- i18n：新文案同时写 `Resources/locales/zh_CN.json` 与 `en.json`（键相同、值不同）；不要改已有键。

完成标准：build 0 error；全量测试全绿（或至少与基线一致，新增测试全绿）；UI 至少能打开、列出会话/操作（没有真实存档时显示空态）；AI 工具名在 `Tools.Schemas` 里可解析，`ToolMeta` 覆盖 5 个工具。

## 4. 每波收尾

1. 自测：build + 指定测试；把命令和结果写进 `progress/timemachine.md`（新增，追加一节，含提交号、测试数、已知限制）。
2. `git status` 确认没有构建产物 / 临时文件；只提交源码与资源。
3. 提交信息：`feat(timemachine): <本波内容>`，正文写设计稿章节与测试结果。
4. 不要 `git push`、不要开 PR（由主线程统一推送与开 PR）。

## 5. 已知限制（写进 progress，不要假装实现）

- 没有真实 1.18/1.20/1.21 存档可测：黄金存档测试用合成数据代替，真实存档验证挂「待实测」。
- LZ4（压缩类型 4）不做，检测到就报「暂不支持」。
- 实体、玩家数据、进度不回滚。
- Heightmaps / 光照只按设计稿的保守做法处理，需进游戏实测。
