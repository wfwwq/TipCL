# 时光机（Time Machine）· 进度记录

> 设计稿：`docs/dev/timemachine-design.md`（v0.1，路线 A）
> 实施口径：`docs/dev/timemachine-plan.md`
> 分支：`feat/timemachine`

---

## Wave 1 · M1 格式层

> 提交号：`0044833`（feat(timemachine): M1 格式层——NBT / Region / Chunk / BlockState）
> 日期：2026-12-03

### 结论

Build 0 error；Rollback 过滤下 **83 个用例全部通过**，其中本次新增 **69 个用例**（52 个测试方法，2 个 Theory 展开成 19 个用例），
另外 14 个是仓库里本来就有、名字里带 Rollback 的用例（Checkpoint / AiContent3 等），一起跑也全绿。
新增文件没有引入任何新 warning（`Rollback` 相关的 warning 一条都没有；全解决方案剩下的 41 条 warning 都在 App/Plugin/Api 等既有文件里）。
设计稿 §16.1 要求的四类用例（NBT 字节级往返、palette 位宽边界、RegionFile 往返 + .mcc 外置、BlockState 规范化）都覆盖到了，
另加一条宽松上限的性能基线。

### 文件清单

新增（源码，`src/TipCL.Core/Launcher/Rollback/`）：

| 文件 | 内容 |
|---|---|
| `RollbackTypes.cs` | 只放计划 §2 里 Wave 1 的三个类型：`DimensionInfo` / `BlockChange` / `BlockEntityChange` |
| `Nbt/NbtTag.cs` | 完整 0–12 类型的标签树；`NbtCompound` 保序、`NbtList` 记元素类型、`NbtString` 留原始字节；`NbtTag.DeepEquals` / `Clone` |
| `Nbt/NbtReader.cs` | 大端读取；Java Modified UTF-8 解码（兼容标准 UTF-8 四字节序列）；嵌套深度上限 512；损坏数据抛 `InvalidDataException` 带偏移 |
| `Nbt/NbtWriter.cs` | 大端写出；Modified UTF-8 编码；未改动的字符串原样回写 ⇒ 同一棵树字节级往返 |
| `Anvil/BlockState.cs` | 规范化字符串（Name + 按键名排序的属性、逗号连接，无属性不带方括号）+ `Parse` + 线程安全的 `BlockStateTable` 全局 intern（id 0 = `minecraft:air`） |
| `Anvil/RegionFile.cs` | `.mca` 读写：头表 / 时间戳 / 扇区、压缩类型 1/2/3、`0x80` 外置 `.mcc`、写回紧凑排扇区、原压缩类型重压、临时文件 + `Flush(true)` + 原子替换 |
| `Anvil/ChunkCodec.cs` | `sections[].block_states` 的 palette/data 编解码（按 section 读写 `int[4096]`）+ `block_entities` 读取 |

新增（测试，`tests/TipCL.Tests/Core/Rollback/`）：`RollbackNbtTests.cs`（18 个方法）、`RollbackBlockStateTests.cs`（7）、
`RollbackChunkCodecTests.cs`（13）、`RollbackRegionFileTests.cs`（14）；最后一个文件末尾的 `RollbackTestChunks` 是合成 1.18+ 区块的工具，
另外两个测试文件也用它。

没有改任何既有文件（`Sync/LevelDat.cs` 原样保留，未复用也未修改）。

### 验收命令与结果

```text
$ cd /workspace/TipCL && dotnet build TipCL.Linux.sln -c Debug --nologo -v q
Build succeeded.
    41 Warning(s)      # 全部是既有文件（App/Plugin/Api 等），新增的 Rollback 文件 0 条
    0 Error(s)

$ dotnet test tests/TipCL.Tests/TipCL.Tests.csproj -c Debug --nologo -v q --filter FullyQualifiedName~Rollback
Passed!  - Failed:     0, Passed:    83, Skipped:     0, Total:    83, Duration: 1 s - TipCL.Tests.dll (net8.0)
```

只跑本波新增的四个测试类时是 69 个用例全绿（`--filter "FullyQualifiedName~TipCL.Tests.Core.Rollback"`）。

覆盖到的点（对应 §16.1）：

- **NBT 字节级往返**：全员 12 种类型、嵌套 list/compound、long array、负数与 `long.MinValue`、空 compound、空 list（保留 ElementType = End / Compound）、
  中文键与 emoji、`\0` 的 Modified UTF-8 编码（`C0 80`）、非规范的标准 UTF-8 四字节序列、非法字节（解码成 U+FFFD 但原字节回写）。
  截断数据在**每一个**截断长度上都抛 `InvalidDataException`；负长度 / 超大长度 / 未知类型 / End 元素类型的非空列表 / 2000 层嵌套也都抛。
- **palette 位宽边界**：1 / 2 / 3 / 5 / 16 / 17 / 33 / 256 / 257 / 4096 种状态往返；`BitsFor` 逐一断言 4/5/6/8/9/12 的抬升点；
  17 种时 data 恰为 342 个 long，且每个 long 的高位留空、值不跨 long；手工构造的 data 验证低位优先与 `(y&15)*256+(z&15)*16+(x&15)` 的 YZX 索引。
- **RegionFile**：三种压缩类型往返（类型与时间戳都保留）、未改动区块不重压（人为在 gzip 头后面塞垃圾字节，写回后原样还在）、
  紧凑排扇区（稀疏布局 24 扇区压到 5 扇区）、`.mcc` 外置写入 + 读回 + 缩回内联时删旧 `.mcc`、手工外置区块从 `.mcc` 读、
  `Save(其他路径)` 连 `.mcc` 一起搬、缺失 `.mcc` / 头表越界 / 长度为负 / 压缩类型未知 / 压缩流损坏都抛带文件与坐标的 `InvalidDataException`。
- **BlockState**：属性顺序不同 → 同一 id；`minecraft:air` 恒为 0；8 线程并发 intern 结果一致且每个状态一个 id。
- **性能**：单区块 1000 次解码（含解压）< 2 s 的宽松上限，实测远低于。

### 已知限制与偏离

1. **LZ4（压缩类型 4）不做**，按设计稿 §5.1 / §18 的 MVP 口径：读到就抛 `NotSupportedException`（信息里写明 LZ4），
   但外置与写回仍然原样保留——加载后再 `Save()`，那个区块的压缩字节与类型 4 一位不变；只有它被改写且原类型仍是 LZ4 时才会拒绝。
   类型 127（自定义算法）同样处理。新区块、以及原先非 1/2/3 的区块改写时一律用 zlib 重压。
2. **没有真实存档可测**：所有用例都是合成数据（自己用 `NbtWriter` / `RegionFile` 造区块与 region 文件）。
   真机存档验证（1.18.2 / 1.20.1 / 1.21.x 各一份）挂「待实测」，见设计稿 §16.2。
3. **Status 判定**：同时接受 `full`（1.18–1.19）与 `minecraft:full`（1.20+），其它状态一律视为未完整生成。
4. **对外 API 只覆盖 Wave 1**：`RollbackTypes.cs` 里没有 `WorldSession` / `RollbackPlan` 等，按计划留给 Wave 2/3；
   本波也没有 `PyDict` 门面（那是 Wave 3 的 `RollbackService`），所以没有「对外入口返回 PyDict」的接线。
5. **字符串编码**：磁盘上的非法 UTF-8 用 U+FFFD 替换并把原字节留在 `NbtString.RawBytes`，值不改就原样写回；
   一旦赋了新值就按 Modified UTF-8 重编码（原字节丢弃）。这样读到损坏内容不至于整块拒绝，而改写出去的东西一定合法。
6. **外置阈值**：单个区块需要 256 个及以上扇区（≥ 1 MiB）就写 `.mcc` 外置，否则内联——判据来自头表里扇区数只有 1 字节这一硬约束。
7. **写回是整文件紧凑重排**：没有做「只改一个槽位、其余原位保留」的增量写（设计稿 §12 也是整文件重排的口径），
   所以只改一个区块也会让扇区布局被压紧；内容没变的部分字节一致，`Load → Save` 无改动时整文件字节级一致已由用例守住。
