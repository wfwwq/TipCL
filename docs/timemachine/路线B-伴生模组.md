# TipCL「时光机」：路线 B · 伴生模组（TipCL Companion）工程设计

> 版本 v0.1 · 2026-12-03 · 状态：设计草案，尚未实现
> 路线 B = 在游戏里装一个轻量模组，实时记录每一次方块变化及其来源，写成日志；启动器读日志切分「操作」，回滚引擎沿用路线 A。另外支持游戏内直接撤销。
> 总览见 [时光机-方案总览.md](时光机-方案总览.md)，路线 A 见 [选择性回档-工程设计.md](选择性回档-工程设计.md)，两者合并见 [时光机-混合方案.md](时光机-混合方案.md)。

---

## 1. 目标与边界

### 1.1 路线 B 要补上路线 A 做不到的事
| 路线 A 的短板 | 路线 B 怎么解决 |
|---|---|
| 不知道顺序和时间 | 每条记录带毫秒时间戳和服务器刻号 |
| 相邻同类的两件事分不开（两栋挨着的房子） | 按「玩家 + 时间间隔 + 空间跳跃」切分 |
| 自然变化只能靠规则猜 | 每条记录带来源（玩家 / 爆炸 / 自然 / 命令……） |
| 多人存档不知道是谁 | 记录玩家 UUID |
| 只能退出后回滚 | 游戏内 `/tipcl undo`，以及（v2）启动器实时调用 |

### 1.2 本期范围（B-MVP）
- 加载器：**Fabric**
- MC 版本：先 **1.21.1**，再 1.20.1 和当时最新的 1.21.x
- 记录：方块变化、方块实体数据变化（箱子内容、告示牌文字等）
- 来源：玩家破坏 / 放置 / 交互、爆炸、命令、其余归为「自然 / 未知」
- 单人游戏（集成服务器）和 TipCL 联机开房（房主的集成服务器）
- 日志写成启动器能读的文件格式（§6）
- 游戏内命令：查看时间线、撤销操作、撤销回滚

### 1.3 不在本期范围
- NeoForge / Forge（B-MVP 之后，见 §14）
- 实体（生物、掉落物、展示框、盔甲架）的记录与回滚
- 玩家背包和材料返还（v2，与路线 A 共用规则）
- 专用服务器的权限系统（LuckPerms 之类）
- 客户端俯视预览、游戏内方块高亮（v2）

---

## 2. 整体架构

```
┌──────────── TipCL 启动器 ────────────┐            ┌──────────── Minecraft 进程 ────────────┐
│ LaunchFlow                            │  JVM 参数   │ 集成服务器线程                           │
│  ├ 选择要不要注入伴生模组 ─────────────┼──────────► │  Level.setBlock (mixin，唯一记录点)       │
│  └ -Dfabric.addMods=<companion.jar>   │            │    + CauseContext（谁、什么动作）          │
│    -Dtipcl.session=<id>               │            │        │                                 │
│    -Dtipcl.journal=<dir>              │            │        ▼                                 │
│                                       │            │  RecordQueue（无锁队列）                  │
│ GameProcess 退出                      │            │        │                                 │
│  └ CompanionLogSource 读日志 ◄────────┼── 文件 ──── │  JournalWriter 线程 → <world>/tipcl/journal│
│     → 切分 → 时间线 → 回滚引擎（A）    │            │                                          │
│                                       │            │  /tipcl 命令 → InGameRollback             │
│ （v2）实时 IPC ◄──────── localhost ───┼──────────► │  （v2）IpcServer                          │
└───────────────────────────────────────┘            └──────────────────────────────────────────┘
```

两部分：
1. **模组（Java）**：记录、写日志、游戏内撤销
2. **启动器（C#）**：注入模组、读日志、切分操作、离线回滚（复用 A）

---

## 3. 模组的分发与注入

### 3.1 不往玩家的 mods 目录里塞文件
Fabric Loader 从 0.12 起支持系统属性 `fabric.addMods`，可以从任意路径加载额外的模组 jar。TipCL 在启动参数里加：

```
-Dfabric.addMods=<TIPCL_HOME>/runtime/companion/tipcl-companion-<mc>-<ver>.jar
```

好处：
- 不污染实例的 `mods/`，卸载 = 不加参数，干净
- 模组列表页、整合包导出都不会带上它
- 版本由 TipCL 统一管理和更新

`fabric.addMods` 的值用平台路径分隔符（Linux `:`，Windows `;`）。如果实例已经设了这个属性，追加而不是覆盖。

### 3.2 挂接点
- `src/TipCL.Core/Launcher/LaunchFlow.cs`：在组装 JVM 参数时判断是否注入（与现有 `launch.before` 插件钩子同一阶段，但这是内置逻辑，不走插件）
- 注入条件（全部满足）：
  1. 该世界开启了时光机，且用户开启了「精确记录（伴生模组）」
  2. 实例加载器是 Fabric，Fabric Loader ≥ 0.12
  3. MC 版本在支持列表里，并且 TipCL 有对应 jar（内置或已下载）
  4. 实例的 mods 里没有同 id 的模组（用户手动装过就不再注入，避免重复）
- 不满足时静默退回路线 A，在时光机页面显示原因

### 3.3 与启动器的握手参数
| 系统属性 | 含义 |
|---|---|
| `tipcl.session` | 本次会话 id（与路线 A 的会话 id 相同） |
| `tipcl.journal` | 可选：日志根目录覆盖；默认写在世界目录下（§6.1） |
| `tipcl.companion.config` | 可选：配置文件路径 |

没有这些属性时（例如玩家用别的启动器打开同一个实例），模组照常记录，会话 id 自己生成，启动器下次看到时把它当作「外部会话」导入。

### 3.4 构建与发布
- 每个 MC 版本一个 jar，TipCL 维护一个清单 `companion-index.json`：`{mc, loader, version, url, sha256, minLoader}`
- 首次需要时下载，走 TipCL 现有下载器，校验 sha256
- 依赖：只依赖 Fabric Loader 和 Fabric API；**不用 Kotlin**（避免额外依赖 fabric-language-kotlin），不打包数据库驱动

---

## 4. 记录点：只挂一个地方

### 4.1 为什么不照抄 Ledger
Ledger 为了给每种行为分类，写了上百个 mixin（门、床、蛋糕、炼药锅、讲台、告示牌、各种实体……）。这对服主查日志有用，对「按操作回滚」是过度设计，而且每个 MC 版本都要逐个修。

路线 B 的做法：**所有方块变化只在一个地方记录，来源由一个线程局部的「上下文栈」标注**。

### 4.2 唯一记录点
在服务器世界写方块的入口上记录变化：

```java
// 伪代码，目标方法按 Mojang 官方映射；签名随版本变化，需按版本确认
@Mixin(Level.class)
abstract class LevelSetBlockMixin {
    @Inject(method = "setBlock(Lnet/minecraft/core/BlockPos;Lnet/minecraft/world/level/block/state/BlockState;II)Z",
            at = @At("HEAD"))
    private void tipcl$before(BlockPos pos, BlockState state, int flags, int depth, CallbackInfoReturnable<Boolean> cir) {
        if (!((Object) this instanceof ServerLevel level)) return;
        Recorder.captureBefore(level, pos);          // 记下旧状态和旧方块实体
    }

    @Inject(method = "...同上...", at = @At("RETURN"))
    private void tipcl$after(..., CallbackInfoReturnable<Boolean> cir) {
        if (!cir.getReturnValue()) return;           // 没改成就不记
        Recorder.captureAfter(level, pos, CauseContext.current());
    }
}
```

要点：
- 只处理 `ServerLevel`（客户端世界不记）
- 旧状态 == 新状态时不记
- 区块生成阶段（世界生成写的是 `ProtoChunk`，不经过这里）天然不记；如果某个版本的生成会走到这里，用区块状态判断排除
- 有些版本里部分写入会直接调 `LevelChunk.setBlockState`。实现时逐版本确认，必要时第二个记录点挂在 `LevelChunk.setBlockState` 上，并用一个线程局部标记防止重复记录

### 4.3 方块实体数据
箱子放进拿出、告示牌改字、讲台放书，不一定经过 `setBlock`。做法：
1. mixin `BlockEntity.setChanged()`，把坐标加入本刻的「脏集合」，同时记下当前上下文
2. 每个服务器刻结束时（`ServerTickEvents.END_WORLD_TICK`），对脏集合里的方块实体取 NBT，和缓存的上一版比较，有变化就出一条 `be` 记录
3. 缓存只保存「本会话里被碰过的」方块实体，首次碰到时先存一份基线

### 4.4 来源上下文（CauseContext）
线程局部的栈。进入某种行为时压栈，离开时弹栈；记录时取栈顶。

| 来源 `cause` | 在哪压栈（mixin 目标按版本确认） | 带的信息 |
|---|---|---|
| `player.break` | `ServerPlayerGameMode.destroyBlock` | 玩家 UUID |
| `player.place` | `BlockItem.place` | 玩家 UUID、物品 |
| `player.use` | `ServerPlayerGameMode.useItemOn`（开门、拉杆、种地、倒水桶……） | 玩家 UUID |
| `player.bucket` | `BucketItem` 的倒出 / 装起 | 玩家 UUID |
| `explosion` | `Explosion` / `ServerExplosion`（1.21.2 起改名）的方块破坏阶段 | 爆炸源（苦力怕 / TNT / 床……）、点燃者（能拿到时） |
| `command` | `/setblock`、`/fill`、`/clone` 的执行 | 执行者 |
| `mob` | 末影人搬方块、凋灵、劫掠兽、羊吃草、蠹虫 | 实体类型 |
| `rollback` | 本模组自己的回滚 | 回滚 id |
| `natural` | 栈为空时的默认值（随机刻、流体刻、计划刻、活塞、红石、火蔓延……） | — |

只有前 4 行需要「玩家」。B-MVP 必做 `player.*`、`explosion`、`command`、`rollback`，`mob` 可以先归 `natural`。

**连带变化**：玩家破坏一个方块导致上面的火把掉落、沙子下落、门的另一半消失，这些变化发生在同一调用栈里，自然继承玩家上下文，正好归到同一个操作。延迟到下一刻才发生的（沙子落地、水流）会变成 `natural`，回滚时由三方比对兜底。

### 4.5 性能预算
- 目标：记录开销 < 1% 服务器刻时间；普通建造（每秒几十个方块）时不可感知
- 记录点只做：取旧状态（已在内存）、构造一个小对象、放进无锁队列
- 方块状态在模组侧 intern 成整数，日志里写字符串表 + 整数（§6）
- 写盘在独立线程，批量 + 定时刷新（默认每 2 秒或每 2,000 条）
- `natural` 来源**默认只计数不写明细**（作物生长、流体、树叶每秒成百上千），可在配置里打开。回滚不需要它们：三方比对已经保证不会误伤
- 压测场景：TNT 连环爆炸（一刻几千个变化）、大型红石机器、刷怪塔。超过队列上限时丢弃 `natural` 明细，绝不阻塞服务器线程

---

## 5. 切分成「操作」（OperationSegmenter，在启动器里）

日志只是一串带来源的方块变化。切分在启动器的 C# 里做，这样算法改了不用发新模组。

### 5.1 规则
只对 `player.*` 来源的记录切分，按玩家分组，按时间排序，满足任一条件就开新操作：

| 条件 | 默认值 |
|---|---|
| 两次变化之间停手超过 | 90 秒 |
| 新变化离当前操作的包围盒超过 | 24 格 |
| 换了维度 | — |
| 主类别变了（建筑 → 农业），且新类别已连续出现 | 20 个方块 |

然后：
1. 每个时间段内再跑一遍路线 A 的空间连通（同一段时间在两个地方干活，比如来回跑）
2. 伙伴修复（门、床、大箱子，规则同 A §9.4）
3. 小于 8 个方块的碎片合并进时间上最近的操作

`explosion`、`command`、`mob` 来源各自单独成操作（例如「苦力怕爆炸 · 37 块」），默认不勾选但可以回滚。`natural` 不成操作。

### 5.2 和路线 A 的区别
| | 路线 A | 路线 B |
|---|---|---|
| 主键 | 空间 | 时间 + 玩家 |
| 两栋挨着的房子 | 分不开 | 先后建的就能分开 |
| 同一时间在两处干活 | 分得开 | 分得开（时间段内再做空间连通） |
| 操作时间 | 只有会话 | 精确到秒 |

### 5.3 命名
沿用 A 的 `OperationNamer`。B 的特征里多了时间和玩家，模板名变成「14:03 建造 · 橡木木板为主 · 412 块」，联机时前面加玩家名。

### 5.4 调参
所有阈值放进配置。上线前用真实游玩录下的日志调参：至少 10 段不同风格（建房、开矿、种地、修红石）的会话，人工标注「这是几件事」，以切分结果和人工标注的一致率为指标。

---

## 6. 日志格式（模组 ↔ 启动器的契约）

### 6.1 存放位置
```
<世界目录>/tipcl/
  world-id                       # 世界的 UUID，首次创建；世界改名后靠它对上时间线
  journal/
    <sessionId>.000.tjl          # 正在写的段
    <sessionId>.001.tjl.gz       # 写完的段，压缩
    <sessionId>.idx.json         # 会话摘要（结束时写）
  companion.json                 # 模组配置（可选）
```

写在世界目录里的理由：日志跟着世界走（复制、备份、改名都不丢）。路线 A 的快照和 diff 必须**排除 `tipcl/` 目录**。

### 6.2 段文件
- 编码：UTF-8，每行一条 JSON（NDJSON）。人能读、C# 和 Java 都不用额外库
- 每段最多 8 MB 或 5 分钟，写满就关闭、gzip、开下一段
- 写入用追加 + 定时 `flush` / `fsync`。游戏崩溃时最多丢最后一次刷新以后的记录（默认 2 秒）
- 启动器读到未关闭的段（没有 `end` 记录）时，读到最后一个完整的行为止，并把会话标记为「不完整」

### 6.3 记录类型（v1）
```jsonc
{"t":"hdr","v":1,"session":"20261203-213000-ab12","world":"<world-id>","mc":"1.21.1","loader":"fabric","mod":"0.1.0","dv":3955,"start":1764768600000}
{"t":"str","i":17,"s":"minecraft:oak_planks"}                      // 字符串表：方块状态（规范化，同 A §5.3）、维度、来源
{"t":"plr","i":2,"uuid":"…","name":"Steve"}                       // 玩家表
{"t":"blk","q":1203,"ts":1764768612345,"tick":48211,"d":3,"x":120,"y":64,"z":-33,"f":0,"to":17,"c":5,"p":2}
{"t":"be","q":1204,"ts":…,"tick":…,"d":3,"x":121,"y":64,"z":-33,"f":"<base64 NBT 或 null>","to":"<base64 NBT 或 null>","c":6,"p":2}
{"t":"nat","tick":48300,"n":512}                                   // natural 计数（不写明细时）
{"t":"rb","q":1300,"ts":…,"rollback":"rb-3","ops":["…"]}            // 本会话内做过的游戏内回滚
{"t":"hb","ts":…,"tick":…}                                         // 心跳，每 30 秒
{"t":"end","ts":…,"reason":"normal"}                               // 正常退出
```

字段说明：
| 字段 | 含义 |
|---|---|
| `q` | 会话内单调递增序号，排序和去重用 |
| `d` | 维度，字符串表索引 |
| `f` / `to` | 旧 / 新方块状态，字符串表索引（`blk`）；或 base64 的二进制 NBT（`be`） |
| `c` | 来源，字符串表索引（`player.break`、`explosion`……） |
| `p` | 玩家表索引，没有就省略 |

约定：
- 方块状态字符串**必须**和路线 A 的 `BlockState.Canonical` 一致：`命名空间:名字[属性按键名排序]`，没有属性就不带方括号
- 方块实体 NBT 用 Minecraft 的二进制 NBT（不压缩），启动器用 A 的 `NbtReader` 解析
- 加字段向后兼容；改语义升 `v`。启动器遇到更高的 `v` 时只读它认识的字段，并提示更新

### 6.4 会话摘要 `<sessionId>.idx.json`
退出时写：记录条数、玩家列表、维度列表、各来源计数、首末时间、段文件列表及 sha256。启动器先读摘要，列时间线不用解压全部段。

---

## 7. 启动器侧（C#）

新增到 `src/TipCL.Core/Launcher/Rollback/Companion/`：

| 文件 | 职责 |
|---|---|
| `CompanionInjector.cs` | 判断能否注入、拼 JVM 参数、管理 jar 下载和版本 |
| `JournalReader.cs` | 读段文件（含 gzip、未关闭的段）、字符串表、校验 |
| `OperationSegmenter.cs` | §5 的切分 |
| `CompanionLogSource.cs` | 实现混合方案里的 `IOperationSource`，产出与 A 相同的 `Session` / `Operation` / `Change` |

复用路线 A：`ChangeClusterer`（时间段内的空间连通、伙伴修复）、`OperationNamer`、`RollbackPlanner`、`RollbackApplier`、`TimelineStore`、界面、AI 工具。

离线回滚（游戏已关闭）完全走 A 的 `RollbackApplier`：日志只负责告诉它「哪些坐标、before、after」。

---

## 8. 游戏内撤销

### 8.1 命令
| 命令 | 作用 |
|---|---|
| `/tipcl timeline [玩家]` | 列出本世界最近的操作（可点击） |
| `/tipcl show <操作>` | 显示操作的方块数、范围、时间 |
| `/tipcl undo <操作>` | 撤销该操作 |
| `/tipcl undo last` | 撤销自己最近的一个操作 |
| `/tipcl redo` | 撤销上一次撤销 |

权限：单人游戏默认可用（开了作弊才可用，与原版命令一致，可配置）；联机时只有房主（权限等级 ≥ 2）能撤销别人的操作，玩家只能撤销自己的。

### 8.2 游戏内的「操作」从哪来
游戏内也需要切分。做法：模组里用同一套规则的 Java 实现（只做 §5.1 的时间 / 距离 / 维度规则，不做类别拆分和命名），名字用模板。启动器侧的切分更完整，两边可能不完全一致，界面上以启动器为准；游戏内命令只用来「快速撤销刚做的事」。

### 8.3 执行
1. 生成计划：三方比对（规则同 A §11.1），当前世界状态直接从 `ServerLevel` 读
2. 有冲突时在聊天栏列出数量，默认跳过冲突格，加 `force` 参数才覆盖
3. 压入 `rollback` 上下文，在服务器线程上分批写：每刻最多 N 个方块（默认 4,096），按区块分组
4. 未加载的区块：临时加票加载，写完释放
5. 写方块用不产生掉落物、不触发邻居更新连锁的标志位组合（具体标志按版本实测，目标是「放回原样」而不是「模拟玩家操作」）
6. 方块实体：先写方块，再用保存的 NBT 恢复数据
7. 回滚本身写进日志（`t:"rb"` + 它产生的 `blk` 记录，来源 `rollback`），所以能被再撤销

### 8.4 安全
- 游戏内撤销前没有整档备份（游戏在运行，不能安全复制），所以：
  - 单次撤销超过 20,000 个方块时要求确认
  - 撤销本身完整记录在日志里，`/tipcl redo` 可以反向执行
  - 退出游戏后，启动器的时间线会显示这次游戏内撤销，必要时还能从会话开始前的快照整体恢复（混合方案里快照一直在）

---

## 9. 多人与联机

- 单人游戏：模组跑在集成服务器里，正常记录
- TipCL 联机开房（Terracotta，局域网开放）：仍是房主的集成服务器，**只需要房主装**，访客不用装，所有人的操作都按 UUID 记下来
- 专用服务器：模组可以装在服务器上单独使用（环境声明为 `*`，客户端部分为空）。启动器读不到远程日志，B-MVP 不做专用服务器的界面，只保留游戏内命令

这正好回答总览里的待定问题「联机怎么划分会话」：会话仍按房主的一次启动划分，操作按玩家区分。

---

## 10. 模组工程结构

```
tipcl-companion/
  build.gradle                # Fabric Loom，Mojang 官方映射
  src/main/java/net/tipcl/companion/
    Companion.java            # 入口：读系统属性、注册事件和命令
    record/
      CauseContext.java       # 线程局部上下文栈
      Recorder.java           # captureBefore / captureAfter，intern
      RecordQueue.java        # 有界无锁队列
      BlockEntityTracker.java # 脏集合 + NBT 比较
    journal/
      JournalWriter.java      # 写盘线程、分段、gzip、心跳、摘要
      Records.java            # 记录序列化
    rollback/
      Segmenter.java          # 游戏内简化切分
      InGameRollback.java     # 计划 + 分批执行
      TipclCommand.java       # /tipcl
    mixin/
      LevelSetBlockMixin.java
      BlockEntitySetChangedMixin.java
      cause/                  # 各来源的压栈点
  src/main/resources/
    fabric.mod.json
    tipcl-companion.mixins.json
```

- 语言：Java（mixin 只能用 Java，整体用 Java 免去 Kotlin 依赖）
- 映射：Mojang 官方映射（可叠加 Parchment 参数名）
- 多版本：每个 MC 版本一个构建；版本差异集中在 mixin 目标和少数 API，用独立的小源码集隔离。版本多了以后可以评估多版本构建工具（如 Stonecutter），B-MVP 不引入
- 许可：参考 Ledger（LGPL-3.0）的设计思路，不复制其代码

---

## 11. 配置（`<世界>/tipcl/companion.json`，启动器可写）

| 键 | 默认 | 说明 |
|---|---|---|
| `enabled` | `true` | 总开关 |
| `recordNatural` | `false` | 是否写 natural 明细 |
| `flushIntervalMs` | `2000` | 刷盘间隔 |
| `queueCapacity` | `200000` | 队列上限，满了丢 natural |
| `segmentMaxBytes` | `8388608` | 段大小 |
| `ingame.enabled` | `true` | 游戏内命令 |
| `ingame.blocksPerTick` | `4096` | 撤销每刻方块数 |
| `ingame.confirmAbove` | `20000` | 超过多少方块要确认 |
| `ingame.requireCheats` | `true` | 单人是否要求开作弊 |

切分阈值（§5.1）在启动器配置里，不在模组里。

---

## 12. 测试

### 12.1 模组
- Fabric 的游戏测试框架（gametest）跑在无头服务器里：
  - 用假玩家放置 / 破坏方块，检查日志记录的来源和玩家
  - 门、床、大箱子：一次操作产生的两半都在同一来源下
  - TNT：来源为 `explosion`
  - `/fill`：来源为 `command`
  - 游戏内撤销后世界与操作前逐格一致；撤销的撤销与撤销前一致
- 压测：TNT 连环爆炸、10 万方块 `/fill`，测服务器刻耗时增量和队列水位

### 12.2 启动器
- `JournalReader`：正常段、gzip 段、截断的段、坏行、更高版本 `v`
- `OperationSegmenter`：合成日志（两栋挨着先后建的房子 → 两个操作；来回跑的两处 → 两个操作）
- 端到端：真实游戏录一段日志 → 退出 → 时间线 → 离线回滚 → 进游戏检查

### 12.3 对账测试（与混合方案共用）
同一会话同时有快照和日志时：日志重放到 Base 上，结果应等于 Head（自然变化除外）。不等就说明有漏记的写入路径（§13）。

---

## 13. 风险

| 风险 | 应对 |
|---|---|
| 有写入路径绕过了记录点（某些版本、某些模组直接改区块） | 对账测试（§12.3）找出来；混合方案里快照 diff 兜底，差集显示为「未记录的变化」 |
| 其它模组也 mixin 了 `setBlock`，冲突或顺序问题 | 只用 `@Inject` 不改行为；记录失败只打日志不抛异常；兼容性列表 |
| 性能模组（如 Lithium）改了相关代码路径 | 重点测试 Lithium、C2ME 等常见优化模组；不兼容时在启动器里提示并退回路线 A |
| MC 版本更新导致 mixin 失效 | mixin 失效时模组自我禁用记录并写一条 `t:"err"`，启动器看到就退回 A；每个新版本发布后跑 gametest |
| 日志被删 / 损坏 | 混合方案里退回快照 diff |
| 游戏内撤销误伤 | 三方比对 + 确认阈值 + 可再撤销 + 启动器快照 |
| 隐私（联机时记录了别人的 UUID 和行为） | 日志只存在房主本地；时间线里玩家名只给房主看；提供清除 |

---

## 14. 里程碑

| 编号 | 内容 | 完成标准 |
|---|---|---|
| B1 | 模组骨架 + 唯一记录点 + 写日志（无来源） | 1.21.1 上放 / 拆方块都有记录，崩溃后日志可读 |
| B2 | 来源上下文：`player.*`、`explosion`、`command` | gametest 的来源用例全过 |
| B3 | 方块实体追踪 | 箱子内容、告示牌改字有记录 |
| B4 | 启动器：注入 + `JournalReader` + `OperationSegmenter` | 两栋先后建的相邻房子切成两个操作 |
| B5 | 接入混合方案，离线回滚走 A 的引擎 | 端到端回滚正确 |
| B6 | 游戏内命令与撤销 | `/tipcl undo last` 正确，可 redo |
| B7 | 1.20.1、最新版适配 | gametest 全过 |
| B8 | NeoForge | 同上 |
| v2 | 实时 IPC（§15）、游戏内高亮预览、材料返还 | — |

B1–B5 是核心，B6 以后可以按需求排。

---

## 15. v2：游戏运行时与启动器实时通信

让 TipCL 的 AI 在游戏开着的时候也能「把刚才那栋房子撤了」：

- 模组在 `127.0.0.1` 上开一个随机端口，端口和一次性令牌写进 `<世界>/tipcl/ipc.json`（启动器也可以通过 `-Dtipcl.ipcToken` 预先给令牌）
- 协议：换行分隔 JSON 的请求 / 响应，方法与 AI 工具一一对应：`list_operations`、`preview_rollback`、`rollback_operations`、`undo_rollback`
- 只接受本机连接，校验令牌
- 启动器侧：时光机服务检测到游戏在运行且 IPC 可用时，走 IPC；否则走离线

---

## 16. NeoForge 说明（B8）

- 记录点和来源上下文的思路完全一样，mixin 目标相同（都是 Mojang 官方映射）
- 注入方式不同：NeoForge 没有和 `fabric.addMods` 对等的成熟方案，B8 时需要实测。退路是把 jar 放进实例 `mods/` 并加 `tipcl-` 前缀，启动器在启动前放入、退出后移除，模组列表页过滤掉它
- 事件注册换成 NeoForge 的事件总线（刻结束、命令注册）
