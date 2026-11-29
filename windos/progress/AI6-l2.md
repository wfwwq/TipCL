# AI6 · L2(Windows 树:布局 v3 启动页改成整页可自定义)

分支 `ai6/l2`(基线 `5f69096` = `ai5/agent-fixes` + 任务书)。用户拍板(2026-11-28):**组件区保持可自定义 + 主区域(英雄区)也纳入 → 整页都能放自己的卡片。**

## 1. 机制(先说清怎么做的)

### 1.1 主区域怎么进布局系统

- `LaunchZone` 新增类型 **`hero`(主区域)**,`Types` 里排第一(`Name = 主区域`,`Sizes = { hf 宽·铺满, h4 宽·4行, mf 半·铺满, m4 半·4行 }`),`Multi = false`。
  `ZoneItem` 多一个可选字段 **`Hidden`**(缺省 false,只有 true 才写进 JSON):「收起来」用标记而不是删项,
  这样「隐藏主区域」能落盘、能撤销、也能从组件库点「添加」放回来(不新建第二项)。
- 主区域**不是新造一份内容**:`_hero`(LaunchPage.cs 里原有那个英雄区元素:实例名 + 标签 + 启动 / 配置 / 联机 + 状态)
  原样复用,`ZoneAttachHero()` 在排到它时把它从页面根搬进自己那张 `ZoneCard` 的 `Glass.Child`(摘父节点 → 挂新父节点),
  `ZoneHeroDetach()` 在卡片被拆掉时把它摘下来。内容、事件、主题配色(`ApplyHeroTone`)、`SyncHero` 全部照旧。
- 编辑态:去掉了 `ZFade(_hero, 0.45)`、`_hero.IsHitTestVisible = false`、`_heroLockChip`(连同 `BuildHeroLockChip()` 整个删掉)。
  主区域卡片走和其它块同一套 `ZoneEditVisual`:虚线框 + 右上尺寸标签 + ✕;常态**不画卡片底**(它还是「页面本身」的样子),
  编辑态才给 10/255 的极浅白底(既能接住拖动,又不抢背景);内容在编辑态不接点击(与其它块一致,拖动时不会误触「启动游戏」)。

### 1.2 网格怎么扩到整页

- `_zHost` 从「右对齐、固定 4 列宽的画布」改成**整页网格**:左边距 56 / 右边距 24 / 上 18 / 下 24(`LaunchZone.Margin*`),
  外面套一层 `ScrollViewer`(`_zScroll`)。
- `ColsFor(pageWidth)` 从「宽 4 / 窄 2」改成 `floor((可用宽度 + 间距) / (列宽 + 间距))`,夹在 1..32:
  1280 宽 → 14 列,1000 → 10,900 → 9,780 → 8,400 → 3。**列宽 74 / 行高 96 / 间距 12 一个数都没动**,所以块的大小观感不变,只是多了列。
- 主区域的宽度是**相对网格**的:`l`(宽)= 总列数 − 4(右边 4 列留给组件 = R35 的右侧组件区),`m`(半)= 总列数/2;
  列数太少(≤ 6)时「宽」直接铺满一整行,免得主区域比半宽还窄;两档宽高都一样时算一档(点尺寸标签给「只有一种尺寸」)。
  高度两档:「铺满」= 看得见的行数(默认)/「4 行」;宽度两档,合计四档,点尺寸标签按 宽·铺满 → 宽·4行 → 半·铺满 → 半·4行 循环。

### 1.3 容量怎么放开

- `Pack(list, cols, rows)` 的语义保留(显式给行上限时仍会 `Over`,旧用例继续有效),新增 **`PackFree(list, cols)`**(行上限 = `MaxFitRows = 64`)
  与 **`RowsUsed(pack)`**;界面所有排版 / 拖动 / 改尺寸都走 `PackFree`,于是 **`Over` 实际只在超过 64 行时才会出现**。
- `RowsFor(pageHeight)` 不再夹到 4 行(只夹 1..64):700 高 → 6 行,1000 高 → 8 行。
- 网格高度 = max(可见行数, 实际用到行数),外面是滚动条:内容超过一屏就滚,不再「放不下就提示」。
  `ZoneAdd` 里原来那句「组件区放满了:先移除一个…」的硬失败整段删掉(现在每加一个只是多一行)。
- `_zOver` chip 保留,只在真的放不进(超过 64 行)时出现,文案改成「另有 {0} 个组件放不进启动页,把窗口拉宽或先收起来一个」。

### 1.4 旧存档怎么兼容

- **`UiPrefs` 不动**(还是只有 `LaunchZone` 字符串),`ZoneItem` 只加可选字段 `Hidden`,文档 `kind/version` 不变(仍是 1)。
- `FromJson`:碰到 items 里**没有 hero 项**(= R35 及更早的存档,那时主区域不进布局系统)→ 在队首补一个 `hero:l`;
  已经有 hero 项(哪怕是收起来的)就原样用,所以「隐藏主区域」不会被读回来时又冒出来。既有容错一条没改:
  未知 type / ref 缺 ref 丢掉那一条、id 重复自动改名、整段坏 JSON 返回 null 退回读时推导。
- `FromLegacy`:主区域永远是第一项,「游戏时长 4×2」排在它后面第一个;老区块一个组件都没显示时仍回 `Defaults()`。
- `Defaults()`:首位加 `hero:l`,组件仍是 `play:l / server:s / short:s`。

## 2. 文件清单

| 文件 | 改了什么 |
|---|---|
| `windos/src/TipCL/Pages/LaunchZone.cs` | 新增 `HeroType` / `HeroReserveCols` / `HeroRows` / `MaxFitRows` / `Margin*` / 主区域四档 `HeroWideFill`·`HeroWideShort`·`HeroHalfFill`·`HeroHalfShort`;`ZoneItem.Hidden`;`Types` 加 hero;`ColsFor` / `RowsFor` 重写;新增 `HeroSize` / `HeroFills` / `HeroCols` / `HeroRowSpan` / `NormSize` / `EffOf` / `ItemCols` / `ItemRows` / `PackFit` / `RowsUsed`(以及 `Pack` / `BestOrder` / `NextSize` 多一个 fillRows 入参的版本);`Defaults` / `FromLegacy` 首位加主区域;`ToJson`/`FromJson` 写读 `hidden`、补 hero |
| `windos/src/TipCL/Pages/LaunchPage.cs` | `BuildHero` 不再造锁标记、`_hero` 不再带「右侧组件区宽」的 margin(改 0,位置交给排版);两处注释同步 |
| `windos/src/TipCL/Pages/LaunchPage.Zone.cs` | `_zScroll` + 整页 `_zHost`;`ZoneMeasure` / `ZoneLayout` 重写(列按整页宽、行按需增、`ZoneDrawCells` 抽出);`ZoneFill(card, item, rect)` 认主区域、尺寸标签改显示真实 `W×H`;`ZoneTone` / `ZoneEditVisual` 加主区域分支;`ZoneAttachHero` / `ZoneHeroDetach` / `ZoneHeroVisible`;`ZoneRemove` 主区域改「收起」、`ZoneAdd` 支持放回 + 去掉硬失败;`ZoneSetMode` 删压暗 / 禁点 / 锁标记;组件库副标题、放不下文案改写;删 `BuildHeroLockChip` |
| `windos/src/TipCL/Pages/SettingsLayoutPage.cs` | 只改两行注释(启动卡片仍按 `UiPrefs.LaunchZone` 判「已自定义」,逻辑没动) |
| `windos/src/TipCL/Pages/Layout/LayoutShellHooks.cs` | 只改一行注释(`CanEditPage("launch")` 的说明) |
| `windos/tests/TipCL.Tests/R35LaunchV3Tests.cs` | 见 §4,改 11 处旧语义断言 |
| `windos/tests/TipCL.Tests/AI6LaunchFullPageTests.cs` | **新增** 13 个用例(主区域可移动 / 改尺寸 / 收起、容量放开、旧存档三条路径、几何) |
| `windos/progress/AI6-l2.md` | 本报告 |

没碰:词表(`Resources/locales/*`)、`docs/**`、`GOAL-layout-v3.md`、`Core/**`、仓库根 `src/` `tests/`、版本号、`.github/**`。

## 3. 复现 → 修复 → 用例转绿(三步证据)

1. **复现**:`R35LaunchV3Tests:381` 断言源码里必须出现「主区域固定,不能拖动、隐藏或缩放」;`DefaultsAreMockupWidgets` 断言默认只有 3 个组件;
   `NarrowWindowTurnsLargeIntoMediumAndCollapsesTheRest` 断言 2 列 4 行时第 4 个组件进 `Over` —— 这三条就是「主区域锁死 + 硬容量」的钉子。
2. **修复**:主区域改成 `hero` 项(可拖动 / 改尺寸 / 收起)、网格按整页宽度算列、行数按需增 + 滚动、删锁标记与 45% 压暗;
   同一批旧断言改成新语义(逐条理由见 §4),新增 `AI6LaunchFullPageTests` 钉住新行为。
3. **转绿**(`C:\tipcl-ai6\l2\windos`,Release):
   - 基线:`dotnet build` 0 错 / **2 警告**;`dotnet test` **1033 过 / 8 跳 / 1041**;exe **5,796,864 B**
   - 现在:`dotnet build` 0 错 / **2 警告**(仍是 `BridgeMutationAndLaunchGuardTests.cs:34,35` xUnit1031,没新增);
     `dotnet test` **1049 过 / 8 跳 / 1057**;exe **5,800,448 B**(**+3,584 B**,红线 5,757,264 早在基线就已被超 39,600 B,见 D-87)
   - 中途确实红过:第一轮 4 次(都是我自己的期望值/字符写错:旧 JSON 补 hero 后的 `JsonRoundTrip`、`FromLegacy` 的 id 顺序、
     「主区域消失后 b/c 会顶到第一行」、8 列时主区域两档一样宽应提示「只有一种尺寸」),逐个改对后转绿,没有放宽任何断言;
     第二轮(高度档 + 四档尺寸)测试一次通过,只有过 1 个编译错(合并 `Pack`/`RowsUsed` 重载时留下重复定义,已删)。
命令(只在 `C:\tipcl-ai6\l2\windos` 里跑过,没启动过 `TipCL.exe`):
```powershell
dotnet build TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1 -nodeReuse:false
dotnet test  TipCL.sln -c Release --no-build -nodeReuse:false
(Get-Item src/TipCL/bin/Release/net48/TipCL.exe).Length
```

## 4. 改了哪些旧断言(逐条理由,没有删覆盖)

| 用例 | 旧断言 | 新断言 | 理由 |
|---|---|---|---|
| `DefaultsAreMockupWidgets` | 默认 = `play:l server:s short:s`,4×4 排成 `a@0,0 b@0,2 c@2,2` | 默认首位多 `hero:l`;14 列下 `hero@0,0,10x4 a@10,0,4x2 b@10,2,2x1 c@12,2,2x1` | 主区域进布局系统后必须是默认列表的一项;右侧三个组件的相对版式与 R35 一致 |
| `ColumnsByWidth` | 1000/900 → 4 列,899/780 → 2 列 | 1280 → 14,1000 → 10,900 → 9,780 → 8,400 → 3,100 → 1 | 列数不再二值,改成按整页可用宽度算(整页可自定义的前提) |
| `NarrowWindowTurnsLargeIntoMediumAndCollapsesTheRest` → `…AndKeepsGrowingRows` | 2 列 4 行时第 4 个组件进 `Over` | 2 列下行数按需增,`Over` 为空 | 硬容量放开:窄窗口靠增行 + 滚动,不再「放不下就收起来」 |
| `RowsFollowPageHeight` | 600 高 → 4 行 | 600 → 5 行,另加 1000 → 8 行 | 行数不再夹到 4(旧公式带「编辑组件按钮 28 + 底栏 70」的扣减,现在按钮改到右下角) |
| `DragToTopLeftPutsItemFirst` / `DragAtOwnPlaceKeepsOrder` | 用 4 列 4 行的几何 | 用 14 列 + `MaxFitRows`;「自己的位置」改成 `Px(12)/Py(2)` | 默认版式变了(主区域在左占 10 列 × 4 行),拖动手感逻辑本身没改 |
| `TypesOnlyUseTheThreeSizes` | 8 种类型 | 9 种(多了 `hero`);三档尺寸断言不变 | 主区域也是组件库里的一项(收起来后要能加回来) |
| `LegacyDefaultOnlyNewsGivesMockupDefaults` | `play:l server:s short:s` | 前面多 `hero:l` | `FromLegacy` / `Defaults` 都得带上主区域 |
| `LegacyUserBlocksMapToWidgetsAndFitTheGrid` | 5 项、`z[4]` 是 ref、`Pack(z,4,4)` 无溢出 | 6 项、`z[5]` 是 ref、`PackFree(z,14)` 无溢出 | 同上;行数不再限 4 行 |
| `LegacyHiddenBlocksStayOut` | `["tasks"]` | `["hero","tasks"]` | 隐藏的块照样不迁,但主区域永远在 |
| `UnknownTypesAreDroppedAndIdsMadeUnique` | `play:l note:s` | `hero:l play:l note:s` | 同一份旧 JSON 现在会补 hero;丢未知类型的容错一字未改 |
| `JsonRoundTrip` | 3 个项目 | 列表里加一项 `hero:hf` | 新格式存档必然含主区域;读写 / 布局码往返断言不变 |
| `MainAreaIsNotInTheLayoutSystem` → `MainAreaIsAnItemInTheLayoutSystem` | 断言主区域不进布局系统(只查 BlockHost / FitBox / `BuildZone(root)`) | 断言 `LaunchZone.HeroType` / `ZoneAttachHero(` 存在,且 `BuildHeroLockChip()` / `_heroLockChip` / `ZFade(_hero` 不再出现 | 本轮的核心语义翻转;从「锁死」改成「和别的块一样」 |
| `TypesOnlyUseTheThreeSizes` | hero 也用 s/m/l 三档 | hero 用自己四档 `hf`/`h4`/`mf`/`m4`,其它类型仍是 s/m/l | 主区域要能改高度(用户验收口径:可拖动 / 改尺寸 / 可隐藏),它的两档高度表达不进 s/m/l |
| `EditBarHasOnlyAddResetDoneAndMore` | 必须出现「主区域固定,不能拖动、隐藏或缩放」「点「添加」放进右侧组件区,放满了会提示」 | 改为必须出现「点「添加」放进启动页,想放哪就拖到哪」「已收起「{0}」 · Ctrl+Z 撤销」「另有 {0} 个组件放不进启动页…」「主区域」;并 `DoesNotContain`「主区域固定」「组件区放满了」「放进右侧组件区」 | 锁标记与硬失败提示按用户要求去掉,新文案要钉住不再回潮 |

## 5. 默认值 / 旧行为变了什么(逐条)

1. **默认布局多了主区域一项**:`Defaults()` 首位 = `hero:hf`(旧的 3 个组件不变),`UiPrefs.LaunchZone` 一旦存过,JSON 里就会带它。
2. **主区域右边界不再由组件区宽度反推**(`_hero.Margin = 56,0,24+zw+40,70` 删除),改成网格里「宽」那一档(1280 宽时 10 列)+ 「铺满」那一档的高度。
3. **主区域高度**:默认「铺满」= 高度跟可见行数走(1280×700 下是 6 行 636px),内容在这个格子里居中 —— 和 R35「无边框、撑满左列、内容垂直居中」的观感基本一致:
   1280×700 下 R35 主区域内容中心 ≈ y350,现在 ≈ y336,**差约 14px**(仍不画卡片底,常态看起来就是页面本身)。另一档「4 行」= 420px,给想要紧凑排布的用户。
   为什么默认是「铺满」:这样主区域内容还停在 R35 那个垂直位置(差 ~14px),不会一打开就看出「启动页变了」。
4. **主区域新增四档尺寸**(`hf`/`h4`/`mf`/`m4`,原来是固定宽 + 固定 4 行):这是本轮唯一新增的「尺寸档」,其它组件仍是 s/m/l 三档。
   尺寸标签显示的是真实格子(例如 `10×6`),点一下换下一档;「4 行」档 = 420px,给想要紧凑排布的用户。
5. **「编辑组件」按钮位置**:从「组件区正下方」挪到**页面右下角、AI 条上方**(margins `0,0,24,68`),`_zOver` chip 在它左边。
   理由:组件区不再是一条固定宽度的边栏,按钮贴着它没有意义;右下角在正常态和编辑态都不会被卡片挤走。
6. **放不下提示**:两句(宽窗口 / 窄窗口)合成一句,且只在超过 64 行时出现;「组件区放满了:先移除一个…」整句删除。
7. **组件库副标题**:「点「添加」放进右侧组件区,放满了会提示」→「点「添加」放进启动页,想放哪就拖到哪」。
8. **列数 / 行数**:列数二值变连续(1..32),行数上限 4 → 64(按页高算可见行 + 主区域「铺满」,超出滚动)。
9. **没变的**:列宽 74 / 行高 96 / 间距 12;组件三档尺寸(2×1 / 2×2 / 4×2)与「窄窗口 4×2 按 2×2 摆」;
   拖动跟手 / 落点框 / 顺序重排 / 撤销重做 / 添加快捷键 / 进出编辑态不留痕 / 导入导出 / 布局码 / 存档 kind 与 version;
   新闻条与底部 AI 条仍是固定层(用户明确只要求主区域 + 组件区参与自定义;理由见 §7)。

## 6. 旧存档 → 新渲染 对应表(LEAD 验收用)

三种情况都实测过(`AI6LaunchFullPageTests` 的 `LegacyBlocksRenderLikeR35` / `NoSavedZoneFallsBackToDefaults` / `OldSavedJsonWithoutHeroGetsOneAndStaysStable`)。
下面按 **1280×700 窗口(14 列 × 6 可见行)** 描述。

| 情况 | 读路径 | 渲染结果 | `Over` | 写回会不会改旧 JSON 字节 |
|---|---|---|---|---|
| **(a)** `UiPrefs.LaunchZone` 空,`LayoutStoreV2` 有 launch 区块(新闻 + 任务 + 时长 + 便签 + 日志 + 自建 `custom:w-1` 全可见) | `FromLegacy` | 主区域 `(0,0)` 10×4;游戏时长 4×2 `(10,0)`;任务 `(10,2)`;便签 `(12,2)`;日志 `(10,3)`;自建 `(12,3)` —— 右边这 4 列与 R35 的组件区逐格一致 | 0 | **不会**。旧区块文档只读不写;`UiPrefs.LaunchZone` 仍然为空,直到用户进编辑态点「完成」且真的改过东西(`ZoneSetMode(0)` 里 `json != _zSavedJson` 才写) |
| **(b)** `UiPrefs.LaunchZone` 空,也没有任何 launch 文档 | `Defaults` | 主区域 `(0,0)` 10×4;游戏时长 4×2 `(10,0)`;服务器 `(10,2)`;快捷入口 `(12,2)` = R35 常态版式 | 0 | **不会**(同上,没提交就不写) |
| **(c)** `UiPrefs.LaunchZone` 是有内容的老 JSON(8 种老类型 + `ref`,**没有 hero 项**) | `FromJson` | 在队首补 `hero:l`,其余原样:主区域 `(0,0)` 10×4,`play:l` `(10,0)`,`server:s` `(10,2)`,`note:m` `(12,2)`,`ref` 紧随其后到 `(10,3)`;未知类型仍丢弃、重复 id 仍改名、`text`/`ref` 原样保留 | 0 | **会**——但只在编辑器「完成」时,而且只补一个 `"type":"hero"` 项(其余项的顺序、id、size、text、ref 一字不动,`hidden` 只在为 true 时写)。读-写-读稳定:再读回来不会多塞第二个 hero(有用例钉死) |

补充:`UiPrefs.LaunchZone` 里存着「收起来的主区域」(`"hidden":true`)时,读回来仍然是收起来的,不会被补回队首。

## 7. 决定与偏离(需要 LEAD 知道)

1. **偏离 LEAD 建议的「新增一档固定尺寸 `f` = 8 列 × 3 行 / `ColsFor` 夹 4..8 列」**:改成「主区域宽度相对网格(总列数 − 4)+ 列数按整页宽度算(1..32)」。
   理由:固定 8 列时 1280 宽窗口的网格只有 8×74+7×12 = 676px,右边会白掉 500px 多;相对宽度能让主区域铺满左侧、右侧组件区正好 4 列 332px(= R35 的 332px),
   默认观感更接近 R35(见 §5 第 4 条,差异 ≤ 20px)。
2. **列宽 / 行高 / 间距 / 尺寸档一个都没改**,只改「有多少列、有多少行」。这样老存档里的 `size` 语义完全不变,块的大小观感也不变。
3. **主区域隐藏 = 标记 `Hidden`,不是删项**。否则「隐藏」在重新读档时会因为「补 hero」又冒出来。
4. **文档 `version` 仍为 1**(没有升版本):靠「列表里有没有 hero 项」区分新旧,符合「只许加可选字段」。
5. **新闻条 / 底部 AI 条保持固定层**:用户只要求主区域 + 组件区参与自定义;这两条是「页面外壳」性质(新闻条还有固定入口),挪进网格会让老存档的语义变乱。
   它们在编辑态照旧淡出 + 不可点,`_zScroll` 的 ZIndex 特意压到 2(在它们之下),免得整页网格的透明底挡住它们。
6. **`_zScroll` 用透明底铺满整页**:为了让「整页都能滚轮滚动」;代价是它铺满可视区,所以必须排在新闻条 / AI 条之下。

## 8. 新增 / 废弃的词表 key(词表归 LEAD,我没动 `Resources/locales/*`)

新增(中文 → 英文建议):
- `主区域` → Main area
- `实例名、启动按钮和联机入口` → Instance name, launch button and multiplayer entry
- `点「添加」放进启动页,想放哪就拖到哪` → Pick "Add" to drop it on the launch page, then drag it anywhere
- `已收起「{0}」 · Ctrl+Z 撤销` → Hid "{0}" · Ctrl+Z to undo
- `另有 {0} 个组件放不进启动页,把窗口拉宽或先收起来一个` → {0} more widget(s) don't fit on the launch page: widen the window or hide one

废弃(不再被引用,可从词表删):
- `主区域固定,不能拖动、隐藏或缩放` → (锁标记已删)
- `点「添加」放进右侧组件区,放满了会提示` → (换成上面那条)
- `另有 {0} 个组件放不下,窗口变宽后自动回来`
- `另有 {0} 个组件放不下,移除一个或换成小尺寸`
- `组件区放满了:先移除一个,或把大组件换成小尺寸`

提醒:我改不动 `.json.gz`,`tips` 里 `CoreResourcesPackTests` 之类因为 `.gz` 与源不同步变红是 LEAD 的活;
另外 `--i18n-check`(不允许跑)会列出上面 5 个新 key 缺失,属预期。

## 9. 待真机(用户不在场,未实测)

1. 1280×700 默认观感:主区域在左、三个组件在右;与 R35 截图的 20px 级差异是否符合预期。
2. 编辑态:主区域的虚线框 / 尺寸标签(显示 `10×6` 这类真实格子)/ ✕ 是否好拖(拖动目标是整张卡片);极浅白底在明暗两主题、有/无截图背景下是否够看不见。
3. 主区域拖到别的格子(顺序重排 + 落点框)、点尺寸标签在四档之间循环(宽·铺满 → 宽·4行 → 半·铺满 → 半·4行)、✕ 收起后再从组件库「添加」放回来。
4. 主区域「铺满」档随窗口高度实时改:拉高 / 压低窗口看主区域是否跟着变、拉低到极限(1~2 行)时内容是否被压坏。
5. 滚动:塞 20+ 个组件后滚轮能否滚到下面的行;滚动条出现时右侧组件区是否被挤(右侧 24px 留白)。
6. 固定层的点击:新闻条、AI 按钮、右下「编辑组件」在整页网格透明底之上是否都点得动。
7. 沉浸态(`IMMERSIVE`/`PREMIUM` 构建,compact 没有):有全幅背景时主区域搬进卡片后 `ApplyHeroTone` 的白字/柔光是否照旧。
8. `--shot launch` / `--shot launch --edit` 存图(`windos/docs/ui-audit/`),及设置 → 布局里启动卡片的「已自定义」判定。
9. 启动进行中(状态行出现)时主区域内容不被裁(`Glass.ClipToBounds = false` 只对主区域生效)。

## 10. 遗留风险

1. **主区域是「搬元素」而不是「新建元素」**:`ZoneAttachHero` 依赖「先摘旧父再挂新父」(`Panel.Children.Remove` / `Decorator.Child = null`)。
   代码路径都覆盖了(页面根 → 卡片、卡片 → 卡片、卡片被拆 → 再建),但**没有实机跑过**,异常路径只在脑内推演;真机请重点看「恢复默认(ZoneReload)」和「撤销掉主区域再撤销回来」。
2. `_zScroll` 铺满整页且带透明底(WPF 里透明 Background 也参与命中测试),所以它排在新闻条 / AI 条之下(ZIndex 2)。
   若真机上发现「滚轮在空白处不滚」或「新闻条偶尔点不动」,把 `_zScroll.Background` 改成 `null`(代价:只有鼠标在卡片上时才能滚)。
3. 主区域的「铺满」档跟着**可见行数**走:窗口很矮时主区域只有 1~2 行高,如果用户想要固定高度,切到「4 行」档即可(这两档都不能输入任意行数)。
4. 拖动时不做边缘自动滚动:把卡片拖到滚动区之外不会自动滚。
5. `MaxFitRows = 64` 是内存兜底,不是产品意义上的上限;真到 64 行(约 6900px)仍会提示「放不进」。

## 11. 要 LEAD 处理的事

1. 词表:合入 §8 的 5 个新 key、删 5 个废弃 key,重新打包 `.json.gz`(否则 `CoreResourcesPackTests` 会红)。
2. `windos/GOAL-layout-v3.md` §5.5「启动页:英雄区仍然不进布局系统」那段由 LEAD 改(我没碰)。
3. `LayoutEditorV3.cs` 里有一句注释还写着「启动页用它压暗英雄区并显示『主区域固定』」——那是 LEAD 的允许清单之外的文件,我只在自己能改的 `LayoutShellHooks.cs` 里同步了注释,这处留给 LEAD。
4. 合并顺序:本包只动启动页 / `LaunchZone` / 两行注释,和 A2(AI 侧)没有交集;如果 L1(Linux 树)也改了 `LaunchZone` 同名语义,对齐时注意 `hero` 这个类型名与 `Hidden` 字段名。
5. 实机验收按 §9 走一遍(尤其第 1 与第 5 条)。