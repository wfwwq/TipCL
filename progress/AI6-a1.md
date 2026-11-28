# AI6-A1 报告(Linux 树:真实上下文管理)

工作区 `C:\tipcl-ai6\a1`(分支 `ai6/a1`),基线 `5f69096`(父 `0274141` = AI5 最终验收,再叠任务书)。
口径:**只在本分支提交,不合 main**。本轮未动 `Resources/locales/*.json`、`docs/**`、`windos/**`、`tests/**/Layout/**`、版本号。

---

## 1. 做了什么(按任务书条目)

| 任务书 | 落地 |
|---|---|
| §2.1 `ContextWindow` | 新增文件。内置 **264,192** 强制(用户设置一律忽略);自定义夹取 8,192–2,000,000、缺省 **204,800**;**只有这一处**写窗口默认值与夹取区间(`Compact.Default/Min/MaxContextWindow` 改成指向它的常量) |
| §2.2 `ContextLedger` + `ContextBook` | 新增文件。按 chatId 记账(provider usage 真值锚点 + 溢出实测窗口),`AiAgent` 不再 `new TokenState()`,改 `ContextBook.For(ChatId)`;账本落进 `ai_chats.json` 的 chat 行**新增可选键 `ctx`**(老存档没有照常读;已有键语义不动) |
| §2.3 触发与保留 | 触发 = 有效窗口 − reserve(`reserve = ai_max_tokens + 1024`);删掉「条数太少不压」门槛,改成「可摘要部分 ≥ min_summarizable_tokens 且压完能省 ≥ min_token_savings」;尾部改 **token 预算**(`keep_tail_tokens` + `keep_tail_min_messages`);`keep_recent_messages` 保留符号但不再参与判定;摘要标记复用(最后一条 `compact_*` 之前丢弃、正文当「已有摘要」并进输入,不产生摘要的摘要) |
| §2.4 微压缩 / 反应式压缩 | 微压缩配置改由 `Compact.MicroConfigFromSettings` 统一算:阈值 = min(窗口 × 0.6, 整段阈值 − 16000, 最少 4000),保留工具结果按 **token 预算** `max(4096, 窗口/20)`(至少留 1 条);反应式压缩加 `ObserveOverflow(used)`(实测更小窗口)、每轮 1 次 / 每回合 2 次、失败文案改成「窗口可能设得比模型真实窗口大,请到设置里调小」;`AIClientError.Category` 新增 `context_overflow`(不再归 `unknown`) |
| §2.5 输出上限 | `MaxOutputTokens` 补上限(512–32768,默认 8192);新增进程内降级阶梯 `8192→4096→2048`(键 = `baseUrl|model`),400/422 + `max_tokens|max_output_tokens|too large|must be less than|exceeds|最大` 文案(且**不是**上下文溢出)→ 发 status 并**同轮重发一次**;`Body()` 统一走有效上限,所以流式与非流式一定一致 |
| §2.6 `Store` | `MaxMessages = 200` 改成 token 预算(`MaxHistoryTokens = 300000` + `HardMaxMessages = 2000`);旧符号保留 |
| §2.7 界面说真话 | 占用环 = **当前占用 / 窗口**(`ContextBook.For(chatId).Ratio`),tooltip 写明窗口来源(内置固定 258K / 自定义)与数据来源(provider 真值 / 本地估算),≥ 80% 带 ⚠;设置页:内置模式窗口**只读显示 264,192**,自定义模式可编辑 + 新增「输出上限(token)」(只在自定义模式暴露) |
| §2.4.1 缺陷清单 | 逐条见第 3 节 |

## 2. 文件清单(逐个)

新增:
- `src/TipCL.Core/Launcher/Ai/ContextWindow.cs`
- `src/TipCL.Core/Launcher/Ai/ContextLedger.cs`(含 `ContextBook`)
- `tests/TipCL.Tests/Core/AiContextTests.cs`(新增 21 个用例:5 个测试类)
- `progress/AI6-a1.md`(本文件)

修改:
- `src/TipCL.Core/Launcher/Ai/Compact.cs`(token 预算判定/切点/摘要复用/预算校验/熔断重置)
- `src/TipCL.Core/Launcher/Ai/CompactTypes.cs`(`keep_tail_tokens`、`keep_tail_min_messages`、`min_summarizable_tokens`、`min_token_savings`、`MicroConfig.keep_tool_tokens`、`CompactionResult.prior_summary`)
- `src/TipCL.Core/Launcher/Ai/AiAgent.cs`(账本接线、`CompactInto` 回滚 + 预算提示、反应式压缩上限与溢出实测、摘要输入按 token、输出降级接线)
- `src/TipCL.Core/Launcher/Ai/Client.cs`(`context_overflow` / `output_limit` 分类、上限夹取、降级阶梯、`Body` 用有效上限)
- `src/TipCL.Core/Launcher/Ai/Store.cs`(token 预算保留、`ctx` 读写、删对话忘账本)
- `src/TipCL.Core/Launcher/Ai/AiUiText.cs`(新增 `ContextRatio(used, window)`)
- `src/TipCL.Core/Launcher/Config.cs`(`ai_context_window` 种子 200000 → **204800**;`ai_max_rounds=20` AI5 已有)
- `src/TipCL.App/Pages/Ai/AiPage.cs`(`RefreshUsage` 改当前占用 / 窗口 + tooltip)
- `src/TipCL.App/Pages/Settings/SettingsPage.cs`、`SettingsPage.SaveLoad.cs`(内置只读窗口、输出上限行、`_aiCtxCustom` 保留用户值、存 `ai_max_tokens`)
- `tests/TipCL.Tests/Core/AiServicesTests.cs`(4 处断言按新口径改对,见第 4 节)
- `tests/TipCL.Tests/Core/AiAgentLoopTests.cs`(溢出场景两条:历史按 token 撑够、失败文案改新句)

## 3. 复现 → 修复 → 用例转绿(缺陷逐条)

1. **`rapid_refills` 只增不减(三次后永久失效)**
   复现:AI5 的 `Compact.CheckRapidRefill` 只在「间隔太短」时 `++`,**没有任何重置路径**;`CompactTests` 里那句注释「rapid_refills 计数照参考版不清,它记的是历史」正是这个行为。
   修复:`CheckRapidRefill` 在不连续(隔够工具轮)时清零;`NoteCompactSuccess(state, freedHeadroom: true)` 在压出余量时清零;新增 `Compact.Reset(state)` 并在 `RunAsync` 开头(新回合)调用。
   转绿:`CompactBudgetTests.RapidRefillCounterResetsSoCompactionNeverLocksUpForever`(连续 → 熔断;不连续 20 次 → 永不熔断;`Reset` 清表),以及既有 `RapidRefillThrowsAfterTooManyQuickCompactions` 仍绿。
2. **压完不做预算校验**
   复现:AI5 算了 `post_token_count` 却从不比较窗口 ⇒ 压完仍超阈值 → 下一轮立刻又触发(叠上第 1 条就是死循环)。
   修复:`CompactConversation` 压完若 `post ≥ 触发线` 且尾部还有可收窄余量,收窄一半**再压一次**(最多两次摘要调用);仍压不下来就由 `AiAgent` 发一条「窗口可能设得比模型真实窗口大,请到设置里调小」。
   转绿:`CompactBudgetTests.CompactionNarrowsTheCutWhenStillAboveTheTriggerLine`(断言摘要调用 2 次、第二次范围更大、尾部收窄)。
3. **摘要失败 / 空摘要静默丢历史**
   核实:AI5 的 Linux 实现是「成功后才 `messages.Clear()`」,所以**异常路径本来就没有丢**(与 Windows 的缺口不同);但成功路径上「压完仍逼近窗口」没有提示、`RapidRefillBlocked` 之外也没有用户可读文案。
   修复:`AiAgent.CompactInto` / `ReactiveCompact` 显式快照 + 失败回滚 + 发 `status`「压缩失败,已保留完整历史:…」;空摘要由 `CompactConversation` 抛 `ValueError` 原地兜住。
   转绿:`AiAgentContextTests.EmptySummaryRollsBackAndKeepsTheWholeHistory`(历史一条不丢 + 明确失败文案)、`AutoCompactionFailureRollsBackAndTellsTheUser`(自动压缩路径,`status` 含「压缩失败」)。
4. **摘要输入按字符截断**
   修复:`AiAgent.SummaryInput(prior, slice, tokenBudget)` 改成**按 token 从尾部装**,预算 = max(reserve/2, 8192) 且「输出上限 + 摘要输入 ≤ 有效窗口 80%」;工具调用附名字、单条超长按 8000 字符兜一层。
   转绿:`CompactBudgetTests.SecondCompactionReusesThePriorSummaryInsteadOfSummarizingItAgain`(断言第二次的摘要输入不含 `[历史摘要]` 标记、不含上一轮摘要原文,`prior_summary` 恰好是上一条正文)。
5. **窗口默认值多处不一致**
   修复:配置种子 / 读路径兜底 / `AutoConfig` 初值 / 设置页初值 / 占用环分母**全部**走 `ContextWindow`(`Config.ai_context_window` 种子 = 204800)。
   转绿:`ContextWindowTests.BuiltinGatewayIsAlways258K_AndIgnoresUserSetting`、`CustomProviderUsesUserValue_ClampedToRange`、`ThresholdIsWindowMinusMaxOutputMinusMargin`。
6. **`ai_max_tokens` 无上限、界面不可见**
   修复:夹 512–32768;设置页新增「输出上限(token)」(仅自定义模式暴露);内置模式固定 8192 + 自动降级。
   转绿:`ContextWindowTests.MaxOutputTokensIsClampedTo512_32768`。
7. **`ModelCaps.contextWindow` 白解析** —— 按用户最终裁决**本轮不接**(继续只用于「能不能看图」),报告第 6 节记「仍存在但本轮不修」。

## 4. 验收数字

| 项 | 基线(LEAD 实测) | 本包实测 |
|---|---|---|
| `dotnet build src/TipCL.App -c Release` | 0 错误 / 1 警告 | **0 错误 / 1 警告**(`Layout/LayoutEditor.cs:196` CS0649,唯一一条) |
| `dotnet test` App 批 | 494 过 / 5 跳 / 499 | **494 过 / 5 跳 / 499** |
| `dotnet test` Core 批 | 1230 过 / 6 跳 / 1236 | **1250 过 / 6 跳 / 1256**(+20 = 本包新增用例) |
| i18n 未接线计数(`tools/i18n-audit.py`) | 3211 | **3210**(≤ 基线) |

**改过断言的既有用例(逐条,都是「按新口径改对」不是改松)**:
- `CompactTests.AutoConfigClampsContextWindow`:改成「内置强制 264,192 / 自定义夹取 / 触发线 = 窗口 − (max_tokens+1024)」。
- `CompactTests.ShouldAutocompactReportsReasonPerCondition`:删掉的条数门槛换成 `too_little_to_summarize`,新增 `below_min_savings` 分支(窗口放大到内置口径,否则门槛会被按窗口夹小)。
- `CompactTests.CompactConversationKeepsSystemAndRecentMessages` / `RefusesEmptySummaryAndShortConversations` / `CompactBoundaryNeverSplitsToolResultsFromTheirCalls`:尾部保留改成显式 `keep_tail_tokens` 后断言(marker 在下标 1、`kept_message_count` 与 token 预算一致、切点不落在 tool 上)。
- `AiAgentLoopTests.ContextOverflow_TriggersOneReactiveCompactAndRetriesTheRound` / `_TwiceInOneRound_DoesNotLoopForever`:历史按 `historyPadChars: 3500` 撑过 token 尾部预算(否则「历史比尾巴还短」根本没东西可压),失败文案断言改成任务书要求的「窗口可能设得比模型真实窗口大」;`RunAsync` 加了一个可选 `int historyPadChars` 参数。
- 其余既有用例(`AiSelfTest` 109 项、`AiRetryTests`、`AiSchedulerTests`、`Ai5T` 全部场景)未改一个字且全绿。

## 5. 偏离任务书的地方与原因

1. **`Compact.ShouldAutocompact` 新增重载 `ShouldAutocompactLedger(messages, cfg, state, ledger, force = false)`**。冻结签名里的 `ShouldAutocompact(..., TokenState?)` 保留并继续工作(账本给 `View()` 只读视图)。加新名字而不是新签名,是因为 4 参重载会让既有 `ShouldAutocompact(msgs, cfg, state, null)` 调用变成二义(编译不过)。
2. **`AiUiText.ContextRatio(used, window)` 是新增重载,3 参数旧版保留**。旧版被 `AiChatOpsTests` / `AiToolsTests` 引用(不在我这包的文件清单里),删掉会编译不过;两者口径差别写进了注释。
3. **两处「按窗口成比例」的护栏**(`Compact.BudgetCap`,以及尾部预算不超过当前历史的一半):
   - 可摘要门槛 / 省够门槛 = min(原值, 窗口/32, 下限 200)。窗口 ≥ 65536 / 64000 时结果就是冻结值 4096 / 2000,**口径不变**;只有自建小窗口(比如 8192)才收紧,否则那两条固定门槛永远达不到、压缩永远不触发。
   - 尾部预算 `keep_tail_tokens` 在窗口很小时不超过窗口的一半(否则 4096 的兜底 > 半个窗口,同样一条都压不了)。
   这两条都是为了「小窗口真的能压缩」,不改大窗口下的行为。
4. **摘要标记的既有摘要合并方式**:冻结说「正文并进本次摘要输入」。实现是 `CompactConversation(..., Func<string prior, List<object> slice, string> summarize, bool force)` 把既有摘要正文**作为回调的第一个参数**交出去(标记本身从待摘要消息里剔除),由 `AiAgent.SummaryInput` 用「【已有摘要(更早的对话)】」段落拼进去。旧的 3 参数回调重载保留(测试与旧引用不受影响)。
5. **输出降级的重发只在流式这一路**:非流式兜底(`FallbackOnceAsync`)走的是同一个 `Body()`,所以**值**一定一致;但兜底请求自身若再被 400 拒,不会在兜底内部再降一档(避免一轮里出现两次重发)。
6. **`Config.ai_context_window` 种子值按用户裁决改成 204800**(原 200000),属任务书 §2.0 明确的行为变化。

## 6. AI5 已修(我没动)/ 我修的 / 仍存在但本轮不修

**AI5 已修,我核实后没动**:微压缩接线(主循环每轮调 `Compact.Microcompact`)、反应式压缩的「溢出 → 压一次 → 重发」骨架、非流式兜底(用本轮流式那份工具表)、`finish_reason=length` 续写(最多 2 次)、`MaxRounds` 读 `ai_max_rounds`(Config 里种子 20)、轮数/取消/失败的**恰好一条**终态事件、失败只报一次、备用模型粘性降级。核实方式:读代码 + 跑 `AiAgentLoopTests` 全 26 条 / `Ai5T` 全部场景,未改动其断言。

**我修的**:第 3 节 1–7 条 + §2.1/2.2/2.3/2.5/2.6/2.7 的落地。

**仍存在但本轮不修(写明)**:
1. `ModelCaps.contextWindow` 仍只用于「能不能看图」,不参与窗口计算(用户裁决)。
2. `Compact.AlignKeepBoundary` 只保证切点不落在 `tool` 消息上;若历史里出现「assistant 没带 tool_calls、但后面紧跟 tool」这种上游非法序列,压缩不管它(与改动前一致)。
3. `Microcompact` 的「闲置 ≥ 30 分钟」这条触发路径在主循环里恒为 `idleSeconds: 0`(AI5 的接法,本轮沿用;要按空闲压缩需要页面侧传真实空闲时长)。
4. 设置页「上下文窗口」的**只读态**是一行静态提示(内置固定 258K),没有做「输入框禁用 + 灰化」以外的视觉强化。
5. 我用 `progress/I18N-BASELINE.md` 之外的 `i18n:ignore` 标记把新增的 5 条「给模型看的提示词/匹配串」排除出统计(它们都不是用户可见文案);未新增任何词表 key。

## 7. 新增或废弃的词表 key(中文 → 英文)

**新增 key:无。** 界面文案一律走 `I18nCore.Tr("中文原文")`,新句子的建议英文列在下面,**请 LEAD 决定是否入词表**(不入表时英文界面显示中文原文,与现状一致):

| 中文原文 | 建议英文 |
|---|---|
| 内置网关固定 258K(264,192 tokens),不能改 | Built-in gateway is fixed at 258K (264,192 tokens); not editable |
| 内置网关固定 258K | Fixed 258K (built-in gateway) |
| 自定义提供商设置 | Set by your provider |
| 输出上限(token) | Max output tokens |
| 默认 8192;接口不支持时会自动降到 4096 / 2048 重试 | Default 8192; falls back to 4096 / 2048 automatically if the endpoint rejects it |
| 内置网关固定 258K(264,192 tokens);自定义模式可编辑,设大了会在超限时报错或被自动压小 | Built-in gateway is fixed at 258K (264,192 tokens); editable in custom mode. Set it too high and requests will fail or be compacted down |
| 当前占用 {used} / 窗口 {window}({source}) | Current {used} / window {window} ({source}) |
| 数据来源:provider 真值 | Source: provider-reported |
| 数据来源:本地估算 | Source: local estimate |
| 本会话累计:输入 {input} / 输出 {output} tokens | This session: {input} in / {output} out tokens |
| 压缩失败,已保留完整历史:{reason} | Compaction failed; the full history was kept: {reason} |
| 压缩后仍接近窗口上限,窗口可能设得比模型真实窗口大,请到设置里调小 | Still near the window limit after compaction — the window may be larger than the model's real one; lower it in Settings |
| 上下文仍超出窗口,窗口可能设得比模型真实窗口大,请到设置里调小(或开新对话) | Still over the window — the window may be larger than the model's real one; lower it in Settings (or start a new chat) |
| 接口不支持这么高的输出上限,已降到 {n} 重试 | The endpoint rejected this output limit; retrying at {n} |

**废弃 key:无。**

## 8. 遗留风险 / 需要 LEAD 处理的事

1. **`Config.ai_context_window` 种子 200000 → 204800**:老 `config.json` 里存过 200000 的用户不受影响(值在文件里),但**新装**用户的缺省窗口变了(任务书 §2.0 裁决)。
2. **触发线变成 token 预算后,「历史比尾部预算还短」时压缩不动作**(例如默认 204800 窗口 + 只有几千 token 的历史)。这是冻结口径的必然结果,反应式压缩在这种情况下会「压了个空」后直接重发;`Ai5T` 场景 07 正是靠这个行为转绿的。若 LEAD 希望「溢出时至少摘要掉一条」,那会多花一次摘要请求,需要用户拍板。
3. **摘要请求的成本**:预算校验可能让一次压缩发**两次**摘要请求(收窄一次),这是 §2.4.1 第 3 条要求换来的;若额度敏感,可把第二档关掉(一处判断)。
4. **`Compact.BudgetCap` 与「尾部不超过历史一半」两处护栏是我加的**(任务书没写),理由与影响写在 §5.3;若 A2(Windows)没有对等实现,两棵树的压缩触发点在**小窗口**下会不一致 —— 建议 LEAD 在合并说明里点明这一条。
5. `progress/I18N-BASELINE.md` 我在核查时被 `python tools/i18n-audit.py --baseline` 覆盖过一次,已 `git checkout` 还原(当前 `git status` 无该文件改动);后续谁再跑这条命令要小心。
6. 本包**没有**跑任何实机/自检 CLI(`--ai-selftest` 是 `dotnet test` 里的进程内自检,109 项全绿);界面部分(占用环 tooltip、设置页只读态)只做了编译级与逻辑级验证,未做界面截图验证。
