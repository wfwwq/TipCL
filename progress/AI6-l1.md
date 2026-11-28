# AI6-L1:启动页整页可自定义(Linux 树)

**分支** `ai6/l1` · **基线** `5f69096`(ai5/agent-fixes)· 用户拍板(2026-11-28)「组件区保持可自定义 + 主区域(英雄区)也纳入自定义 → 整页都能放自己的卡片」。
本报告按 LEAD 要求逐条给:机制 / 文件清单与「为什么非改不可」/ 复现→修复→转绿三步证据 / 构建与测试数字 / 默认值与旧行为变化 / **旧存档 → 新渲染对应表** / 新增词表 key / 待真机 / 遗留风险。

---

## 1. 机制(英雄区是怎么变成可布局的)

- **新块,不是新 widget**:英雄区成为启动页 `BlockHost` 的**第 0 个 spec**(`Id = "hero"`,`Title = Tr("主区域")`,`Content = _hero`)。它走的就是既有块系统:拖动 / 改尺寸 / 隐藏 / 查找回,**卡片也能落进它所在的区域**(整页 12 列网格)。没有新增块类型、没有新增持久化字段 —— 布局文档的 `kind` / `version` 一字未动。
- **宿主盖住整页**:`LaunchPage` 的根从 `Grid("*,Auto")`(英雄区 `*` 行 / 内容区 `Auto` 行)改成**单格 Grid**:`[背景图, 遮罩, 区块宿主]` 同格叠放。截图 / 内置 hero 仍是**页面背景**(`IsHitTestVisible=false`,在宿主之下),不被任何块吃掉。
- **默认观感靠"主体块"保住**:英雄区内容挂 `LayoutFill.SetFillsBody(_hero, true)`(既有标记),grid 模式下由画布做**软填充**:放得下就把"可见高 − 其它块"的剩余高度全吃掉(英雄区继续在这块里 **垂直居中**),放不下则保持内容高、**外层滚动条照常出现**。这条是"默认观感等同现状"与"放开容量"能同时成立的关键。
  - 硬填充(`FillsViewport`,AI 对话区)语义**未动**:关外层滚动、按剩余高量。软填充只在**没有**硬填充块时启用(`LayoutEditor.RenderBox`),两块互不干扰。
- **旧存档**:文档里没有 `hero` 时,`LayoutPageState.Load` 读入时把它插到顺序首位(纯内存推导,磁盘不动);`hero` 在文档里(哪怕被隐藏 / 被排到最后)时**完全照文档**。旧 stack 存档按网格呈现(与既有 canvas→grid 同口径,只换内存那份)。

## 2. 文件清单(逐个说明"为什么非改不可")

| 文件 | 改了什么 | 为什么非改不可 |
|---|---|---|
| `src/TipCL.App/Pages/Launch/LaunchPage.cs` | 英雄区进 specs 第 0 位;根改单格(grid);删 `_heroLock` / `HeroEditOpacity` / 压暗 / 62% 限高 / 滚轮转发 / `IsInside` | 本包主体。限高与滚轮转发是"英雄区占一行、内容区被压到 62%"时代的产物,英雄区进布局后它们反而会让滚动区拿到错的可见高 |
| `src/TipCL.App/Pages/Layout/BlockHost.cs` | `PageDefaultLayouts.LaunchContent()` 加 `hero` 整行、`news` 下移一行;注释更新 | 出厂默认(文档里没有 launch 时的形状)= 预期内,LEAD 已指定 |
| `src/TipCL.App/Pages/Layout/LayoutEngine.cs` | 新增 `LaunchHeroPageId` / `LaunchHeroBlockId` 常量;`LayoutPageState.Load` 里"旧存档把 hero 插到首位" | 预期内(LEAD 指定)。常量放引擎里是为了"页面 id / 块 id 只有一处真源" |
| `src/TipCL.App/Pages/Layout/GridCanvasPanel.cs` | 新增 `FillSoft`(软填充)+ `_softFillLimit`,在 Arrange 里拿到真实可见高后补量一趟 | **非改不可**:既有的"吃剩余高度"只有硬填充(关外层滚动),启动页上用户会往页面里加卡片,硬填充会把下面的块挤出可滚范围。软填充只在 `FillSoft=true` 时生效,其它页(含 AI 页的硬填充)一行行为都没变 |
| `src/TipCL.App/Pages/Layout/LayoutEditor.cs` | ① 启动页 stack→grid 读入折算;② 软填充接线(`BodyFillId` / `FillSoft`);③ `Render` / `RenderBox` 里"子元素序列没变就不清空重挂";④ `Detach` 参数类型 `LayoutCard`→`Control`;⑤ FitBox 对 `FillsBody` 块也不缩放 | ① 见上;② 让英雄区吃剩余高度;③ **非改不可**:英雄区进了卡片之后,一次无改动的重排(主题刷新 / 布局文档被别处保存 / 编辑态进出)会把卡片从可视树摘下再挂回,而启动页的三个浮层(实例切换 / 启动配置 / 公告)都锚在卡片里的控件上 —— 实测导致「配置浮层一点开就关」(见 §3 第 1 条);④ ③ 的顺带(循环变量是 `Control`);⑤ 与既有"吃满视口块不参与等比缩放"同一条理由,否则英雄区会被 FitBox 整体缩小(字号一起缩) |
| `src/TipCL.App/Pages/Layout/LayoutFill.cs` | 只改文档注释(说明 grid 软填充) | 零代码改动 |
| `src/TipCL.App/Pages/Settings/SettingsPage.Layout.cs` | 「启动」页缩略图:英雄 + 两个半栏 → 英雄整行 + 新闻整行(示意) | 默认布局变了,缩略图必须跟着,否则设置页画的是旧形状 |
| `tests/TipCL.Tests/Layout/PageDefaultsV3Tests.cs` | 5 处旧断言改新语义(见 §5) | 钉死「英雄区固定 / 内容区 5 块」的用例 |
| `tests/TipCL.Tests/Layout/LaunchWholePageTests.cs` | **新增 10 条**(5 纯模型 + 5 无头真宿主) | 本轮新增覆盖 |
| `tests/TipCL.Tests/App/LayoutSplitTests.cs` | 只加一条注释(说明 62% 限高已删、`SplitCatalog` 那行仍成立) | 事实表本身归 `Controls/PageLayoutHost.cs`(不在本包范围) |

**没有碰**:`src/TipCL.Core/**`(含 A1 的 `Launcher/Ai/**` 与 `Launcher/Config.cs`)、`Pages/Ai/**`、`SettingsPage.cs` / `SettingsPage.SaveLoad.cs`、`Resources/locales/*.json`、`docs/**`、`windos/**`、版本号。

## 3. 复现 → 修复 → 用例转绿(三步证据)

**证据 1(真回归,被既有用例抓到)「启动配置浮层一点开就关」**
1. 复现:`LaunchResolutionTests.ConfigPopup_OpensAndExposesTheResolutionField` 红 —— `Assert.True(popup.IsOpen)` 得到 False(App 批 493/499)。诊断脚本打出:`[opened, no render] IsOpen=True` → `[after render] IsOpen=False`,而改动前同样时序是通过的。
2. 定位:`LayoutEditor.RenderBox` / `Render` 每次重排都 `Children.Clear()` 再挂回 → 英雄区进了卡片之后,浮层的锚点(齿轮钮 / 标题行)被**摘下可视树**,Avalonia 因此关掉 Popup(锚点在卡片里的浮层都会这样)。
3. 修复:`SetListChildren` / `RenderBox` 里"序列按引用逐个比,一致就不清空重挂"。转绿:该用例恢复通过,App 批回到 **494 过 / 5 跳**。

**证据 2(旧语义用例改新语义,逐条)**
1. 复现:`PageDefaultsV3Tests` 里 5 处旧断言红(内容区 5 块 / 英雄区 45% 压暗 / 「主区域固定」标签 / 旧 stack 文档 `Mode==stack` / 可见块只有 news)。
2. 修复:按新语义重写断言(不是删覆盖)——
   - `Launch_NewsFull_OthersHidden` → `Launch_HeroAndNewsFull_OthersHidden`(6 块;hero (0,0,12)、news (0,1,12));
   - `Launch_ShowingAllHidden_...`:hero / news 各整行,任务 + 时长并排移到第 2 行、便签第 3 行、日志第 4 行;
   - `FourPages_NoDocEntry...`:默认段 `hero (0,0,12) + news (0,1,12)`;文档段(旧 stack 文档)断言 `Mode==grid`、`Order[0]=="hero"`、其余顺序 / 隐藏照文档;
   - `SingleBlockPages_..._LaunchHeroEditLook` → `..._LaunchHeroIsABlock`:`SpecCount==6`、编辑态 `Hero.Opacity == 1.0`(不再压暗)、`FillsBody(Hero)==true`(不再有 `HeroLock`);
   - `LayoutMenuRule_...`:启动页块数 5 → 6。
3. 转绿:`TipCL.Tests.Layout` 78 过 / 1 跳;App 批 494 过 / 5 跳。

**证据 3(新覆盖 10 条全绿)** `--filter FullyQualifiedName~LaunchWholePage` → **10 过 / 0 跳**
- 纯模型:旧 stack 文档缺 hero → 插首位且文档本身一个字节没变;旧 grid 文档 → hero 坐第 0 行、其余下移不重叠;文档里已有 hero(隐藏)→ 完全照文档;默认形状 = hero 第 0 行 + news 第 1 行;别的页不受这条规则影响。
- 无头真宿主:宿主盖住整页(根只剩 3 个子元素、`Grid.Row==0`)、英雄区是第 0 块、AI 预检条挂在英雄区里;英雄区可隐藏 / 找回;可移到第 2 行且不重叠;**编辑态英雄区内容不接点击**(内容体 `IsHitTestVisible==false`,退出编辑恢复 true,且不再有 45% 压暗);**默认观感**:英雄区填满剩余高度(实测 > 120px)且内容在该块里**垂直居中(上下差 ≤ 2px)**、新闻块不压在英雄区上;把 4 块隐藏块显示出来后内容放不下 ⇒ **还能往下滚**,英雄区收回内容高(实测 `natural < filled`)。

## 4. 构建与测试数字(改动前后)

| 项 | 基线(2026-11-28,`5f69096`) | 本轮收尾实测 |
|---|---|---|
| `dotnet build src/TipCL.App -c Release` | 0 错误 / **1 警告**(`Pages/Layout/LayoutEditor.cs:196` CS0649) | 0 错误 / **1 警告**(同一条,没新增) |
| `dotnet test --filter TipCL.Tests.App` | 494 过 / 5 跳 / 499 | **494 过 / 5 跳 / 499** |
| `dotnet test --filter !~TipCL.Tests.App` | 1230 过 / 6 跳 / 1236 | **1240 过 / 6 跳 / 1246**(+10 = 本轮新增) |
| 体积 | — | 未测(不跑程序;Windows 侧 compact 红线与本包无关) |

命令一律 `-nodeReuse:false`;没有跑任何程序(`--shot` / `--smoke` / `--visual` 都没跑)。

## 5. 默认值 / 旧行为变了什么(逐条)

1. **出厂默认布局**(文档里没有 launch 时):`[news 整行]` → `[hero 整行(第 0 行), news 整行(第 1 行)]`,默认隐藏的 4 块不变。`PageDefaultLayouts.LaunchContent()` 的签名与调用方不变,只是内容多一块。
2. **英雄区不再是固定层**:进布局系统,可拖动 / 改尺寸 / 隐藏,`LayoutFill` 主体块标记挂在它上面。
3. **删掉 3 样东西**:编辑态 45% 压暗、右上角「🔒 主区域固定,不能拖动或隐藏」标签、内容区 `MaxHeight = 页高 62%`(以及随之废弃的"滚轮从英雄区转交内容区"转发,英雄区现在是宿主的第 0 块,滚轮由宿主自己接手)。
4. **启动页旧 stack 存档读入按 12 列网格呈现**(磁盘上 `mode: "stack"` 原样保留,用户真正编辑过 / 重置本页之后才按 grid 落盘)—— 与既有 canvas→grid 同一条口径。
5. **旧存档缺 hero 时 hero 插到顺序首位**(内存推导,不写盘)。
6. **启动页块数 5 → 6**(`BlockHost.SpecCount`、`BlockHost.Editor.KnownBlockCount("launch")`),右键「自定义布局...」的判定仍是"≥2 块",不受影响。
7. **编辑态英雄区内容不接点击**:由 `LayoutCard.SetEdit` 统一做(与其它块一致),页面自己不再管 —— LEAD 裁决 1 落地。
8. 新增:i18n key `主区域`(en 待补,见 §7)。`Tr("主区域固定,不能拖动或隐藏")` 不再被调用(词表里的 key 与 en 译文可以删,由 LEAD 定)。

**默认观感对照(实测几何,无头 900×550 窗口)**:英雄区卡片吃掉"可见高 − 新闻块 − 间距"(实测 > 120px);英雄区内容在该块里垂直居中(上下留白差 ≤ 2px);新闻块紧贴其下 —— 与改动前「英雄区在 `*` 行居中、新闻在 `Auto` 行贴底」同一观感。**待真机逐像素核对**(见 §8)。

## 6. 「旧存档 → 新渲染」对应表(LEAD 验收用)

三种情况(`ui_layout_v2.json` 的 `layout.pages.launch`):

| 存档情况 | 读入后 Order | 可见块 / 隐藏块 | 渲染结果 |
|---|---|---|---|
| **A. 没有 `launch` 条目**(从来没编辑过启动页) | `hero, news, tasks, playtime, notes, log`(出厂默认) | 可见 `hero`(整行第 0 行)+ `news`(整行第 1 行);其余 4 块隐藏 | 英雄区吃掉剩余高度、内容垂直居中;新闻贴在它下面(等同改动前的画面)。文档里**不会**因此多出 launch 条目 |
| **B. 有 `launch` 条目、但没有 `hero` 块**(改动前编辑过 / 导入过 / 应用过方案的存档) | **`hero` 插到首位**,其余顺序逐字保留(例:旧文档 `log, news, tasks, playtime, notes` → `hero, log, news, tasks, playtime, notes`) | `hero` 可见(整行,12 列;hero 自己没存档几何 ⇒ 自动流坐进第 0 行,原来的块被顶下去、不丢不重叠);文档的显隐照旧(例:news 仍隐藏) | 英雄区在最上面,后面的块按文档顺序排;若旧文档是 stack,整页按 12 列网格呈现(磁盘仍是 stack,编辑过才改成 grid) |
| **C. 有 `launch` 条目、也有 `hero` 块** | **完全照文档**(不插、不提、不动顺序) | 照文档。**`hero` 被隐藏 ⇒ 就一直隐藏**(启动页上就没有启动按钮 —— 这是用户自己的选择,改动后也可以随时在「添加」里找回) | 照文档几何渲染;`hero` 可见且是唯一挂 `FillsBody` 的块时才吃剩余高度 |

补充:AI 工具(`layout_apply`)或方案导入把启动页写成不含 hero 的块表 → 走 B(英雄区插首位,不会"整个页面没有启动按钮")。

## 7. 新增 / 废弃的词表 key(交 LEAD)

- **新增**:`主区域` → 建议 en:`Main area`(启动页英雄区块的块名,编辑态块名条显示)。
- **废弃**:`主区域固定,不能拖动或隐藏`(代码里已无调用方,词表 key 与 en 译文可留可删)。

## 8. 待真机清单(用户不在场,一律没跑)

1. **默认首帧逐像素对照**(Windows 侧同款截图脚本):无存档时英雄区位置 / 垂直居中 / 新闻贴底 / 背景(截图与内置 hero)不被块吃掉。
2. 编辑态:右键「自定义布局...」进出的观感;拖动英雄区、改宽 / 改高(拖下边缘)、隐藏后从「添加」找回;列表 / 网格切换;「编辑启动页」入口(设置 → 布局 → 启动 → 编辑)。
3. 浮层:实例切换 / 启动配置 / 公告三个 Popup 在编辑态进出与窗口缩放后都还打得到(本轮修过一次相关的生命周期回归,见 §3 证据 1)。
4. 窗口很矮 / 很窄:英雄区最小高度、滚动条出现时机、芯片行不溢出。
5. 旧存档导入(含 v1 `ui_page_layouts.json` 走通 v2 bridge 的那一批)→ 英雄区在首位、块不丢、顺序不乱。
6. 启动流程照旧:点「启动游戏」、配置浮层里的分辨率 / Java / 内存 / 直连、AI 预检条(在英雄区块里)。

## 9. 遗留风险

1. **`SplitCatalog` 里 `("launch","hero")` 那行的 Note 过期了**(还写着"内容区 MaxHeight=页高 62%"),它归 `src/TipCL.App/Controls/PageLayoutHost.cs`(不在本包写范围):行的 `Kind=HeightClamp` 仍然成立(英雄区 MaxWidth 680 的限宽),只是 Note 要改。
2. **`LayoutVisualTokens.HeroEditOpacity`(0.45)已无调用方**:token 表由 L0/R35 维护且有测试钉着这张表,本包没删,交 LEAD 决定。
3. **启动页浮层锚点**:无改动重排不再摘卡片(本轮修的),但**真的变了顺序 / 删了块**时锚点仍会移走 —— 那是浮层本身的语义(锚点没了就该关),真机上确认一下编辑态里浮层的行为可接受。
4. **体积**:Linux 树本轮不加包、不加资源,只加代码(`LaunchWholePageTests` 是测试工程,不进 exe)。
5. 英雄区被隐藏后**页面就没有启动入口**(只能从「添加」抽屉找回)。这是"可隐藏"的应有之义,但用户可能困惑 —— 是否需要一句提示,请 LEAD 定(本轮没加,避免自作主张加文案)。

## 10. 要 LEAD 处理的事

1. **§7 的词表**:新增 `主区域`;`主区域固定,不能拖动或隐藏` 可删。
2. **`Controls/PageLayoutHost.cs` 里 `("launch","hero")` 的 Note** 需要更新(§9-1)。
3. **`LayoutVisualTokens.HeroEditOpacity`** 是否删(§9-2)。
4. **§10 追加**:LEAD 问的 Linux 侧 AI 默认值(内置网关 258K / 自定义默认 204,800 / `Config.cs` 的 `ai_context_window`)**不在 L1 范围** —— 本工作区里 `src/TipCL.Core/Launcher/Ai/ContextWindow.cs` **尚不存在**(A1 未合入),`src/TipCL.Core/Launcher/Config.cs:123` 仍是 `pyDict["ai_context_window"] = 200000L;`。这两处归 A1,请派给 A1(本包按红线不碰 `Core/**`)。
5. **`docs/**` / `windos/**`**:「英雄区不进布局系统」的说法由 LEAD 改(本包没碰)。
