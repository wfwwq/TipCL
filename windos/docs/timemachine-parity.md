# 时光机 · WPF(net48) × Avalonia 主线对齐矩阵

> 审计日期 2026-12-04 · 基线 `198ca71`（main；`wpf/tm-core` 的三个提交 `a52e9bb` / `039bda8` / `198ca71` 已全部在 main 上）· 审计分支 `audit/tm-parity`
> 口径：以文件名与公共符号为准，行号对应当前基线。**「一致」= `diff` 0 行且 sha256 相同**；**「差异」= 有改动但算法与数据格式不变**（逐条给出语义）；**「缺失」= WPF 侧没有对应文件**。
> 路径缩写：`源` = `src/TipCL.Core/Launcher/Rollback/`，`W` = `windos/src/TipCL/Core/Launcher/Rollback/`。

---

## 0. 结论

核心引擎 33 个源文件**全部落地，没有一处算法或数据格式差异**：14 份逐字节相同，19 份的改动只来自三件事 —— net48 BCL 垫片、5 个 helper 的 `internal`→`public`、把中文串收进 `I18nCore.Tr`。两边公共类型都是 98 个，公共成员只多了那 5 个 helper（另有 2 处 `GetHashCode` 换了实现）。

没落地的是引擎之外的三层，且都在别人名下：AI 工具 4 文件（子代理 21）、界面 3 文件 + 存档页入口（子代理 20）、测试 3 文件 21 个测试方法（子代理 22）。也就是说 **WPF 现在「算得出、回得动」，但用户点不到、模型也调不到**。

实测：构建 0 错误 / 2 个既有警告，`TipCL.exe` = 6,085,632 B，时光机测试 **152 通过 / 0 失败 / 0 跳过**。

---

## 1. 判定方法与实测输出

| 检查 | 做法 | 结果 |
|---|---|---|
| 文件集 | `find` 两侧 `Rollback/**` 后按相对路径配对 | 源 33 / WPF 34（多 `Net48Compat.cs`），**无缺失、无多余** |
| 逐文件差异 | `diff -u` 每对文件，读全部 hunk | 14 对 0 行；19 对共 46 处变更（详见 §2、§3） |
| 字节相同 | 14 对做 `sha256sum` 对比 | 14/14 相同 |
| 公共面 | 抽 `^\s*public ` 行归一化后 `diff` | 仅 5 个 helper 由 `internal` 变 `public`；2 处 `GetHashCode` 换了实现 |
| 公共类型数 | 统计 `public (static\|sealed\|abstract\|partial)? (class\|enum\|interface\|struct)` | 源 98 / WPF 98 |
| 构建 | `dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1` | **0 个错误**。首轮全量构建 2 个警告（`BridgeMutationAndLaunchGuardTests.cs:34,35` 的 xUnit1031，与时光机无关，改前就有），增量复跑 0 警告 |
| 产物 | `ls -l .../bin/Release/net48/TipCL.exe` | **6,085,632 B** |
| 时光机测试 | `dotnet test windos/tests/TipCL.Tests/TipCL.Tests.csproj --filter "FullyQualifiedName~TimeMachine"` | **失败 0 / 通过 152 / 跳过 0 / 总计 152**，2 s |
| 全量回归 | 同上，不加 `--filter` | **失败 0 / 通过 1243 / 跳过 8 / 总计 1251**，20 s（与移植时数字一致） |
| 词表内嵌 | 解压 `locales/*.json.gz` 与同名 `.json` 比对 | `zh_CN` 与 `en` 各 3434 键，**完全一致**（打包没漏） |

---

## 2. 全量矩阵

下面四张表（本节核心引擎、§4 AI 工具、§5 界面、§6 测试）列完全相同 —— **源文件 → WPF 对应文件 → 状态 → 证据** —— 合起来就是全量矩阵：52 个源文件，10 个在 WPF 侧没有对应物。

| 层 | 源文件 | 一致 | 差异 | 缺失 | WPF 侧文件数 |
|---|---|---|---|---|---|
| 核心引擎 `Core/Launcher/Rollback/**` | 33 | 14 | 19 | 0 | 34（+`Net48Compat.cs`） |
| AI 工具 `Core/Launcher/Ai/TimeMachine*` + `ToolRunner.TimeMachine.cs` | 4 | 0 | 0 | 4 | 0 |
| 界面 `App/Pages/Version/TimeMachine/**` | 3 | 0 | 0 | 3 | 0 |
| 测试 `Core/TimeMachine/**` + `App/TimeMachineDialogTests` | 12 | 6 | 3 | 3 | 9 |
| **合计** | **52** | **20** | **22** | **10** | **43** |

### 2.1 核心引擎（33 个源文件 + 1 个 WPF 独有垫片）

状态取值：`一致` / `差异（垫片）` / `差异（可见性）` / `差异（本地化）`，可组合。垫片 = net48 兼容替换，语义见 §3.1。

| 源文件 | WPF 对应 | 状态 | 证据 |
|---|---|---|---|
| `Anvil/BlockShapes.cs` | 同名 | 一致 | sha256 相同，121 行；`public static class BlockShapes:24` |
| `Anvil/BlockStateTable.cs` | 同名 | 一致 | sha256 相同，132 行；`public sealed class BlockStateTable:11` |
| `Anvil/ChunkCodec.cs` | 同名 | 差异（垫片+可见性） | W:90 `PaletteIds[PaletteIds.Length-1]`（源 `[^1]`）；W:115 `BitOps.LeadingZeroCount`；W:241 `public static long[] PackLongs`（源 internal） |
| `Anvil/ChunkPostWrite.cs` | 同名 | 差异（垫片+可见性） | W:166 `BitOps.LeadingZeroCount`；W:235 `public static long[] Pack`（源 internal） |
| `Anvil/Lz4Block.cs` | 同名 | 差异（垫片+可见性） | W:73 `for` 填 -1（源 `Array.Fill`）；W:288 `public static uint XxHash32`（源 internal） |
| `Anvil/RegionFile.cs` | 同名 | 差异（垫片） | W:348 `Zlib.Compress(nbt)`（源 `ZLibStream`）；W:373 `Zlib.Decompress(payload)`；文件 457→448 行 |
| `BlockCategories.cs` | 同名 | 差异（可见性） | W:188 `public static bool WildcardMatch`（源 internal） |
| `ChangeClusterer.cs` | 同名 | 差异（垫片+本地化+可见性） | W:94 `Math.Min/Max`（源 `Math.Clamp`）；W:154 零散桶名 `I18nCore.Tr("零散改动")`；W:280 `public static void RepairPartnerOperations`；W:610/644 `Hash.Combine` |
| `ChunkRollback.cs` | 同名 | 一致 | sha256 相同，78 行；`public static class ChunkRollback:11` |
| `Companion/CompanionInjector.cs` | 同名 | 差异（垫片） | W:217 `Split(new[]{Path.PathSeparator}, …)` 与 W:219 `Utils.IS_WINDOWS`（源 `Split(char, …)`、`OperatingSystem.IsWindows()`） |
| `Companion/JournalReader.cs` | 同名 | 差异（垫片） | W:195 `Segments[Segments.Count-1]`（源 `Segments[^1]`） |
| `Companion/OperationSegmenter.cs` | 同名 | 差异（本地化） | W:355 比较 `I18nCore.Tr("零散改动")`；W:453 起的事件名（命令/生物/回滚/苦力怕/TNT/床/爆炸/其他）与 `{name} · {n} 块` 全部走 Tr（该文件共 10 处 Tr） |
| `Companion/WorldId.cs` | 同名 | 差异（垫片） | W:80、W:193 `Files.MoveOverwrite`；W:209 `Utils.IS_WINDOWS` |
| `EntityClusterer.cs` | 同名 | 一致 | sha256 相同，192 行；`public static class EntityClusterer:10` |
| `EntityDiff.cs` | 同名 | 一致 | sha256 相同，343 行；`public static class EntityDiff:29` |
| `HeadWorld.cs` | 同名 | 一致 | sha256 相同，133 行；`public sealed class HeadWorld : IBlockReader, IEntityReader, IDisposable:11` |
| `Nbt/NbtIo.cs` | 同名 | 差异（垫片） | W:104/W:113 改走 `Zlib`；W:208/W:311 `BitCast.Int32BitsToSingle` / `SingleToInt32Bits`；文件 470→463 行 |
| `Nbt/NbtTag.cs` | 同名 | 一致 | sha256 相同，230 行；`public enum NbtTagType : byte:11` |
| `Net48Compat.cs` | *（WPF 独有）* | 差异（新增垫片） | 159 行：`Zlib`(16) / `BitOps`(88) / `Hash`(104) / `BitCast`(133) / `Files`(151) / `StreamExtensions`；只为 net48 补齐 BCL，无业务逻辑 |
| `NoiseFilter.cs` | 同名 | 差异（本地化） | W:151-155 `DescribeNatural` 走 `I18nCore.Tr`；W:2 补 `using System.Globalization`（源 192 → W 195 行） |
| `OperationNamer.cs` | 同名 | 差异（本地化） | W:18 起全部分支的短名模板走 Tr（14 处），新增私有 `ChangeName(number)`（199→201 行） |
| `PlayerDataDiff.cs` | 同名 | 一致 | sha256 相同，133 行；`public static class PlayerDataDiff:22` |
| `RollbackApplier.cs` | 同名 | 差异（垫片） | W:302 `Files.MoveOverwrite(tmp, path)`（源 `File.Move(..., overwrite: true)`） |
| `RollbackPlanner.cs` | 同名 | 一致 | sha256 相同，184 行；`public static class RollbackPlanner:9` |
| `RollbackService.cs` | 同名 | 差异（本地化） | W:178 无伴生日志原因；W:300 对账备注；W:370/376/387/393 写回错误；W:426 撤销备注 |
| `RollbackTypes.cs` | 同名 | 一致 | sha256 相同，488 行；`public sealed class RollbackOptions:421`、`FromConfig():443` 逐行相同（含 9 个 `timemachine.*` 键与同值兜底） |
| `SnapshotStore.cs` | 同名 | 差异（垫片） | W:261 `BitConverter.ToString(hash).Replace("-","")`（源 `Convert.ToHexString`）；W:304/W:320 `Files.MoveOverwrite` |
| `Sources/CompanionLogSource.cs` | 同名 | 差异（本地化） | W:48 无日志备注；W:115-120 五条诊断文案走 Tr（156→158 行） |
| `Sources/OperationSource.cs` | 同名 | 一致 | sha256 相同，101 行；`public enum SourceKind:10` |
| `Sources/Reconciler.cs` | 同名 | 差异（垫片+本地化） | W:150 「未记录的变化」模板走 Tr 且 `ToString("N0", InvariantCulture)`；W:235 `Hash.Combine` |
| `Sources/SnapshotDiffSource.cs` | 同名 | 差异（本地化） | W:45 缺快照清单备注；W:118 「没有检测到变化」 |
| `Sources/SourceSelector.cs` | 同名 | 一致 | sha256 相同，202 行；`public static class SourceSelector:33` |
| `TimelineStore.cs` | 同名 | 一致 | sha256 相同，468 行；`public static class TimelineStore:10` |
| `WorldDiff.cs` | 同名 | 一致 | sha256 相同，235 行；`public static class WorldDiff:26` |

---

## 3. 差异的语义说明（不是「改了哪儿」，是「行为一样不一样」）

### 3.1 net48 垫片：9 类替换，逐条等价性

| # | 源（net8） | WPF（net48） | 语义差别 | 结论 |
|---|---|---|---|---|
| 1 | `ZLibStream` | `Zlib.Compress/Decompress`（`DeflateStream` + 手写 CMF/FLG + Adler-32，`Net48Compat.cs:16-86`） | RFC1950 **字节流格式相同**，Minecraft 与源实现都能读。差别有三：压缩出来的字节序列不同（FLG 固定 `0x9C`，deflate 实现细节也不同）；解压时显式校验头部与 Adler-32（`ZLibStream` 也校验，但异常类型不同）；压缩先整块进内存再写，源是流式。**影响面**：`RegionFile` 写出的 region 文件与源实现不逐字节相同，但方块/NBT 语义一致；快照与 diff 比的是解压后的内容，不比对压缩字节 | 等价（输出字节不同） |
| 2 | `BitOperations.LeadingZeroCount` | `BitOps.LeadingZeroCount`（`Net48Compat.cs:88-102`，分支式） | 对 `0` 返回 32，其余逐级位移，与 BCL 定义一致 | 等价 |
| 3 | `HashCode.Combine` | `Hash.Combine`（`Net48Compat.cs:104-131`，`h=17; h=h*31+a…`） | **哈希值不同**（.NET 的 `HashCode` 用随机种子混合）。`Equals` 未动，因此只影响字典桶分布；没有任何地方持久化这个值 | 等价（桶分布不同） |
| 4 | `Math.Clamp(v,0,1)` | `Math.Min(1.0, Math.Max(0.0, v))`（`ChangeClusterer.cs:94`） | `NaN` 与 `±∞` 两条路径结果相同 | 等价 |
| 5 | `Array.Fill(table,-1)` | `for` 循环赋值（`Lz4Block.cs:73`） | 无 | 等价 |
| 6 | `BitConverter.Int32BitsToSingle` / `SingleToInt32Bits` | `BitCast`（`Net48Compat.cs:133-141`，`BitConverter.GetBytes` 往返） | 数值等价，多一次数组分配（热路径上是 NBT 浮点读写） | 等价 |
| 7 | `arr[^1]` | `arr[arr.Length-1]`（`ChunkCodec.cs:90`、`JournalReader.cs:195`） | 无 | 等价 |
| 8 | `string.Split(char, StringSplitOptions)` | `Split(new[]{char}, StringSplitOptions)`（`CompanionInjector.cs:217`） | 无 | 等价 |
| 9 | `File.Move(src, dst, overwrite: true)` | `Files.MoveOverwrite`（`Net48Compat.cs:151-158`）：目标存在走 `File.Replace(src, dst, null)`，否则 `File.Move` | 两处差别：`File.Replace` 继承**目标**的 ACL/创建时间、要求同卷且目标可写；`File.Move` 走 `MoveFileEx(REPLACE_EXISTING)`。调用点全是「同目录 `<file>.tmp-xxxx` → 正式文件」，且 `RollbackApplier.cs:302`、`SnapshotStore.cs:304` 都 `catch (IOException)` 清理临时文件，失败路径一致 | 等价（元数据归属不同） |
| 10 | `OperatingSystem.IsWindows()` | `Utils.IS_WINDOWS`（`Utils.cs:241-243`，`RuntimeInformation.IsOSPlatform(Windows)`） | 相同的运行时判定，静态只读 | 等价 |

### 3.2 可见性放宽（5 个）

`PackLongs`（`ChunkCodec.cs:241`）、`Pack`（`ChunkPostWrite.cs:235`）、`XxHash32`（`Lz4Block.cs:288`）、`WildcardMatch`（`BlockCategories.cs:188`）、`RepairPartnerOperations`（`ChangeClusterer.cs:280`）由 `internal` 变 `public`，理由写在代码注释里：**net8 测试宿主是另一个程序集，仓库没有 `InternalsVisibleTo`**。
副作用：这 5 个实现细节进了 WPF 的公共面；源侧仍是 internal。如果以后给源侧补 `InternalsVisibleTo`，这是唯一需要回退的差异。

### 3.3 本地化：WPF 比源多 38 处 `I18nCore.Tr`

| 侧 | Tr 调用点 | 覆盖 |
|---|---|---|
| 源 | 13 处 | 只有实体名、玩家数据名（`OperationNamer.cs:24/67/69`、`PlayerDataDiff.cs:127-130`、`RollbackApplier.cs:219-296` 的写回错误；均为源侧行号） |
| WPF | 51 处 | 上面这些 + 操作名模板全套（`OperationNamer`）、事件名（`OperationSegmenter`）、自然变化（`NoiseFilter`）、会话备注与写回错误（`RollbackService`、`SnapshotDiffSource`、`CompanionLogSource`、`Reconciler`） |

行为差别：`I18nCore.Tr(key)` 在找不到译文时**返回 key 本身**（`I18nCore.cs:134-146`），而 zh_CN 词表是 `key == value`，所以在中文下 WPF 与源**逐字符相同**；切到 en 时 WPF 出英文、源仍出中文。

两处要注意的耦合：

- `ChangeClusterer.cs:154` 建桶时用的是 `Tr("零散改动")`，`OperationSegmenter.cs:355` 判定时用的也是 `Tr("零散改动")` —— 同一次运行同一语言，能对上。
- 但**已写进 `timeline.json` 的操作名不会随语言切换而变**（`OperationNamer.cs:19` 先 `return op.Name`）。旧会话在 en 下仍显示中文操作名，这是既有行为，源侧一样。

---

## 4. AI 工具层：4 文件缺失（子代理 21 的路径，只记不改）

`windos/src/TipCL/Core/Launcher/Ai/` 现有 70 个 `.cs` 文件，里面**没有**时光机相关文件（`Preview.cs` 是通用预览，与源的 `Preview.cs` 同名但无关）。源侧这 4 个文件在 WPF 一个都没有：

| 源文件 | 行数 | 承载的东西 | WPF |
|---|---|---|---|
| `Ai/TimeMachineTools.cs` | 794 | 5 个工具的实算：`list_world_sessions` / `list_operations` / `preview_rollback` / `rollback_operations` / `undo_rollback`；`Names:30`；对外 id 口径 `会话id#操作id`；`GameRunningProbe`、`NeedsGameClosed`、`IsWriteTool`、`NeverAlwaysAllow` | 缺失 |
| `Ai/ToolRunner.TimeMachine.cs` | 24 | 分发 + 写工具的游戏运行守卫（`needs_game_closed`） | 缺失 |
| `Ai/TimeMachinePreview.cs` | 80 | 确认卡预览（写多少块 / 备份到哪 / 冲突处理 / 游戏运行中会失败），全走 Tr | 缺失 |
| `Ai/TimeMachineAi.cs` | 90 | `TimeMachineSuggestion` 与 AI 命名/建议 | 缺失 |

配套：`Ai/Tools.cs:88-92` 一行一条，共 5 条工具 schema（`list_world_sessions`、`list_operations`、`preview_rollback`、`rollback_operations`、`undo_rollback`），WPF 的 `Tools.cs` 里搜不到这几个名字。`Tools.cs:895` 还有一条「回滚不进检查点」的豁免逻辑。

**结论**：WPF 的模型现在**调不到时光机**。这不是移植漏了，是这条线本来就归 21 号子代理。

---

## 5. 界面层：3 文件 + 1 个入口缺失（子代理 20 的路径，只记不改，表 4 行 = 3 文件 + 存档页入口）

| 源文件 | 行数 | 承载的东西 | WPF |
|---|---|---|---|
| `App/Pages/Version/TimeMachine/TimeMachineDialog.cs` | 1050 | 时光机主对话框：会话列表、操作树、勾选、预览、确认、撤销 | 缺失 |
| `App/Pages/Version/TimeMachine/TimeMachineSource.cs` | 142 | `timemachine.source` / `timemachine.ai` 的读写；来源模式（自动/快照/精确）；伴生模组探测（`runtime/companion` 下找 `tipcl-companion-*.jar`，`:122`） | 缺失 |
| `App/Pages/Version/TimeMachine/TopDownPreview.cs` | 404 | 俯视预览图（改动块的二维投影） | 缺失 |
| `App/Pages/Version/SavesDialog.cs:72-76` | 5 | 存档行上的「时光机」按钮与入口 | 缺失（WPF 连 `Pages/Version/` 目录都没有） |

`windos/src/TipCL/Pages/` 下没有 `Version` 子目录，`SavesDialog`、`SavesRestore`、`VersionManagePage` 这一整片都不在。所以**用户现在点不到时光机**，即使引擎和（将来的）AI 工具都在。

---

## 6. 测试：9 文件对齐 + 3 文件缺失（子代理 22 的路径）

| 源测试文件 | WPF | 状态 | 说明 |
|---|---|---|---|
| `Core/TimeMachine/ChunkPaletteStyleTests.cs` | 同名 | 一致 | 366 行，仅 BOM 差 |
| `Core/TimeMachine/ChunkPostWriteTests.cs` | 同名 | 一致 | 434 行，仅 BOM 差 |
| `Core/TimeMachine/ClusterTests.cs` | 同名 | 差异 | 去掉 `[Collection(GlobalStateCollection.Name)]`（WPF 测试工程没有这个集合定义） |
| `Core/TimeMachine/EntityPlayerDataTests.cs` | 同名 | 差异 | 去掉 `[Collection(...)]`；3 处 `Assert.Single(x.Where(p))` → `Assert.Single(x, p)`，1 处 `Assert.Equal(0, …Count)` → `Assert.Empty(…)`（写法更直白，断言等价） |
| `Core/TimeMachine/Format26Tests.cs` | 同名 | 一致 | 129 行 |
| `Core/TimeMachine/Lz4Tests.cs` | 同名 | 一致 | 480 行 |
| `Core/TimeMachine/NbtAnvilTests.cs` | 同名 | 一致 | 532 行 |
| `Core/TimeMachine/SourceSelectionTests.cs` | 同名 | 差异 | 2 处 `Assert.Single(ops.Where(p))` → `Assert.Single(ops, p)`、1 处 `Assert.True(args.Any(...))` → `Assert.Contains(args, …)` |
| `Core/TimeMachine/TimeMachineFlowTests.cs` | 同名 | 一致 | 217 行 |
| `Core/TimeMachine/TimeMachineAiTests.cs` | — | 缺失 | 93 行，8 个 `[Fact]`/`[Theory]`（依赖 `TimeMachineAi`） |
| `Core/TimeMachine/AiToolsTimeMachineTests.cs` | — | 缺失 | 444 行，7 个 `[Fact]`/`[Theory]`（依赖 `TimeMachineTools`） |
| `App/TimeMachineDialogTests.cs` | — | 缺失 | 236 行，6 个 `[Fact]`/`[Theory]`（依赖 `TimeMachineDialog`） |

合计：WPF 9 文件跑出 **152 例全部通过**（`[Theory]` 展开后的用例数；`[Fact]`/`[Theory]` 声明共 107 个）。缺的 3 文件 21 个测试方法正好对应缺的 AI 层与 UI 层，**等 20/21 落地后再补**才有意义。

---

## 7. 词表：63 条新增，28 条源侧已有、35 条源侧没有

`039bda8` 在 `windos/src/TipCL/Resources/locales/{zh_CN,en}.json` 各加 **63 条**（提交说明写 63，实测 json 键差也是 63），并重打 `.gz`。

| 项 | 数量 | 证据 |
|---|---|---|
| WPF 新增键 | 63 | `039bda8^` 与 `039bda8` 的 zh_CN 键集差 |
| en 侧有译文 | 63/63 | 逐个键在 `en.json` 命中 |
| 源 zh_CN 已有 | 28 | 实体名、玩家数据名、实体写回错误（源早就有这批） |
| 源 zh_CN 缺 | 35 | 操作名模板 9、自然变化 2、零散改动 1、界面/写回提示 5、日志事件名 7、备注与对账 11 |
| `.gz` 与 `.json` 同步 | 是 | 两侧各 3434 键，解压后逐键相等 |

**语义**：这 35 条不是「WPF 多做了」，而是**源侧这些字符串还硬编码在 core 里**（源 `OperationNamer.cs`、`OperationSegmenter.cs` 里就是中文字面量）。WPF 顺手把它们收进了词表，所以 WPF 的时光机在 en 下比源完整。若要回灌源侧，属于 20/21 的词表改动，不在本次范围。

---

## 8. 公开 API 与插件面

### 8.1 引擎公共面（一致）

98 个公共类型两边相同，入口签名逐个对过，例如：

| 类型 | 关键成员（WPF 侧行号；源侧同名同序） |
|---|---|
| `RollbackService` | `TimeMachineRoot:15`、`Enabled:17`、`ListWorlds:19`、`StoreFor:32`、`TableFor:36`、`BeginSession:63`、`EndSession:121`、`Analyze:192`、`AnalyzeWithSource:210`、`Sessions:315`、`Session:318`、`Preview:326`、`Apply:364`、`PruneOldSessions:453` |
| `RollbackPlanner` | `Plan(changes, head, …):17` 与带实体/文件的重载 `:25` |
| `RollbackApplier` | `Apply`（含整档备份、`session.lock` 抢锁、region 写回） |
| `TimelineStore` | 时间线读写（`TimelineStore.cs:10`） |
| `SnapshotStore` | 快照 manifest / 内容寻址（`SnapshotStore.cs`） |
| `SourceSelector` / `SourcePreference` | 来源选择（`SourceSelector.cs:33`） |
| `CompanionInjector` / `JournalReader` / `OperationSegmenter` / `WorldId` | 伴生模组日志链路 |
| `WorldDiff` / `EntityDiff` / `PlayerDataDiff` / `ChangeClusterer` / `EntityClusterer` / `NoiseFilter` / `OperationNamer` | diff → 聚类 → 命名 |

### 8.2 插件 API（`ui.action` / `tasks.*` / `worlds.*` / `app.ready`）

**两条线都没有时光机的插件入口**，所以这里是「一致（不适用）」，不是缺口：

- `src/TipCL.Core/Plugins/*.cs` 里搜 `Rollback|TimeMachine|时光机`，只有 `PluginWorlds.cs:22` 的 `using …Rollback.Nbt` 和 `:114` 一句注释（存档判据与 `RollbackService.ListWorlds` 同源），**没有注册任何时光机 action / task / world 主题**。
- 时光机在 Avalonia 侧的唯一入口是 `SavesDialog.cs:72-76` 的按钮，直接调 `TimeMachineDialog.ShowAsync`，不走插件总线。
- `windos/src/TipCL` 里 `app.ready` / `ui.action` / `tasks.` / `worlds.` 一个都搜不到（WPF 整条插件运行时都还没起）。

### 8.3 配置键

源 `Config.cs:143-152` 有 9 个默认键（`timemachine.enabled/keep_sessions/keep_days/cluster_gap/split_min_blocks/split_min_ratio/ai_naming/source/world_limit`），WPF `Config.cs` **没有**。

但行为等价：`RollbackOptions.FromConfig()`（两侧逐行相同，`RollbackTypes.cs:443-468`）在键缺失时回落到 `RollbackOptions` 的字段默认值，而两边默认值恰好是同一组数字（true / 20 / 30 / 2 / 30 / 0.15 / true）。`timemachine.source` 与 `world_limit` 只有界面读，WPF 还没有界面。

**风险**：一旦 20 号接界面，`Config.CONFIG.Get("timemachine.source")` 会拿到空值而不是 `"auto"`，需要顺手把这 9 个默认键补进 WPF `Config.cs`。

---

## 9. 缺口清单（按归属，含建议顺序）

| # | 缺口 | 归属 | 影响 | 建议 |
|---|---|---|---|---|
| 1 | 界面 3 文件 + 存档页入口 | 子代理 20 | 用户点不到时光机 | 先做，因为它是唯一能让人看见的入口 |
| 2 | AI 工具 4 文件 + `Tools.cs` 5 条 schema + 检查点豁免 | 子代理 21 | 模型调不到时光机 | 与 1 并行；`GameRunningProbe` 的守卫别省 |
| 3 | 测试 3 文件 21 个测试方法 | 子代理 22 | AI/UI 无回归网 | 等 1、2 落地后再补，现在补没有被测对象 |
| 4 | 词表 35 条（源侧缺） | 20/21 改词表时顺带 | en 下源侧仍出中文操作名 | 回灌源侧，不是 WPF 的事 |
| 5 | `Config.cs` 9 个 `timemachine.*` 默认键 | 建议给 20 | 界面读不到默认 `source=auto` | 接界面时一起补 |
| 6 | `Pages/Version/` 整片（`SavesDialog` 等） | 超出时光机范围 | WPF 没有存档管理页 | 单独排期，不在本矩阵结论里 |

---

## 10. 本轮改了什么

**只新增本文档，没有改任何代码、词表或测试。** 理由：

- 核心引擎在我能动的范围（纯核心文件）里**没有缺口**——33 个文件全在，14 份逐字节相同，19 份的差异全是垫片/可见性/本地化，且逐条验证了等价性（§3）。
- 唯一看起来像缺口的 `Config.cs` 9 个默认键，**改了没有消费者**（WPF 没有界面读它），而它会改变 `config.json` 的落盘键集；等 20 号接界面时补更安全，已写进 §8.3 与 §9。
- 词表、测试、AI、界面四条路径都归别人，按约定只记录不动手。

## 11. 复现命令

```powershell
# 文件集与逐文件差异
cd <repo>
diff -u src/TipCL.Core/Launcher/Rollback/<f> windos/src/TipCL/Core/Launcher/Rollback/<f>

# 构建（0 错误）
dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1

# 时光机测试（152 通过）
dotnet test windos/tests/TipCL.Tests/TipCL.Tests.csproj --filter "FullyQualifiedName~TimeMachine"
```
