# SAVES-TM 全局存档管理 + 时光机旧格式 / 加载器扩展 —— 完成（2026-12-05）

分支 `feat/saves-tm`（worktree `wt-saves-tm`），基于 main `4137f16`。两套 UI（WPF `windos/` 与 Avalonia `src/`）同步落地，业务逻辑共用同一份 Core。

## 提交

| 提交 | 内容 |
|---|---|
| `33d8bba` | 时光机支持 1.2.1–1.17 旧区块格式（`LegacyChunkCodec`：数字 ID / 1.13–1.17 palette，DataVersion 2529 前后两种 long 打包）；`WorldFormat.Probe` 按存档格式分级（完整 / 仅方块 / 仅整档快照），McRegion、Alpha、基岩版、坏 level.dat 给出明确说明；区域文件压缩类型 127 明确提示不支持 |
| `0bb7fb4` | 伴生模组注入支持 Quilt（`-Dloader.addMods`，下限 0.26.0）；Forge / NeoForge / 原版不注入并说明改用快照比对；修 `McVersionOf` 遇到带连字符的加载器版本时解析错误 |
| `0e6b389` | 共享的 `SaveManager` 核心：按实例 → 共享 saves / 各存档隔离版本分组；level.dat 详情、图标、大小、格式探测、时光机状态；重命名（world-id 不变，时间线跟着走）、复制 / 克隆、导入 zip / 文件夹（防路径穿越）、删除进回收站、立即快照；世界级时光机开关 `<世界>/tipcl/timemachine.json`；修 `timemachine.enabled=false` 读不进来 |
| `2378169` | WPF 全局「存档管理」界面 + 入口 |
| `a70c2e1` | Avalonia 全局「存档管理」界面 + 入口，与 WPF 对齐；保留插件世界行动作槽 |
| `b653115` | 中英文案（WPF +110、Avalonia +103，只在 locale 末尾追加；WPF `.gz` 重打包） |
| `68ab68a` | WPF：`icon.png` 走 `WebpFallback`；去掉 6 个内嵌图标字体里没有的字形 |
| `6d1c525` | 测试回归修复（见下） |

## 全量测试发现并修掉的回归（`6d1c525`）

| 失败用例 | 根因 | 处理 |
|---|---|---|
| Avalonia `SavesPluginActionTests` ×2 | ① 新的 `ListWorldFolders` 只认有 level.dat / region / db 的目录，比既有的 `Saves.ListSaves` 严，空世界目录不显示；② 新对话框没订阅 `PluginRuntime.Changed`；③ 插件按钮直接放进 `WrapPanel`，和原来的按钮条结构不一致 | 列表口径改回和 `ListSaves` 一致（所有非隐藏子目录；没有 level.dat 的在详情里显示为读不出来）；`LooksLikeWorld` 只用于导入校验；订阅插件变化，关闭时退订；插件动作单独放一条横向按钮条。两例都通过，含真 Node 端到端 |
| Avalonia `I18nBaselineTests` | 未接线 CJK 字面量 3699 → 3735（+36，全部来自本分支） | 把面向用户的接上 `Tr`：Forge / NeoForge / 原版提示、类型 127 提示、存档管理的错误拼接与分隔符；日志行标 `i18n:ignore`。剩下的 27 条是 `LegacyChunkCodec` 的底层损坏数据诊断文案，沿用同目录 `ChunkCodec` 的惯例不接线，基线重生成为 3726 |
| WPF `Win7CompatTests` / `IconFontTests` | 直接用 WIC 解码；使用了字体子集外的码位 | 见 `68ab68a` |

## 验证

- **WPF 全量**：1339 条 → 通过 1331 / 跳过 8 / **失败 0**。
- **Avalonia 全量**：2230 条 → 通过 2215 / 跳过 11 / 失败 4，4 条都是既有失败（见下）。
- 两套解决方案 Release 构建 0 错误，新文件没有引入新警告。
- 范围内的用例：`SaveManagerTests`（各 20 例）、`LegacyFormatTests`、`SourceSelectionTests`、`SavesPluginActionTests`、`I18nBaselineTests` 全部通过。

### 既有失败（main `4137f16` 的干净临时克隆上也以相同断言失败，与本分支无关）

- Avalonia `PhoneLinkProtocolTests.Compare_ShowsLocalOnlyAndPhoneOnlyRows` / `SyncAll_PushesTheLocalWorldAndPullsThePhoneWorld`（期望 `OnlyRemote`，实际 `Conflict`）
- Avalonia `RepoConsistencyTests.PowerShellScriptsWithNonAsciiTextCarryAUtf8Bom`（`windos/tools/test.ps1`、`windos/tools/tm-accept.ps1` 没有 BOM；本分支没动这两个文件）
- Avalonia `R36InstanceRegressionTests.EffectiveDefaultFallsBackToRootWhenDefaultMissing`
- WPF `PhoneLinkTests.FullFlow`：单独跑时 main 和本分支都稳定失败（同样是 `OnlyRemote` / `Conflict`），全量跑时有时通过，依赖执行顺序
- WPF `AiReplayPlanSubagentPermissionTests.Scenario22b`：偶发失败，单独跑通过

## 遗留 / 已知限制

- 这份报告只记录自动化验证：构建、单测、Avalonia headless 界面用例。
- 列表口径变化：saves 下的空目录或非世界目录现在也会出现在存档管理里，和旧对话框、AI 的 `list_saves` 一致。
- WPF 有 6 个按钮去掉图标、只留文字。要加回来，需要先把码位加进图标字体子集（`tools/iconfont/README.md`），这会影响包体积。
- `LegacyChunkCodec` 的 27 条诊断文案没有英文版。
- Forge / NeoForge 没有伴生模组，时光机只能用快照比对（精度为整次游玩）。
