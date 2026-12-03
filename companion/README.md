# TipCL Companion（Fabric 1.21.1）

TipCL「时光机」路线 B 的伴生模组：在服务器线程上记录每一个方块和方块实体变化及其来源，
写成启动器可读的 NDJSON 日志，并提供游戏内 `/tipcl` 撤销/重做。

模组只依赖 Fabric Loader，**不依赖 Fabric API**，因此可以通过 `-Dfabric.addMods=...`
注入到任何 Fabric 1.21.1 实例（客户端、集成服务器、专用服务器均可）。

## 构建

要求：

- JDK 21（编译目标 Java 21；用 JDK 25 运行 Gradle 8.8 不受支持，请把 `JAVA_HOME` 指向 21）
- 网络可访问 `maven.fabricmc.net`、Maven Central 和 Mojang 的版本元数据

```bash
cd companion
export JAVA_HOME=/path/to/jdk-21
./gradlew build          # Windows: gradlew.bat build
```

产物：

```
companion/build/libs/tipcl-companion-0.1.0.jar
companion/build/libs/tipcl-companion-0.1.0-sources.jar
```

工程参数：

| 项 | 值 |
|---|---|
| Minecraft | 1.21.1 |
| 映射 | **Mojang 官方映射（mojmap）**，`loom.officialMojangMappings()` |
| Fabric Loom | 1.7.4 |
| Gradle | 8.8（wrapper 已生成） |
| Fabric Loader | 0.16.9 |
| Java | 21 |

`gradle/wrapper/gradle-wrapper.properties` 的下载地址指向华为云 Gradle 镜像
（本机到 `services.gradle.org` 很慢）；如果你的网络访问官方源更快，可以改回：

```
distributionUrl=https\://services.gradle.org/distributions/gradle-8.8-bin.zip
```

## 注入与握手

启动器在 JVM 参数里加：

```
-Dfabric.addMods=<TIPCL_HOME>/runtime/companion/tipcl-companion-1.21.1-0.1.0.jar
-Dtipcl.session=20261203-213000-ab12
-Dtipcl.journal=<可选的 journal 目录>
-Dtipcl.mc=1.21.1
```

- `tipcl.session`：会话 id，和启动器侧一致；没有时模组自己生成
  `yyyyMMdd-HHmmss-xxxx`，启动器下次看到时按「外部会话」导入。
- `tipcl.journal`：**journal 目录本身**的覆盖（不是 world 根目录）；
  默认 `<world>/tipcl/journal`。
- `tipcl.mc`：写入 header 的 MC 版本；没有时取当前游戏的版本。
- `tipcl.companion.config`：可选的配置文件路径覆盖；默认 `<world>/tipcl/companion.json`。
- 如果实例已经设置了 `fabric.addMods`，启动器应使用平台路径分隔符追加，不要覆盖。

模组不写实例的 `mods/` 目录；卸载 = 去掉参数。

## 配置

`<world>/tipcl/companion.json`，首次启动自动生成：

```json
{
  "enabled": true,
  "recordNatural": false,
  "flushIntervalMs": 2000,
  "queueCapacity": 200000,
  "segmentMaxBytes": 8388608,
  "ingame": {
    "enabled": true,
    "blocksPerTick": 4096,
    "confirmAbove": 20000,
    "requireCheats": true
  }
}
```

| 键 | 默认 | 说明 |
|---|---|---|
| `enabled` | `true` | 总开关；关闭后不建日志、不注册可用命令 |
| `recordNatural` | `false` | 是否写 `natural` 明细；关闭时只写 `nat` 计数 |
| `flushIntervalMs` | `2000` | 刷盘间隔（同时每 2000 条记录刷一次） |
| `queueCapacity` | `200000` | 有界无锁队列；满了丢记录，绝不阻塞服务器刻 |
| `segmentMaxBytes` | `8388608` | 单段上限，超过后 gzip 并开下一段 |
| `ingame.enabled` | `true` | 游戏内 `/tipcl` 命令 |
| `ingame.blocksPerTick` | `4096` | 撤销每刻最多写回的方块数 |
| `ingame.confirmAbove` | `20000` | 超过该数量需要 `confirm` |
| `ingame.requireCheats` | `true` | 单人游戏是否要求开启作弊 |

## 日志契约（v1）

### 位置

```
<世界目录>/tipcl/
  world-id                       # 世界 UUID，首次创建后写入
  companion.json
  journal/
    <session>.000.tjl            # 正在写的段（play 中）
    <session>.000.tjl.gz         # 写完/退出后压缩
    <session>.001.tjl.gz
    <session>.idx.json           # 正常退出时写
```

写在世界目录里，日志跟着世界复制、备份、改名走。路线 A 的快照/diff 必须排除 `tipcl/`。

### 记录类型

UTF-8，每行一条 JSON（NDJSON）。以下是真实运行产生的样例（NBT 过长处用 `…` 代替）：

```json
{"t":"hdr","v":1,"session":"test-20261204-6","world":"12071303-2fb6-4a65-94a3-f16945e17ba8","mc":"1.21.1","loader":"fabric","mod":"0.1.0","dv":3955,"start":1796318507453}
{"t":"str","i":1,"s":"player.break"}
{"t":"plr","i":0,"uuid":"30fecbe1-2271-3418-8553-d3ded0e95f56","name":"TestBot"}
{"t":"str","i":2,"s":"minecraft:grass_block[snowy=false]"}
{"t":"str","i":3,"s":"minecraft:air"}
{"t":"blk","q":1,"ts":1796318513653,"tick":124,"d":0,"x":-9,"y":-61,"z":8,"f":2,"to":3,"c":1,"p":0}
{"t":"str","i":4,"s":"player.place"}
{"t":"str","i":5,"s":"minecraft:oak_planks"}
{"t":"blk","q":2,"ts":1796318515192,"tick":155,"d":0,"x":-7,"y":-60,"z":8,"f":3,"to":5,"c":4,"p":0}
{"t":"str","i":8,"s":"player.use"}
{"t":"str","i":9,"s":"minecraft:oak_door[facing=east,half=lower,hinge=left,open=true,powered=false]"}
{"t":"blk","q":6,"ts":1796318517307,"tick":197,"d":0,"x":-6,"y":-60,"z":8,"f":6,"to":9,"c":8,"p":0}
{"t":"be","q":19,"ts":1796316565128,"tick":53,"d":0,"x":5,"y":64,"z":5,"f":null,"to":"CgAAAwABeAAAAAUDAAF5AAAAQAkABUl0ZW1zAAAAAAADAAF6AAAABQgAAmlkAA9taW5lY3JhZnQ6Y2hlc3QA","c":1}
{"t":"nat","tick":48300,"n":512}
{"t":"rb","q":21,"ts":1796316567543,"rollback":"rb-1","ops":["op-1"]}
{"t":"hb","ts":1796316277402,"tick":601}
{"t":"end","ts":1796316575590,"reason":"normal"}
```

字段：

| 字段 | 含义 |
|---|---|
| `q` | 会话内单调递增序号，排序/去重；允许有空洞（未产生记录或被丢弃） |
| `d` | 维度在字符串表里的索引 |
| `f` / `to` | `blk`：旧/新方块状态索引；`be`：base64 的二进制 NBT 或 `null` |
| `c` | 来源在字符串表里的索引：`player.break`、`player.place`、`player.use`、`player.bucket`、`explosion`、`command`、`rollback`、`natural` |
| `p` | 玩家表索引，没有就省略 |
| `dv` | 数据版本，1.21.1 为 3955；运行时从游戏读取 |

约定：

- 方块状态规范串与路线 A 的 `BlockStateTable.Canonical` 一致：
  `命名空间:名字[属性按键名排序]`，无属性不带方括号。
- 玩家 UUID 和名字一起记录；同一个 UUID 名字变化时会再写一条同 `i` 的 `plr`。
- 方块实体 NBT 是 **Minecraft 二进制 NBT（不压缩）再 base64**，启动器用路线 A 的
  `NbtReader` 解析。
- 加字段向后兼容；改语义升 `v`。

### 分段与摘要

- 正在写的段 `<session>.<NNN>.tjl`；写满 `segmentMaxBytes` 或超过 5 分钟后关闭，
  gzip 成 `<session>.<NNN>.tjl.gz`，再开下一段。
- 每 `flushIntervalMs` 或 2000 条 flush 一次并 `force` 到磁盘；崩溃最多丢最后一次刷新。
- 正常退出写 `end`，压缩最后一段，再写 `<session>.idx.json`：记录条数、玩家、维度、
  各来源计数、首末时间、段文件及 sha256。启动器先读摘要，列时间线不用解压全部段。

## 游戏内命令

```
/tipcl timeline [玩家]
/tipcl show <op>
/tipcl undo <op> [confirm]
/tipcl undo last [confirm]
/tipcl redo [confirm]
```

- `timeline` 列出最近 10 个操作（时间、id、来源、玩家、块数、范围、是否已撤销），
  点击 id 可 `show`。
- `undo` 做三方比对（当前 / 操作前 / 操作后）：
  - 当前 == 操作后 → 写回操作前；
  - 当前 == 操作前 → 跳过（已经是最新）；
  - 其它 → 跳过并计冲突。
- 超过 `ingame.confirmAbove` 时先拒绝并提示，再执行一次并加 `confirm`。
- 写回用 `UPDATE_CLIENTS | UPDATE_KNOWN_SHAPE | UPDATE_SUPPRESS_DROPS`（`2|16|32`），
  不产生掉落、不触发邻居连锁；方块实体先写方块再灌回 NBT。
- 每刻最多 `blocksPerTick` 块；未加载区块先 `getChunk` 并临时加 `FORCED` 票，
  任务结束释放。
- 撤销本身写 `rb` + 它产生的 `blk`/`be`（来源 `rollback`），并把反向写回栈压入内存，
  所以 `/tipcl redo` 能反向执行。
- 权限：单人游戏 `requireCheats=true` 时要求开作弊（权限等级 2）；联机时玩家可以撤销
  自己（或自己刚撤销的）操作，撤销/重做别人的操作需要权限等级 ≥ 2；命令方块/控制台
  需要权限等级 2。`ingame.enabled=false` 时命令存在但会拒绝执行。

## 记录点与来源

### 唯一记录点

1. **主记录点**：`Level.setBlock(BlockPos, BlockState, int, int)`（HEAD/RETURN）。
   1.21.1 的 `ServerLevel` **没有重写** `setBlock`，服务器分支就在 `Level.setBlock` 里，
   所以 mixin 挂在 `Level` 上并用 `instanceof ServerLevel` 过滤。这与文档里写的
   “ServerLevel.setBlock”是同一入口，只是 1.21.1 的实际字节码位置在父类。
2. **兜底**：`LevelChunk.setBlockState(BlockPos, BlockState, boolean)`，用于绕过
   `Level.setBlock` 直接写区块的路径。线程局部的深度/捕获栈保证正常路径不会重复记录。
3. 旧状态 == 新状态不记；只有 `ServerLevel` 记；`ProtoChunk` 的世界生成不经过
   `LevelChunk`/`Level.setBlock`，因此天然不记。
4. 同一次 `setBlock` 引发的递归/邻居写入会按调用顺序（`q` 递增）在同一批里写入，
   不会因为嵌套 return 顺序而乱序。

### 来源上下文 `CauseContext`

线程局部的栈，记录（来源, 玩家 UUID, 玩家名, 调用 id）。压栈点：

| 来源 | mixin |
|---|---|
| `player.break` | `ServerPlayerGameMode.destroyBlock` |
| `player.place` | `BlockItem.place` |
| `player.use` | `ServerPlayerGameMode.useItemOn`（门、拉杆、种地……） |
| `player.bucket` | `BucketItem.use`（倒水/装水） |
| `explosion` | `Explosion.finalizeExplosion` |
| `command` | `Commands.performCommand`（`/setblock`、`/fill`、`/clone`、`/execute` 等） |
| `rollback` | `InGameRollback` 每刻写回批次 |
| `natural` | 栈空时的默认值 |

玩家破坏导致上面的火把掉落、门另一半消失等连带变化发生在同一调用栈里，继承同一来源；
延迟到之后的沙子下落、水流会变成 `natural`，由三方比对兜底。

### 方块实体

- `BlockEntity.setChanged()` 把坐标加入本刻脏集合，并记下当时的来源上下文。
- 每个 `ServerLevel` 刻结束时比对当前 NBT 与基线：
  - 基线在方块实体注册进区块时（`LevelChunk.addAndRegisterBlockEntity`）采集；
  - 有差异才写 `be`；`setBlock` 替换/移除带方块实体的方块时也会写一条 `be`
    （旧 NBT → 新 NBT）。
- 基线缓存有上限（32 MiB / 200k 条），超过后新方块实体按首次观察懒加载基线，
  避免大型仓储世界无限吃堆内存。

## 目录结构

```
companion/
  build.gradle / gradle.properties / settings.gradle / gradlew(.bat)
  gradle/wrapper/...
  src/main/resources/
    fabric.mod.json
    tipcl-companion.mixins.json
  src/main/java/net/tipcl/companion/
    Companion.java                 # 入口、握手、会话/世界 id、生命周期
    CompanionConfig.java           # companion.json
    record/
      CauseContext.java            # 线程局部来源栈
      Recorder.java                # captureBefore/After、状态 intern、入队
      RecordQueue.java             # 有界无锁队列
      BlockEntityTracker.java      # 脏集合 + NBT 基线
      StringTable.java / PlayerTable.java
    journal/
      JournalWriter.java           # 写盘线程、分段、gzip、心跳、idx
      Records.java                 # v1 记录序列化
      NbtCodec.java                # 二进制 NBT <-> byte[]
    rollback/
      Segmenter.java               # 游戏内简化切分（时间/距离/维度）
      InGameRollback.java          # 计划 + 分批写回 + redo
      TipclCommand.java            # /tipcl
    gametest/
      CompanionGameTests.java      # fabric-gametest 用例
      JournalProbe.java            # 直接读 NDJSON 段做端到端断言
      CommandProbe.java            # 捕获命令反馈文案
    mixin/
      LevelSetBlockMixin.java
      LevelChunkSetBlockStateMixin.java
      BlockEntitySetChangedMixin.java
      LevelChunkBlockEntityMixin.java
      MinecraftServerMixin.java
      ServerLevelTickMixin.java
      CommandsMixin.java
      cause/*.java
  tools/
    loadtest.py                    # RCON 压测驱动（fill100k / mixed / 无模组基线）
    analyze-journal.py             # 统计段数、记录数、字节数、q 序列
```

## 已验证 / 未验证

已验证（Windows，Java 21，Fabric Loader 0.16.9，Minecraft 1.21.1 专用服务器）：

- 构建：`gradlew.bat build` 成功，产物 86 KB。
- 模组加载、mixin 应用、无崩溃；世界目录下生成 `world-id`、`companion.json`、journal。
- `/setblock`、`/fill`、`/clone` 路径的来源为 `command`；`/data merge block` 产生 `be` 记录。
- 用 mineflayer 离线 bot 实测 `player.break` / `player.place` / `player.use`，门的两半在
  同一次 `player.use` 下；`plr` 记录带 UUID 和名字。
- TNT 爆炸产生 `explosion` 来源。
- `/tipcl undo` / `undo last` / `redo`：方块、门、箱子内容（NBT）均能撤销并重做；
  撤销写 `rb` + `rollback` 来源的 `blk`/`be`。
- 分段：`segmentMaxBytes=2048` 时生成 `.000.tjl.gz` … `.003.tjl.gz`，`idx.json`
  列出每段 sha256；`tipcl.journal` 覆盖、`tipcl.mc` 覆盖、`confirmAbove` 确认路径、
  `blocksPerTick` 分批写回均已实测。
- **Fabric gametest**（`fabric-gametest-api-v1`）：6 个用例全过，覆盖玩家破坏/放置上下文、
  `command`、`explosion`、容器内容撤销、redo 幂等，以及单人开/关作弊闸门；无头服务端跑，
  产出 JUnit XML。详见 `docs/timemachine/路线B-验收记录.md`。
- **单人开/关作弊**：用 `MinecraftServer.setSingleplayerProfile(...)` 把专用服务端切到集成服务器
  状态，配合权限 0/2 的命令源，逐字断言两条中文提示；关作弊拒绝且不崩，开作弊撤销成功。
- **10 万方块压测**：4×25k `/fill`（10 万）与 8×25k fill/break（20 万），记录吞吐
  11.4–17.4 万块/s，撤销 6.8–8.4 万块/s，日志约 100 B/方块、压缩比约 11:1，队列 0 丢弃；
  同机无模组基线 35.6 万块/s。数字与复现命令见验收记录。

未验证：

- **真实 1.21.1 客户端 GUI**：没有客户端实例和图形会话，单人开/关作弊只覆盖到服务端的
  `isSingleplayer()` + 权限 0/2 这条等价路径；聊天栏输入与消息渲染未跑。
  联机多人权限路径也只做了代码审查。
- `player.bucket` 的 mixin 目标已按 1.21.1 反编译源码确认，但没有用真人客户端倒水实测。
- 模组如果因为未来版本类结构变化导致 mixin **类转换**失败，Java 代码无法捕获
  Mixin 加载器抛出的异常；本工程用 `require = 0`、`defaultRequire = 0` 和每个
  handler 的 try/catch 把可降级的失败限制为“记录停用 + 写 `err`”，但不能保证
  所有类转换错误都不崩游戏。1.21.1 上已实测正常加载。
- 压测是命令驱动，没有模拟玩家高频小批量破坏（每刻几个方块、带掉落物）；玩家路径的语义
  由 gametest 的 mock player 覆盖，但吞吐没有。
