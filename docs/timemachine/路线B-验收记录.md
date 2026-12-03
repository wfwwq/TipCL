# 路线 B · 伴生模组验收记录（GameTest / 单人作弊 / 10 万方块压测）

> 2026-12-04 · 对应《[路线B-伴生模组.md](路线B-伴生模组.md)》§12「测试」与 §13「风险」里挂起的项
> 状态：三块都补上了 —— Fabric gametest 6/6 通过；单人开/关作弊分支用集成服务器的真实状态位在无头服务端验证；
> 10 万方块压测给出吞吐、日志、分段、撤销、内存数字。**真实客户端 GUI 一项仍未跑**，见 §3.4 与 §5。

---

## 0. 结论

| 项 | 结论 | 关键数字 |
|---|---|---|
| Fabric gametest | 通过 | 6 个用例、6/6 通过，四次运行 1.8–3.3 s；覆盖玩家破坏/放置上下文、command、explosion、容器撤销、redo 幂等、单人作弊闸门 |
| 单人 + 开/关作弊 | 通过（服务端等价路径） | 关作弊：`[TipCL] 单人游戏需要开启作弊才能使用 /tipcl undo`，方块不变、服务端不崩；开作弊：`[TipCL] 开始撤销 op-N（1 块）` |
| 10 万方块压测 | 可接受，有一处需要留意 | 记录吞吐 11.4–17.4 万块/s（同机基线 35.6 万块/s）；撤销 6.8–8.4 万块/s；日志约 100 B/方块；队列 0 丢弃；单条 25k `/fill` 的刻耗时约为无模组的 2 倍 |

---

## 1. 环境

| 项 | 值 |
|---|---|
| 系统 | Windows 10 专业版 10.0.19045，x86_64，23.2 GB 内存，AMD Ryzen 9 7845HX |
| JDK | OpenJDK 21.0.13.1 LTS（Microsoft build 21.0.13.1+2-LTS） |
| Minecraft | 1.21.1 专用服务端（Fabric installer 生成的 `fabric-server.jar`，离线模式） |
| Fabric Loader | 0.16.9 |
| Fabric API | 0.116.18+1.21.1（完整包）+ 单独放入 `fabric-gametest-api-v1-2.0.5+6fc22b9919.jar` |
| 模组构建 | Gradle 8.8 / Fabric Loom 1.7.4 / Mojang 官方映射 / `options.release = 21` |
| 服务端 JVM | `-Xms1G -Xmx2G`（压测另加 `-Xlog:gc:file=...`） |
| 服务端配置 | `online-mode=false`、`view-distance=10`、`max-tick-time=-1`（否则 10 万方块命令会触发看门狗） |

> 压测与 RCON 在同一台机器上，绝对吞吐只能作同机对比，不代表低配机器。

---

## 2. Fabric GameTest

### 2.1 怎么跑

模组新增了 `fabric-gametest` 入口点，测试类在 `companion/src/main/java/net/tipcl/companion/gametest/`。
构建仍然只有 Fabric Loader 一个运行时依赖：`fabric-gametest-api-v1` 是 `modImplementation`（只进开发/测试
classpath），产物 jar 的 `fabric.mod.json` 不声明 Fabric API。

```
# 1) 构建 + 跑 gametest（loom 的 server run；首次会自动准备 build/gametest 与 eula.txt）
cd companion && gradlew build runGameTest
# 报告：build/gametest/junit.xml
# 期望结尾：6 GAME TESTS COMPLETE ... / All 6 required tests passed :)

# 2) 等价的"真实发布 jar"跑法：起一个一次性服务端，mods/ 放
#    fabric-api 完整包 + fabric-gametest-api-v1 + 本模组
java -Xms1G -Xmx2G   -Dfabric-api.gametest   -Dfabric-api.gametest.report-file=<dir>/gt/junit.xml   -Dtipcl.session=gametest   -Dtipcl.journal=<dir>/gt/journal   -Dtipcl.companion.config=<dir>/gt/companion.json   -jar fabric-server.jar nogui
```

`companion.json` 里 `flushIntervalMs=100`，测试才能在同一个刻内读到 journal；其余与默认一致。
服务端跑完所有用例会自己 `System.exit`，不常驻。

### 2.2 覆盖

| 用例 | 覆盖点 | 断言方式 |
|---|---|---|
| `playerBreakRecordsContext` | 玩家破坏的上下文 | `makeMockServerPlayerInLevel()` 拿到真实 `ServerPlayer`，走 `gameMode.destroyBlock`（命中 `ServerPlayerGameModeDestroyMixin`）；断言 Segmenter 操作来源 `player.break`、UUID/玩家名正确；journal 里 `minecraft:stone → minecraft:air` 且 `p` 指向 `test-mock-player` |
| `playerPlaceRecordsContext` | 玩家放置的上下文 | 用 `BlockPlaceContext` 直接调 `BlockItem.place`（命中 `BlockItemPlaceMixin`）；断言来源 `player.place`；journal 里出现 `minecraft:oak_planks` |
| `commandMarksCommand` | 命令放置 | `/setblock ... minecraft:gold_block`（走 `Commands.performCommand`）；断言来源 `command`，journal 记录 `→ gold_block` |
| `explosionMarksExplosion` | 爆炸 | 3×3×3 泥土（石头的爆炸抗性 6 会吸收掉大部分射线，4 级爆炸只炸 1 块），5 级 TNT 爆炸；断言来源 `explosion`、记录块数 ≥ 5（实测 43–47）、中心方块 `→ air` |
| `containerUndoAndRedo` | 容器内容撤销 + redo 幂等 | 放箱子、`/item replace block ... container.0 with minecraft:diamond 1` 写入；`/tipcl undo <op>` 后箱空；再 undo 一次被拒（`没有需要撤回的方块`）；`/tipcl redo` 后钻石回来；再 redo 一次被拒（`没有可以重做的撤销`），内容不变 |
| `singleplayerCheatGate` | 单人开/关作弊 | 见 §3 |

### 2.3 原始输出

```
[07:35:02] [Server thread/INFO] (tipcl-companion) [gametest] explosion op=op-1 blocks=43
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] place result=CONSUME at BlockPos{x=11061887, y=-58, z=7849338}
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] container step1 block=Block{minecraft:chest}[facing=north,type=single,waterlogged=false]
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] container step1 op=op-6
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] container undo=[TipCL] 开始撤销 op-6（1 块）
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] container step2 empty=true
[07:35:03] [Server thread/INFO] (tipcl-companion) [gametest] container step3 redo=[TipCL] 开始重做 op-6（1 块）
[07:35:03] [Server thread/INFO] (Minecraft) ========= 6 GAME TESTS COMPLETE IN 1.770 s ======================
[07:35:03] [Server thread/INFO] (Minecraft) All 6 required tests passed :)
```

`junit.xml`（`-Dfabric-api.gametest.report-file` 生成）：

```xml
<testsuite time="3.636" ...>
  <testcase classname="fabric-gametest-api-v1:empty" name="companiongametests.explosionmarksexplosion" time="0.180"/>
  <testcase ... name="companiongametests.commandmarkscommand" time="0.063"/>
  <testcase ... name="companiongametests.singleplayercheatgate" time="0.391"/>
  <testcase ... name="companiongametests.playerbreakrecordscontext" time="0.063"/>
  <testcase ... name="companiongametests.playerplacerecordscontext" time="0.064"/>
  <testcase ... name="companiongametests.containerundoandredo" time="0.034"/>
</testsuite>
```

> 容器用例的 `time` 只是方法本身的时间；三段 `runAfterDelay` 的断言在方法返回后继续跑，计入 batch 总时长。

### 2.4 限制

- 测试结构用 `fabric-gametest-api-v1` 自带的 `empty`（8×8×8 空结构），相对坐标只能用 0..7。
- 每个用例单独一个 batch（串行），因为 journal 是整个会话共用的；用例之间用行号/坐标隔离。
- 测试类会打进发布 jar（入口点指向它），但没有 `fabric-gametest-api-v1` 时 Loader 不会加载这个入口点，生产环境无影响。

---

## 3. 单人 + 开/关作弊

### 3.1 做法

单人（集成服务器）在服务端侧的全部差异只有两点：`MinecraftServer.isSingleplayer()` 为 true，以及房主玩家的权限等级
（关作弊 = 0，开作弊 ≥ 2）。命令里的判断就是：

```java
if (config.ingame.requireCheats && source.getServer().isSingleplayer() && !source.hasPermission(2)) { 拒绝 }
```

所以 gametest 在无头服务端上做两件事就能走到**同一行代码**：

1. `server.setSingleplayerProfile(player.getGameProfile())` —— `isSingleplayer()` 的实现就是 `singleplayerProfile != null`；
2. 用 `createCommandSourceStack().withPermission(0/2).withEntity(mockPlayer)` 构造命令源，执行真实的 `/tipcl undo <op>`。

### 3.2 原始断言（`singleplayerCheatGate`）

```java
server.setSingleplayerProfile(player.getGameProfile());
// 关作弊：permission 0
server.getCommands().performPrefixedCommand(source0, "tipcl undo " + op.id);
check(off.saw("单人游戏需要开启作弊才能使用 /tipcl undo"));   // 文案逐字匹配
check(!off.saw("开始撤销"));                                  // 没有真的开始撤销
helper.assertBlockPresent(Blocks.GOLD_BLOCK, rel);            // 方块没变
// 开作弊：permission 2
server.getCommands().performPrefixedCommand(source2, "tipcl undo " + op.id);
check(on.saw("开始撤销"));                                    // 撤销被接受
server.setSingleplayerProfile(null);                          // 还原
```

用 `CommandProbe`（自定义 `CommandSource`）抓 `sendSystemMessage`，断言的是玩家实际收到的中文文案，不是返回码。

### 3.3 结论

| 状态 | 玩家看到的提示 | 结果 |
|---|---|---|
| 单人 + 关作弊（权限 0） | `[TipCL] 单人游戏需要开启作弊才能使用 /tipcl undo` | 拒绝，方块不变，服务端继续跑完后续用例（未崩） |
| 单人 + 开作弊（权限 2） | `[TipCL] 开始撤销 op-N（1 块）` | 接受，写回完成 |

用例通过（`All 6 required tests passed`），说明分支、文案和"拒绝后不崩"都成立。

### 3.4 未完成

**没有在真实 1.21.1 客户端里用聊天栏敲 `/tipcl undo` 并看聊天框渲染。**
原因：本机只装了 26.3 客户端（`E:\.minecraft\probe`），没有 1.21.1 客户端、对应资源文件和图形会话里的离线账号；
本轮用上面的等价路径覆盖了服务端判断本身，客户端只是把 `allowCommands` 映射成权限等级 0/4，属于原版行为。
需要补的话：一个 1.21.1 Fabric 客户端（客户端 jar + 资源索引 17 + natives）+ 图形桌面 + 两个世界（`allowCommands` true/false）。

---

## 4. 10 万方块压测

### 4.1 方法

- 服务端：本仓库构建的发布 jar，用 `-Dfabric.addMods=` 注入（不写 `mods/`），配置 `queueCapacity=1000000`、
  `flushIntervalMs=2000`、`segmentMaxBytes=8388608`、`ingame.blocksPerTick=4096`。
- 驱动：`companion/tools/loadtest.py`（RCON，`localhost:25586`），所有耗时都是**从 RCON 发出到收到命令响应**的墙钟时间。
- 场景 A（写入 10 万）：`forceload add 0 0 99 99` 后，4 条 `/fill` 拼成 100×100×10，y=100..109（高空；
  合计 99,877 块真实变化，差 123 块是山体本来就有的石头）。
  原版 `/fill` 单条上限 32768 块，所以 10 万必然是连续多条命令。
- 场景 B（fill/break 混合）：4 轮「`/fill stone` + `/fill air`」，每轮 50×10×50=25000 块，共 200000 块变化。
- 基线：同样 8 条命令，不加载模组，跑一遍作对比。
- 撤销：`/tipcl undo <op> confirm`（超过 `confirmAbove=20000`），100 ms 轮询 `/tipcl show <op>` 直到出现「已撤销」。

### 4.2 写入吞吐（命令侧）

| 场景 | 命令 | 实际变化方块 | 总耗时 | 吞吐 |
|---|---|---|---|---|
| A 4×25k fill | 4 | 99,877 | 0.880 s | **113,519 块/s** |
| B 8×25k fill/break | 8 | 200,000 | 1.150 s | **173,899 块/s** |
| 基线 ×2（同 B，无模组） | 8 | 200,000 | 0.562 s / 0.547 s | 355,827 / 365,819 块/s |

逐条（场景 B）：

```
fill 0 120 0 49 129 49 stone -> 0.287s 25000 (87195 块/s)
fill 0 120 0 49 129 49 air   -> 0.193s 25000 (129758 块/s)
fill 50 130 0 99 139 49 stone-> 0.123s 25000 (203916 块/s)
fill 50 130 0 99 139 49 air  -> 0.120s 25000 (208897 块/s)
fill 0 140 0 49 149 49 stone -> 0.128s 25000 (195298 块/s)
fill 0 140 0 49 149 49 air   -> 0.108s 25000 (232004 块/s)
fill 50 150 0 99 159 49 stone-> 0.091s 25000 (275607 块/s)
fill 50 150 0 99 159 49 air  -> 0.102s 25000 (245182 块/s)
```

两次独立的无模组基线一致（0.562 s / 0.547 s），说明数字可重复。按单条命令的中位数看：无模组 62–64 ms，
装模组 121 ms，**约 1.95 倍**；200k 块总耗时 1.15 s vs 0.56 s，换算到单条 25k 命令约多 60 ms。
考虑到 25k 块本来就要吃掉 1–2 个服务器刻，这个量级可以接受；但一条 10 万块的命令（拆 4 条）会让服务器明显卡顿 1 秒左右，
属于「可感知」而不是「无感」。

### 4.3 撤销耗时

| 场景 | 方块数 | 耗时 | 吞吐 |
|---|---|---|---|
| 场景 A，单 op（`op-4`，25196 块） | 25,196 | 0.370 s | 68,125 块/s |
| 场景 A，4 个 op 共 10 万块 | 100,000 | 1.193 s | 83,800 块/s |
| 场景 B，单 op（`op-9`，25000 块） | 25,000 | 0.333 s | 74,972 块/s |

与 `blocksPerTick=4096` 吻合：25k 块 ≈ 7 刻 ≈ 0.35 s（20 TPS），说明瓶颈是刻预算而不是磁盘或队列。
100 ms 轮询带来的误差约 ±0.1 s。

### 4.4 日志大小与分段

| 场景 | 记录数 | 写入后（进程内） | 撤销后（进程内） | 正常退出后 |
|---|---|---|---|---|
| A（10 万写入 + 10 万撤销写回） | 200,202 条 `blk`（command 100,324 / rollback 99,878） | 2 段，1.75 MB | 3 段，3.76 MB | 3 段，917 KB |
| B（20 万写入 + 2.5 万撤销写回） | 225,017 条 `blk`（command 200,017 / rollback 25,000） | 3 段，3.66 MB | 3 段，6.18 MB | 3 段，990 KB |

> 「进程内」的数字是在命令结束后 4 秒采的，最后一段还是没压缩的 `.tjl`；正常 `stop` 会把最后一段 gzip 并写 `idx.json`，
> 所以「退出后」才是磁盘上的最终大小（含 gz）。表格里 A 的「写入后」比「退出后」大，也是这个原因。

- 原始 NDJSON（解压后）A 为 20,203,137 B、B 为 22,612,721 B；平均每条 `blk` 记录 **99.9 B / 99.5 B**。
- 压缩比约 **11:1**（A：20.2 MB 原始 → 917 KB 落盘）。
- 段文件在 `segmentMaxBytes=8388608` 下按未压缩字节数切分；10 万条记录（约 10 MB）刚好跨 2 段。
- `idx.json` 里 `dropped: 0`，**队列没有丢记录**；`segments` 带每个段的 sha256，可直接校验。
- 撤销会再写一遍同样规模的记录（`rollback` 来源），所以「10 万方块」一次完整来回的日志是 **20 万条**，这是设计使然。

### 4.5 内存

| 指标 | 场景 A | 场景 B |
|---|---|---|
| JVM 堆（写入后，`jcmd GC.heap_info`） | 709 MB | 808 MB |
| JVM 堆（撤销后） | 593 MB | 386 MB |
| 进程峰值工作集（`PeakWorkingSet64`） | 1.275 GB | 1.260 GB |
| GC 日志最大「回收前已用」 | 793 MB（committed 1024 MB） | 同左 |
| 单次 GC 最大停顿 | 16.06 ms | 同左 |

堆峰值出现在 20 万条记录排队/写盘期间；`-Xmx2G` 下没有 OOM，也没有触发 Full GC。GC 日志里最大停顿 16 ms，属于可接受范围。

### 4.6 结论

**可接受**：
- 记录吞吐 11–17 万块/s，10 万方块写入 + 撤销在一台开发机上 3 秒内完成；
- 队列 0 丢弃，日志约 100 B/方块、压缩后约 9 B/方块；
- 撤销按刻预算推进（4096 块/刻），不会一次性卡死服务器。

**需要优化/需要写进文档**：
- 单条 25k 的 `/fill` 在装模组后从 ~70 ms 涨到 ~145 ms，玩家的感觉是「大命令更卡了」。如果以后要支持 100 万级操作，
  建议在启动器侧限制单次回滚规模，或把记录点从 `Level.setBlock` 改成区块级批量接口（代价是丢失逐方块来源）。
- 撤销 10 万块需要 1.2 s，期间服务器仍在跑；`blocksPerTick` 可以调小以进一步平滑，但会更慢。

---

## 5. 已知限制

1. **真实客户端 GUI 未验证**（§3.4）：单人开/关作弊只用服务端等价路径覆盖。
2. **多人权限路径未用真人验证**：非单人、权限 0 撤销自己的操作这条分支只做了代码检查，没跑真人客户端。
3. **压测是命令驱动**：没有模拟玩家高频小批量破坏（每刻几个方块、带掉落物）；玩家路径的语义已由 gametest 覆盖，但吞吐没有。
4. **单机同测**：服务端、RCON、游戏同机，绝对数字受 CPU/磁盘影响；换机器请重跑 `tools/loadtest.py`。
5. **`/fill` 上限**：原版单条 32768 块，10 万方块必然拆成多条命令，也就会切成多个 op（4 条 → 4 个 op）；这是操作切分口径，不是 bug。
6. **只测了 1.21.1**：1.20.1 / 其他 1.21.x 没有跑。
7. **队列满时的行为**是丢记录（设计如此），压测里 `dropped=0` 未触发。

---

## 6. 复现清单

```bash
# 1. 构建模组
cd companion && gradlew --offline build

# 2. gametest（需要 fabric-api 完整包 + fabric-gametest-api-v1 在 mods/）
java -Xms1G -Xmx2G -Dfabric-api.gametest \
  -Dfabric-api.gametest.report-file=$PWD/build/gametest/junit.xml \
  -Dtipcl.session=gametest -Dtipcl.journal=$PWD/build/gametest/journal \
  -Dtipcl.companion.config=$PWD/build/gametest/companion.json \
  -jar fabric-server.jar nogui
# 期望最后两行：6 GAME TESTS COMPLETE ... / All 6 required tests passed :)

# 3. 压测（先准备一个**一次性** 1.21.1 Fabric 服务端目录；脚本会清空它的世界目录）
export TIPCL_TM_SERVER=<服务端目录> TIPCL_TM_ALLOW_WIPE=1
python companion/tools/loadtest.py <tipcl-companion-0.1.0.jar> fill100k   # 4×25k
python companion/tools/loadtest.py <tipcl-companion-0.1.0.jar> mixed      # 8×25k fill/break
python companion/tools/loadtest.py none                          mixed     # 无模组基线
python companion/tools/analyze-journal.py <服务端>/data/journal-<phase>-8388608
```

原始日志、`junit.xml`、各阶段 JSON 都在实施机的 `~/.capy/work/tm-gt/`（`evidence-gametest-pass.log`、
`load-fill100k.json`、`load-mixed.json`、`load-baseline.json`、`server/data/*/…idx.json`）。
