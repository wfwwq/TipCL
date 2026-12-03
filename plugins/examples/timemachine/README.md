# 时光机插件 · 纯逻辑引擎（Node，无第三方依赖）

`plugins/examples/timemachine/` 里这一层只做存档读写与计算，不碰宿主 API。
入口：`lib/index.mjs`（ESM）。之后接入口 / 任务 / 页面时，宿主插件直接 import 它即可。

```js
import {
  BlockStateTable, SnapshotStore, diffWorld, clusterChanges,
  rollbackOperations, undoLastRollback,
} from './lib/index.mjs';
```

## 模块

| 文件 | 职责 |
|---|---|
| `lib/nbt.mjs` | 大端 NBT 编解码：Compound / List / Byte / Short / Int / Long / Float / Double / String / ByteArray / IntArray / LongArray；字符串是 Java Modified UTF-8；Long 用 BigInt |
| `lib/region.mjs` | Anvil `.mca` 读写：8 KiB 头 + 扇区分配；压缩 1 gzip / 2 zlib / 3 不压缩 / 4 LZ4（只解压，写入会明确报错）；`0x80` 外置 `.mcc` |
| `lib/lz4.mjs` | 最小 LZ4 解压器（裸 block + `LZ4Block` 帧），只解不压 |
| `lib/chunk.mjs` | 1.18+/26.x 区块：`sections` / `block_states` / `palette` / `data` 长数组 / `block_entities` / `isLightOn`，`(x,y,z)` ↔ 全局方块状态 id |
| `lib/snapshot.mjs` | 内容寻址快照：`level.dat` + 各维度 `region/*.mca`（含 `.mcc`），增量复制，JSON 清单 |
| `lib/diff.mjs` | 快照 vs 世界 / 快照 vs 快照的逐区块方块 diff；按 3D 连通分量 + 类别聚成操作 |
| `lib/naming.mjs` | 方块类别（建筑/农业/红石/地形/装饰/其它）与操作中文命名 |
| `lib/apply.mjs` | 三方比对回滚、写前整档备份、撤销上次回滚（用备份覆盖） |
| `lib/edit.mjs` | 验收/排障用：直接写方块 |
| `test/` | `node --test` 单测 + 真实存档端到端 |
| `scripts/edit-world.mjs` | 改方块小命令行（`fill` / `clear` / `set` / `get`） |

## 数据布局

快照目录与 C# 参考实现（`src/TipCL.Core/Launcher/Rollback/SnapshotStore.cs`）一致：

```
<store>/objects/<sha 前两位>/<sha>.mca   内容块
<store>/sessions/<id>.json              清单（相对路径 → sha/size/mtime）
<backupRoot>/backup-<时间>/world/…      回滚前整档备份（整个存档目录，跳过 session.lock）
<backupRoot>/undo.json                  最近一次回滚指针
```

清单只记录 `level.dat` 和各维度 `region/` 下的文件；`tipcl/`、`data/`、`players/` 不进快照。
第二次快照对 `size + mtime` 没变的文件复用 sha，内容没变就不复制第二份对象。

## 测试

```bash
cd plugins/examples/timemachine
node --test                      # 全部单测（含真实存档用例；找不到存档会 skip）
```

真实存档默认路径是 `~/.capy/work/tm-inst2/saves/tm2`，可用 `TM_REAL_SAVE` 覆盖。
端到端用例会把存档复制到 `~/.capy/work/tm17-e2e-*` 再动，原档只读：

```bash
node --test test/e2e.real.test.mjs
```

## 格式校准（真实 26.3 存档）

- `DataVersion = 5023`，`level.dat` 为 gzip NBT，根下只有 `Data`，`Data.Version.Name = "26.3"`。
- 主世界在 `dimensions/minecraft/overworld/region/`，section Y 覆盖 -4..19（-64..319，24 个）。
- `sections[].block_states.palette` 有两种写法，**同一份存档、甚至同一个区块里会混用**：
  - 字符串：`"minecraft:oak_planks"`、`"minecraft:oak_stairs[facing=north,…]"`（房子那个区块）；
  - 26.x 复合：无属性 `{"": "minecraft:bedrock"}`，有属性
    `{"id": "minecraft:wheat", "properties": {"age": "1"}}`（农田那个区块的 Y=-4）。
  解码器两种都认；编码器**按 section 保留原写法**，不会把整块统一成一种。
  1.18–1.21 的 `{Name, Properties}` 也一起兼容。
- 空 section 的 `block_states` 只有 `palette: ["minecraft:air"]`，没有 `data`。
- `data` 是 long 数组，位宽 `max(4, ceil(log2(palette 项数)))`，每个 long 内不跨值。
- `block_entities` 在区块根下（不在 section 里），坐标是绝对世界坐标；箱子带 `LootTable`。
- `isLightOn` 是根下的 byte，回滚后置 0 让游戏重算光照。
- 实测区域文件全部是 zlib（类型 2）；LZ4（类型 4）与 `.mcc` 外置按格式实现并有合成用例。

## 与 C# 参考实现的关系

行为对齐 `src/TipCL.Core/Launcher/Rollback/`：diff 只比较两边都有的区块、Head 不是
`minecraft:full` 时跳过、聚类参数（间隙 2 / 拆分类别 30 块或 15% / 碎片 8 块 / 合并半径 6）、
命名模板、回滚前整档备份、`isLightOn = 0`。差别在存储细节：备份是目录拷贝而不是 zip，
快照清单多了 `level_name` / `created_at_ms` 两个字段（C# 读清单时会忽略）。
