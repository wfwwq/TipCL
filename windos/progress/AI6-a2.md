# AI6-A2 · Windows 树 真实上下文管理(报告)

> 基线:`ai6/ctx-launch` = `5f69096`(父 `0274141`,含全部 AI5)。分支 `ai6/a2`,只提交不合 main。
> 收尾实测:Release 构建 **0 错误 / 2 警告**(与基线同两条 `BridgeMutationAndLaunchGuardTests.cs:34,35` xUnit1031);
> `dotnet test` **1050 过 / 8 跳 / 1058**(基线 1033 / 8 / 1041,+17 过、+17 总);
> compact exe **5,808,640 B**(基线 5,796,864 B,**+11,776 B**;红线 5,757,264 早已被 AI5 突破 39,600 B,按 LEAD 指令如实记录、本轮不压)。

---

## 一、做了什么

一套真源 + 一套预算 + 一本账,把「按消息条数猜占用」换成「按 token 记账 + provider 真值锚点」:

1. **`ContextWindow`(新增)**:窗口唯一真源。内置网关强制 **264,192(258 × 1024,用户设置一律忽略)**;自定义走 `ai_context_window`,夹 8,192–2,000,000,缺省 **204,800(200 × 1024,用户裁决)**。
2. **`ContextLedger` + `ContextBook`(新增)**:每 chat 一本账(`window / reserve / anchor_tokens / anchor_index / learned_window / source / updated`),provider usage 做真值锚点,锚点之后只累加**新增**消息;溢出实测学出更小的有效窗口;落进 `ai_chats.json` chat 行的**新增可选键 `ctx`**(老存档无此键照常)。
3. **压缩全部按 token**:触发 = `有效窗口 − (ai_max_tokens + 1024)`;尾部保留 = `max(窗口×0.25, 4096)` 且至少 `keep_tail_min_messages = 4` 条;`keep_recent_messages` / `keep_recent_tool_results` / `threshold_tokens` 只留符号、**不再参与任何判定**。
4. **摘要标记复用**:最后一条 `compact_*` 之前的消息直接丢弃,它的正文并进本次摘要输入 —— 不产生「摘要的摘要」。
5. **微压缩按 token**:占用 ≥ 有效窗口 × 0.6 或闲置 ≥ 30 分钟才动;保留最近工具结果 `max(4096, 窗口/20)`(**至少 1 条**);省不足 2,000 token 不动手;动手发 `microcompact` 事件 + `Store.LogEvent("Microcompact")`。
6. **反应式压缩**:`AIClientError.Category` 新增 `context_overflow`(排在 `rate_limited` 之前,防止中文溢出文案里的「限制」把它抢走);溢出 → `ObserveOverflow` → 忽略阈值强压一次 → 重发该轮;每轮 1 次、每回合 2 次;压不动/仍溢出给能读懂的失败文案。
7. **输出上限**:默认 8,192,夹 512–32,768;`400/422 + max_tokens|max_output_tokens|too large|must be less than|exceeds|最大`(且**不是**上下文溢出)→ 降级阶梯 8192→4096→2048,进程内按 `(baseUrl, model)` 记住,**流式与非流式共用**。
8. **`Store` 保留口径**:单对话由「200 条」改成 token 预算 300,000 + 2,000 条兜底,并丢掉截断后孤立的 `tool` 消息;删对话同时 `ContextBook.Forget`。
9. **界面说真话**:占用环 = **当前占用 / 窗口**(`AiUiText.ContextRatio(used, window)`),tooltip 写窗口来源(内置网关固定 258K / 自定义端点)与数据来源(上游 usage 真值 / 本地估算),占用 ≥ 80% 追加「接近上限」;设置页内置模式窗口行**只读**显示 264,192,自定义模式可编辑 + 新增「输出上限(token)」行。

## 二、文件清单

新增:

| 文件 | 说明 |
|---|---|
| `windos/src/TipCL/Core/Launcher/Ai/ContextWindow.cs` | 窗口真源(`BuiltinGatewayTokens/DefaultCustomTokens/MinTokens/MaxTokens/IsBuiltin/Resolve/Clamp`) |
| `windos/src/TipCL/Core/Launcher/Ai/ContextLedger.cs` | `ContextLedger`(账本)+ `ContextBook`(chatId→账本,LRU 64,落盘/恢复) |
| `windos/tests/TipCL.Tests/AiContextTests.cs` | 16 个用例(见 §四) |

修改:

| 文件 | 改了什么 |
|---|---|
| `Ai/Compact.cs` | 整体重写:窗口走 `ContextWindow`;`ShouldAutocompact` 去掉条数门槛、改 token + 「可摘要部分 ≥ 4096 且能省 ≥ 2000」;`CompactConversation` 标记复用 + token 尾部保留 + 切点对齐;新增 `CompactToBudget`(压完仍超就收窄切点重试,最多 3 次)、`KeepTailTokens`、`WindowOf`、`ReserveOf`、`Microcompact(…, ledger)`;`CheckRapidRefill` 按「压完是否跑够工具轮」复位连击;`ResetCompactState` |
| `Ai/Agent.cs` | `_trim_history` → `_trim_history_ex`(多回 `status`;旧标记的「留 24 条」改 token 倒推;`HISTORY_MIN_KEEP=4` 条数兜底删除;摘要失败/空摘要**整段回滚**不再静默丢);回合入口改用 `ContextBook.For(sessionId)` + `ledger.Configure`;压缩/微压缩/反应式压缩统一走 `ledger` 与本轮预算;`_summary_input` 改 token 预算(`_summaryBudget()`:且「输出上限 + 摘要输入 ≤ 窗口 × 0.8」);输出上限降级(流式 + 非流式两条路,同一轮只降一次);`_result` 往 `usage` 里补 `used_tokens / context_window / context_source / window_source`;删掉 `tokenState` 局部变量 |
| `Ai/Client.cs` | `DefaultMaxOutputTokens/Min/Max` + `RequestedMaxTokens`(512–32768)+ 降级阶梯(`IsMaxTokensRejected / DowngradeMaxTokens / OutputCapKey / ResetOutputCaps`);`Categorize` 新增 `context_overflow`(含 413) |
| `Ai/AIClientError.cs` | 未改(类别来自 `Client.Categorize`,自动获得 `context_overflow`) |
| `Ai/Store.cs` | `TrimHistory`(token 预算 300,000 + 2,000 条兜底 + 丢孤立 tool 头),两处字面量 200 → `TrimHistory`;`Save` 把账本刷进 chat 行 `ctx`;`Load` 恢复 `ctx`;`DeleteChat` 顺手 `ContextBook.Forget` |
| `Ai/AutoConfig.cs` / `Ai/MicroConfig.cs` | 新增 `keep_tail_tokens / keep_tail_min_messages`、`keep_tool_tokens / trigger_ratio`;旧字段标 `@deprecated` 并注明不参与判定 |
| `Ai/CompactState.cs` | 新增 `Reset()`(LEAD 明确要求;清失败连击与连击计数,**保留** `tool_turns_since_compact` 这个「距上次压缩」的时钟) |
| `Core/BackendApi.cs` | 只动 AI 默认值 4 行:`ai_context_window` 走 `ContextWindow.Clamp`(缺省 204,800),`ai_max_tokens` 走 `Client.RequestedMaxTokens`(读、写两条路径各 2 行) |
| `Pages/Ai/AiUiText.cs` | `ContextRatio(long used, long window)`(去掉 requests 参数) |
| `Pages/AiPage.cs` | `_contextWindow` 去掉硬编码 131,072(改 `ContextWindow.DefaultCustomTokens`,并由回合下发的真值刷新);`ShowUsage` 用 `used_tokens / context_window`,tooltip 重写,≥80% 追加「接近上限」 |
| `Pages/SettingsPage.cs` | 窗口行两种模式都显示(内置只读 264,192 + 说明,自定义可编辑、切回时还原用户值);新增 `_aiMaxTok` 行(只在自定义模式暴露,内置固定 8192);`ai_context_window` 只在内置之外写回;`ai_max_tokens` 夹 512–32768 |
| `tests/AiCompactTests.cs` | 1 条断言按新语义重写(见 §五) |
| `tests/AiReplay/AiReplayLoopTests.cs` | `Scenario07` 拆分重写(见 §五) |

## 三、逐条缺陷:复现 → 修复 → 用例转绿

| # | 缺陷 | 复现 | 修复 | 用例 |
|---|---|---|---|---|
| 1 | 窗口五处不一致、`_trim_history` 只读 `ai_context_window` | `Compact.AutoConfigFromSettings` 里 `Math.Max(8192, min(x,2000000))` 自带一份默认;`AiPage._contextWindow` 硬编码且**全文件无任何赋值** | 全部改走 `ContextWindow.Resolve`;`Compact.DefaultContextWindow/Min/Max` 指向新常量;`AiPage` 分母由回合真值刷新 | `BuiltinGatewayAlwaysForces258K`、`CustomWindowUsesUserValueAndClamps`、`TriggerLineIsWindowMinusOutputReserve` |
| 2 | `_compact_state_for` 满 16 个 `Clear()` | — | **AI5 已修**(`_COMPACT_TOUCH` + `COMPACT_STATES_MAX` + `ForgetCompactState` + `CompactStateSessions`),本轮**未重做**,只补了 `Reset()` 与它的用例 | 既有 `AiCompactStateLruTests`(4 例)、`RapidRefillCounterResetsAfterAHealthyGap` |
| 3 | 无 provider usage 时每轮整段估算累加 | — | **AI5 已修**(`EstimateNewMessages` + `usageEstBase`);本轮把它接到账本上(锚点跨轮保留,`Used` 不再整段重估) | `ProviderAnchorSurvivesTurnsAndRestart`(断言追加两条短消息只涨 < 500 token) |
| 4 | 三处压缩各用一套口径 | `microcompact` 用 `keep_recent_tool_results=5` 条、autocompact 用 `buffer_tokens=13000`、反应式不看阈值 | 统一 `ledger` + `AutoConfig`(`buffer_tokens = 输出上限 + 1024`,`keep_tail_tokens` 按窗口);`keep_recent_messages` 不再参与判定 | `AutocompactUsesTokensNotMessageCount`(6 条超长消息该压 / 60 条短消息不压)、`TailKeepFollowsTokenBudgetNotMessageCount` |
| 5 | 输出上限只有下限、无降级、界面不可见 | `Math.Max(512, x)` 无上限;`Client.MaxOutputTokens` 无降级记忆 | 512–32768 + 阶梯降级 + 两条路径共用 + 设置页可见 | `OutputCapDefaultsTo8192AndClamps`(含 512/32768 夹取、阶梯、换端点不受影响) |
| 6 | 占用环是「每轮平均输入 / 窗口」 | `ContextRatio(input, requests, window)` 除以请求数 | `ContextRatio(used, window)` + 真值来源 | `TurnResultCarriesCurrentOccupancy`(used/window/source 三个字段) |
| 7 | 设置页内置模式窗口不可见/可改、无输出上限 | `_aiCtx` 被整行折叠进 `_aiCustomRows` | 内置只读 + 自定义可编辑 + 输出上限行 | 编译期 + `OutputCapDefaultsTo8192AndClamps`;界面行为未跑实机(见 §七) |
| 8 | `Store` 单对话 200 条截断 | `Tail(list3, 200)` / `Tail(l, 200)` 两处 | token 预算 300,000 + 2,000 条兜底 | `StoreKeepsThreeHundredShortMessages`(300 条全留)、`StoreTrimsByTokenBudgetAndDropsOrphanToolHead` |

### §2.4.1 七条(AI5 未覆盖)

| 条 | 状态 | 证据 |
|---|---|---|
| 1 `rapid_refills` 只增不减 ⇒ 三次后永久熔断 | **修** | `Compact.CheckRapidRefill`:跑够 `tool_turn_threshold` 个工具轮就归零,只有「压完没几轮又满」才累加;`CompactState.Reset()` 在新回合调用(保留 `tool_turns_since_compact` 时钟,否则熔断永远触发不了)。用例 `RapidRefillCounterResetsAfterAHealthyGap`:熔断 → 跑够 10 个工具轮 → 连击归零 → 之后只累加到 2、不再熔断 |
| 2 摘要失败/空摘要静默丢历史 | **修** | `_trim_history_ex` 失败分支改成 `kept = 整段 uncovered`(一条不丢)+ `status`;调用方发 `compact_warn`(含可读文案)+ `Store.LogEvent("CompactFailed")`,不再只留尾部队 |
| 3 压完不做预算校验 | **修** | `Compact.CompactToBudget(…, postTarget)` 逐次收窄切点(最多 3 次);autocompact 之后仍超 `窗口 − 预留` 就按**压缩失败**计(`NoteCompactFailure`)并发 `compact_warn/post_over_budget`,不让下一轮立刻又触发 |
| 4 摘要输入按字符截 | **修** | `_summary_input(slice, tokenBudget)` + `_summaryBudget()`:`max(预留/2, 8192)` 且 `输出上限 + 摘要输入 ≤ 窗口 × 0.8`,超了从尾部保留最新内容 |
| 5 窗口默认值五处不一致 | **修(除下文一处)** | 全部指向 `ContextWindow`。**未修一处**:`Core/Launcher/Config.cs:119` 的配置种子仍是 `200000L`,该文件不在本包清单内(见 §八) |
| 6 `ModelCaps.contextWindow` 白解析 | **不做** | 用户 2026-11-28 裁决:本轮不参与窗口计算(继续只用于看图)。`ContextWindow.Resolve` 保持冻结签名 |
| 7 `ai_max_tokens` 无上限、界面不可见 | **修** | 夹 512–32768;设置页「输出上限(token)」行(自定义模式);内置固定 8192 + 自动降级 |

## 四、新增用例(AiContextTests.cs,16 个全绿)

窗口真源 2 · 账本锚点/落盘/溢出实测 1 · 触发线 1 · 无条数门槛 1 · 尾部按 token 2 组 1 · 摘要标记复用 1 · 切点不拆散 tool_calls 1 · 微压缩 1 · 熔断复位 1 · 输出上限与降级阶梯 1 · `Store` 三条 3 · `Store` 落 `ctx` 1 · 回合占用字段 1。

## 五、改过断言的既有用例(逐条说明,没删用例、没改松)

1. `AiCompactTests.LegacyMarkerEveryTurnIsReused`:`Assert.Equal(26, kept.Count)` → `Assert.Equal(62, kept.Count)`。
   **理由**:26 = 2 + 旧 `LEGACY_KEEP=24`(条数口径)。按任务书 §2.4.1/LEAD 指令「旧标记的条数口径要按 token 重写」,现在用「当前窗口 204,800 × 0.25 = 51,200 token」从标记前的尾部倒推;这 60 条短消息共约 420 token,全在预算内 ⇒ 全部保留,后面 2 条照接,共 62 条。**断言本意不变**:仍断言「旧标记被复用、没有再调一次摘要」(`calls == 0`、`summary.reused == true`)。
   （另一条 `OverBudgetSummarizesOnceThenReuses` 我一开始加了「keep 下限 4096」导致它红,后来意识到那等于推翻「按比例保留」的设计,已回退 —— 该用例**原样通过**,`kept == 4`、`kept2 == 6`、起点 `m8` 全部保持。)
2. `AiReplayLoopTests.Scenario07_上下文溢出_反应式压缩一次后继续` → 拆成两条:
   - `Scenario07_上下文溢出_压不动时给出明确失败文案`:空历史(只剩系统消息 + 本轮用户消息)溢出时**没有可摘要的部分**,旧断言「压一次然后继续」等于「假压一次再重发」。按 §2.4「压不动就带明确文案失败」改成断言抛出 `AIClientError` 且文案含「窗口可能设得比模型真实窗口大」。
   - `Scenario07b_上下文溢出_反应式压缩一次后继续`:**保留原意**——历史足够长(8 条超长消息,超过 `keep_tail_tokens`)时,溢出 → 反应式压缩**恰好一次** → 重发该轮成功;仍断言 `reactive_compact` 恰一条、`CompactBoundary` 恰一条且 `trigger=reactive`、`compact` status 的 `reason=reactive`、终态恰一条。请求数从「2」改成「2 条流式 + 1 条摘要」(摘要请求本来也记一次账)。

## 六、新增/废弃的词表 key(中文 → 英文)

**新增(界面)**
- `当前占用 {0} / 窗口 {1}({2})` → `Using {0} of a {1} window ({2})`
- `占用数据来源:{0}` → `Occupancy source: {0}`
- `内置网关固定 258K` → `builtin gateway, fixed at 258K`
- `自定义端点` → `custom endpoint`
- `上游 usage 真值` → `provider usage (exact)`
- `本地估算` → `local estimate`
- `接近上限` → `near the limit`
- `输出上限(token)` → `Max output tokens`
- `默认 8192,夹在 512–32768;接口不支持时会自动降到 4096 / 2048` → `Defaults to 8192, clamped to 512–32768; falls back to 4096 / 2048 if the endpoint rejects it`
- `内置网关固定 258K(264,192 tokens),不能改` → `Built-in gateway is fixed at 258K (264,192 tokens) and cannot be changed`
- `窗口设大了会在超限时报错或被自动压小;内置网关固定 258K(264,192 tokens),不能改` → `Too large a window will either error out or get auto-shrunk; the built-in gateway is fixed at 258K (264,192 tokens) and cannot be changed`

**废弃**
- `上下文窗口 {0},圆环为每轮平均占用的估算`(占用环不再显示「每轮平均」)
- `模型真实窗口未知时按 128k 保守压缩;实测后可改大`(替换为上一条新文案;128k 也不再是默认)

**不改词表、只走状态行的中文**(与既有风格一致,`_status` payload 用原文,不经过 `I18n.L`)
- `接口不支持这个输出上限,已降到 {n} 重试`
- `上下文仍超出窗口,窗口可能设得比模型真实窗口大,请到设置里调小`
- `压缩后上下文仍超出窗口:窗口可能设得比模型真实窗口大,请到设置里调小`
- `这次没能压缩历史(摘要失败|摘要为空),已按原样继续,上下文可能很快又满`

## 七、偏离任务书之处(及原因)

1. **`Ai/CompactState.cs` 不在本包文件清单里**,但 §2.4.1 第 1 条与 LEAD 消息都要求给 `CompactState` 一个 `Reset()`,故新增了这一个方法(19 行改动)。其余一字未动。
2. **`Ai/AIClientError.cs` 最终没改**:`Category` 是构造时用 `Client.Categorize` 算出来的,`context_overflow` 在 `Client.Categorize` 里加即可(`AIClientError.cs` 无 diff)。
3. **`_trim_history` 没有加 token 下限**:任务书说尾部保留 `max(窗口×0.25, 4096)`,我一开始照做,结果把「按比例保留」整个否掉(窗口 2,000 的用例直接不压了)。现在 `_trim_history` 按纯比例(至少 1 条),`4096` 下限只用在 `Compact.KeepTailTokens`(autocompact / 微压缩那条路径)—— 与 LEAD「`_trim_history` 的 token 比例设计是好的,别推翻;只换窗口来源 + 去条数」一致。
4. **`reset` 的语义**:任务书说「压缩成功后清零」连击计数。字面照做会让熔断永远触发不了(每次成功后立刻把正在计数的值清回 0)。实现成「**跑够了工具轮才清零**」(`CheckRapidRefill` 里的健康间隔判定),这才是「压完又满」的真正反面;`Reset()` 负责新回合清失败连击与连击计数。
5. **反应式压缩「每回合最多 2 次」**:AI5 现有的每轮上限(`flag6`)保留;回合级计数器 `reactiveCompacts` 只是叠加,**本轮没有改 AI5 的每轮语义**。
6. **`Compact.Microcompact` 多了一个可选参数 `ContextLedger`**:为了按「有效窗口」算触发线与保留预算。旧的三参调用仍能编译(默认 null → 走 `ContextWindow.DefaultCustomTokens`)。
7. **`ModelCaps` 未接**(见 §2.4.1 第 6 条,用户裁决)。

## 八、遗留风险 / 需要 LEAD 处理的事

1. **`windos/src/TipCL/Core/Launcher/Config.cs:119` 仍是 `pyDict["ai_context_window"] = 200000L;`**(配置种子)。它不在本包清单里,我没动。后果:自定义模式**首次运行**时 `ai_context_window` 已存在(200000),`ContextWindow.DefaultCustomTokens = 204800` 只在「键缺失」时生效 ⇒ 用户看到的默认值实际是 200,000。**要落地「缺省 204,800」,这一行需要改成 `ContextWindow.DefaultCustomTokens`(或 204800L)** —— 请 LEAD 裁决由谁改。
2. **界面行为没有实机验证**:按纪律不启动 `TipCL.exe`(没有 `--shot`/`--smoke`/`--ai-ui-selftest`/`--i18n-check`)。设置页的只读行、占用环 tooltip、`compact_warn` 状态行都只到「编译通过 + 单测覆盖数据通路」这一层,建议 LEAD 合并后统一跑一次 UI 自检。
3. **新增的 11 个界面词条还没进 `locales/*.json`**(词表归 LEAD)。en 语言下会回退成中文原文,不会崩,但会显示中文。
4. **测试全局状态**:`Client._OUTPUT_CAPS` 与 `ContextBook` 都是进程级静态量。我的用例都成对 `ResetOutputCaps()` / `ContextBook.Clear()`,但**别的包若新增 AI 用例**,要注意 `AiContextTests` 不并行(仓库本来就 `DisableTestParallelization`),不会互相污染。
5. **`Store.MAX_MESSAGES = 200` 保留但已不参与截断**;若还有别的代码读它做判断(本树内已无),语义会误导 —— 已标 `@deprecated`。
6. **反应式压缩压不动的场景**:现在会「重发一次 → 若再溢出则抛可读失败」。极端情况下多花一次请求;若 LEAD 更希望「压不动就立刻失败、不重发」,把 `_force_compact` 里 `summarized_message_count <= 0 → return false` 改回 `return true` 即可(单点)。