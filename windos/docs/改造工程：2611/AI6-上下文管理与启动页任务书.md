# AI6 任务书:真实上下文管理 + 启动页整页可自定义(Windows / Linux 两棵树)

> 用户口令(2026-11-28):「给内置 AI Agent 加上真实的上下文管理,不再使用现在按消息条数统计;输出长度改成大部分模型都通用的;
> 用户自定义的提供商模型可以自己设定上下文长度,但内置 AI 网关只允许用 258K,然后进行自动压缩,顺便把自动压缩这边的缺陷改好;
> 自定义布局 v3 的启动页现在是「一部分区域」能自定义放卡片,把这块改成整页都能放自己的卡片。」
>
> 已拍板(2026-11-28,用户答):1 两棵树都改;2 内置网关上限取 **258 × 1024 = 264,192**;3 输出上限 **保持 8192,端点不支持时自动降级**;
> 4 启动页 **组件区继续可自定义 + 主区域也纳入自定义**(整页自由);5 改动只落在 worktree 分支 `ai6/ctx-launch`,**不 push**。
>
> 路径口径:`windos/...` = Windows 树(WPF / net48),仓库根 `src/`、`tests/` = Linux 树(Avalonia / net8)。
> 行号取自 `b4cd7a2`;改动后行号会变,**以符号名为准**。

---

## 0. 执行方式

- **基线(2026-11-28 用户拍板):基于 `ai5/agent-fixes`(`0274141`),不是 main。** AI5 比 main 多 89 个提交、131 个文件,已改写两棵树的
  `AiAgent.cs` / `Agent.cs` / `Client.cs` / `AiPage.cs` / `BackendApi.cs` 等;`main` 是它的直接祖先(可 fast-forward)。
  ⇒ 任务书 §2.4 / §2.5 里与 AI5 重合的缺陷(微压缩接线、反应式压缩、非流式兜底、`length` 续写、轮数读配置、终态事件收敛)**先在 AI5 基线上核实,已修的不重做**。
- 工作区:`C:\tipcl-ai6\ctx`(分支 `ai6/ctx-launch` = `ai5/agent-fixes` + 本任务书)。**主工作区 `D:\项目\TipCL\TipCL` 一个字节都不动。**
  - 为什么在 C 盘:中文路径下 `dotnet test` 的 testhost 会 `Failed to resolve full path of the current executable`(实测),所以测试必须在 ASCII 路径的 worktree 里跑。
- 每个包一个子代理、**独占文件**、**各自独立 worktree + 分支**(§4)。清单外的文件一律不改;非改不可就写进报告交主 agent 裁决。
- **共享文件归主 agent**:`*/Resources/locales/*.json` 词表、`docs/**`、`*/progress/**`。各包只在报告末尾列「新增/废弃 key」。
- **不跑实机**:用户不在场时不启动 `TipCL.exe` / `TipCL.App`(含 `--shot`、`--smoke`、`--ai-selftest`、`--i18n-check`、`--design-sheet`),不做界面自动化。允许 `dotnet build` 与 `dotnet test`。
- 每个包收尾必须自证:Release 构建 0 错误、不新增警告;`dotnet test` 不低于基线(§7);写明「复现 → 修复 → 用例转绿」三步证据。

---

## 1. 目标

### A · 真实上下文管理(两棵树语义一致)

现状:上下文占用靠**字符启发式估算**(CJK 1 / 其余 0.25 + 每条 4)且**每个 AiAgent 实例各持一份 `TokenState`** —— 实例每轮新建 ⇒ provider 回传的真值锚点每轮丢失;
压缩触发用固定 `buffer_tokens = 13000`;**保留尾部按消息条数**(`keep_recent_messages = 6`);`Store` 单对话**按 200 条消息**截断;
界面占用环显示的是「本会话每轮平均输入 / 窗口」(`AiUiText.ContextRatio(input, requests, window)`),**不是当前占用**。

目标:
1. **一套真源**:`ContextWindow.Resolve(settings)` 决定窗口;`ContextLedger` 按 chat 记账,跨轮跨重启保留,provider usage 为真值锚点;
2. **预算驱动**:压缩触发 = `占用 ≥ 窗口 - 预留`,预留 = `ai_max_tokens + 1024`;保留尾部按 **token 预算**而不是条数;
3. **窗口口径**:内置网关 **强制 264,192**(用户设置一律忽略);自定义提供商 **用户可设**(`ai_context_window`,夹在 8,192–2,000,000,缺省 131,072);
4. **输出上限**:默认 8192,端点拒绝时自动降级到 4096(进程内记住),失败文案里说清降级动作;
5. **自动压缩缺陷修复**(§2.3–§2.5):微压缩没接线、溢出没有反应式压缩、摘要标记被反复重压、切点/摘要输入未按预算、熔断语义;
6. **界面说真话**:占用环 = 当前占用 / 窗口,tooltip 写明「内置网关固定/自定义」与「真值/估算」。

### B · 启动页整页可自定义(两棵树现状不同,目标一致)

现状:两棵树的启动页都只有**一块区域**能自定义 —— Windows 是右侧「组件区」(4 列网格、2×1 / 2×2 / 4×2 三档、最多 4 行、放不下就提示、
`UiPrefs.LaunchZone` 存档),Linux 是英雄区下方的内容区 `BlockHost`;**主区域(英雄区)被锁死**:编辑态压暗 45% + 「🔒 主区域固定,不能拖动或隐藏」。

目标:**整页都能放自己的卡片** —— 组件区(Windows)/内容区(Linux)**保持并强化可自定义**,同时**主区域不再锁死**(可拖动 / 改尺寸 / 隐藏 / 往里面放卡片),
去掉「主区域固定」提示与压暗,编辑态外观与其它块一致。

---

## 2. 设计的冻结项(各包必须按此对齐,不许各自发挥)

### 2.0 最终裁决快照(2026-11-28 夜,用户拍板;与下面冲突时以本表为准)

| # | 事项 | 裁决 |
|---|---|---|
| 1 | 基线 | **`ai5/agent-fixes`**(不是 main) |
| 2 | 内置网关窗口 | **258 × 1024 = 264,192**,忽略用户设置 |
| 3 | 自定义提供商未填窗口 | **204,800**(200 × 1024) |
| 4 | 输出上限 | 默认 8192,端点拒绝时自动降级 4096;设置项**只在自定义模式暴露** |
| 5 | 启动页 | 组件区保持可自定义 + **主区域纳入自定义**(整页可放卡片);默认观感**等同现状优先**;Windows 新闻条 / 底部 AI 条**保持固定层** |
| 6 | 体积 | 如实记录即可,**不要求压回红线**(基线已超 39,600 B) |
| 7 | 交付 | 只留在 `ai6/ctx-launch` 分支,**不合 main** |

### 2.1 `ContextWindow`(两棵树同名同语义,新增文件)

```csharp
public static class ContextWindow
{
    public const long BuiltinGatewayTokens = 258 * 1024; // 264,192 —— 内置网关唯一允许的窗口
    public const long DefaultCustomTokens  = 204800;     // 200k(200 × 1024):自定义提供商未填时的默认(2026-11-28 用户拍板)
    public const long MinTokens            = 8192;
    public const long MaxTokens            = 2000000;

    public static bool IsBuiltin(PyDict settings);  // Client.Mode(settings) != "custom"
    public static long Resolve(PyDict settings);    // builtin → BuiltinGatewayTokens;custom → Clamp(ai_context_window)
    public static long Clamp(long v);
}
```
- Linux:`src/TipCL.Core/Launcher/Ai/ContextWindow.cs`;Windows:`windos/src/TipCL/Core/Launcher/Ai/ContextWindow.cs`。
- `Compact.AutoConfigFromSettings` 与设置页、占用环**一律**走它,不许再各写一份默认值 / 夹取区间。
- `Compact.DefaultContextWindow / MinContextWindow / MaxContextWindow` 保留符号(旧测试引用),值改为指向 `ContextWindow` 的常量。

### 2.2 `ContextLedger` + `ContextBook`(每会话一行账,新增文件)

```csharp
public sealed class ContextLedger
{
    public long window;         // 解析出的窗口
    public long reserve;        // = ai_max_tokens + ReserveMargin(1024)
    public long anchor_tokens;  // provider 回传的 prompt_tokens(真值)
    public long anchor_index;   // 真值对应「已发送消息条数」
    public long learned_window; // 溢出实测出的更小窗口(0 = 未知);有效窗口 = min(window, learned_window ?: ∞)
    public string source;       // "provider_usage" | "estimate"
    public long updated;        // unix 秒

    public long EffectiveWindow { get; }
    public long Used(List<object> messages);      // 有锚点:anchor_tokens + 锚点之后新增消息的估算;无锚点:整体估算
    public long Remaining(List<object> messages);
    public double Ratio(List<object> messages);
    public void Observe(PyDict usage, long messageCount);  // 校准锚点(键名 OpenAI/Anthropic 都认,含 cached_tokens)
    public void ObserveOverflow(long usedAtFailure);       // learned_window = max(8192, used*9/10)
}

public static class ContextBook   // chatId → ContextLedger(内存),并落进 ai_chats.json 的 chat 行
{
    public static ContextLedger For(string chatId);
    public static void Load(string chatId, PyDict? saved);   // 存档恢复(键可缺省)
    public static PyDict Save(string chatId);                // 交给 Store 写盘
    public static void Forget(string chatId);
}
```
- 持久化:`ai_chats.json` 的 chat 行新增可选键 `ctx`(`Store` 读写,缺省 = 无账本,老存档照常)。**不许改已有键的语义。**
- `AiAgent` 不再自己 `new TokenState()`,改用 `ContextBook.For(ChatId)` —— 这是「跨轮真值不丢」的关键改动。
- Windows 侧沿用 `Tokens.UpdateFromUsage` 的既有校准逻辑,搬进 ledger;`TokenState` 保留(内部字段)避免大面积改签名。

### 2.3 压缩触发与保留(**只用 token,不用条数**)

| 项 | 现在 | 改成 |
|---|---|---|
| 触发 | `used ≥ window - 13000`(固定预留) | `used ≥ EffectiveWindow - reserve`,reserve = `ai_max_tokens + 1024` |
| 「消息太少不压」 | 非 system 条数 `< keep_recent_messages + 2` | **删掉条数门槛**;改成:可摘要部分估算 token ≥ `MinSummarizableTokens`(4096)且摘要后确实能省下 `min_token_savings`(2000) |
| 尾部保留 | `keep_recent_messages = 6` 条 | `keep_tail_tokens = max(EffectiveWindow × 0.25, 4096)`,并至少留 `keep_tail_min_messages = 4` 条;切点仍要 `AlignKeepBoundary` 不拆散 `assistant.tool_calls` 与它的 `tool` 结果 |
| 摘要标记 | 每次压缩都把上一条 `[历史摘要]` 当普通消息**再摘要一遍** | 找到最后一条 `compact_*` 标记:它之前的消息直接丢弃,它的正文作为「已有摘要」**并进**本次摘要输入,不产生摘要的摘要 |
| 摘要请求自身 | 输入按**字符**截到 24000 | 按 token 预算截(`max(reserve/2, 8192)`),仍从尾部保留最新内容 |

`AutoConfig` 字段:`keep_recent_messages` **保留符号但不再参与判定**(旧测试/旧引用仍能编译),新增 `keep_tail_tokens`、`keep_tail_min_messages`。

### 2.4 微压缩(microcompact)接进主循环 + 反应式压缩

> **AI5 基线上先核实**:AI5 这一轮已做「微压缩接线 / 反应式压缩 / 非流式兜底 / `length` 续写 / 轮数读 `ai_max_rounds`」。
> 已实现的**不重做**,但要按下面口径核对行为(尤其「每轮最多 1 次 / 每回合最多 2 次」「降级后的窗口下调」);
> 另有几条 AI5 没做的缺陷,见 §2.4.1。

- **微压缩**:每轮工具结果回填之后调一次 `Compact.Microcompact`;触发条件 `used ≥ EffectiveWindow × 0.6` 或闲置 ≥ 30 分钟;
  保留最近工具结果的 token 预算 `keep_tool_tokens = max(4096, EffectiveWindow/20)`(**至少保留最近 1 条**),省下 ≥ 2000 tokens 才动手;
  动手就发 `compact` 事件(文案含清了几条、省了多少)并 `Store.LogEvent(chatId, "Microcompact", …)`。
  **不许把 `read_artifact` 依赖的落盘信息一起裁掉**(占位串已经写了「需要时重新调用」,保持)。
- **反应式压缩**:`AIClientError.Category` 新增 `context_overflow`(`Client.IsContextOverflow` 已有但零调用者);
  本轮失败原因是 `context_overflow` 且本轮**还没**反应式压过 → `ObserveOverflow(used)` → 强制压缩一次(忽略阈值,压不动就带明确文案失败)→ 重发该轮。
  每轮最多 1 次、每回合最多 2 次。仍然溢出 → 失败文案要能读懂:「上下文仍超出窗口,窗口可能设得比模型真实窗口大,请到设置里调小」。

### 2.4.1 自动压缩的缺陷清单(AI5 未覆盖的部分,本轮必须修)

> 来源:对 `main` 的逐行勘测(`Ai/Agent.cs` 1770 行、`Ai/Compact.cs`、`windos/src/TipCL/Pages/AiPage.cs` 等)。
> **在 AI5 基线上先核实**;已修的在报告里标「AI5 已修」,仍存在的按下列口径修。

1. **`rapid_refills` 只增不减、无重置入口**(Windows `Ai/Compact.cs:157-167`,`CompactState` 无重置字段):
   同一会话累计 3 次「压完又满」后,**此后每次触发压缩都直接失败**(`RapidRefillBlocked`),直到进程重启或压缩状态被整表清空。**最严重的一条。**
   修法:压缩成功后清零;并把「压完仍超窗口」与「间隔太短」区分开(前者按压缩失败计,后者计 rapid_refill);给 `CompactState` 一个 `Reset()` 并在新回合 / 用户新消息时按口径调用。
2. **摘要失败 / 空摘要静默丢历史**(Windows `Agent.cs:229-247`:异常或空摘要时只留尾部 `keepN` 条、界面不提示):失败必须回滚到压缩前的历史并提示用户,不许静默丢。
3. **压完不做预算校验**(Windows `Compact.cs:239` 算了 `post_token_count` 却从不与窗口比较):压完仍超阈值就继续收窄切点(或按失败处理),不许让下一轮立刻又触发。
4. **摘要请求输入按字符截断**(Windows `_summary_input` 60000 字符 / 单条 4000;Linux 24000 字符):改成按 token 预算,且 `max_tokens + 摘要输入` 不得超过窗口的 80%。
5. **`ModelCaps.contextWindow` 白解析**:解析了但从不用于窗口(只用于「能不能看图」)。**2026-11-28 用户拍板:自定义提供商未填窗口时默认 204,800;`ModelCaps.contextWindow` 本轮不参与窗口计算**(保持只用于看图),在报告里写明。
6. **窗口默认值多处不一致**:配置种子 / 读路径兜底 / `AutoConfig` 兜底 / 设置页初值 / 占用环分母,五处口径统一到 `ContextWindow`。
7. **`ai_max_tokens` 只有下限、无上限、界面不可见**:见 §2.5(界面可见 + 夹 512–32768)。

### 2.5 输出上限:8192 默认 + 失败自动降级

- `Client.MaxOutputTokens(settings)`:默认 **8192**,夹在 512–32768。
- 新增降级阶梯 `8192 → 4096 → 2048`:HTTP 400/422 且错误文案匹配 `max_tokens|max_output_tokens|too large|must be less than|exceeds|最大`(且**不是**上下文溢出)
  → 进程内记住 `(baseUrl, model) → 下一档`,发一条 status「接口不支持 8192 的上限,已降到 4096 重试」,**同一轮重发一次**;之后所有请求(流式与非流式)都用降级后的值。
- 设置页(自定义模式)新增「输出上限(token)」输入框,默认 8192。**2026-11-28 用户拍板:只在自定义模式暴露**;内置网关不给改,固定 8192 + 失败自动降级。

### 2.6 `Store` 保留口径

- `MaxMessages = 200`(条)改为 **token 预算**:单对话保留尾部直到估算 token 超 `MaxHistoryTokens = 300000`,并保留 `HardMaxMessages = 2000` 条兜底。
- 读旧存档行为不变(不再按 200 条砍),`MaxChats = 40` 不动。

### 2.7 界面说真话

- `AiUiText.ContextRatio(long used, long window)`(**去掉 requests 参数**);占用环 = `ContextBook.For(chatId).Ratio(messages)`;
  tooltip 写「当前占用 X / 窗口 Y(内置网关固定 258K / 自定义)」+ 数据来源(provider 真值 / 本地估算);占用 ≥ 80% 时标签走警示色(有现成令牌就用,没有就只改文案)。
- 设置页「AI 助手」卡片:内置模式把「上下文窗口(token)」显示为**只读**:「内置网关固定 258K(264,192 tokens),不能改」;
  自定义模式可编辑 + 新增「输出上限(token)」。**文案要说清「窗口设大了会在超限时报错/被自动压小」**。

### 2.8 启动页(两棵树各自落地,语义一致)

1. **主区域不再锁死**:去掉编辑态「🔒 主区域固定,不能拖动或隐藏」提示与 45% 压暗;主区域变成可拖动 / 改尺寸 / 隐藏的一块,卡片能放进它所在的区域。
2. **组件区(Windows)/内容区(Linux)保持可自定义**并放开硬容量:不再「放满了给提示就完事」——允许按需增行 / 滚动 / 更大尺寸档,真的放不下才提示。
3. **数据兼容**:`UiPrefs.LaunchZone`(Windows)与启动页的布局文档(Linux)**只许加可选字段**;旧存档读进来必须正常渲染、块不丢、顺序不乱;未知字段原样写回。
4. **常态外观不变**:没有存档时,外观与改动前一致(默认值可以变,但必须在报告里写明哪些默认值变了)。
5. **编辑态**:进出编辑态不留痕迹;飞行 / 拖动 / 落点框等既有动效不许回退。
6. **测试**:钉死「主区域固定 / 4 行 / 放满提示」的用例必须**改成新语义**(不许删除覆盖,只许改断言并写明理由)。

---

## 3. 红线

1. 规则以 `docs/dev/交接必读.md`、`docs/DECISIONS.md` 为准。**禁止改版本号、禁止打 tag / 发 release / git push**(功能分支也不推)。
2. Windows 树:TFM 保持 `net48` + 单 exe(Costura),**不新增 NuGet 包**;Linux 树同样不加包。C# 都是 `LangVersion 12.0`;net48 侧不得用 .NET Core 专有 API。
3. compact 体积红线 5,757,264 B,D-87 口径。**现状**:AI5 基线已 **5,796,864 B**(超 39,600 B)。**2026-11-28 用户拍板:本轮如实记录即可,不要求压回红线**;各包在报告里记实测值与增量,premium 也记。
4. **向后兼容**:旧 `config.json`、旧 `ai_chats.json`、旧 `UiPrefs`、旧布局 JSON 都要能用;新增设置项一律给默认值,默认行为与现在一致 —— **例外**只有本任务书明写的行为变化(内置网关窗口、输出降级、占用环口径、启动页主区域可编辑)。
5. 权限相关代码(确认卡、`PermissionRules`、MCP 外部确认)本轮**一个字都不改**。
6. 不许为了让测试变绿而删测试;改断言的必须在报告里逐条说明。
7. 遇到本书没覆盖的情况:先停下,写进报告问主 agent;需要用户拍板的由主 agent 去问。

---

## 4. 工作包与文件属主

**4 个包,各自独立分支 + 独立 worktree,改完各自提交;由 LEAD 合并到 `ai6/ctx-launch`。**
每包都必须能**独立编译、独立跑测试**(这是不按语言层再拆包的原因:界面层要吃核心层的新类型)。

| 包 | 范围 | 独占文件(相对所在树根) | 分支 / 工作区 |
|---|---|---|---|
| **A1** | Linux 树 AI 上下文(核心 + 界面,一体) | 新增 `src/TipCL.Core/Launcher/Ai/ContextWindow.cs`、`ContextLedger.cs`;改 `Ai/Tokens.cs`、`TokenState.cs`、`Compact.cs`、`CompactTypes.cs`、`AiAgent.cs`、`Client.cs`、`AIClientError.cs`、`Store.cs`、`AiUiText.cs`、`Launcher/Config.cs`、`src/TipCL.App/Pages/Ai/AiPage.cs`、`src/TipCL.App/Pages/Settings/SettingsPage.cs`、`SettingsPage.SaveLoad.cs`;测试 `tests/TipCL.Tests/Core/Ai*.cs`(新增 `AiContextTests.cs`)、`tests/TipCL.Tests/App/Ai*.cs` | `ai6/a1` · `C:\tipcl-ai6\a1` |
| **A2** | Windows 树 AI 上下文(核心 + 界面,一体) | 新增 `windos/src/TipCL/Core/Launcher/Ai/ContextWindow.cs`、`ContextLedger.cs`;改 `Ai/Tokens.cs`、`TokenState.cs`、`Compact.cs`、`Agent.cs`、`Client.cs`、`AIClientError.cs`、`Store.cs`、`AutoConfig.cs`、`MicroConfig.cs`、`Core/BackendApi.cs`(只改 AI 默认值那几行)、`windos/src/TipCL/Pages/AiPage.cs`、`Pages/Ai/AiUiText.cs`、`Pages/SettingsPage.cs`;测试 `windos/tests/TipCL.Tests/Ai*.cs` + 新增 `AiContextTests.cs` | `ai6/a2` · `C:\tipcl-ai6\a2` |
| **L1** | Linux 树启动页整页自定义 | `src/TipCL.App/Pages/Launch/**`、`src/TipCL.App/Pages/Layout/**`(按需)、`src/TipCL.App/Pages/Settings/SettingsPage.Layout.cs`(**只这一个设置文件归你**,`SettingsPage.cs` / `SaveLoad.cs` 归 A1);测试 `tests/TipCL.Tests/Layout/**`、`tests/TipCL.Tests/App/Launch*.cs` `Layout*.cs` | `ai6/l1` · `C:\tipcl-ai6\l1` |
| **L2** | Windows 树启动页整页自定义 | `windos/src/TipCL/Pages/LaunchPage*.cs`、`LaunchZone.cs`、`UiPrefs.cs`、`windos/src/TipCL/Pages/SettingsLayoutPage.cs`;测试 `windos/tests/TipCL.Tests/R35*.cs`、`Launch*.cs` `Layout*Launch*.cs` | `ai6/l2` · `C:\tipcl-ai6\l2` |
| **LEAD** | 任务书、i18n 词表、合并、构建/测试/体积验收、progress 报告、最终汇总 | `*/Resources/locales/*.json`、`.json.gz` 重打包、`docs/**`、`*/progress/**` | `ai6/ctx-launch` · `C:\tipcl-ai6\ctx` |

跨包接口只允许用 §2.1 / §2.2 冻结的签名(`ContextWindow.Resolve`、`ContextBook.For(chatId)`、`ContextLedger.Ratio(messages)`、`AiUiText.ContextRatio(used, window)`);
A1 / A2 若必须偏离,自己改完并**在报告里写清偏离原因与最终签名**,LEAD 合并时再对齐 L1 / L2。

---

## 5. 每个包的验收

**A1 / A2(核心)**
- 单测(新增 `AiContextTests`):1 内置网关解析出 264,192,自定义按用户值且越界夹取;2 真值锚点跨轮保留(两轮之间 `Used` 不重复累计历史);3 触发线 = 窗口 − (max_tokens + 1024);
  4 尾部保留按 token:构造「少量超长消息」与「大量短消息」两组,断言保留的是 token 预算而不是条数;5 摘要标记复用:第二次压缩不产生摘要的摘要(断言摘要输入不含上一条摘要原文以外的重复内容);
  6 切点不拆散 `assistant.tool_calls` + `tool`:被保留的尾部第一条不是 `tool` 消息;7 微压缩:陈旧工具结果被替换、最近 N 条按 token 预算保留、省不够 2000 不生效;
  8 反应式压缩:溢出错误 → 只压一次后继续,`stop_reason` 不是失败;连续溢出 → 明确失败文案;9 输出降级:400 + `max_tokens` 文案 → 用 4096 重发且记住;
  10 `Store` 不再按 200 条截断(构造 300 条短消息,断言全保留;构造超预算的长消息,断言按 token 砍)。
- 既有测试:`AiCompactTests`(Windows)、`AiSelfTest`、`AiRetryTests`、`AiSchedulerTests` 不许红;红的必须改对(不是改松)。

**A3 / A4(界面)**
- 占用环显示当前占用比例,tooltip 含窗口来源与真值/估算;设置页内置模式只读、自定义模式可编辑 + 输出上限;
- i18n:新增文案按 §6 报给 LEAD,不许自己改词表;`ContextRatio` 旧签名相关的测试断言同步更新。

**L1 / L2(启动页)**
- 主区域可编辑(拖动 / 改尺寸 / 隐藏),编辑态不再压暗、不再有「主区域固定」提示;
- 组件区 / 内容区放开容量;旧存档读进来渲染正常(用仓库里现成的种子文档做断言);
- 受影响的既有测试改成新语义并逐条说明;
- 报告里写清「默认值变了什么」「哪些旧行为变了」。

---

## 6. 每个包的报告(`<树>/progress/AI6-<包号>.md`,由 LEAD 合并)

内容:做了什么 / 文件清单(逐个列)/ **复现 → 修复 → 用例转绿** 三步证据 / 验收数字(构建警告数、测试前后数字)/ 新增或废弃的词表 key(中文 → 英文)/ 「决定」/ 遗留问题与风险 / 要 LEAD 处理的事。

---

## 7. 基线(2026-11-28 实测于 `C:\tipcl-ai6\ctx`,基线 = `ai5/agent-fixes` + 任务书,`5f69096`)

| 项 | Linux 树 | Windows 树 |
|---|---|---|
| `dotnet build` Release | 0 错误 / **1 警告**(`src/TipCL.App/Pages/Layout/LayoutEditor.cs:196` CS0649) | 0 错误 / **2 警告**(`windos/tests/TipCL.Tests/BridgeMutationAndLaunchGuardTests.cs:34,35` xUnit1031) |
| `dotnet test` | App 批 **494 过 / 5 跳 / 499**;Core 批 **1230 过 / 6 跳 / 1236**(合计 1724 过 / 11 跳) | **1033 过 / 8 跳 / 1041** |
| 体积 | — | compact **5,796,864 B**(红线 5,757,264 ⇒ **基线已超 39,600 B**,AI5 带来的;D-87 口径:如实记录 + 另立回收包) |

> 体积口径(本轮):各包**不许再明显上涨**;A2 / L2 报告里记实测值,若超过基线就写明涨了多少、为什么。回收包不在本轮范围。
> 上游参考(`main` @ `b4cd7a2`,仅供对照):Linux 1596 过 / 11 跳;Windows 803 过 / 6 跳 / 809,exe 5,759,488 B。

**命令(只在 `C:\tipcl-ai6\ctx` 里跑)**
```powershell
# Linux 树
dotnet build src/TipCL.App/TipCL.App.csproj -c Release --nologo -nodeReuse:false
dotnet test  tests/TipCL.Tests/TipCL.Tests.csproj -c Release --nologo -nodeReuse:false --filter "FullyQualifiedName~TipCL.Tests.App"
dotnet test  tests/TipCL.Tests/TipCL.Tests.csproj -c Release --nologo -nodeReuse:false --filter "FullyQualifiedName!~TipCL.Tests.App"

# Windows 树
dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1 -nodeReuse:false
dotnet test  windos/TipCL.sln -c Release --no-build -nodeReuse:false
# 体积
(Get-Item windos/src/TipCL/bin/Release/net48/TipCL.exe).Length
```
> 注意:有别的会话在别的 worktree 里编译,**不要**跑 `dotnet build-server shutdown`;一律带 `-nodeReuse:false`。
