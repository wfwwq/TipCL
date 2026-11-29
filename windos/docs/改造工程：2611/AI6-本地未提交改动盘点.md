# AI6 · 本地未提交改动盘点(2026-11-28)

> 口径:只读 `git status / diff / stash` 与仓库文件盘点,未修改任何代码。
> 范围:`D:\项目\TipCL` 下 3 个仓库 + 全部 worktree(含 `C:\` 下的 AI5 工作区)。
> **2026-11-28 夜更新**:用户已对下面「三件待拍板」给出指示,处置结果见 §四。

---

## 一、总览(盘点当时)

| 位置 | 分支 | HEAD | 已暂存 | 未暂存 | 未跟踪 | 一句话 |
|---|---|---|---|---|---|---|
| `D:\项目\TipCL`(根仓库) | main | `eefb193` | 0 | **1 个删除** | — | 唯一非忽略文件 `CLOUD-AGENT-SMOKE.md` 在工作区被删 |
| `D:\项目\TipCL\TipCL`(主仓库,含两棵树) | main | `b4cd7a2` | 0 | 0 | **4 个 md** | 代码树干净;只有 AI5 任务书原稿未入库 |
| `D:\项目\TipCL\TipCL-Android` | `audit/E-android2` | `ac6a8491` | 0 | **20 个文件** | **7 个** | **R37 触控/性能重构,悬空两天未收尾** |
| `C:\tipcl-fix` | `ai5/agent-fixes` | `0274141` | 0 | **17 个测试文件** | **1 个** | AI5 收尾时的「UI 线程泵」改造,未提交 |
| `C:\tipcl-ai5\*`(**15 个** worktree) | `ai5/*` | 见下 | 0 | 0 | 0 | 全部干净,活都提交了 |
| `C:\tipcl-sec-review` | `release/v1.3` | `b4cd7a2` | 0 | 0 | 0 | clean |
| `D:\项目\TipCL\wt-r31-merge` | `r32-r31-merge` | `0a304a7` | 0 | 0 | 0 | clean |
| `D:\项目\TipCL\wt-sec-review` | `hark/security-fixes-2026-11-28` | `a9106de` | 0 | 0 | 0 | clean |
| `C:\tipcl-ai6\*`(本次 AI6 的 5 个工作区) | `ai6/*` | — | 0 | 0 | 0 | 本任务自己建的,与上面互不干扰 |

- **stash**:8 处抽查(根 / 主 / Android / ctx / wt-r31-merge / wt-sec-review / tipcl-fix / tipcl-sec-review)**全部 0 条**。
- 全仓无 `index.lock`,无进行中的 rebase / merge / cherry-pick。
- 15 个 `ai5/*` worktree 的 HEAD:`ai5-0-env` `7d303b8`、`ci-e` `e74eaab`、`intent-i` `560e7ee`、`linux-loop` `820797a`、`linux-loop-fu` `d0d4435`、`linux-memperm` `7eb8215`、`linux-tools` `471485e`、`observ-o` `9350b2b`、`research-r` `f967c03`、`t-linux` `a280a12`、`t-win` `33226e8`、`win-agent` `3f0b082`、`win-guard` `0697a81`、`win-perm` `84f6c01`、`win-rollback` `d710c24` —— 全部 `status --porcelain -uall` 零行。

---

## 二、逐个明细

### 1. 根仓库 `D:\项目\TipCL`(main @ `eefb193`)

- **未暂存删除**:`CLOUD-AGENT-SMOKE.md`。
- `.gitignore` 是 `*` + 两条白名单,所以**只跟踪 2 个文件**(`.gitignore` 与 `CLOUD-AGENT-SMOKE.md`)⇒ 这仓库的「未提交改动」就只有这一条删除。
- 被忽略的顶层条目(14 项):`TipCL/`、`TipCL-Android/`、`wt-r31-merge/`、`wt-sec-review/`、`_tools/`、`_ui-audit/`、`_visual/`、`_ci-fix-verify/`、`docs/`、`progress/`,以及三个散文件:`Ai5TScenarioTests.cs`(**0 B,空文件**)、`dsh_file_io_test.txt`、`dsh_rw_test.txt`(DSH 文件读写自测的探针文件)。

### 2. 主仓库 `D:\项目\TipCL\TipCL`(main @ `b4cd7a2`)

跟踪区**完全干净**(`git diff --numstat` 与 `git diff --cached --numstat` 皆空)。未跟踪 4 个,全是文档:

| 路径 | 大小 | 是什么 |
|---|---|---|
| `windos/docs/m2.md` | 127 B | 「Cloud agent smoke test」说明,与根仓库那个被删文件同批 |
| `windos/docs/改造工程：2611/AI-agent-合并任务书.md` | 49,953 B | AI5 合并任务书终稿(含勘误段与已裁决项) |
| `windos/docs/改造工程：2611/a1.md` | 22,855 B | AI5 第一轮任务书(Linux 树缺陷审核) |
| `windos/docs/改造工程：2611/a2.md` | 17,878 B | AI5 Windows 树优化任务书 |

### 3. `D:\项目\TipCL\TipCL-Android`(`audit/E-android2` @ `ac6a8491`,已停两天)—— 最大一块未提交活

27 条 status = **20 个 `M` + 7 个 `??`**;修改文件 mtime 全落在 **11-25 22:50 ~ 11-26 23:47**。

| 文件 | 增/删 | 一句话 |
|---|---|---|
| `core-ui/.../OverlayInputPipeline.kt` | +256 / -52 | 触控管线大改(新增 105 行分发/调度块 + 30 个 hunk) |
| `app/.../download/InstanceDownloadService.kt` | +89 / -35 | 下载/补齐路径重写 |
| `app/.../GameHostActivity.kt` | +84 / -4 | 宿主 Activity 新增环绕层接线与权限/Log 导入 |
| `core-input/.../LookGesture.kt` | +75 / -24 | 视角手势新增构造参数/状态 |
| `core-ui/.../InputOverlay.kt` | +69 / -73 | 覆盖层重组(删掉原手势层,改由管线驱动) |
| `core-ui/.../ChatInputBar.kt` | +31 / -15 | 聊天输入栏焦点/键盘 |
| `core-input/.../DirectionStick.kt` | +27 / -14 | 摇杆死区/采样 |
| `core-input/.../TouchRouter.kt` | +8 / -2 | 路由接线 |
| `core-launch/.../AssetInstaller.kt` | +11 / -2 | 资源索引落盘 |
| `core-launch/.../LibraryResolver.kt` | +6 / -1 | natives-only 库不再合成不存在的主 jar |
| `core-launch/.../{InstanceManager,LaunchService}.kt` | +2 / -2、+1 / -1 | 换用新的安全读写 |
| `core-launch/.../VersionManifest.kt` | +4 / -4 | 同上 |
| 4 个测试(`LookGestureTest` +98/-9、`OverlayInputPipelineTest` +86、`DirectionStickTest` +31、`TouchRouterTest` +22) | | R37 验收用例 |
| `android-app/gradle.properties` | +2 | 构建开关 |

未跟踪(7):

| 路径 | 大小 | 是什么 |
|---|---|---|
| `core-input/.../LongPressScheduler.kt` | 724 B | 新接口:把长按定时抽象出宿主 |
| `core-launch/.../PathIo.kt` | 1,140 B | `readTextUtf8/writeTextUtf8`,绕开 Android 未实现的 `Files.readString/writeString` |
| `progress/R37-ANDROID-PERF-TOUCH.md` | 11,511 B | R37 交付报告(5 条真机缺陷 + 证据) |
| `android-app/.kotlin/errors/*.log` ×4 | 186 B ~ 4,972 B | Kotlin daemon / 增量编译失败日志(机器垃圾) |

### 4. `C:\tipcl-fix`(`ai5/agent-fixes` @ `0274141`)

**17 个测试文件各改 1~7 行 + 1 个未跟踪新文件**,内容是机械替换:`Dispatcher.UIThread.RunJobs()` → `TestUiPump.Drain()` / `await TestUiPump.DrainAsync()`。
未跟踪:`tests/TipCL.Tests/TestUiPump.cs`(3,585 B,写于 19:20,晚于该分支最后一次提交 18:03)——文件头写明动机:裸 `RunJobs()` 只在 UI 线程安全,否则 windows-latest 上间歇 `Call from invalid thread`。

涉及文件:`UpdateTargetIsolationTests`(+7/-3)、`LayoutMoreTests`(+5/-5)、`LayoutV3TokensTests`(+4/-4)、`AiI18nUxAppTests`(+2/-2),以及 `AiStabilityUiTests`、`ClickSweepTests`、`DlgCloseTests`、`InstanceDetailCrashTests`、`LaunchResolutionTests`、`LayoutPagesSplitTests`、`MdViewInlineCodeTests`、`PhoneSyncTests`、`RebindSubscriptionTests`、`SelfUpdateFeedbackTests`、`VisualTourTests`、`LayoutEditorV3Tests`、`SettingsLayoutV3Tests`(各 ±1)。

> 判断:AI5 收尾时「把 CIFLAKE 修法推广到 17 个测试文件」的活,与主仓库 HEAD `b4cd7a2`(同类修复)同主题,**像另一个会话正在进行中**。

---

## 三、判断

1. **互不冲突**:未提交改动集中在三个互不重叠的位置(Android 仓库、`C:\tipcl-fix` 的 tests、主仓库的 4 个未跟踪 md)。跨仓无同名文件。
2. **正在进行的活**:`C:\tipcl-fix`(18:03 提交 + 19:20 未跟踪文件)最可疑;Android 的 R37 是**已停下未收尾**;15 个 `ai5/*` 与两个 D 盘 worktree 都干净。
3. **与 AI6 的关系**:AI6 全部改动只在 `C:\tipcl-ai6\*` 的 5 个工作区(分支 `ai6/*`),不碰上面任何一处。

---

## 四、已处置(2026-11-28 夜,按用户指示执行)

用户指示:「按你的建议清理干净(**不动 R37 代码**)」。已执行三笔,均可单独回退:

| # | 处置 | 提交 | 结果 |
|---|---|---|---|
| 1 | 根仓库 `CLOUD-AGENT-SMOKE.md` 的删除**落成提交** | 根仓库 `78d13b8 chore: 移除 cloud agent smoke 测试文件(工作区早已删除)` | 根仓库跟踪区恢复干净(0 条) |
| 2 | Android 仓库 `.gitignore` **新增 `.kotlin/`** 忽略(只提交这一个文件) | `34c65a8c chore(gitignore): 忽略 Kotlin daemon 错误日志(.kotlin/),避免 add -A 误入库` | 4 个 `.kotlin/errors/*.log` 不再进 status(`git check-ignore` 已复核:`.gitignore:20:.kotlin/`) |
| 3 | 主仓库 4 个未跟踪文档**入库** | `b5c2dc4 docs: 入库 AI5 任务书原稿(a1/a2/合并任务书)与 m2 说明` | 主工作区恢复干净(0 条) |

**未动**(按「不动 R37 代码」):
- Android 的 R37 改动(20 个文件 + 4 个测试 + 2 个新文件 + 报告)仍留在工作区,**未提交、未废弃**;
- `C:\tipcl-fix` 的 17 个测试改动与 `TestUiPump.cs` 仍留在那个 worktree(那是另一个会话的活,我无权收尾)。

**一个副作用要知道**:处置 3 使 `main` 从 `b4cd7a2` 前进到 `b5c2dc4`(多一个纯文档提交),而 AI5 线(`ai5/agent-fixes`)是从 `b4cd7a2` 分出去的 89 个提交。
⇒ 以后把 AI5 合进 main **不再是纯 fast-forward**,而是一次普通 merge(零冲突:那个文档提交没碰任何 AI5 改过的文件)。想恢复 ff 只需把 `b5c2dc4` 移到 AI5 之后即可。