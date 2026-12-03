# TipCL「时光机」：按操作选择性回档 · 工程设计（路线 A）

> 版本 v0.1 · 2026-12-03 · 状态：设计草案，实施中
> 适用：Linux / Avalonia 主线（`src/TipCL.Core` net8.0 + `src/TipCL.App`），Windows 版（`windos/`，net48）后续移植
> 路线 A = 纯启动器实现，不装任何模组：快照对比 → 方块级 diff → 聚类成「操作」→ 选择性回滚

---

## 1. 目标与边界

### 1.1 目标
玩家在一次（或几次）游戏会话里做了多件事，例如「盖了房子」和「在旁边开垦了农田」。退出游戏后，TipCL 把这段时间的世界变化自动拆成若干「操作」，玩家可以只撤销其中一部分（撤销房子、保留农田）。

### 1.2 本期范围（MVP）
- Java 版，世界 `DataVersion >= 2860`（1.18 及以上）
- 只处理**方块**与**方块实体**（箱子内容、告示牌文字等）
- 主世界、下界、末地，以及 `dimensions/<ns>/<name>/` 自定义维度
- 只在**游戏未运行**时读写存档
- 任何回滚前强制做安全备份，回滚本身可撤销

### 1.3 不在本期范围
- 实体回滚（`entities/` 下的生物、掉落物、展示框、盔甲架）：只在报告里提示「实体不会回滚」
- 玩家背包、进度、统计数据
- 1.18 以前的世界格式（直接禁用该功能并给出提示）
- 识别「是谁做的」（多人存档）：路线 A 拿不到，留给路线 B 的伴生模组
- 材料返还：放在 v2（见 §11）

---

## 2. 核心思路

TipCL 自己负责拉起游戏，所以天然知道每次会话的开始和结束：

```
点「启动」 ──► 启动前给世界拍「基线快照」(Base)
          ──► 游戏运行 ……
游戏退出 ──► 当前世界 (Head) 与 Base 做方块级 diff
          ──► 过滤自然变化噪声
          ──► 空间聚类 + 类别拆分 ──► 若干「操作」
          ──► 写入时间线，等玩家查看 / 回滚
```

一次会话 = 时间线上的一个节点，节点下挂若干操作。玩家勾选操作 → 生成回滚计划 → 冲突检测 → 预览 → 安全备份 → 写回。

---

## 3. 术语

| 术语 | 含义 |
|---|---|
| Base | 会话开始前的世界快照 |
| Head | 回滚时的当前世界 |
| Change | 单个坐标上的变化：`(dim, x, y, z, before, after, beBefore, beAfter)` |
| Operation | 一组 Change，代表玩家的一件事（如「橡木小屋」） |
| Session | 一次游戏启动到退出，含若干 Operation |
| Plan | 选中操作后生成的待写入列表 + 冲突列表 |

---

## 4. 模块划分

全部新代码放在 `src/TipCL.Core/Launcher/Rollback/`，UI 放在 `src/TipCL.App/Pages/Version/TimeMachine/`。

| 文件 | 职责 |
|---|---|
| `Nbt/NbtReader.cs`、`NbtWriter.cs`、`NbtTag.cs` | 完整的大端 NBT 读写（现有 `Sync/LevelDat.cs` 只做顺序遍历，不够用） |
| `Anvil/RegionFile.cs` | `.mca` 读写：头表、扇区、压缩类型 |
| `Anvil/ChunkCodec.cs` | 区块 NBT ⇄ 方块状态数组（palette 解码 / 编码） |
| `Anvil/BlockState.cs` | 方块状态规范化字符串 + 全局 intern 表 |
| `SnapshotStore.cs` | 内容寻址的快照仓库（只存变化过的 region 文件） |
| `WorldDiff.cs` | Base vs Head 的方块级 diff |
| `NoiseFilter.cs` | 过滤自然变化 |
| `ChangeClusterer.cs` | 聚类成 Operation |
| `OperationNamer.cs` | 本地模板命名 + 可选 AI 命名 |
| `RollbackPlanner.cs` | 生成 Plan、三方比对、冲突检测 |
| `RollbackApplier.cs` | 原子写回 region 文件 |
| `TimelineStore.cs` | 会话 / 操作的持久化（JSON） |
| `RollbackService.cs` | 对外门面，供 UI、AI 工具、MCP 调用 |

挂接点：
- `LaunchFlow.cs`：启动前调用 `RollbackService.BeginSession(instance, world)`
- `GameProcess.cs`：进程退出后调用 `RollbackService.EndSession(...)`，后台算 diff
- `Saves.cs` / `SaveBackups.cs`：复用现有备份逻辑做回滚前安全备份

> 移植提示：Core 层尽量不用 net8 独有 API（如 `Span` 重度用法可保留，但避免 `System.IO.Compression.ZLibStream` 以外的新类型），方便以后搬到 `windos/` 的 net48。zlib 在 net48 上可用 `DeflateStream` 手动跳过 2 字节头和末尾 Adler-32。

---

## 5. 存档格式要点（实现时逐条实测）

### 5.1 Region 文件（`.mca`）
- 每个文件 32×32 区块，文件名 `r.<rx>.<rz>.mca`
- 前 4 KiB：1024 个位置项，每项 3 字节扇区偏移 + 1 字节扇区数（扇区 4 KiB）
- 接着 4 KiB：1024 个最后修改时间戳（秒）
- 区块数据：4 字节长度（大端）+ 1 字节压缩类型 + 压缩后的 NBT
  - 1 = gzip，2 = zlib（最常见），3 = 不压缩
  - 4 = LZ4（1.20.5 起可在服务端配置中启用）。注意它用的是 lz4-java 的 `LZ4BlockOutputStream` 分块格式，不是标准 LZ4 Frame，需要单独实现。**MVP：遇到就把该世界标记为暂不支持。**
  - 压缩类型最高位 `0x80` 置位表示区块过大，数据外置在 `c.<x>.<z>.mcc`。MVP 需支持读写，否则大红石机器所在区块会出错。

### 5.2 区块 NBT（1.18+）
- 根级 `DataVersion`、`Status`（只处理 `minecraft:full`）、`sections`、`block_entities`、`Heightmaps`、`isLightOn` 等
- `sections[]`：每项有 `Y`（字节），`block_states { palette: [...], data: long[] }`，`biomes` 另存（不碰）
- palette 只有一项时没有 `data`，整段都是这个方块
- 每格位数 `bits = max(4, ceil(log2(palette.Count)))`；每个 long 装 `floor(64 / bits)` 个值，**不跨 long**，高位留空
- 段内索引 `i = (y & 15) * 256 + (z & 15) * 16 + (x & 15)`
- `block_entities[]`：每项自带 `x, y, z, id`

### 5.3 规范化方块状态
`BlockState.Canonical(paletteEntry)` = `Name` + 按键名排序的 `Properties`，例如：
`minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]`
全局 intern 成 `int`，diff 和聚类都只比较整数。

### 5.4 维度目录
- 主世界：`region/`
- 下界：`DIM-1/region/`
- 末地：`DIM1/region/`
- 模组 / 数据包维度：`dimensions/<namespace>/<name>/region/`

---

## 6. 快照（SnapshotStore）

### 6.1 存放位置
`<实例备份目录>/timemachine/<世界名>/`

```
objects/ab/cdef1234....mca      # 按 SHA-256 内容寻址的 region 文件
sessions/20261203-213000.json   # 会话清单
timeline.json                   # 会话与操作索引
```

### 6.2 拍快照（启动前）
1. 遍历所有维度的 `region/*.mca`
2. 对每个文件算 SHA-256；`objects/` 里已有就跳过，没有就复制进去
3. 会话清单记录 `相对路径 → 哈希`，外加 `level.dat` 的 `DataVersion`、`LastPlayed`

第一次会把整套 region 复制一遍，之后只复制变化过的文件。Linux 上可以优先尝试 reflink（btrfs / xfs），失败再普通复制。

### 6.3 空间回收
- 默认保留最近 20 个会话或 30 天，可在设置里改
- 清理时做一次引用计数，删掉没有清单引用的 object

### 6.4 加速
启动前很多世界很大。优化顺序：
1. 先比 `文件大小 + mtime`，和上一份清单相同就直接沿用哈希
2. 不同才算哈希
3. 后台线程做，启动不等它；但**必须在游戏打开世界前完成**。做法：快照未完成时，在启动流程里等待并显示进度（大存档首次可能要几十秒，要在 UI 里讲清楚）

---

## 7. 方块级 Diff（WorldDiff）

```
for each region 文件 (Base 与 Head 都有 / 只有一边):
    if 哈希相同: skip
    读两边的头表
    for each 区块槽位 (0..1023):
        if 两边原始压缩字节完全相同: skip
        if 只有 Head 有: 记为「新生成区块」，不参与回滚
        解码两边 sections
        for each section Y:
            if 两边 palette + data 完全一致: skip
            逐格比较 intern 后的整数，不同就产出 Change
        比较 block_entities（按坐标对齐，比较规范化 NBT 的哈希）
```

- 按 region 文件并行
- Change 用紧凑结构存：坐标打包成 `long`，before / after 是 `int`
- 目标性能：一次普通会话（≤ 200 个变化区块）在 3 秒内算完

---

## 8. 噪声过滤（NoiseFilter）

玩家没动手，世界也会变。这些不该算进「操作」：

| 类型 | 判定规则 |
|---|---|
| 作物 / 树苗生长 | 方块名相同，只有 `age`、`stage` 不同 |
| 耕地湿度 | `farmland` 只有 `moisture` 不同 |
| 树叶 | 只有 `distance`、`persistent` 不同；或自然叶子 → 空气（腐烂） |
| 红石状态 | 只有 `power`、`powered`、`lit`、`triggered` 不同 |
| 流体 | 只有 `level` 不同 |
| 草 / 菌丝蔓延 | `dirt` ⇄ `grass_block` / `mycelium` |
| 积雪结冰 | `snow` 层数变化、`water` ⇄ `ice` |
| 火 | `fire` 出现或消失 |

实现成一张可配置的规则表 `noise_rules.json`，模组方块后续可以追加。

被过滤的 Change **不丢掉**，单独记为「自然变化」，回滚时默认不动，但高级选项里可以一起回滚。

> 已知局限：苦力怕炸坑、末影人搬方块、火烧掉的木头等，路线 A 区分不出来，会被当成玩家操作。UI 上的操作名称要用「挖掘 / 破坏」这样中性的词。

---

## 9. 聚类（ChangeClusterer）

### 9.1 第一步：空间连通
- 对所有 Change 坐标做 3D 连通分量，容差半径 `r = 2`（两个变化方块相距 ≤ 2 格就算一伙，能连上窗户、门洞的空隙）
- 实现：空间哈希（按 4×4×4 分桶）+ 并查集，复杂度近似 O(n)

### 9.2 第二步：类别拆分（解决「房子紧挨着农田」）
每个方块归到一个类别：

| 类别 | 例子 |
|---|---|
| 建筑 | 木板、原木、石砖、玻璃、门、楼梯、台阶、灯 |
| 农业 | 耕地、作物、水（农田里的）、南瓜 / 西瓜、堆肥桶 |
| 红石 | 红石线、中继器、活塞、侦测器、漏斗 |
| 地形 | 泥土、石头、沙子、圆石（大量挖掘） |
| 装饰 | 花、地毯、画框所在方块 |
| 其他 | 未识别的模组方块 |

在每个连通分量内部，按类别再做一次连通分量。如果拆出来的某个子块满足：
- 方块数 ≥ 30，且
- 占原分量 ≥ 15%

就把它独立成一个操作。阈值放进配置，用真实存档调参。

类别表用规则文件 `block_categories.json`，支持通配（`*_planks`、`*_log`）和方块标签名。

### 9.3 第三步：小碎片合并
少于 8 个方块的小分量，合并进 6 格内最近的操作；附近没有就归入「零散改动」。

### 9.4 多方块结构保持完整
这些方块必须成对出现在同一个操作里，否则回滚出半扇门：
- 门（`half=upper/lower`）、床（`part=head/foot`）、高花和高草（`half`）
- 大箱子（`type=left/right`）、活塞与活塞头
- 下界传送门框架内的整片 `nether_portal`

聚类结束后做一次「伙伴修复」，把被拆开的伙伴拉回同一个操作。

### 9.5 操作的特征
每个操作记录：方块数、放置数 / 移除数、包围盒、中心点、类别占比、前 5 种主要方块。这些既给 UI 展示，也给命名用。

---

## 10. 命名（OperationNamer）

1. **本地模板**（离线可用，默认）：
   - 主要是放置 + 建筑类 → 「建造 · 橡木木板为主 · 412 块」
   - 主要是放置 + 农业类 → 「农田 · 小麦 · 96 块」
   - 主要是移除 + 地形类 → 「挖掘 · 1,203 块」
2. **AI 命名**（可选）：把特征 JSON（不含坐标以外的隐私）交给内置 AI，要求返回不超过 8 个字的名字，例如「橡木小屋」「小麦田」。失败就用模板名。

---

## 11. 回滚计划与冲突（RollbackPlanner）

### 11.1 三方比对
对选中操作里的每个 Change：

| Head 当前值 | 处理 |
|---|---|
| == `after` | 正常，写回 `before` |
| == `before` | 已经是目标状态，跳过 |
| 其他 | **冲突**：之后又被改过 |

刚退出游戏就回滚时 Head 等于 diff 时的世界，基本不会冲突。回滚更早的会话时，冲突就会出现（例如农田的水渠后来挖穿了房子的墙）。

### 11.2 冲突处理
在 UI 里列出冲突，按操作分组，给三个选项：
- 跳过冲突格（默认）
- 强制写回 `before`
- 取消

### 11.3 跨会话回滚
回滚第 N 次会话的操作时，`before / after` 取自该会话的 diff，Head 是现在的世界，三方比对规则不变。

### 11.4 预览数据
Plan 输出每个受影响区块的俯视高亮数据，给 UI 画图（§13）。

### 11.5 v2：材料返还
回滚「放置」时，被移除的方块按掉落物换算成物品，放进玩家所在位置的一个新箱子，或写进玩家背包（需要改 `playerdata/<uuid>.dat`）。本期不做。

---

## 12. 写回（RollbackApplier）

1. **确认游戏没在运行**：查 TipCL 自己的 `GameProcess` 记录，再尝试独占打开世界的 `session.lock`，失败就拒绝
2. **安全备份**：调用 `Saves.BackupSave(...)` 做整档备份，命名带 `-before-rollback`
3. 把回滚本身登记成时间线上的一次特殊会话（这样「撤销回滚」就是再回滚一次）
4. 逐个 region 文件：
   - 读进内存，解码受影响区块
   - 修改对应 section 的 palette 和 data（必要时重建 palette、重算位宽）
   - 修改 `block_entities`：`before` 有就写回原 NBT，`before` 没有就删掉
   - 把区块的 `isLightOn` 置 0，让游戏加载时重算光照（**需实测各版本是否生效**；不生效就删除受影响 section 的 `BlockLight` / `SkyLight`）
   - `Heightmaps` 处理方式同样需要实测：先保留，观察游戏是否自动修正
   - 用原压缩类型重新压缩
   - 整个 region 文件重新紧凑排扇区，写到 `.mca.tmp`，`fsync` 后原子替换
5. 任一步失败：从第 2 步的备份整体恢复，报错

---

## 13. 界面（App）

入口：实例详情 → 存档 → 选中世界 → 「时光机」。

```
┌ 时光机 · 我的生存世界 ─────────────────────────────┐
│ 时间线                    │  俯视预览                │
│ ● 12/03 21:00–22:10       │  ┌──────────────────┐   │
│   ☑ 橡木小屋   412 块      │  │  蓝 = 建筑          │   │
│   ☐ 小麦田      96 块      │  │  绿 = 农业          │   │
│   ☐ 零散改动    23 块      │  │  红框 = 将被回滚     │   │
│ ● 12/02 20:15–21:40       │  └──────────────────┘   │
│   ☐ 挖掘     1,203 块      │                         │
│                           │  [预览]  [回档所选]       │
└───────────────────────────────────────────────────┘
```

- 俯视图：对每个操作的包围盒，取每列最高的变化方块，按类别上色
- 点操作 → 右侧地图定位、显示包围盒坐标，方便玩家进游戏确认
- 「回档所选」→ 冲突对话框（有冲突时）→ 确认卡 → 进度 → 完成提示「已备份，可在时间线里撤销」
- 会话结束后如果检测到操作，在首页「日志」卡片或通知里提示一句

---

## 14. AI 与 MCP 工具

接进 `Launcher/Ai/Tools.cs` 的按需加载机制，写操作走现有 `ConfirmCard` 确认：

| 工具 | 读 / 写 | 说明 |
|---|---|---|
| `list_world_sessions` | 读 | 某世界的会话列表 |
| `list_operations` | 读 | 某会话的操作及特征 |
| `preview_rollback` | 读 | 给定操作 ID，返回改动数、冲突数、预览摘要 |
| `rollback_operations` | 写（需确认） | 执行回滚 |
| `undo_rollback` | 写（需确认） | 撤销上一次回滚 |

典型对话：「把昨天盖的房子撤了，农田留着」→ AI 调 `list_operations` 匹配到「橡木小屋」→ `preview_rollback` → 确认卡 → `rollback_operations`。

---

## 15. 配置项

| 键 | 默认 | 说明 |
|---|---|---|
| `timemachine.enabled` | `true` | 总开关 |
| `timemachine.keep_sessions` | `20` | 保留会话数 |
| `timemachine.keep_days` | `30` | 保留天数 |
| `timemachine.cluster_gap` | `2` | 连通容差 |
| `timemachine.split_min_blocks` | `30` | 类别拆分最小方块数 |
| `timemachine.split_min_ratio` | `0.15` | 类别拆分最小占比 |
| `timemachine.ai_naming` | `true` | AI 命名 |

---

## 16. 测试

### 16.1 单元测试（`tests/TipCL.Tests`）
- NBT 读写往返：读进再写出，字节级一致
- palette 编解码：随机方块数组 → 编码 → 解码，完全一致；覆盖 1、2、16、17、256 种方块的位宽边界
- RegionFile：读写往返；外置 `.mcc` 区块
- 聚类：合成坐标集（两个相邻长方体，一个木板一个耕地）能拆成两个操作
- 伙伴修复：门、床、大箱子不会被拆开
- Planner：三种 Head 状态各一条用例

### 16.2 黄金存档测试
在 1.18.2、1.20.1、1.21.x 各准备一个小存档，脚本化场景：
1. 只盖房子 → 回滚 → 与 Base 逐格一致
2. 房子 + 相邻农田 → 只回滚房子 → 房子区域等于 Base，农田区域等于 Head
3. 箱子装物品后回滚 → 箱子消失
4. 回滚后撤销回滚 → 与回滚前一致

### 16.3 属性测试
「回滚某会话的全部操作」后，世界应等于 Base（自然变化除外）。

### 16.4 手动验证
回滚后进游戏：光照有没有黑块、有没有「区块损坏」报错、模组方块是否正常。

---

## 17. 里程碑

| 编号 | 内容 | 完成标准 |
|---|---|---|
| M1 | NBT + RegionFile + ChunkCodec | 往返测试全过，能读三个版本的黄金存档 |
| M2 | SnapshotStore + 启动 / 退出挂接 | 启动前自动快照，退出后生成会话清单 |
| M3 | WorldDiff + NoiseFilter | 黄金存档场景 1、2 的 diff 正确 |
| M4 | ChangeClusterer + Namer | 场景 2 能拆成两个操作 |
| M5 | Planner + Applier | 场景 1–4 全过，进游戏无异常 |
| M6 | 时光机界面 | 能勾选、预览、回滚、撤销 |
| M7 | AI / MCP 工具 | 一句话完成回滚 |

M1–M5 是核心，可以不带界面先用 MCP 工具跑通。

---

## 18. 风险与待定问题

| 风险 | 应对 |
|---|---|
| 首次快照大存档很慢 | 后台复制 + 进度提示；支持 reflink；可以只对「最近玩过的世界」开启 |
| 磁盘占用 | 内容寻址去重 + 保留策略 + 设置里显示占用 |
| 改完光照 / 高度图出问题 | M5 前做专项实测；保底删除光照数据让游戏重算 |
| 模组把数据存在区块之外（如部分科技模组的网络数据） | 回滚只动方块，界面提示「模组附加数据可能不一致」；可做黑名单 |
| 自然变化误判 | 规则表可配置；自然变化单独归类、默认不回滚 |
| 相邻且同类别的两件事（两栋挨着的房子） | 路线 A 分不开，玩家可以手动「拆分操作」（v2：在俯视图上框选）；根治靠路线 B |
| LZ4 压缩的世界 | MVP 不支持，提示；后续实现 lz4-java 分块格式 |

待定：
1. 快照是每次启动都拍，还是只对开启了时光机的世界拍？（建议：默认只对最近 3 个玩过的世界开启）
2. Windows 版是否同步做，还是 Linux 主线跑稳后再移植？
3. 多人联机（Terracotta 开房）时房主世界的会话怎么划分？

---

## 19. 与路线 B 的衔接

路线 B 的伴生模组会产出带时间和玩家的精确日志。届时只需要：
- 新增一个 `OperationSource` 接口：`SnapshotDiffSource`（本设计）和 `CompanionLogSource`（模组日志）
- 聚类、命名、Planner、Applier、界面、AI 工具全部复用

所以先做 A 不会白做。
