# AI5 合并任务书：内置 AI 助手缺陷修复与测试安全网（Windows / Linux 两棵树）

> **来源**：合并自同目录 `a1.md`（以 Linux 树为主的缺陷审核）和 `a2.md`（以 Windows 树为主的优化任务书）。2026-11-28 已去重，并对照工作区核对；冲突项已由用户在 2026-11-28 拍板（见 §3）。
> **路径口径**：一律相对于仓库根 `TipCL/`（即 `D:\项目\TipCL\TipCL`）。Linux 树在根下的 `src/`、`tests/`，Windows 树在 `windos/`。
> **行号**：取自 `66d9b8e`（v1.3.0）。改动后行号会变，**以符号名为准**。
> **复核标记**：✅ 已逐行核对；🕓 开工前复核（来自子代理报告或推断，没有逐行确认）。
> 执行前先读完 §3 已裁决事项、§4 红线、§5 交付纪律。

> **⚠ 勘误(2026-11-28 执行期全体施工子代理交叉实测,以下以此为准;原文保留但不再有效)**
>
> 1. §1「net48 参照程序集缺失 → Windows 树本机编译不了」**错**。参照程序集来自 `windos/src/TipCL/TipCL.csproj:53` 的 `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3(NuGet 包,已在本地缓存),机器级 `v4.8` 目录缺失**不影响**编译。Windows 树本机**可编译、可测试**,无需 Developer Pack、无需管理员权限。
> 2. §1「testhost 启动失败是 testhost.exe 自身问题」**错**。根因是环境变量 `DOTNET_ROOT` 指向 `C:\Users\Administrator\.dotnet`(该目录只有遥测文件,无 `host\fxr`、无运行时)。进程级覆盖 `$env:DOTNET_ROOT='C:\Program Files\dotnet'`(须写在同一命令内)即恢复。详见 `docs/dev/交接必读.md`。
> 3. §6「Linux 1491 过 / 7 跳 / 0 败」**过期**。实测基线为 **1594 过 / 11 跳 / 0 败 / 总 1605**。
> 4. §6「`TipCL.exe --ai-selftest`」**参数名错**。Windows 实际是 **`--ai-ui-selftest`**,且是 WPF 页面级、需交互桌面,CI 中只能作提示、不作门槛。
> 5. §1「体积最近一次记录:余量 224,080 B」**是 D-38(2026-11-14)的旧记录**,被误当成最近一次。最新记录为 5,534,208 B(余量 223,056);开工前基线实测 **5,759,488 B,已超 D-19 红线 2,224 B**,处置见 **D-87**(沿用 D-11/D-28 先例:如实记录 + 另立回收包)。
>
> 另有两处口径更正:
> - §7 B2 称「`remember`/`forget` 经 MCP 调用时也不确认」**不准**:它们在 `McpServer._hidden` 名单里,外部 agent 调不到。改 `IsWriteTool` 的真实收益是「以后移出 `_hidden` 就会自动要确认」。
> - §7 AI5-T 场景表第 1 条期望「纯文字回复 → `no_tool_call`」**与 Windows 实际不符**:Windows 返回 `completed`(`Agent._result` 归一化),只有「声称做过却没调工具」才保留 `no_tool_call`。详见 `docs/ai-agent-parity.md`。

---

## 0. 结论摘要

目标：**先建测试安全网，再修缺陷；双实现收敛本书只做调研。** 除 §3 已裁决的两处行为变化外，不改变用户可见的交互流程。

1. **主循环可靠性（Linux）**：有 6 条路径「写了没接上」或静默失败：轮次可能没有终态事件、一次失败报两遍、微压缩/溢出压缩/兜底模型都没接线、`length` 不续写。
2. **记忆与权限接线（Linux）**：长期记忆分成两份，助手和面板互相看不见；确认卡选的作用域被丢掉，重启就失效；`remember`/`forget` 标成只读却会写盘（Windows 同病）。
3. **Windows 树同类缺陷**：`fs_write` 没有路径守卫；回滚和预览的覆盖落后于工具表；非流式兜底把全量工具发给模型；压缩状态缓存一满就整表清空；插件工具绕过确认和检查点。
4. **子代理（两棵树）**：轮数写死为 4，会话 id 固定为 `<id>-sub`；Windows 还会把多个子代理并行执行，导致状态串在一起。
5. **权限语义（本轮裁决改动）**：「不询问」档改成放行；计划审批改到执行之前。
6. **回归防护为零**：两棵树的 `--ai-selftest` 都不在 CI 里，全仓没有录制/回放式的行为评测。

---

## 1. 现状快照（实测）

| 项 | 事实 | 证据 |
|---|---|---|
| 分支 / worktree | `main` @ `b4cd7a2`；`ai5/agent-fixes` @ `66d9b8e`，worktree 在 `C:\tipcl-fix`。两者只差一个测试文件 `tests/TipCL.Tests/App/UpdateTargetIsolationTests.cs` | `git worktree list`、`git diff --stat 66d9b8e b4cd7a2` |
| 规则文档 | 现行版本是 `docs/DECISIONS.md`（已到 D-85）和 `docs/dev/交接必读.md`。`windos/DECISIONS.md`、`windos/交接必读.md` 是 2026-11-14 的旧副本，**不作依据** | `git log -1` |
| 体积红线 | compact ≤ **5,757,264 B**（D-19）；最近一次记录是合规、余量 224,080 B | `docs/DECISIONS.md:888`、`:1083` |
| 两套实现 | Windows（WPF / net48，`windos/`）和 Linux（Avalonia / net8，`src/`）各有一份完整的 AI 子系统 | `docs/AUDIT-NOTES.md` |
| 重复度 | 38 个同名文件；Linux 侧 8932 行非空行里只有 3372 行（≈38%）和 Windows 逐行相同 | a1 实测 |
| 工具面 | Linux 78 个；Windows 56 个（38 个基础 + 18 个 extra） | `src/TipCL.Core/Launcher/Ai/AiToolTypes.cs:48`、`windos/src/TipCL/Core/Launcher/Ai/ToolMeta.cs:10` |
| 提示词成本 | 系统提示约 5.0k token；18 个常驻工具约 2.1k；78 个全发约 12.0k | a1 实测 |
| 轮数上限 | Linux 硬编码 12；Windows 默认 20，可由 `ai_max_rounds`/预设覆盖 | `src/TipCL.Core/Launcher/Ai/AiAgent.cs:70` |
| StopReason | 两棵树是同一组 10 个常量（completed / no_tool_call / max_rounds / truncated / pending_task / stream_failed / empty_response / rate_limited / cancelled / error） | 两边的 `StopReason.cs` ✅ |
| 压缩状态 | Windows 是静态字典，满 16 个会话就 `Clear()`；Linux 每个 `AiAgent` 实例各持一份 `CompactState`，**没有这个问题** | `windos/.../Agent.cs:17`、`:418-433` ✅；`src/.../AiAgent.cs:97` ✅ |
| 子代理并行 | Linux 的 `Scheduler` 把 `update_plan/remember/forget/dispatch_subagent` 排除在并行之外；Windows 的 `Scheduler` **没有这张排除表**，只读且 side_effect 为 none/read/network 的工具都会进并行组 | `src/.../Scheduler.cs:38` ✅；`windos/.../Scheduler.cs:28-40` ✅ |
| 计划审批时序 | Windows **先执行工具**（`Scheduler.RunGroups`，`Agent.cs:1233`），**再弹计划审批**（`:1247-1266`）。驳回时写操作可能已经落盘 | ✅ |
| 自检入口 | Linux `src/TipCL.Core/Launcher/Ai/AiSelfTest.cs`（110 项）；Windows `windos/src/TipCL/Pages/Ai/AiSelfTest.cs`（`App.xaml.cs:161` 调起） | ✅ |
| CI | `ci.yml`：管 Linux 树（`paths-ignore: windos/**`），跑 build、两批 `dotnet test`、逐页冒烟矩阵和打包。`ci-windows.yml`：管 `windos/**`，只在 push 到 main、提 PR 或手动触发时跑，内容是 build、编译 NativeBlockE2E、`dotnet test`。**两条都不跑 `--ai-selftest`** | ✅ |
| 本机环境 | ① 没有 net48 参照程序集（`v4.8` 目录不存在，已复测）→ Windows 树本机编译不了；② `dotnet test` 的 testhost 起不来（a1 §8.1 记了四种现象，都指向 testhost.exe 自身）；③ a2 记录过 shell 进不了 `D:\项目\TipCL`，但 2026-11-28 本会话 pwsh 已能进入目录并跑 git | 实测 |

---

## 2. 代码地图

| 事实 | Windows（`windos/src/TipCL/Core/`） | Linux（`src/TipCL.Core/`） |
|---|---|---|
| 主循环 | `Launcher/Ai/Agent.cs`：`RunAgent`（≈L466，外层发插件事件）→ `RunAgentCore`（≈L535），上千行反编译代码 | `Launcher/Ai/AiAgent.cs`：实例类 + async，已拆出 `RoundState`/`StreamAttempt`/`ToolInvocation` |
| 网络入口 | `Launcher/Ai/Client.cs`：`AssembleStream`(:467)、`ChatStream`(:833)、`ChatOnce`(:872) | `Launcher/Ai/Client.cs` |
| 意图正则 | `Agent.cs` L21-31；`WantsAction`/`ClaimsAction` L435-460 | 🕓 有没有同类逻辑待核 |
| 压缩 | 阈值 `Agent.cs` L119-147；实现 `Compact.cs`；缓存 `_compact_state_for` L418-433 | `Compact.cs`、`CompactTypes.cs` |
| 非流式兜底 | `Agent.cs` ≈L885，传的是 `Tools.TOOL_SCHEMAS` 全量 | 没实现（见 A5） |
| 工具漏选重试 | `Agent.cs` L959-977（`tool_schema_miss`） | 没有（见 C2） |
| 工具按需选择 | `Tools.SelectToolSchemas`（`Tools.cs` L125-183，扫最近 12 条 user/tool 消息） | `Tools.cs:295-345`（只看 `LastUserText`） |
| 权限 / 确认 / 计划审批 / 并行 | `Agent.cs` L1077-1267；`Permission.cs`、`Scheduler.cs` | `ToolRunner.cs`、`PermissionRules.cs`、`Scheduler.cs` |
| 插件工具 | 直接 allow `Agent.cs` L1132-1137；来源标签 L1237-1241；`Plugins/PluginAgentBridge.cs`、`Plugins/AgentPresets.cs` | 没有插件运行时（`PluginHost.cs:4-5`） |
| 检查点 | `Agent.cs` ≈L1308-1322（只看 `ToolMeta.side_effect`） | `Rewind.cs` |
| 子代理 | `RunSubagent` L1731-1769；白名单 `SubagentAllows` L88-95 | `RunSubagentAsync`（`AiAgent.cs:459-501`） |
| 现有 AI 测试 | `windos/tests/TipCL.Tests/`（AiChatOps、AiCompact、AiFileTools、AiFixChatStore、AiHistory、AiMode、ExtraTools、ToolRegistry 等） | `tests/TipCL.Tests/{App,Core}/Ai*Tests.cs`（约 40 个文件） |

---

## 3. 已裁决事项（2026-11-28 用户拍板）

| # | 事项 | 裁决 | 落到 |
|---|---|---|---|
| 1 | 双实现收敛的范围 | 本书**只做差异调研**（原 AG1），合并实施和主循环拆分（原 AG9）另立任务书 | R |
| 2 | 计划审批时序 | **本轮改成先审批再执行**：驳回后不执行任何写操作 | P2 |
| 3 | 没有声明 `sideEffect` 的旧插件工具 | **方案 A（兼容优先）**：仍然放行，但结果统一加「内容不可信」标记 | G |
| 4 | 验证路径 | **本机补环境**：装 net48 参照程序集，修好 testhost。「禁止 git push」红线不变 | AI5-0 |
| 5 | 分支与提交 | 沿用 `ai5/agent-fixes`（worktree `C:\tipcl-fix`），提交信息写成 `<type>(agent): AI5-<包号> <摘要>`，其中 type 取 `ai`/`test`/`docs` | §5 |
| 6 | 「不询问」(`dontAsk`) 档 | **改成放行**；删除类不放宽，显式 deny 规则仍然优先 | P1 |

上述裁决要在 AI5-0 写进 `docs/DECISIONS.md`，作为 D-86（草稿见附录 B）。

---

## 4. 红线（必须遵守）

1. 规则以 `docs/dev/交接必读.md` 和 `docs/DECISIONS.md` 为准。**禁止改版本号、禁止发 release、禁止 git push**（功能分支也不推）。用中文沟通，日期写 ISO 8601。
2. Windows 树：TFM 保持 net48，保持单 exe（Costura），**不新增 NuGet 包**。Linux 树原则上也不新增；确实需要时先问用户。
3. compact 体积不超过 5,757,264 B（D-19，以 `docs/DECISIONS.md` 最新裁决为准），每个包收尾都要检查。
4. 向后兼容：旧配置、旧会话记录、已安装插件、已有记忆数据都要能用。新增设置项一律给默认值，默认行为和现在一致。**例外**只有修缺陷本身，以及 §3 第 2、6 条的两处行为变化。
5. 插件协议（`windos/docs/plugins/DESIGN.md`）只许**加字段**，不许改已有字段的语义。
6. **不放宽权限**：除 §3 第 6 条外，不放宽任何权限；删除类不给无限定 allow 的既有规则必须保留。
7. 所有改动只在 worktree `C:\tipcl-fix` 里做。主工作区可能有其它会话在写，合流由用户负责。
8. 遇到本书没覆盖的情况：先停下，在 `docs/DECISIONS.md` 追加裁决条目；需要用户拍板的先问用户。

---

## 5. 分支、提交与交付纪律

1. **分支**：开工先把 `ai5/agent-fixes` 快进到 `main` 的 `b4cd7a2`（该分支目前没有自己的提交；如果已经有了，就 rebase）。
2. **提交**：一个包一组提交，例如 `test(agent): AI5-T 回放框架与 14 个现状场景`、`ai(agent): AI5-A1 收敛终态事件`、`docs(agent): AI5-B1 README 记忆位置口径`。
3. **每个包交付**：代码 + 用例 + `progress/AI5-<包号>.md`。内容包括：做了什么、文件清单、**复现 → 修复 → 用例转绿**三步证据、验收数字、遗留问题、要改的文档行。不允许只贴一句「改了」。
4. **热点文件指定唯一属主**：Linux 的 `AiAgent.cs`、`ToolRunner.cs`、`Tools.cs`、`AiPage.cs`；Windows 的 `Agent.cs`、`Tools.cs`、`Permission.cs`。并行施工时每个文件同一时间只有一个属主。T 包和 E 包只新增文件（T 包在 `Client.cs` 加的注入点除外）。
5. **文档同步**：README 里的记忆位置（随 B1）；`docs/PARITY.md` 的 AI 三节（在 `177b77d` 合并时被删，可用 `git show d96a5a6:docs/PARITY.md` 取回）；`docs/ai-agent-parity.md`（R 包）；`windos/docs/plugins/DESIGN.md`（G 包）；`docs/DECISIONS.md` 追加本轮各项决策。

---

## 6. 构建、验证命令与验收总口径

```powershell
# —— Linux 树(仓库根)——
dotnet build src/TipCL.App/TipCL.App.csproj -c Release --nologo
dotnet test tests/TipCL.Tests/TipCL.Tests.csproj -c Release --nologo --filter "FullyQualifiedName~TipCL.Tests.App"
dotnet test tests/TipCL.Tests/TipCL.Tests.csproj -c Release --nologo --filter "FullyQualifiedName!~TipCL.Tests.App"
# 自检(🕓 开工前核对入口参数写法)
dotnet src/TipCL.App/bin/Release/net8.0/TipCL.App.dll --ai-selftest
pwsh tools/verify-smoke.ps1

# —— Windows 树 ——
dotnet build-server shutdown
dotnet build windos/TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1
# premium 版加 -p:Premium=true
dotnet test windos/tests/TipCL.Tests -c Release
$p = "windos/src/TipCL/bin/Release/net48/TipCL.exe"; $len = (Get-Item $p).Length
if ($len -gt 5757264) { throw "SIZE FAIL: $len" } else { "SIZE OK: $len bytes" }
.\windos\src\TipCL\bin\Release\net48\TipCL.exe --smoke
.\windos\src\TipCL\bin\Release\net48\TipCL.exe --ai-selftest   # 🕓 核对参数写法(App.xaml.cs:161)
```

| 判据 | 基线 | 本轮要求 |
|---|---|---|
| Linux Release 构建 | 0 error / 1 warning（`src/TipCL.App/Pages/Layout/LayoutEditor.cs:196` CS0649） | 不新增警告；要消掉这一条就单独提交 |
| Windows Release 构建（compact + premium） | 由 AI5-0 测出 | 零错误、零新增警告 |
| `dotnet test`（两棵树） | 由 AI5-0 测出（Linux 文档口径：1491 过 / 7 跳 / 0 败） | 全过，测试数 ≥ 基线 + 新增场景数 |
| `--ai-selftest`（两棵树） | Linux 110 项；Windows 由 AI5-0 测出 | 全绿，并接进 CI 配置（E 包） |
| smoke | Linux `tools/verify-smoke.ps1`（8 帧）；Windows `--smoke` | 动到 AI 页面的包：exit 0、日志 0 WARN / 0 ERROR、目视检查 PNG；Windows 两版都全绿 |
| 体积 | 由 AI5-0 测出 | compact ≤ 5,757,264 B |
| i18n | `progress/I18N-BASELINE.md` | 新增的用户可见文案要么接线，要么加 `i18n:ignore`；基线不得回退 |

---

## 7. 工作包

> 每条按「现象 / 证据 / 修法 / 验收 / 风险」写。来源标在标题后：`a1:X` 或 `a2:WP-AGn`。

### AI5-0 · 环境与基线（前置，阻塞其余所有包）〔a1:§8 + a2:WP-AG0〕

1. **补 net48 参照程序集**：装 .NET Framework 4.8 Developer Pack，确认 `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8` 存在。这一步需要管理员权限；如果会话自动拒绝审批，交给用户手动装，**不要绕过**。
2. **修 testhost 启动失败**：a1 §8.1 记了四种现象（中文目录、ASCII worktree、显式 `DOTNET_ROOT`、`subst` 映射盘符），都指向 testhost.exe 自身启动失败，和路径编码无关。先在会话沙箱外的普通终端跑一次 `dotnet test`，判断是不是沙箱限制；Windows 上可以用 `diagnose-windows-sandbox-acl` 排查。
3. **ACL**：a2 记录过 shell 进不了 `D:\项目\TipCL`。复核一下，如果问题已经不存在，在 progress 里记一句即可。
4. **取基线**：两棵树的构建警告数，测试总数/通过/跳过，Windows compact 和 premium 两版 exe 的字节数，两边 `--ai-selftest` 的项数，smoke 结果。
5. 把 §3 的裁决写进 `docs/DECISIONS.md`，作为 D-86。

**验收**：`progress/AI5-0-baseline.md`。后续每个包都和这份基线对比，不许出现新的失败。
**受阻**：第 1、2 步解决不了时，停下来问用户。**不许**回落到 push 跑 CI。

---

### AI5-T · 假模型回放测试框架（P0，后续所有修复包的前提）〔a1:E1 + a2:WP-AG2〕

**背景**：两棵树的主循环都有十几条分支（流式重试、降级、reactive compact、续写、计划审批、权限、并行、`tool_schema_miss` 重试），没有任何端到端行为测试。全仓 grep `replay|golden|eval` 零命中。

**任务**
1. **注入点**
   - Windows：在 `Client.ChatStream`(:833) 和 `ChatOnce`(:872) 的网络入口加一个 **internal** 的可替换传输（例如 `Client.TestTransport`），生产默认为 null，行为不变。
   - Linux：复用现有的假门面 `ToolRunner.IBackend` / `RecordingBackend`（`AiSelfTest.cs:54-57`），在 `Client` 侧加同类注入点。
   - 两边的假流都要经过 `Client.AssembleStream` 的**现有 SSE 解析路径**，不要绕开它。
2. **FakeModel**：按脚本依次吐出 delta、tool_calls、usage、`finish_reason`、错误（上下文溢出、可重试的 429/5xx、致命错误），并记录每次请求收到的 messages、tools 和 model。
3. **桩**：假 `BackendApi`/工具执行、`confirmFn`、`askFn`，让工具结果可控。
4. **断言**：每个场景都断言 `stop_reason`、最终文本、请求序列（含 tools 集合和 model）、终态事件条数、工具调用序列（不能只看「有没有报错」）。Windows 另外断言插件事件序列 `turn/start` → … → `turn/end`。
5. **两棵树共用一张场景表**（见下）。依赖修复的场景先按**期望行为**写好，标成 skip/expected-fail 并注明转绿包号；对应的修复包负责去掉标记。

| # | 场景 | 期望 | 树 | 转绿 |
|---|---|---|---|---|
| 1 | 纯文字回复 | `no_tool_call`，只有 1 条 `done` | 两 | 现状 |
| 2 | 单个只读工具 → 文字 | `completed` | 两 | 现状 |
| 3 | 一轮多个工具，部分并行 | 分组符合 `Scheduler.Group`，结果顺序正确 | 两 | 现状 |
| 4 | 写工具，用户拒绝 | 工具状态 `denied`，不落盘，模型收到拒绝结果，轮次继续 | 两 | 现状 |
| 5 | 写工具确认后返回 `AiRule` / 选作用域 | 规则被写入，后续同类调用不再询问；Linux 选「全局」后重启仍然生效 | 两 | L→B3 |
| 6 | `update_plan` 后计划被驳回 | 返回「计划未获批准」，**没有执行任何写操作，也没有生成检查点** | W（L 🕓） | P2 |
| 7 | 流式报上下文溢出 | 只做 1 次 reactive compact 后继续，`stop_reason` 不是失败 | 两 | L→A4 |
| 8 | `finish_reason=length` | 最多续写 2 次，之后返回 `truncated` | 两 | L→A6 |
| 9 | 流式失败 → 非流式兜底成功 | 文本不重复拼接；**兜底请求的 tools 集合 == 流式请求的 tools 集合** | 两 | L→A5，W→D8 |
| 10 | 流式和兜底都空 | `stream_failed` / `empty_response`；只有 1 条 `error`，文案里没有内部 token | 两 | L→A2/A6 |
| 11 | 模型调用了本轮没下发的工具 | 记录 `tool_schema_miss`，用全量工具重试一次（每轮最多 1 次） | 两 | L→C2 |
| 12 | 子代理尝试写工具 | 被拦截，返回 `permission_denied`；子代理的兜底请求里也没有写工具 | 两 | W→D8 |
| 13 | 中途取消 | `cancelled`（Windows 抛 `AgentCancelled`）；Windows 插件收到 `turn/end reason=cancelled` | 两 | 现状 |
| 14 | 达到最大轮数 | `max_rounds`；恰好 1 个终态事件，UI 解锁；上限读 `ai_max_rounds` | 两 | L→A1/A7 |
| 15 | 先 429/5xx | 重试，并粘性切换到 `ai_fallback_model`，留下切换记录 | 两 | L→A8 |
| 16 | 「给 1.20.1 Fabric 装上钠和小地图」 | `search_mods` → `ask_user` → `install_mod`×2 | 两 | 现状 🕓 |
| 17 | 「游戏闪退了」 | `get_crash_report` / `get_latest_log` → `diagnose_launch` | 两 | 现状 🕓 |
| 18 | 「好卡」 | `get_system_info` → `diagnose_lag` → `tune_jvm` | 两 | 现状 🕓 |
| 19 | 第一轮「装钠」→ 第二轮「再装个小地图」 | 第二轮仍然下发 `install_mod` | 两 | L→C1 |
| 20 | 在记忆面板写入一条 | 下一轮的系统提示里能看到；反向亦然 | L | B1 |
| 21 | 派两个子代理 | 会话 id 不同，压缩状态互不影响（Windows 并发派发，Linux 串行派发） | 两 | S |
| 22 | `dontAsk` 档 | 写工具不弹卡直接执行；删除类仍然拒绝；显式 deny 规则仍然生效 | 两 | P1 |

**验收**：标为「现状」的场景全绿；挂起场景清单写进 `progress/AI5-T.md`；生产代码除注入点外零改动；体积检查通过。
**风险**：中。假 provider 必须和 SSE 的形状对齐；场景 16-18 的工具序列依赖关键词路由，开工前先确认工具名在两棵树都存在。

---

### A · Linux 主循环可靠性（8 条）〔a1:A1-A8〕

**A1 轮次可能没有终态事件 → 页面永远停在「生成中」** ✅
- 证据：`src/TipCL.Core/Launcher/Ai/AiAgent.cs:263-276`。轮数用尽后的收尾轮如果 `tail.Failed`，只写 `Store.LogEvent`，不发任何事件；而 `src/TipCL.App/Pages/Ai/AiPage.cs:729-744` 只有收到 `error`/`done` 才会 `FinishRun`。
- 修法：收敛出口。任何结束路径都保证**恰好一个**终态事件（`done` 或 `error`，带 `stop_reason`）。
- 验收：场景 14；另加用例：收尾轮的流失败时，只收到 1 条 `error`，且 `stop_reason == stream_failed`。
- 风险：低。别和 A2 的去重改动互相抵消。

**A2 一次失败报两遍，第二遍是内部代号 `stream_failed`** ✅
- 证据：`AiAgent.cs:631-635` 发出第一条 `error`（provider 原文）；回到 `RunAsync` 后 `failReason = "stream_failed"`，`AiAgent.cs:255-260` 又发第二条 `error`。`AiPage.cs:737-739` 把每条都渲染成气泡 + toast。
- 修法：删掉重复的终态报错，只留一条用户能读懂的文案，并走 i18n。
- 验收：场景 10。
- 风险：低。

**A3 微压缩写好了但没接进主循环** ✅
- 证据：`Compact.cs:34` 的 `Microcompact`，唯一调用点是 `AiSelfTest.cs:281`；Windows 每轮都调（`windos/.../Agent.cs:747-756`）。
- 修法：每轮 `MaybeCompact` 之后，按 Windows 口径接上 `Microcompact`，保留最近若干条 tool 结果。
- 验收：用例：构造多轮 tool 结果，陈旧结果被替换成占位串，最近 N 条保留。
- 风险：低。别把 `read_artifact` 需要的落盘信息一起裁掉。

**A4 上下文溢出没有反应式压缩** 🕓
- 证据：`Client.cs:55` 的 `IsContextOverflow` 零调用者；`AIClientError` 把它归成 `unknown`，且不可重试。
- 修法：识别出 overflow → 强制压缩一次 → 重发该轮（参考 Windows `Agent.cs:868-876`、`1532-1559`），每轮最多 1 次。
- 验收：场景 7。
- 风险：中（压缩会丢上下文）。

**A5 没有非流式兜底，文案却说有（合并 a2 WP-AG3 的口径）** 🕓
- 证据：`Client.cs:503 / 539 / 641 / 673` 写着「正在换一次非流式」；而 `AiAgent.StreamOnceAsync` 只是重试同一个流（`AiAgent.cs:606-630`）。
- 修法：实现 `ChatOnce` 兜底，至少覆盖工具参数不完整（`ArgsComplete=false`）的情形。**兜底请求用本轮流式请求实际下发的那份工具表**（含预设筛选和子代理只读过滤），不要用全量表。如果实现成本超出预期，想退回到「删掉误导文案」，先问用户。
- 验收：场景 9、12（Linux 侧）。
- 风险：中。

**A6 `finish_reason=length` 不续写，空回复没有终态语义** 🕓
- 证据：`AiAgent.cs:638` 记了 `state.FinishReason` 但从不检查；`StopReason` 里的 `TRUNCATED / EMPTY_RESPONSE / PENDING_TASK / COMPLETED / RATE_LIMITED` 在 Linux 侧从未被赋值。
- 修法：`length` → 最多 2 次「继续」续写；空回复 → `EMPTY_RESPONSE`；让这些枚举真正被赋值。
- 验收：场景 8、10。
- 风险：低。

**A7 轮数上限硬编码 12，不读设置** ✅
- 证据：`AiAgent.cs:70` `MaxRounds = 12`；全仓没有读 `ai_max_rounds` 的地方。
- 修法：读 config 的 `ai_max_rounds`，默认 20（与 Windows 对齐）。设置页加一项是可选的，可以后置。
- 验收：场景 14；用例：配置为 3 时第 4 轮不再发起；不配置时默认 20。
- 风险：低。注意默认值从 12 变成 20，这属于 Linux 侧的行为变化，要在 progress 里写明。

**A8 兜底模型设置是空转的** ✅
- 证据：`src/TipCL.App/Pages/Settings/SettingsPage.SaveLoad.cs:130`、`:346` 读写 `ai_fallback_model`，但 `src/TipCL.Core/` 下没有任何读取方。
- 修法：实现粘性 fallback 并记录切换（参考 Windows `Agent.cs:1568-1585`）。如果想改成撤掉设置项，先问用户。
- 验收：场景 15。
- 风险：低。

---

### B · Linux 记忆 / 权限接线（4 条）〔a1:B1-B4，B2 合并 a1:D5〕

**B1 长期记忆分成两份，助手和面板互相看不见（最高优先）** ✅
- 证据：助手侧 `AiAgent.cs:132` 注入 `AiMemory.Context()`，`ToolRunner.cs:568-573`、`811` 读写 `AiMemory`，存在 `$TIPCL_HOME/ai-memory.json`（`AiMemory.cs:20`）。UI 侧的记忆面板 `src/TipCL.App/Pages/Ai/AiMemoryPanel.cs:32-116` 和设置页 `SettingsPage.Cards.cs:33-75` 走的是 `FileMemory`，存在 `$TIPCL_HOME/ai_memory.md`（`FileMemory.cs:24`）。两侧零交叉调用。
- 修法：统一成一份，以 `FileMemory` 为准（与 Windows 的单一 `Memory` 抽象一致）。已有的 `ai-memory.json` 做一次幂等迁移；README 口径同步。
- 验收：场景 20。
- 风险：低到中（涉及用户已有数据，迁移必须幂等）。

**B2 `remember`/`forget` 标成只读却会写盘（两棵树一起改）** ✅
- 证据：Linux `AiToolTypes.cs:67-68`（`readonly: true`），实际写文件在 `ToolRunner.cs:805-812`；Windows `windos/.../ToolMeta.cs:48-49`。`Tools.IsWriteTool` 还是 MCP Server 判断「要不要外部确认」的依据，所以经 MCP 调用时也不确认。
- 修法：两棵树都标成 `write_local`（risk `low`）。如果不想每次弹卡，就在权限层加**显式白名单**，并在文档写明；但元信息必须和真实副作用一致。同步更新两边的测试断言（Windows：`windos/tests/TipCL.Tests/ToolRegistryTests.cs:53`）。
- 验收：两边元信息 `readonly == false`；MCP 侧这些调用要求确认，或者有白名单用例锁住。
- 风险：低。注意它和 S 包（并行排除表）、P1（`dontAsk` 放行）的交互。

**B3 确认卡的作用域被丢掉，「本对话都允许」重启就失效** ✅
- 证据：`ConfirmCard.cs:164` 算出了 `"global" | "instance"`；`AiPage.cs:969` 绑定成 `(ok, always, _)`，`:981` 只回传 `(ok, always)`；修复面板同样如此（`AiFixView.cs:441`）。`AllowAlways` 是进程内的 `HashSet`（`ToolRunner.cs:34`、`:251`）。
- 修法：按作用域写进 `config.json` 的 `ai_permission_rules`（`PermissionRules` 已经认这张表，含 `instance` 限定）；面板显示已持久化的规则。
- 验收：场景 5（Linux）；选「全局」重启后仍生效，选「本实例」换实例后不生效。
- 风险：中。删除类不给无限定 allow 的规则必须保留。

**B4 崩溃修复面板和主对话共用检查点/轮次作用域** ✅
- 证据：`AiFixView.cs:183` 构造 `AiAgent` 时没设 `ChatId`，落到默认的 `"active"`（`AiAgent.cs:79`），与主对话（`AiPage.cs:658`）同域；`Rewind` 按轮次回退（`Rewind.cs:99-120`）。
- 修法：给修复面板一个独立的 `ChatId`。
- 验收：用例：修复面板跑一轮后，主对话的「撤回上一轮」不受影响。
- 风险：低。

---

### C · 工具选择与信任标记〔a1:C1-C2 + a2:WP-AG7〕

**C1 Linux 按需加载只看最后一条用户消息** ✅
- 证据：`src/TipCL.Core/Launcher/Ai/Tools.cs:295-345`（`SelectToolSchemas` 用 `LastUserText`，`:347-358`）；Windows 扫的是最近 12 条 user/tool 消息。
- 修法：聚合最近 12 条再算关键词命中，与 Windows 对齐。
- 验收：场景 19。
- 风险：低（工具表会变大一点，注意 token 预算）。

**C2 Linux 没有 schema-miss 升级，也没有工具结果来源标记** 🕓
- 证据：Windows 有「调用了未下发的工具 → 用全量表重发一次」（`Agent.cs:959-977`）和来源前缀（`Agent.cs:1237`）；Linux grep `[来源` 零命中，`unknown_tool` 直接回错（`ToolRunner.cs:262-263`）。
- 修法：① `unknown_tool` → `forceAll` 重发一次，每轮最多 1 次；② 按 Windows 的口径给工具结果加来源前缀，网络和 MCP 来源标成「内容不可信」。plan 档和子代理在全量重发时仍然要过滤写工具（见 P2 的核实项）。
- 验收：场景 11；来源前缀用例一条。
- 风险：低到中（重发要防死循环）。

**C3 工具选择：先量化，再优化（两棵树，排在 C1 之后）** 〔a2:WP-AG7〕
- 背景：漏选时模型会调用没下发的工具，触发 `tool_schema_miss` 后用全量工具再请求一次，白白浪费一轮和一次完整上下文。
- 任务：① 从 `Trace` 统计 `tool_schema_miss` 的出现率（每百回合）和最常漏选的工具；真实数据不够时，用 AI5-T 的框架和一份 30-50 条的典型请求集离线回放。② 比较两种方案对单轮请求 token 的影响：方案 1 是给漏选最多的工具补关键词或并入 `CORE_TOOLS`；方案 2 是常驻一份「每个工具一行」的简短目录，再提供 `find_tools`/`load_tools` 按需加载完整 schema。③ **带着数据问用户选哪个**，裁决写进 `docs/DECISIONS.md`，再实施。
- 验收：同一个请求集上，`tool_schema_miss` 率下降，平均请求 token 不超过现状的 +10%；数据写进 `progress/AI5-C3.md`。

> 插件工具的不可信标记见 G 包。

---

### D · Windows 树加固（8 条）〔a1:D1-D4、D6-D7 + a2:WP-AG3、WP-AG5〕

> 依赖 AI5-0 补好的 net48 环境，必须本机编译、测试通过才算完成。原 a1 的 D5 已并入 B2。

**D1 `fs_write` 没有守卫，能改写自己的权限库/对话历史/记忆** ✅
- 证据：`windos/src/TipCL/Core/Launcher/Ai/ExtraTools.cs:541` 把 `Utils.ROOT` 列为允许根；`:773-797` 的 `FsWrite` 只判断大小，不拒绝任何路径或后缀。而 `ai_permissions.json`（`Permission.cs:321`）、`ai_chats.json`（`Store.cs:29`）、`ai_memory.md`、`mcp_server.json` 都在这个目录下。
- 修法：移植 Linux 的守卫，即 `src/TipCL.Core/Launcher/Ai/AiFsTools.cs:91-98` 的 `SecretFiles`/`NoWriteFiles`/`NoWriteDirs`，以及 `:412-415` 的脚本/二进制后缀拒绝。
- 验收：写 `ai_permissions.json` 被拒；写 `.bat`/`.exe` 被拒；正常写实例文件放行。
- 风险：中（改的是发布版行为，别误伤插件和正常用途）。

**D2 权限面板硬编码 34 条，工具表已经有 56 条** ✅
- 证据：`windos/src/TipCL/Pages/AiPermissionPanel.cs:25-31`。
- 修法：从注册表（`ToolMeta.Map`）生成条目。
- 验收：面板条目集合 == 注册表工具集合。
- 风险：低。

**D3 回滚不覆盖若干写工具** ✅
- 证据：`windos/.../Tools.cs:392` 起的 `AffectedPaths`，默认分支 `:496-498` 返回空，所以 `tune_jvm`、`restore_save_backup`、`multiplayer`、账号/皮肤类、`layout_apply` 都拿不到快照，UI 却可能显示「已撤回」。
- 修法：移植 Linux 的分包实现（`PerfSavesTools.cs:290`、`AcctLayoutMpTools.cs:192`、`LayoutTools`、`NewFeatureEffects.cs:29`）。
- 验收：逐个工具断言返回非空且路径正确；不可回退时 UI 明确说「这一步无法回退」。
- 风险：中。

**D4 预览覆盖落后于工具表** 🕓
- 证据：`windos/.../Preview.cs:86-299` 没有 `fs_write` / `layout_apply` / `restore_save_backup` / `tune_jvm` 分支。
- 修法：补分支，可参考 Linux 的 `Preview.cs`。
- 验收：每个写工具要么有预览，要么在显式豁免表里，用例锁住豁免表。
- 风险：低。

**D6 确认卡没有超时，能永久挂住** 🕓
- 证据：`windos/src/TipCL/Core/BackendApi.cs:898-908`（`WaitCard` 每 200ms 轮询一次，没有超时）。
- 修法：加超时（参考 MCP 外部确认的 120 秒口径），超时自动拒绝，并在 UI 上说明。
- 验收：超时 → 拒绝 + 事件。
- 风险：低。

**D7 用量重复累加** 🕓
- 证据：`windos/.../Agent.cs:950-953`：没有 provider usage 时，每轮都拿**整段** `messages` 做估算再累加。
- 修法：只累加本轮新增的消息。
- 验收：单轮估算值不超过实际消息算一次的值。
- 风险：低。

**D8 非流式兜底的工具列表要与流式一致** 〔a2:WP-AG3〕🕓
- 证据：`Agent.cs` ≈L885 的兜底调用是 `Client.ChatOnce(..., PluginAgentBridge.Tools(pturn, Tools.TOOL_SCHEMAS), ...)`，传的是全量工具，而流式请求用的是本轮按需选出的列表。结果是兜底时上下文变大，子代理在兜底时也能看到写工具。
- 修法：兜底改用本轮流式请求实际下发的那份列表（`list3 ?? list4` 一类变量，先读上下文确认是哪个），包括预设筛选和子代理只读过滤后的结果。
- 验收：场景 9、12（Windows 侧）。
- 风险：低。

**D9 压缩状态缓存改为 LRU** 〔a2:WP-AG5〕✅
- 证据：`Agent._compact_state_for`（`Agent.cs:418-433`）在 `Count >= 16` 时直接 `Clear()`，正在用的会话会丢掉 `CheckRapidRefill` 保护和失败计数。
- 修法：按最近访问时间淘汰最旧的条目，容量保持 16，沿用现有的 lock。
- 验收：依次访问 17 个会话后，最近访问过的会话状态仍在，只有最久未访问的那一个被淘汰。
- 风险：低。

---

### S · 子代理改造（两棵树）〔a2:WP-AG4，扩展到 Linux〕

**现象与证据**
- Windows：`RunSubagent`（`Agent.cs:1731-1769`）把轮数写死为 4，会话 id 固定为 `<父id>-sub`（`:1743` ✅）；调 `RunAgent` 时 onDelta/onStatus 都传 null，界面看不到进度；只返回 `{ok, answer, stop_reason}`。
- Linux：`RunSubagentAsync`（`AiAgent.cs:459-501` ✅）同样写死 `MaxRounds = 4`、`ChatId + "-sub"`，传入的事件回调也是空的。
- **并行**：Windows 的 `Scheduler` 没有会话状态工具排除表（✅），只要 `ToolMeta` 里标了只读且 side_effect 为 none/read/network，`dispatch_subagent` / `update_plan` / `remember` / `forget` 就会进并行组（🕓 核对这几个工具在 Windows `ToolMeta` 里的 side_effect）。同一轮派多个子代理时，它们共用一个会话 id，压缩状态和事件日志会串。Linux 的 `Scheduler.cs:38` 已经把它们排除了。

**任务**
1. 两棵树都把会话 id 改成 `<父id>-sub-<短随机id>`，每次派发都唯一。
2. 新增设置项 `ai_subagent_max_rounds`，默认 4（与现在一致）；允许 `dispatch_subagent` 的参数在硬上限内覆盖它。
3. 把子代理的 onStatus 转给父回合，事件加 `subagent` 字段；UI 先只显示一行「子任务进行中：<工具名>」。
4. 返回值保留原字段，**新增** `rounds`、`tools_used`、`truncated`。
5. 子代理结束后清掉自己的压缩状态条目（Windows 的静态字典）。
6. Windows 的 `Scheduler` 补上会话状态工具不并行的规则：`update_plan` / `remember` / `forget` 与 Linux 对齐，排除在并行之外。`dispatch_subagent` 在会话 id 唯一之后保留并行；Linux 维持串行不动，这一差异记进 R 包。

**验收**：场景 21；轮数设置生效，不设时仍为 4；返回 JSON 同时含新旧字段；两棵树 smoke 全绿。
**风险**：低到中（Windows 并行路径）。

---

### P · 权限语义：本轮裁决的两处行为变化

> 这两条是**有意的行为变化**（§3 第 2、6 条），单独成一组提交，方便回滚；完工后在 `docs/DECISIONS.md` D-86 里补上实测结论。

**P1 「不询问」(`dontAsk`) 档改成放行（两棵树）**
- 现状：两棵树都实现成 ask → deny（`windos/.../Permission.cs:245-246`、`src/.../ToolRunner.cs:85-92`，🕓 复核行号），名字和行为相反。
- 修法：在 `dontAsk` 档下，判定结果原本是 ask 的改为 **allow**。以下保持不变：① 显式 deny 规则优先；② 删除类（side_effect = `delete`）仍然 **deny**，不给无限定放行；③ plan 档、子代理只读限制不受影响；④ MCP 外部确认口径不变（🕓 核实它是否读档位）。UI 文案和文档写明：「不询问 = 自动放行，删除类除外」。
- 验收：场景 22；单测分别覆盖 write_local → allow、delete → deny、命中 deny 规则 → deny；i18n 接线。
- 风险：**中到高**（放宽权限）。和 B2、G 包有交互：`remember`/`forget`、声明了写入的插件工具在这一档下都会被放行，要各有一条用例锁住。

**P2 计划审批改到执行之前（Windows）**
- 现状：`Agent.cs:1230-1266` ✅：先 `Scheduler.RunGroups`（:1233）执行工具，回填结果之后才在 :1247 弹 `plan_approval`；驳回时（:1257-1264）写操作已经执行了。
- 修法：plan 档且计划未批准时，把审批挪到 `Scheduler.RunGroups` **之前**。驳回 → 本轮工具一律不执行，回填「计划未获批准」，不生成检查点；批准 → 照常执行。插件事件序列要同步调整。
- 🕓 先弄清 plan 档下写工具是从哪来的：a1 记录的既有设计是「plan 不给写工具」，写工具可能是经 D8 的全量兜底或 schema-miss 全量重试混进来的。如果是这样，D8 和 schema-miss 重试在 plan 档下也要保持写工具过滤，并各加一条用例。
- Linux：grep 只在 `AiAgent.cs:56` 看到一条 `update_plan` 注释，没看到审批实现（🕓 核实）。如果确实没有，记进 R 包的差异清单，本包不新增。
- 验收：场景 6 转绿；批准路径不回归；Windows 两版 smoke 全绿。
- 风险：中（动的是执行流程语义）。

---

### G · 插件工具接入权限、检查点和不可信标记（Windows）〔a2:WP-AG6，方案已定为 A〕

> Linux 没有插件运行时，本包只改 Windows 树；Linux 插件运行时另立任务书（§9）。

- 现状：`Agent.cs` L1132-1137 让插件工具一律 `allow`；检查点只看 `ToolMeta.Get(name)?.side_effect`，插件工具在 `ToolMeta` 里大概率没有条目（🕓 核实）；L1237-1241 插件工具结果的来源标签是「插件工具 xxx」，没有「内容不可信」。
- 任务：
  1. 在插件 manifest 的工具声明里**新增可选字段** `sideEffect`（`none | read | network | write_local | delete | launch`），同步更新 `windos/docs/plugins/DESIGN.md`。
  2. 声明了 `write_local`/`delete` 的插件工具走 `Permission.Decide`（受现有规则和档位约束，包括 P1 之后的「不询问 = 放行，删除类除外」），执行前做检查点快照。需要插件提供受影响路径时，再新增可选字段 `affectedPaths`。
  3. 声明了 `network` 的插件工具：来源标签加「内容不可信」。
  4. **没有声明** `sideEffect` 的旧插件：按方案 A，行为不变，仍然放行，但来源标签统一加「内容不可信」。
- 验收：声明了写入的插件工具会触发确认，拒绝后不执行；执行前生成检查点；没有声明的旧插件仍然直接放行，结果带不可信标签；`samples/hello-plugin` 等示例插件照常可用。
- 风险：中。

---

### E · 自检与场景套件接进 CI（两棵树）〔a1:E2，扩展到 Windows〕

- 现状：两条 CI 都不跑 `--ai-selftest`。Linux 的自检只在 `tools/linux-real/verify.sh` 和 `.deb` 的手工步骤里跑。
- 修法：`ci.yml` 加 Linux `--ai-selftest` 步骤；`ci-windows.yml` 加 Windows `--ai-selftest` 步骤。AI5-T 的场景套件放在测试工程里，会随现有的 `dotnet test` 一起跑；Linux 继续保持分两批跑的口径。
- 🕓 风险点：Windows 自检要经 WPF `App` 启动，托管 runner 没有交互桌面（`ci.yml` 里 win-x64 smoke 因此只作提示）。开工前确认自检能不能无窗口跑；不能的话，这一步也只作提示、不作门槛，并写明原因。
- 验收（不许 push，所以在本机做）：把 workflow 里同样的命令序列在本机跑一遍，全绿；做一次**变异验证**，故意改坏一条路由，场景套件应变红；workflow 文件通过 YAML 语法检查。真正跑 CI 留到用户推送之后。
- 风险：低。

---

### I · 「光说没做」检测改为对照实际执行记录（P2）〔a2:WP-AG8〕

- 现状：Windows 的 `ClaimsAction`/`WantsAction`（`Agent.cs` L435-460）用一大串中文正则判断，误判多。Linux 有没有同类逻辑 🕓 待核。
- 任务：① grep 出所有调用点，弄清它们触发什么补救行为。② 改成：回复声称完成了某类操作（安装、删除、修改……），但**本回合没有任何对应类别的工具成功执行**，才算命中。类别从 `ToolMeta.side_effect` 和工具名前缀（如 `install_`）推出；正则只用来提取「声称的动作类别」。③ 在 `windos/tests/TipCL.Tests/Data/` 放一份标注好的评测集（≥50 条用户输入、≥50 条模型回复）。
- 验收：评测集上的误判率不高于现状；「声称已安装但没有安装调用」这类核心场景 100% 命中。

---

### R · 两版 agent 差异清单（只读调研）〔a2:WP-AG1；收敛本身另立任务书〕

- 任务：逐行通读 Linux 的 `AiAgent.cs`、`ToolRunner*.cs` 和 Windows 的 `Agent.cs`，按以下维度做对照表：主循环阶段、重试/降级、压缩、续写、计划审批、权限模型、子代理、MCP、插件桥、工具清单、测试覆盖。每项标成「两边一致」「只有 Windows 有」「只有 Linux 有」或「同名但行为不同」。
- 必须收进清单的已知差异：压缩状态（静态字典 vs 实例）、子代理调度（Windows 并行 vs Linux 串行）、Linux 是否有计划审批、插件运行时、工具数 56 vs 78、本书修完后两边剩下的差异。
- 给出合并方案草案：以 a1 §7.1 的「先做数据单源（工具 schema、`ToolMeta`、系统提示、权限规则匹配、token 估算），再合逻辑」为起点，对照 a2 的「以 Linux 结构为准、下沉为共享 Core」，写清 net48 兼容性风险和对体积的影响。
- 产出：`docs/ai-agent-parity.md`。
- **闸门**：合并方案必须由用户拍板，然后另立任务书。本书不包含合并或拆分 `RunAgentCore`（原 AG9）。
- 可以和 AI5-T 之后的任意阶段并行。

---

### O · 会话级可观测性汇总（可选）〔a2:WP-AG10〕

- 任务：基于现有的 `Trace` / `Usage` / `Store.LogEvent`，按会话汇总以下指标：轮数、工具调用数、工具失败率、`tool_schema_miss` 次数、压缩次数（主动/被动）、输入/输出 token。先在诊断导出（`Diagnose.cs`）里输出；UI 面板等用户确认后再做。
- 验收：诊断导出里能看到上述字段，数值与 Trace 原始记录一致。

---

## 8. 执行顺序

```
AI5-0 环境与基线
  → AI5-T 回放框架(P0)
  → 修复,按树并行(热点文件唯一属主):
       Linux  : A → B → C1 / C2
       Windows: D8 → D9 → D1–D4、D6、D7
       两棵树 : S(Windows 侧在 D8/D9 之后,和它们同一个 Agent.cs 属主)
  → P1 / P2 有意的行为变化(单独一组提交)
  → G 插件权限(依赖 P1 定下的 Decide 口径)
  → C3 工具选择(先出数据,再问方案 1 / 2)
  → E 接 CI(场景套件稳定之后)
  → I 意图检测
R 差异清单:AI5-T 之后可随时并行,产出后交用户拍板
O 可观测性:可选,随时插入
```

Windows 的 `Agent.cs` 会被 D8、D9、S、P2、G、I 依次改动，必须串行，由同一个属主负责。

---

## 9. 仍需用户拍板（执行到时再问）

| # | 事项 | 什么时候问 |
|---|---|---|
| 1 | 两版合并方案（以哪边为准、分几步） | R 产出 `docs/ai-agent-parity.md` 后 |
| 2 | 工具选择用方案 1 还是方案 2 | C3 的数据出来后 |
| 3 | 可观测性要不要做 UI 面板 | O 的诊断导出完成后 |
| 4 | A5 / A8 如果想退回到撤文案、撤设置项，而不是实现 | 开工评估时 |
| 5 | AI5-0 的环境补不起来怎么办 | AI5-0 受阻时 |

**本书不做**：双实现的合并实施和 `RunAgentCore` 拆分（原 AG9，等 #1 拍板后另立）；Linux 插件运行时和插件↔agent 桥（a1 §7.2，属于新子系统）；`phone_sync` 放出（M5 未完成）。

---

## 10. 完成定义（DoD）

- [ ] AI5-0 基线齐备：`progress/AI5-0-baseline.md`；D-86 已写进 `docs/DECISIONS.md`
- [ ] Linux Release 构建零错误、不新增警告；Windows compact 和 premium 两版 Release 构建零错误、零新增警告
- [ ] 两棵树 `dotnet test` 全过，测试数 ≥ 基线 + 新增场景数；AI5-T 场景表里没有残留的 skip/expected-fail（本书范围外的除外，并写明原因）
- [ ] 两棵树 `--ai-selftest` 全绿，并已接进 `ci.yml` / `ci-windows.yml`；本机变异验证有证据
- [ ] Linux smoke 和 Windows 两版 `--smoke` 全绿；compact 体积检查通过
- [ ] i18n 基线不回退
- [ ] 每个包都有 `progress/AI5-<包号>.md`，含「复现 → 修复 → 转绿」三步证据；另有 `progress/AI5-C3.md` 数据报告和 `docs/ai-agent-parity.md`
- [ ] 文档同步完成：README 记忆位置、`docs/PARITY.md` AI 三节、`windos/docs/plugins/DESIGN.md`、`docs/DECISIONS.md`
- [ ] §9 里本轮触发的拍板事项都已在 `docs/DECISIONS.md` 留下裁决
- [ ] 没有改版本号、没有发 release、没有 push

---

## 附录 A：去重对照（原条目 → 本书包号）

| 原文 | 本书 | 说明 |
|---|---|---|
| a1 §8.1 环境 + a2 WP-AG0 | AI5-0 | 合并；验证路径按裁决 4 |
| a1 E1 + a2 WP-AG2 | AI5-T | 合成一张两棵树共用的场景表（22 条） |
| a1 A1-A8 | A1-A8 | A5 吸收 a2 WP-AG3 的「兜底用同一份工具表」 |
| a1 B1-B4 | B1-B4 | B2 吸收 a1 D5（两棵树一起改） |
| a1 C1、C2 | C1、C2 | — |
| a2 WP-AG7 | C3 | 放在 C1 之后，两棵树都量化 |
| a1 D1-D4、D6、D7 | D1-D4、D6、D7 | — |
| a1 D5 | B2 | 并入 |
| a2 WP-AG3 | D8（Windows）+ A5（Linux） | — |
| a2 WP-AG5 | D9 | 只有 Windows 有这个问题 |
| a2 WP-AG4 | S | 扩展到 Linux；补上 Windows 并行排除表 |
| a1 §5 `dontAsk` | P1 | 裁决 6：改成放行 |
| a1 §5 计划审批时序 + a2 场景 6 | P2 | 裁决 2：先审批再执行 |
| a2 WP-AG6 | G | 裁决 3：方案 A |
| a1 E2 | E | 扩展到 Windows；按裁决 4 在本机验证 |
| a2 WP-AG8 | I | — |
| a2 WP-AG1 + a1 §7.1 | R | 裁决 1：只做调研 |
| a2 WP-AG9 | 不做 | 另立任务书 |
| a2 WP-AG10 | O | 可选 |
| a1 §7.2 Linux 插件运行时 | 不做 | 另立任务书 |

## 附录 B：`docs/DECISIONS.md` D-86 草稿

```markdown
### D-86 · AI5:内置 agent 缺陷修复与测试安全网的六项裁决(2026-11-28,用户拍板)
- 处境:a1(Linux 为主的缺陷审核)与 a2(Windows 为主的优化任务书)合并为
  `windos/docs/改造工程：2611/AI-agent-合并任务书.md`,其中六处冲突或待定项需要拍板。
- 决定:
  1. 双实现收敛:本轮只做差异调研(docs/ai-agent-parity.md),合并与主循环拆分另立任务书;
  2. plan 模式计划审批改为**先审批再执行**,驳回后不执行任何写操作(Windows `Agent.cs` 原先是先执行、后审批);
  3. 未声明 `sideEffect` 的旧插件工具:方案 A,行为不变、仍然放行,结果统一标「内容不可信」;
  4. 验证在本机做:补 .NET Framework 4.8 Developer Pack、修 testhost 启动;「禁止 git push」不变;
  5. 分支沿用 `ai5/agent-fixes`,提交信息写成 `<type>(agent): AI5-<包号> <摘要>`;
  6. 「不询问」(dontAsk)由 ask→deny 改为 ask→allow;删除类仍拒绝,显式 deny 规则仍优先。
- 影响:第 2、6 条是有意的行为变化,单独成一组提交;完工后在本条补上实测结论。
```

## 附录 C：证据索引（文件 → 包号）

| 文件（仓库相对路径） | 关联 |
|---|---|
| `src/TipCL.Core/Launcher/Ai/AiAgent.cs` | A1 A2 A3 A4 A6 A7 B1 B4 S |
| `src/TipCL.Core/Launcher/Ai/Client.cs` | T A4 A5 |
| `src/TipCL.Core/Launcher/Ai/Compact.cs` | A3 |
| `src/TipCL.Core/Launcher/Ai/StopReason.cs` | A6 |
| `src/TipCL.Core/Launcher/Ai/ToolRunner.cs` | B1 B2 B3 C2 P1 |
| `src/TipCL.Core/Launcher/Ai/AiToolTypes.cs` | B2 |
| `src/TipCL.Core/Launcher/Ai/AiMemory.cs` · `FileMemory.cs` | B1 |
| `src/TipCL.Core/Launcher/Ai/Tools.cs` | C1 |
| `src/TipCL.Core/Launcher/Ai/PermissionRules.cs` | B3 |
| `src/TipCL.Core/Launcher/Ai/Scheduler.cs` | S |
| `src/TipCL.App/Pages/Ai/AiPage.cs` | A1 A2 B3 |
| `src/TipCL.App/Pages/Ai/AiFixView.cs` | B3 B4 |
| `src/TipCL.App/Pages/Settings/SettingsPage.SaveLoad.cs` | A8 |
| `windos/src/TipCL/Core/Launcher/Ai/Agent.cs` | D7 D8 D9 S P2 G I |
| `windos/src/TipCL/Core/Launcher/Ai/Client.cs` | T |
| `windos/src/TipCL/Core/Launcher/Ai/Scheduler.cs` | S |
| `windos/src/TipCL/Core/Launcher/Ai/Permission.cs` | P1 G |
| `windos/src/TipCL/Core/Launcher/Ai/ExtraTools.cs` | D1 |
| `windos/src/TipCL/Core/Launcher/Ai/Tools.cs` | D3 |
| `windos/src/TipCL/Core/Launcher/Ai/ToolMeta.cs` | B2 S |
| `windos/src/TipCL/Core/Launcher/Ai/Preview.cs` | D4 |
| `windos/src/TipCL/Core/Plugins/PluginAgentBridge.cs` | G |
| `windos/src/TipCL/Pages/AiPermissionPanel.cs` | D2 |
| `windos/src/TipCL/Core/BackendApi.cs` | D6 |
| `windos/docs/plugins/DESIGN.md` | G |
| `.github/workflows/ci.yml` · `ci-windows.yml` | E |
