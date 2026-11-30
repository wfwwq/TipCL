# PROGRESS — TipCL Linux 版 M1

> 工作包状态表。各代理收尾后在自己行内更新状态；详细报告见 `progress/M1-<包>.md`。
> 共享文件编辑纪律见 docs/dev/GOAL.md §6：各包只追加自己的小节，禁止重写他人内容。

| 工作包 | 内容 | 独占地盘 | 状态 | 报告 |
|---|---|---|---|---|
| M1-A1 ✅ | 工程脚手架（git init、sln、App 空壳、根文档、tools 骨架） | 仓库根、src/TipCL.App、tools/ | 已完成（本包范围；整体 build 待 A4 落地后复验） | progress/M1-A1.md |
| M1-A2 ✅ | 设计令牌与主题库（Palette 明暗、Controls、UiHelpers、ThemeGalleryPage） | src/TipCL.App/Themes/、src/TipCL.App/Ui/ | 已完成 | progress/M1-A2.md |
| M1-A3 ✅ | 窗口外壳与导航框架（Shell/：MainWindow、TitleBar、SideNav、NavRegistry） | src/TipCL.App/Shell/、Pages/ | 已完成 | progress/M1-A3.md |
| M1-A4 ✅ | Core 业务复用层（Windows 版 Core/Services 跨平台搬运 + 复用清单） | src/TipCL.Core/ | 已完成 | progress/M1-A4.md |
| M1-A5 ✅ | 测试与构建基建 + 冒烟（xunit、build 脚本、docs/、smoke 文档化） | tests/TipCL.Tests/、tools/（充实）、docs/ | 已完成 | progress/M1-A5.md |

## 状态约定

- 待开始 / 进行中 / 已完成（自证 build/test 通过后才能标"已完成"）。
- 冲突与依赖申请写各自 progress/M1-*.md，由主 agent 裁决。

## 2026-11-08 M1 集成验收（主 agent）
- 五个工作包全部完成：A1 7979b2b / A4 7d3dc30 / A3 415bd95+845bb75 / A2 adb558b / A5 由主 agent 代为收尾。
- M2 先遣侦察 3 份报告入库：docs/m2-recon/R1/R2/R3（commit 7e07387 / 30b7358 / 29b2292）。
- 集成期修复见 DECISIONS D-6；整体 sln 构建 0 警告 0 错误，测试 34/35（1 个 Skip 为占位）。
- M1 验收标准（GOAL §4）逐条核对：①构建 ✅ ②测试 ✅ ③外壳窗口（1180×740、标题栏/页签/主题切换/窗口按钮、侧栏分组导航）✅ ④Core 复用层 + 复用清单（progress/M1-A4.md）✅ ⑤--smoke 出图 ✅（明暗两帧）⑥tools/build.sh+ps1 ✅ ⑦文档（PROGRESS/DECISIONS/交接必读/README）✅。
- M2 开局共识（来自侦察报告）：先做 R0 公共件（IApi 门面对齐 BackendApi 契约 + TaskStore + PageBase）与 Core 续搬（Ai/FileMemory、Sync、Plugins 市场文件），再并行铺页面；图标方案（沿用 TTF glyph vs 嵌 SVG）待用户拍板。

## 2026-11-08 M2 集成验收（主 agent）

- 六个工作包全部完成：B0（12b9d92+7ad24da，IApi 20 方法/TaskStore/PageBase/ThemeService/IconLib 51 图标）、B2（846054a 实例库+详情）、B4（f9b9b6a 插件页+布局自定义框架）、B1/B3/B5（代码落盘后代理中断，主 agent 代为收尾：e4f6936/c91c7a8/fd37c6f）。
- 集成期修复（934→0 错误）：全页面 UiClass 别名（Ui 双重名）、BoxShadow 构造、TextElement/Path/Config/Py 缺 using、_statusRow 类型、toggle/send 自引用两步赋值、ComboBox.Text/IsEditable→SelectedItem、LauncherConfig.data.ContainsKey、PageBase.ShellAttach 系替换 protected 生命周期直调、IApi.ToDict 公开。
- 验收：整体构建 0 警告 0 错误；测试 66/67（1 Skip 冒烟占位）；SMOKE_PAGE=library/download/plugins/settings 逐页冒烟人工核对通过，SMOKE_DARK 深色正常。
- 遗留给 M3：启动链路（真正拉起 Minecraft）、B2 报告的 9 个 IApi 方法补齐、启动按钮内版本号视觉微调、29 条编译警告清理（多为 nullable 与过时 API）、安装页 csproj 资源项合入确认。

## 2026-11-09 M3 验收（主 agent；用户指示本轮起禁用子代理）

- 工作包：C0 启动链路与 Java 管理（c2e4494）、C1 插件宿主与 AI 运行时（856f75b）、C2 打包交付（主 agent 收尾提交）、C3 总验收（主 agent 亲自执行）。
- C2 与 C0/C1 的首次运行均被手动中断，产物落盘后由主 agent（C2）或重启代理（C0/C1）接续完成；C3 起全部由主 agent 直接执行。
- 验收：全量重建 0 警告 0 错误（清理 29 条 nullable 警告）；测试 108/109（1 Skip）；冒烟矩阵五项目通过；版本统一 0.1.0-m3。
- 交付物：dist/linux-x64/TipCL.App（42.5 MB 单文件）、dist/win-x64/TipCL.App.exe（43.3 MB，冒烟通过）、tools/package.ps1|sh、tools/AppImage/、docs/DELIVERY.md。
- M3 遗留见 progress/M3-C3.md §6。

## 2026-11-09 真机验证（主 agent，盒子 Ubuntu 24.04）

- 通过临时文件中转把 linux-x64 单文件送进 Ubuntu 24.04 真机：无头冒烟矩阵 5 项全过，真实 GUI 窗口启动、页签导航、明暗切换均验证。
- 真机发现并修复缺陷（commit 见下）：`SetDark` 未同步 Avalonia `RequestedThemeVariant`，导致「先浅色构建、后切深色」的页面文字不可读；同时补启动读回已保存主题。修复后真机复验通过。
- 修复后重发双端产物：linux-x64 44,641,606 B / win-x64 45,487,941 B（win 冒烟通过）。

## 2026-11-09 M3 回归修复(主 agent,续上一次会话)

- 页面生命周期(下载页版本列表恒空的根因):`MainWindow.Navigate` 现在调用 `PageBase.ShellDetach/ShellAttach`,OnCreate/OnActivate 才真正执行;LaunchPage 的临时 OnAttachedToVisualTree 首载清理掉,统一改回 OnCreate。
- 跨线程崩溃:InProcessApi.RaiseEvent 与 TaskStore 的 Added/Updated/Changed 统一经 Dispatcher.UIThread 封送,下载 worker 不再因非 UI 线程碰控件打断安装任务。
- 下载页远程清单超时:FetchTimeoutMs=9000 由 CannotCancel 的假取消改为 Task.WhenAny UI 兜底——超时只提示「仍在后台刷新」,结果到达后照常渲染,慢网不再丢清单。
- 文件日志:新增 src/TipCL.App/Common/AppLog.cs,写入 $TIPCL_HOME/logs/tipcl-YYYYMMDD.log 并镜像 Console,接管 AppDomain / TaskScheduler / UI 线程未处理异常,同时替换 Avalonia Logger.Sink;真机 nohup 场景 app*.log 为 0 字节时可用该文件排查。
- 测试:移除未跟踪的联网调试探针 tests/TipCL.Tests/App/ProbeInstall.cs(会导致 dotnet test 长时间挂起);结果 108 通过 / 1 跳过 / 0 失败,构建 0 警告 0 错误。
- 冒烟复验:启动页(实例/版本/内存/新闻)与下载页 922 条版本列表均正常渲染(smoke-launch-after.png / smoke-dl-after3.png)。
- Windows 开发机已知噪声:WriteJson 写 cache 的 .tmp 偶发 [Errno 13](疑似 Defender 占锁),清单自动回落旧缓存;Linux 真机未复现,暂不改 Core 行为。

### 2026-11-09 续:真机 GUI 安装链路打通(主 agent)

- 真机(Ubuntu 24.04 盒子)点「开始安装」后进程直接消失,真因有二,均已在盒子复现并修复:
  1. 任务体读控件:InstallPage.InstallAsync 的 StartTaskAsync 回调里读 `_of.IsChecked`/`_liteRow.IsVisible` → Avalonia VerifyAccess 抛「Call from invalid thread」,任务瞬间失败且无日志。修法:所有控件状态在 UI 线程先取值,再进任务体(SettingsPage 手机同步卡同类问题一并修,含 PhoneLink 回调回 UI 线程)。
  2. 进度事件递归:页面上的 Pump 把 BridgeEvent 里的 progress 又喂回 progress.Report,Report 再发事件 → Report→事件→Pump→Report 无限递归,栈溢出(SIGRTMIN)直接杀进程。修法:Pump 忽略带 taskId 的事件(那是自己 Report 出去的回声)。
- 任务可观测性:StartTaskAsync 现在把任务开始/完成/失败(含异常栈)写进文件日志,Core 的 log 事件也落盘——此前失败是完全静默的。
- 真机验收(新产物 tipcl11):下载页 → 26.3 → 开始安装 → 14:38:20 任务开始 / 14:38:41 任务完成,594 MB 落盘到 `~/.tipcl/.minecraft/26.3/versions/26.3`,进程存活、实例库页显示「26.3 · 1 个版本 · 正式版 26.3 · 完全独立」。
- 新增回归测试 `tests/TipCL.Tests/App/NavigateTests.cs`(每页签导航 + 回「启动」),并抽出 `TestApp.Ensure()` 供无头初始化复用;测试 109 通过 / 1 跳过 / 0 失败。

## 2026-11-10 M4-A 外壳对齐 Windows v2(主 agent)

- **纠偏**:上一轮「必须造 6 分组侧栏」的差距判断有误——`NavModel.TopKeys/GroupedNav` 只服务排序与 `NavDump`,不是 UI 结构。真实 Windows v2 外壳**无侧栏**,是「顶部 5 页签 + 设置子导航」;详见 DECISIONS D-11 的三重证据。
- 改动:删 `Shell/SideNav.axaml(.cs)`;`NavRegistry` 收敛为 5 页签;`MainWindow.axaml` 改 900×550 / 标题栏 46px / 单列全幅 + `B.PageWash`;`TitleBar` 补 AI 药丸钮与账号钮(默认「未登录」)、`Tab.Top` 去悬停底块;`MainWindow.axaml.cs` 接线 `AiClicked/AccountClicked` 并整理 `GetPage` 键。
- 清理:删死占位 `PlaceholderDashboard/Java/About`,新增 `PlaceholderAi`。
- 验收:`dotnet build` 0 警告 0 错误;`dotnet test` 109 通过 / 1 跳过 / 0 失败;无头冒烟浅色帧 `smoke-shell-light.png` 与 `_eval_shots/final/launch-light.png` 结构一致。
- 下一步:启动页内容细节对齐(如版本/Java/内存胶囊行)、`tasks` 页真实化、长尾页与 AI 对话子系统(见 `docs/PARITY.md`)。

### 2026-11-10 M4-B 启动页补 Java 支持(主 agent)

- 缺口:Linux 启动页**完全没有 Java**(无下拉项、无 Java 胶囊)。参考版有「更多设置 → Java / 内存 / 分辨率 / 直连」四字段与 chip 行的 Java 标签。
- 改动:
  - `Common/Api.cs` 补 4 个契约方法(照 Windows `Core/BackendApi.cs`):`java_combo_options`(首项「自动选择」+ 去重已装 Java + 实例已存但不在列表者标注「已保存 (…)」)、`java_combo_label_for`、`get_instance_java`、`set_instance_java`(经 `LaunchCore.NormalizeJavaPref` 归一化)。
  - `Pages/Launch/LaunchPage.cs`:加 `_java` 下拉 + `_javaOpts` 标签/取值表;`SelectedJava()`、`ReloadJavaAsync(scan)`、`SaveJavaAsync()`;实例切换/首载后刷新 Java 列表(先 scan:false 再后台 scan:true);换 Java 即存;`SyncHero` 增加 Java 胶囊(`自动 → Java 自动`;`Java 17 (…)`/`jdk1.8.0_301` → `Java 17`;认不出原样)。
  - `Pages/Launch/LaunchPopups.cs`:「更多设置」内加 `Java` 字段(顺序 Java / 内存 / 直连)。
- 验收:`dotnet build` 0 警告 0 错误;`dotnet test` **111 通过 / 1 跳过 / 0 失败**(新增 `JavaComboOptions_StartsWithAutoChoice`、`InstanceJava_RoundTrips_AndAppearsInComboAsSaved`);无头冒烟(带实例 + 已保存 Java 的夹具)chip 行渲染为 `26.3 | Java 17 | 4 GB`,与参考版同形。
- 仍缺(后续):「分辨率」字段、新闻行线上内容、`tasks` 页。

### 2026-11-10 M4-C 任务页真实化 + 整站取色修复(主 agent)

- **任务页**:新增 `Pages/TasksPage.cs`(移植 Windows `TasksPage.cs`):概览(进行中 N · 共 M + 清除已完成)+ 任务列表;卡片 = 标题 / 状态 / 进度条 / 速度 + 取消(完成后变「清除」)+ 日志折叠;数据源 `TaskStore`(Added/Updated/Cleared 增量刷新),行内 `BlockHost("tasks", 概览/任务列表)`。`GetPage("tasks")` 接入,删 `PlaceholderTasks`。差异:崩溃分析钮(Windows 走 CrashUi)未移植 → 不呈现,不做死按钮。
- **整站取色修复(D-12,本轮最大发现)**:`Ui.Dyn`/`Res.Bind`/`Ui.Theme`/`Ui.Res` 原先全解析为 null(主题资源从未挂到 Application 级 + `Ui.ApplyTheme` 里的 `ResourceInclude(Uri)` 写法是 D-6 记录过的坑 + `Controls.axaml` 的 ComboBox 主题含跨两层模板选择器而无法加载)。修复后:启动页绿按钮/绿点/下拉箭头/新闻底色回来、设置页滑块变主题绿、库页版本行图标不再是字面文字。
- **冒烟基建**:`--smoke` 现在先关动画(FadeIn 把子项初值设 Opacity=0 靠过渡补回,无头单帧捕获不跑过渡 → 内容整片不可见);新增 `SMOKE_TASKS=1` 塞两条假任务供任务页视觉回归。
- **测试基建**:`TestApp` 改用 `HeadlessUnitTestSession`(测试体派发到会话专属 UI 线程),31 个测试方法改造;`AssemblyInfo.cs` 关闭并行。根治既有的「换线程就随机失败」。
- **验收**:`dotnet build` 0 警告 0 错误;`dotnet test` 连续 3 次 **113 通过 / 1 跳过 / 0 失败**;冒烟矩阵六页 × 明暗 12 帧全出图,启动页与 `_eval_shots/final/launch-*.png` 结构一致。
- 仍缺:壁纸/整窗沉浸层(Windows `Wallpaper` 服务)、`Services` 视觉件(SPanel/SideFrost/SmoothScroll/LucideAssets 等)、长尾页与 AI 对话子系统。

### 2026-11-11 M4-D 契约补齐 + 账号链路(主 agent)

- **修掉两处「静默失效」的调用约定缺陷(见 D-13)**:① `ToDict` 不递归 → `save_settings(new { data = … })` 的嵌套字典判不成 `PyDict`,**设置保存全是空操作且不落盘**;② `CallAsync/TryCallAsync` 不把 `PyDict` 落 POCO → 清理预览/智能推荐/语言表这类按 POCO 取结果的地方永远拿默认值。两者都已修并加测试锁定。
- **Core 补搬**(纯 C#,无 WPF/Win32 依赖):`Servers / Cleaner / Feedback(+Defaults/Error) / Themes / Repair / Worlds / Thumbnails / UiLayout(+LayoutDoc/LayoutItem) / ContentExport / ExportPack / HelpContent / Updater / Terracotta` 及缺失的错误类型。
- **Api 契约 +25**(UI 已在调用但原先落桩):账号行/离线账号/删除/设为当前、`authlib_presets`、`skin_urls`、`get·set_account_skin`、三种登录 `start_microsoft|authlib|nide8_login`(后台任务 + `login_code`/`login_status` 事件,`ApiEvent` 增 `Code`/`Uri`)、全局 Java `list_java`/`scan_java`/`add_java`/`set_default_java`、服务器 `list/add/update/delete/import/export_servers`、`cleaner_preview|apply`、`get_smart_recommendation`、反馈 `feedback_has_consent|consent|submit|history`、语言 `get_language`/`set_language`/`available_languages`/`translate`(**⚠️ 2026-11-14 task-30 更正:当时这四条只是"契约实现" —— 移植侧 `TipCL.Core.csproj` 里没有内嵌词表,`I18nCore.Tr()` 一律回落返回 key 本身 ⇒ 一旦把语言切成 English,整站仍显示中文;现已内嵌 en/zh_CN 各 2967 键并加用例兜底。但"整站双语"仍不成立:全树 4578 条中文字面量里只有 122 条走了查表,未走查表的那些换语言也不会变**)、`allow|set_multi_instance`、`test_ai_connection`、主题包 `list|save|load|delete|import|export_theme`、`clear_playtime`。
- **账号页**:新增 `Pages/AccountPage.cs`(移植 Windows `AccountPage.cs`:操作区 + 英雄卡 + 账号行 + 皮肤编辑弹窗 + 设备码/皮肤站/统一通行证登录),`GetPage("account")` 接入,删 `PlaceholderAccount`。配套新增 `Pages/SkinPng.cs`(64×64 → 128×256 正面视图**纯像素合成**,不依赖绘图 API)、`Common/Thumbs.cs`(远程图 + 内存缓存)、`Common/AvatarTile.cs`(圆形头像块)。
- **`Ui.Icon`**(见 D-13):`IconBtn`/`Empty` 都改走它,图标名不再被当文字画出来。
- 验收:`dotnet build` 0 警告 0 错误(仅 NU1900 联网警告);`dotnet test` **120 通过 / 1 跳过 / 0 失败**(新增 `ApiContractsTests` 4 项、`AccountPageTests` 3 项);账号页冒烟出图正常。
- 仍缺:MultiplayerPage、CatalogPage(六分段)、VersionManagePage/InstancePage、FeedbackPage/FirstRunWizard/CrashUi/各 Dialog、壁纸服务、AI 对话子系统。

### 2026-11-11 M4-E 联机页 + 账号钮联动(主 agent)

- **联机页**:新增 `Pages/MultiplayerPage.cs`(移植 Windows `MultiplayerPage.cs`:陶瓦联机)。说明 + 局域网地址、状态卡(状态点/详情/防火墙钮)、房间卡(邀请码 + 复制)、按 16 种状态渲染的操作卡、房间成员、会合节点;1.2s 轮询 `terracotta_snapshot`,进页在「已装但未运行」时自动准备内核。`GetPage("multiplayer")` 接入(此前启动页「联机」钮点了无反应)。
- **联机契约**:`lan_hint` / `local_ips` / `terracotta_player|snapshot|prepare|host|join|idle|allow_firewall|open_firewall_settings|shutdown|enter_world|direct_connect`;`terracotta_enter_world`/`direct_connect` 走 `LaunchIntoLobby`(记住大厅 → 取最新版本 → `--server host --port N` 直连启动,返回 `task-` 任务 id,与 Windows 语义一致)。
- **账号钮联动**:`TitleBar.SetAccount` + `MainWindow` 订阅 `ui_changed` 事件 → 标题栏显示当前账号名与首字母圆(此前恒为「未登录」)。
- **`TryCallAsync` 不再静默**(修可观测性):吞异常时改为 `AppLog.Warn`,并说明「页面用 TryCall 的地方失败只表现为什么都不显示」的排查痛点。
- 过程中自查出并修掉两个自己的疏漏:联机页漏调 `ReloadAsync`(状态卡恒空)、快照键名写成 camelCase 而 Core 实际输出 snake_case(`error_hint`/`difficulty_hint`)。
- 验收:`dotnet build` **0 警告 0 错误**(仅 NU1900 联网警告);`dotnet test` 连续 2 次 **121 通过 / 1 跳过 / 0 失败**;冒烟 8 页(launch/library/download/plugins/settings/tasks/account/multiplayer)全部出图。

### 2026-11-11 M4-F 反馈链路打通(用户点名:必须真发出去、不被拒)

- 发现两处让「点了发送等于没发」的问题:未过同意门(`Feedback.Submit` 未同意直接抛错,而 UI 从没问过)+ `TryCallAsync` 吞错把 403/400 伪装成「后端 M3 接入」。
- 对真实服务器(`114.66.28.184:53611`)做无副作用探测,确认门禁顺序:**无 `X-PyMCL-Client` → 403「缺少客户端标识」**;带标识但空载荷 → 400「请填写标题或内容」;`/health` 200 `pymcl-ingest`。客户端头/UA 本就正确。
- 落地:同意门(说明上送内容 → `feedback_consent`)→ `CallAsync` 发送并把服务器原话显示出来 → 带 category(bug/feature/other,桌面端特有分类归并为 other)与 sysinfo(「key: value」多行文本);新增 `feedback_submit_crash`。
- 验证:新增 `FeedbackTests`(4 项)用本机 TCP sink **复刻服务器规则**,断言请求形状 + 两道门 + 200/id,并锁「未同意不发送」与「403 原样抛出」。
- 验收:`dotnet build` 0 警告 0 错误;`dotnet test` **125 通过 / 1 跳过 / 0 失败**。
- **仍待用户拍板的一项**:向生产 ingest 发一条**真实**反馈以取得 200 + 真实 id(需用户同意,属对外动作)。

### 2026-11-11 M4-G 逐页细节对照 + 测试真正跑起来(主 agent,续上一次会话)

- **逐页细节对照**(用户:「再抓一下各种细节」):按 900×550 渲 Linux 明暗帧,与 `windos/_eval_shots/final/*.png` 做分块差分 + 像素量测,只改量得出的差异:
  - 漏图标:库页「实例详情 / 刷新」等按钮补图标(参考为带图标 chip),再按 Windows「按钮文案 → 图标」对表补齐其余漏图标;`IconLib` 增 `ChevronDown/More/Gear`;标题栏主题图标线宽 1.3 → 1.7。
  - 设置页左导航项:Padding 对齐 (12,8,12,8)、去掉多余外边距 → 154×34(参考 156×33;此前 146×36,同屏少放一项)。
  - 输入框高 45(参考实测 45,原 32);库页两栏 `1*:18:2*`;行尾图标 13px。
  - 启动页:底部改由 `BlockHost` 承载、标签垂直居中 → 标题 / 启动钮 / 新闻标签纵向位置与参考差 1–2px(原差 12 / 13 / 27px)。
  - 页签横向差 1px 与中文字形差异来自 D-5 的系统字体回退,不修。
- **日志可读**:`AppLog` 按序填充 Avalonia 日志的具名占位符(`{Property}` 之类,`string.Format` 不认,日志原样输出模板)→ 由此揪出 `Controls.axaml` ComboBox 弹层沿用 WPF 的 `ActualWidth` 绑定(每页 10 条绑定错误),修后 8 页日志清零。
- **`TaskStore`**:Added / Updated / Changed / ClearFinished / Remove 统一经 `Emit` 派发到 UI 线程,新增「工作线程上报进度」回归测试。
- **测试框架缺陷(D-16)**:`TestApp.Run/RunAsync` 没等 `Session.Dispatch` 返回的 Task → 测试体还没执行就判通过、断言失败全被吞掉(`TestApp` 自 M4-C 引入起即如此)。改为阻塞等待。
- **测试数据隔离(D-16)**:新增 `tests/TipCL.Tests/TestIsolation.cs`;已核实真实 `%LOCALAPPDATA%\TipCL\config.json` 从未被测试改过。
- **测试体真正执行后暴露 4 个失败,逐个修掉**:
  1. `Api.Deep()` 参数数值归一:int 系 → `long`、float → `double`(D-15)。
  2. 反馈分类:设置页「功能建议」→ 桌面键 `suggest`,Core 上送时转服务端的 `feature`(D-15)。
  3. `FeedbackTests` 本机 sink 补 `EnforceIngestRules`(复刻 403 / 400 / 200)。
  4. `AccountSkin_SetAndClear_RoundTrip`:① 产品缺陷——`SkinPng.TryRead` 漏了 `bmp.CopyPixels`,解码后像素全空,正面视图恒透明;② 测试会话用的是默认无头绘图桩(实测 `Bitmap.Save` 写出 0 字节、任何 PNG 都解码成 1×1),`TestApp` 改由自带的 `BuildAvaloniaApp()`(`UseSkia()` + `UseHeadlessDrawing = false`)起会话(D-16)。
- **标题栏明暗切换不落盘(收尾时发现,D-17)**:月牙钮只换主题不写 `ui_dark`,而设置页加载以配置为准 → 切深色后一打开设置页就被改回浅色,重启也不记得(此前深色冒烟的 settings 帧实为浅色即此)。`MainWindow.ToggleTheme` 照 Windows `PushDarkAsync` 经 `save_settings` 写回;`SmokeRunner` 的明暗改为先写进内存配置再构造窗口。新增 `ThemeToggleTests`(修前红、修后绿)。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;`dotnet test` 连续 3 次 **127 通过 / 1 跳过 / 0 失败**;冒烟 8 页 + 3 深色页全部出图,日志 WARN/ERROR 0 行(深色 settings 帧现为深色);真实 `config.json` / `accounts.json` 修改时间未变。
- **环境注意(Windows 开发机)**:`D:\项目\tipcl` 带可继承的**低完整性标签**(沙箱所设),仓库里构建出的 exe(`testhost.exe`、`TipCL.App.exe`)一律以低完整性启动、写不了 `%TEMP%` → 普通终端里直接 `dotnet test` 会全红(`TestIsolation` 建目录被拒)。规避:`dotnet test ... -- RunConfiguration.DotNetHostPath=<dotnet.exe 绝对路径>`;冒烟用 `dotnet <TipCL.App.dll> --smoke`。

### 2026-11-12 M4-H P1 下载页六分段 + CatalogPage(移植代理)

- **缺口**:下载页 Mod / 整合包 / 数据包 / 资源包 / 光影 / 世界 六分段此前全是占位空态(「该分段内容将在目录页移植后提供」),目录页整文件缺失。
- **页面**:新增 `Pages/Download/CatalogPage.cs`(移植 Windows `Pages/CatalogPage.cs`,1309 行)+ `Pages/Download/CatalogModels.cs`(CatalogKind 六类别 / CatalogItem / CatalogFile / ModEntry / ModsTarget / SaveRow + `CatalogFmt.Downloads`);新增 `Common/ThumbTile.cs`(方形缩略图块)。
  - 三态:**搜索下载 / 已安装 / 收藏**;筛选:来源(全部·Modrinth·CurseForge)/ 类型 / 游戏版本 / 实例 / 已装于版本;搜索框 320ms 防抖 + 回车即时搜 + 9s 超时兜底(超时只提示,不丢结果)。
  - 行操作:结果卡(缩略图 + 名称/作者/下载量/描述/标签 + 收藏星 + 安装)、已装行(启停开关 / 删除 / 导出 / 移除整合包标记)、顶栏「链接安装 / 导入本地文件 / 检查更新 / 全部导出 / 重置条件 / 刷新」。
  - 安装流程:版本文件对话框(游戏版本 + 加载器双筛选;取消 / 安装最新 / 安装所选)→ 数据包问「装进哪个存档」→ 世界解压到实例 saves → 起后台任务并跳「任务」页。
  - 剪贴板 Modrinth / CurseForge 链接自动识别(照 Windows `SniffClipboard`)。
- **Core 补搬**:`Core/Launcher/Modpack.cs`(1843 行,整合包安装引擎)+ `Core/Launcher/ModUpdate.cs`(312 行,模组更新检查),均纯 C#、无 WPF/Win32 依赖;`CatalogFiles._hit_row` 补 `icon_url` / `website_url`(结果卡缩略图与「打开介绍页」要用)。
- **Api 契约 +33**:`search_mods|modpacks|datapacks|resourcepacks|shaders|worlds`、`list_catalog_files`、`install_mod|shader|resourcepack|datapack|world|modpack`(后台任务,返回 task_id)、`get_installed_mods|modpacks|datapacks`、`delete_mod|datapack|modpack`、`get_mods_targets`、`open_mods_folder|open_global_mods`、`catalog_favorites|toggle_favorite`、`default_export_dir|remember_export_dir|export_content|export_contents`、`check_mod_updates`、`list_global_mods|set_global_mod_enabled`、`wait_task`;`enable_mod / disable_mod / delete_mod / get_installed_mod_entries / get_installed_resourcepacks / get_installed_shaders` 一并支持 `version`(指向隔离版本的目录)。
- **冒烟基建**:`SMOKE_SEG=1..6` 让无头冒烟停在下载页某个目录分段(配套新增 `DownloadPage.SelectSegment(int)` 与 `MainWindow.CurrentPage`)。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;`dotnet test` **134 通过 / 1 跳过 / 0 失败**(新增 `CatalogApiTests` 7 项:六类别契约表、六种页面构造、分段宿主、已装模组启停删、数据包删、收藏往返、导出单件+批量);冒烟八帧(六分段 + 原版分段 + 深色资源包)全部出图,六个分段均拉到并渲染真实搜索结果,日志 WARN/ERROR 0 行;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间未变。
- **遗留**:(1)「导入本地文件」只支持单文件选择(Windows 支持多选 + 拖放安装,Linux 侧无 FileDrop 服务);(2)数据包「装进存档」只把存档名交给 Core,落盘位置未与 Windows 逐路径核对;(3)整合包/世界的完整安装链路未在真机跑通(需联网 + Ubuntu 盒子)。

### 2026-11-12 M4-H P2 版本管理页 + 版本设置/模组/存档对话框(移植代理)

- **缺口**:Windows NavDefs 的 "instance"(标题「版本管理」)整页缺失——启动页版本浮层的「管理」点了没反应;版本设置 / 模组管理 / 存档管理 / 全局模组四个对话框全缺。
- **页面**:新增 `Pages/Version/VersionManagePage.cs`(移植 Windows 1110 行:左栏文件夹列表卡 + 右栏按来源分组的版本卡(收藏 / Fabric / Forge / Quilt / NeoForge / OptiFine / LiteLoader / 原版 / 不常用 / 隐藏),组可折叠并记住折叠态;行内收藏星、隔离开关、卸载、版本设置;双击启动;版本右键菜单 9 项;文件夹右键菜单 8 项)。
- **对话框**:`Pages/Version/VersionSetupDialog.cs`(14 个字段:隔离 / 内存 / JVM / GC / 直连 / 端口 / 启动前命令与等待 / 退出后命令 / 窗口标题与模式 / 绑定账号 / 统一通行证 / 隐藏)、`Pages/Version/ModsDialog.cs`(目标目录切换 + 启停 / 删除 + 导入 jar + 勾选式更新 + 全局模组入口,含 `CheckUpdatesAsync`)、`Pages/Version/SavesDialog.cs`(存档 备份 / 导出 / 打开 / 装数据包 / 删除 + 备份列表 还原·删除 + 截图·崩溃报告·日志)、`Pages/Version/GlobalModsDialog.cs`。
- **接线**:`MainWindow.GetPage("instance")`;`MainWindow.PreferLaunch(inst, ver)` + `LaunchPage.Prefer(...)`(照 Windows PreferInstance:预选实例与版本后切启动页);启动页实例浮层补「管理」按钮(照 Windows ManageLink);新增共用件 `Pages/Layout/ContextMenuFx.cs`、`Dlg.Panel`(只有「关闭」的交互面板)、`Dlg.Choose`(多分支选择对话框)。
- **Api 契约 +31**:`get_version_settings / save_version_settings / get·set·toggle_version_isolation / rename_version / copy_version / hide_version / open_version_folder / repair_version / export_launch_script / export_modpack / start_mod_updates / apply_mod_update / get_accounts / instance_java_label / game_root_name / game_root_path / open_media / detect_official_launcher / official_launcher_dir / scan_official_versions / migrate_official_launcher / delete_save / open_save / export_save / install_datapack_into_save / list_media / backup_save / list_save_backups / restore_save_backup / delete_save_backup / get_saves_targets`;`build_launch_command` 抽出共用实现供导出启动脚本复用。
- **平台适配**:`export_launch_script` 在 Linux 侧写可执行 `#!/bin/sh` 脚本(Windows 写 .bat,同一调用链);`create_desktop_shortcut` 不移植(理由见 D-19)。
- **验收**:Debug / Release 全量重编 0 警告 0 错误;`dotnet test` 连续 3 次 **141 通过 / 1 跳过 / 0 失败**(新增 `VersionManageTests` 7 项:版本设置往返+落盘+版本行带出、隔离切换、重命名·复制·隐藏、Java 标签与游戏根、存档目标与媒体、页面构造、外壳导航到 instance);冒烟:版本管理页明暗两帧 + 启动页回归帧出图,日志 WARN/ERROR 0 行;真实 `config.json` 修改时间未变。
- **遗留**:(1)折叠态与版本收藏在 Windows 落 wpf-ui.json(UiPrefs),Linux 侧 UiPrefs 未落地 → 先进程内静态表;(2)「创建桌面快捷方式」不呈现(启动器无 `--launch` CLI,做了也是死按钮);(3)`export_launch_script` 产出的 .sh 未在真机执行验证(需 Ubuntu 盒子)。

### 2026-11-12 M4-H P3 Java 子页真实化(移植代理)

- **缺口**:设置页内层导航第 3 项(Java)只有一个「扫描 + 手动添加 + 设为默认」的空壳——缺 Windows `JavaPage.cs` 的下载卡、发行版选择、实例默认区与已检测列表。
- **落地**:按 Windows `Pages/JavaPage.cs`(413 行)重写 `Pages/Settings/SettingsSubs.cs` 的 `JavaView`:
  - 头部操作区(计数 / 刷新 / 扫描系统 Java)改挂到子视图标题行右列(**修掉重复标题**——`SettingsSubView` 基类已给出标题与副标题,另插一个 `UiClass.Section` 会出现两个「Java」);
  - 「下载新运行时」卡:发行版下拉(`java_vendor_list` + `java_vendor_label`)+ 5 张下载卡(Java 8 / 11 / 17 / 21 / 25,含各自适用版本说明);
  - 「实例默认」卡:实例下拉 / 默认 Java 下拉(`java_combo_options` + `java_combo_label_for`)/ 自定义路径 + 「用这个路径」(`normalize_java_pref` 先归一)/ 当前记录行(`instance_java_label`);
  - 「已检测列表」:大号 major 方块 + 名称 + mono 路径 + 设为默认 / 给本实例 / 打开所在目录;任务完成后(`OnEvent finished` 且标题含 Java)自动重载。
- **Api 契约 +4**:`java_vendor_list`、`java_vendor_label`、`download_java`(adoptium 走 `Java.InstallAdoptium`,其它发行版转 `install_java`)、`install_java`(`Java.InstallJavaVendor`),都是后台任务 + 立刻返回 task_id。
- **冒烟基建**:新增 `SMOKE_SETTINGS_TAB=0..6` 让无头冒烟停在设置页某个内层导航项(配套 `SettingsPage.SelectTab`)。
- **顺带修掉一类静默失效**:`CallAsync<List<PyDict>>` / `TryCallAsync<List<PyDict>>` 会因为 `Coerce` 把 `List<object>` 反序列化成 `List<PyDict>` 失败而**整体回默认值**(不报错)——`java_combo_options` 与 `get_java_list` 两处中招(前者会让「选择 Java」对话框直接显示「没找到 Java」)。全部改成 `List<object?>` + `OfType<PyDict>()`,并加测试锁住 `java_combo_options` 的形状。
- **验收**:Debug / Release 全量重编 0 警告 0 错误;`dotnet test` **145 通过 / 1 跳过 / 0 失败**(新增 `JavaPageTests` 4 项:发行版列表与标签、Java 列表行字段、自动选择首项、设置页 Java 内层项切换);冒烟:Java 页明暗两帧 + 版本管理页回归帧出图,日志 WARN/ERROR 0 行。
- **遗留**:Java 下载(走网络下载几百 MB 运行时)未在真机跑通;「打开所在目录」在 Linux 上交给 `xdg-open`。

### 2026-11-12 M4-H P4 反馈独立页 + 首启向导 + 崩溃界面(移植代理)

- **缺口**:`FeedbackPage` / `FeedbackConsent` / `FirstRunWizard` / `CrashUi` 四个文件全缺;设置页「反馈与关于」是一张内联提交卡,没有提交历史与帮助文章;游戏崩溃只在任务卡里显示一行错误。
- **反馈页**:新增 `Pages/Feedback/FeedbackView.cs`(挂设置页内层导航第 6 项,替换原内联卡):提交反馈(类型 / 标题 / 正文 / 联系方式 / 附带系统信息 / 附件)+ 我提交过的(历史,含状态标签)+ 常见问题(搜索 + 点标题展开,`help_articles`/`help_article`)+ 关于(版本 / 数据目录 / 重新运行向导)。提交链路沿用 M4-F 打通的两道门:同意门(`feedback_has_consent` → 说明 → `feedback_consent`)→ `submit_feedback` → **把服务器原话显示出来**(403/400 可见)。
- **同意门纯逻辑**:新增 `Common/FeedbackConsent.cs`(`Raw` / `ParseRaw` / `ReadRaw` / `ShouldAsk` / `MaybeAskAsync`),照 Windows 语义:**config 文件里没有 `feedback_consent` 键才问一次**(文件优先于后端值),问过就不再打扰;Windows 那份 CLI 自检用例表搬成了 xunit。
- **首启向导**:新增 `Pages/Feedback/FirstRunWizard.cs`(4 步:说明 / 游戏目录与下载源 / 默认内存与隔离 / 容易错过的功能),`MaybeShowAsync` 按 `first_run` 决定是否弹;走完写回 `download_source` / `default_memory_mb` / `default_isolation` / `first_run`,「重新运行向导」也能手动再跑。启动顺序照 Windows:先向导,再同意门(`App.OnFrameworkInitializationCompleted`;`--smoke` 下不打扰无头截图)。
- **崩溃界面**:新增 `Pages/Feedback/CrashUi.cs` —— 标题 / 摘要 / 退出码+提示 / 帮助 / 详情日志 + 报告自带修复动作按钮 + 打开日志文件 / 导出报告 / 上传给开发者 / 附说明反馈 / 复制全文;返回「重新启动」时外壳重跑该版本。接线:Core 抛 `GameCrashError` 时 `InProcessApi` 缓存报告(按 task_id,最多 40 份)并发 `crash` 事件,`MainWindow` 订阅后弹界面(照 Windows 的 `crash` event + CrashUi)。
- **Api 契约 +16**:`submit_feedback`(归一成 `{ok,message,id}`)、`help_articles` / `help_article`(标题本地化)、`collect_sysinfo` / `sysinfo_text`、`stash_upload`(base64 → `$TIPCL_HOME/uploads`)、`get_crash` / `export_crash_report` / `open_crash_file` / `apply_crash_action`(8 个分支)/ `submit_crash_report` / `submit_crash_feedback`、`set_game_dir`(写测试后落 `instances_dir`)。
- **降级项**:Windows 的「交给 AI 修复」依赖 AiFixWindow(P5 AI 子系统),Linux 侧暂不呈现(不做死按钮);`Dlg.Layer` 自绘浮层 → `Dlg.OpenPanel` 非模态窗口。
- **验收**:Debug / Release 全量重编 0 警告 0 错误;`dotnet test` **155 通过 / 1 跳过 / 0 失败**(新增 `FeedbackConsentTests` 4 项 + `FeedbackApiTests` 5 项:帮助文章、系统信息、附件落盘与非法 base64、崩溃动作表与 bump_memory、get_crash 空态、配置键存在);冒烟:反馈页明暗两帧出图,日志 WARN/ERROR 0 行;真实 config.json 修改时间未变。
- **遗留**:(1)`CrashUi` 只在游戏异常退出路径上有真实数据,需真机跑一次崩溃复现(需 Ubuntu 盒子/真实游戏);(2)首启向导与同意门在冒烟里被 `--smoke` 跳过,真机首次启动才走;(3)「交给 AI 修复」等 P5 落地后补。

### 2026-11-12 M4-H P5(部分完成)AI 对话子系统 · Markdown 链 + 对话页(移植代理)

- **已完成**:
  - **Markdown 解析链**(从 Windows `Pages/Ai/Md*.cs` 原样搬运,纯 C#):`MdBlockKind / MdBlock / MdInlineKind / MdInline / MdParser`(465 行,块级:标题·段落·有序/无序列表·引用·代码围栏·表格·分隔线;行内:粗体·斜体·删除线·行内码·链接·换行;转义与 `PlainText` 扁平化)。
  - **`Pages/Ai/MdView.cs`**:Avalonia 渲染器(Windows 是 WPF `RichTextBox`/`FlowDocument`,Avalonia 没有对应物)→ 段落用 `TextBlock.Inlines`(Run/Bold/Italic/Span+TextDecorations/LineBreak),列表按深度缩进、引用带左边框、代码块深底 + 语言标签 + 复制钮 + 横向滚动、表格用 `Grid` 并支持左/中/右对齐;`SetMarkdown(text, live)` 带 80ms 节流(流式输出用)。
  - **`Pages/Ai/AiBubble.cs`**:气泡(角色头像 + 名字 + Markdown 正文 + 复制 + 思考折叠块)。
  - **`Pages/Ai/ChatInput.cs`**:输入区(多行 / Enter 发送 / Shift+Enter 换行 / 发送·停止切换 / 提示行)。
  - **`Pages/Ai/AiPage.cs`**:真实对话页 —— 头部(接入方式 · 模型 + AI 设置 + 清空对话)、消息列表、空态 + 4 条常用提问建议、流式增量写入最后一个气泡、`<think>…</think>` 收进折叠块、停止、错误提示、未配置时给引导文案。`GetPage("ai")` 由 `PlaceholderAi` 换成 `AiPage`(标题栏 AI 药丸钮终于有落点)。
- **测试**:`MdParserTests` 10 项(标题 / 段落换行 / 列表深度与起始序号 / 引用递归 / 代码围栏与 `~~~` / 表格对齐与参差补齐 / 分隔线 / 行内六种 + 转义 + 合并 / 空输入 / MdView 真渲染);`AiPageTests` 3 项(页面构造、外壳导航到 ai、端点键 mode/model/url)。测试可见性:给 `TipCL.App` 加 `InternalsVisibleTo("TipCL.Tests")`(与 Core 同款,只放宽可见性,见 D-22)。
- **顺手修掉的缺陷**:`AiPage` 起初按 `label`/`configured` 读端点,而 `Client.ResolveEndpoint` 真实返回的是 `mode`/`model`/`url` → 头部永远显示「未配置」;已按真实键改写并在无端点时兜底(`AIClientError` → null → 显示引导)。另把 `ThemeToggleTests.SavedDark` 改成带重试读取(本机 Defender 偶发占锁会让单次读拿到半截文件,曾两次把环境噪声报成失败)。
- **验收**:Debug / Release 全量重编 0 警告 0 错误;`dotnet test` 连续 3 次 **169 通过 / 1 跳过 / 0 失败**;冒烟 AI 页明暗两帧出图,日志 WARN/ERROR 0 行。
- **遗留(P5 剩余项,下一轮继续)**:
  1. **工具调用链**:`ToolLine` / `ToolState` / `StepGroup` / `ChatInput` 的工具状态、`AiChatOps` 的工具卡呈现;Core 侧 `Launcher/Ai/Agent|Tools|ToolCall|ToolMeta` 尚未搬。
  2. **权限与确认**:`AiPermissionPanel` / `ConfirmCard` / `AskBlock` / `AskCard`(ask_user 结构化选择题)、权限模式(plan/edit/auto…)、风险分级 `AiRisk`。
  3. **计划与任务卡**:`PlanCard` / `TaskCard`。
  4. **上下文与自检**:`AiSelfTest`、`AiUiText`、会话列表与记忆面板(`Launcher/Ai` 的 Store/Checkpoint/Rewind/Memory 已搬一部分)。
  5. **视觉细节**:`AiIcons`(Windows 的 SVG 图标集)、AiViewStrip(插件 AI 视图条,与 P6 一起做)。
  6. 未接:模型切换下拉、附件/图片输入(`AiPage.Images.cs`)、Markdown 里的链接点击(Avalonia 的 `Span` 不是控件,没有 Click/ToolTip → 链接目前只有主题色 + 下划线)。

### 2026-11-12 M4-H P7 + P8 收尾:Services 逐项判定 + 全页冒烟矩阵 + PARITY 对齐(移植代理)

- **P7 Services 视觉/交互件逐项判定**(结论写进 `docs/PARITY.md` §5,不移植的写明理由):
  - **不移植**:`SPanel`(Avalonia 的 StackPanel/WrapPanel 已覆盖)、`SmoothScroll`(无等价的 OffsetProperty 动画挂点,收益低于风险)、`SideFrost/SideFrostEx`(v2 外壳没有侧栏)、`WebViewHost` 三件 871 行(**Linux 没有 WebView2 等价宿主,引 CEF/WebKitGTK 属依赖白名单外**)、`Backdrop`(窗口级亚克力是 Win32 DwmSetWindowAttribute,桌面合成器决定)、`ImeGuard`(Avalonia 自处理 IME)。
  - **已有等价物**:`LucideAssets/Lucide` → `Common/IconLib.cs`(51 个语义键的矢量 Path);`PhoneSyncPanel` → 设置页手机同步卡;`Wallpaper` → 启动页静态背景 + 遮罩(B1),mp4/轮播不做。
  - **部分**:`FileDrop/FileKinds` → 目录页用「链接安装 / 导入本地文件」替代,统一拖放入口记为遗留。
- **P8 决策件对齐**:`DashCard/DashLayout` 数据模型已在 `Pages/Library/DashModels.cs`;**`DashHost` 画布宿主不移植** —— 核查确认 Windows v2 的 `LaunchPage` 只 `new DashHost()` + `RefreshThemeVisuals()`,**从未把 `_dash` 加进可视树**,属死代码。
- **PARITY 收尾**:关键缺口汇总里两条早已完成的项(外壳 IA、任务页)改写成「已完成」并注明 v1/v2 设计线;AI 小节标题与说明更新为「部分完成」并列清单;Dash 行改为 🔷 并写明宿主不移植的理由。
- **全页冒烟矩阵(Release 产物)**:浅色 10 页(`launch / library / download / plugins / settings / tasks / account / multiplayer / ai / instance`)+ 深色 6 页(`launch / library / download / settings / ai / instance`)全部 **exit=0 且出图**,`_cmp/logs` 当日日志 **WARN/ERROR 0 行**;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间仍是 `2026-11-08 17:13:58`。
- **清理**:删掉已无引用的 `Pages/PlaceholderAi.cs`(AI 页真实化后它成了死代码;对照 Windows 也没有这个文件)。
- **验收**:Debug / Release 全量重编 0 警告 0 错误;`dotnet test` 连续 3 次 **169 通过 / 1 跳过 / 0 失败**。
- **仍未完成(留给下一轮,顺序即优先级)**:P5 剩余(AI 工具调用链 / 权限确认与 ask_user 卡 / 计划卡与任务卡 / 自检 / 图片输入 / AiIcons / AiViewStrip)、P6 插件宿主全链(市场·已安装·设置·开发者四分段拆分、PluginActionBar/Overlays/DashCards/Events/PluginUi、MainWindow.Plugins)、P7 的拖放入口、P8 的插件动态顶部页签。
- **销账(2026-11-14 补,linux-finalize)**:上面这四项在**后续两棒内全部关闭** —— P5 剩余见本文件「M4-H P5(主体完成)AI 工具链 + 权限 + 三张卡 + 自检 + 图片输入 + AiFixWindow」小节;P6 插件宿主全链与 P7 统一拖放入口见「M4-H P6 + P7 + P5 尾巴」小节;P8 插件动态顶部页签见 `docs/PARITY.md` §2 的「`Shell/TitleBar.SetPluginTabs` + `MainWindow.SyncPluginTabs`(2026-11-12 P8)」一行。本节保留原样留档,**不要再把它当未完成项引用**。

### 2026-11-12 M4-H P3.5 桌面快捷方式 + CLI 入口(移植代理;用户复核否决了上一棒「不移植」的裁决)

- **背景(参考实现缺陷)**:Windows `Core/Launcher/Shortcut.cs:79` 生成的目标参数是 `-i <实例> launch <版本> [--account X|--username Y]`,该文件甚至**自带 `_create_linux` 分支**(Shortcut.cs:180)会写 `.desktop`;但整个 Windows 工程**没有任何地方消费这些参数**——`App.xaml.cs` 的 `OnStartup` 只认 `--smoke/--shot/--nav-dump/--ime-check/--i18n-check/--consent-check/--ai-ui-selftest`,全仓库搜 `"-i"` 只有 Shortcut.cs 那一处。即 **Windows 的「创建桌面快捷方式」本身就是坏的**(双击只开启动器,不启动那个版本)。Linux 侧本轮把它真的做通。
- **Core**:新增 `src/TipCL.Core/Launcher/Shortcut.cs`(移植参考版,只保留 Linux/macOS 分支)+ `src/TipCL.Core/Launcher/ShortcutIcon.cs`(程序化生成 128×128 PNG 图标,自带最小 PNG 编码器,只依赖 `System.IO.Compression.ZLibStream`)。修掉参考版自带 Linux 分支的两个缺陷:`Chmod755` 是空方法(.desktop 无可执行位)、`Path=`/`Icon=`/`Exec=` 直接沿用 Windows 反斜杠路径;另补 XDG 桌面目录(`$XDG_DESKTOP_DIR` → `~/.config/user-dirs.dirs` → 候选目录)与真实图标文件。
- **CLI 入口**:`src/TipCL.App/Session/CommandLine.cs` 实现 `-i <实例> launch <版本> [--account X|--username Y]`(另接受 `--force` / `--print-command`),`Program.cs` 在 `--smoke` 之后接上,**走与 UI 完全相同的启动链路**(`LaunchCore.RunAsync`,与 `launch_game` 同一个方法),日志与崩溃回传打到 stdout,退出码:0 正常 / 3 启动失败或崩溃 / 4 用法错误。参数形状与 `Shortcut.LaunchArgs` 的输出严格对齐并加测试锁定。
- **UI**:版本管理页版本右键菜单恢复「创建桌面快捷方式」(已存在时变为「删除桌面快捷方式」),成功后把 `.desktop` 路径弹给用户(照 Windows `VersionManagePage.cs:869` 的 Alert 文案)。
- **Api 契约 +2**(名字以 Windows `BackendApi.cs:1099` 为准):`create_desktop_shortcut(instance, version, username?, account?, name?)` → 返回 `.desktop` 绝对路径;`delete_desktop_shortcut(name)` → `{ok, path}`。
- **测试**(`tests/TipCL.Tests/App/ShortcutTests.cs`,`ShortcutTests` 12 项):.desktop 内容逐键断言(首行/Type/Name/Comment/Terminal/Categories/Exec 尾部 4 参严格等于 `-i <实例> launch <版本>`/Path/Icon 且 Icon 文件真实存在且是合法 PNG)、可执行位、**临时 HOME 下真实生成再清理**、XDG 目录重定向、缺版本抛 `ShortcutError`、删除往返与「再删一次 ok=false」、PNG 头与尺寸、CLI 解析形状与坏用法、`--print-command`、未知实例退出码 3、以及**端到端**:照着 .desktop 里那条命令行跑 CLI,用假 java 记录收到的参数,断言真的把版本启动起来。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;`dotnet test` **181 通过 / 1 跳过 / 0 失败**(169 → 181,新增 12);冒烟(版本管理页)exit=0 出图、日志 WARN/ERROR 0 行(`_cmp/logs/tipcl-20261112.log`);`--smoke` 优先级未破坏(带 `-i foo launch 1.0` 仍走冒烟);进程外 CLI 实测:缺参数 exit=4、未知实例 exit=3(**该结论当时判错了**:这个 3 其实来自「没有离线账号」,未知实例根本没被拒绝;已在本轮 P0 修成 exit=4 + 明确原因)(把预检原因原样打出来)、`--print-command` exit=0 且回显 `-i foo launch 1.0`;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间仍是 `2026-11-08 17:13:58.504`。
- **遗留**:`.desktop` 未经真机(Ubuntu 桌面双击)验证,需盒子;`Icon=` 用的是程序化生成的 PNG(`$TIPCL_HOME/tipcl.png`)而不是 .ico 风格的多尺寸图标;`TIPCL_SHORTCUT_POSIX=1` 是把「Windows 开发机上跑 Linux 分支」这条测试路径打开用的开关(见 D-23),仅影响 Shortcut 的路径判定。
### 2026-11-12 M4-H P5(主体完成)AI 工具链 + 权限 + 三张卡 + 自检 + 图片输入 + AiFixWindow(移植代理)

- **背景**:上一棒把「对话能跑起来」做实了(Markdown 链 / 气泡 / 输入区 / 流式),本轮把 AI 子系统的**行为层**补齐:工具调用、权限确认、结构化选择题、计划卡、任务卡、崩溃修复、自检、图片输入。参考版的核心 Agent 在 Python 侧(约 8000 行,依赖 Mcp/Checkpoint/Compact/Store 等 20 余个模块),Linux 侧没有 Python 桥,故按同一批**工具名**与**事件名**在进程内重实现,而不是照搬那套依赖。
- **Core**:新增 `Launcher/Ai/AiToolTypes.cs`(ToolMetaInfo / ToolMeta / ToolCall / ToolCallStatus)、`AiData.cs`(系统提示词逐字照搬 + 关键词工具表)、`Tools.cs`(34 个工具的 schema、标签、参数解析、错误码)、`ToolRunner.cs`(工具执行 + 权限裁决)、`AiAgent.cs`(带工具的会话循环)、`AiUiText.cs`(界面文案小工具)、`AiRisk.cs`、`AiMemory.cs`(remember/forget 落 `$TIPCL_HOME/ai-memory.json`)、`AiFixChat.cs`(崩溃修复开场上下文)、`AiSelfTest.cs`、`Conflict.cs`(从参考版原样搬,供 scan_mod_conflicts/inspect_mod)。
- **工具集口径**:名字与 schema 与 Windows 版一致(`ask_user / get_launcher_state / list_instances / list_installed_versions / search_* / list_mods / get_java_list / diagnose_launch / scan_mod_conflicts / inspect_mod / list_mod_configs / read_mod_config / write_mod_config / install_game / install_mod / install_modpack / install_shader / install_resourcepack / install_datapack / install_world / download_java / launch_game / create_instance / delete_instance / delete_mod / disable_mod / enable_mod / update_plan / remember / forget`),**Linux 没落地的能力(tune_jvm / backup_save / dispatch_subagent / read_artifact / MCP 工具)不写进表**,避免出现「点了报未知工具」的假条目。
- **权限**:五档与 Windows 同键同值(`config.json` 的 `ai_permission_mode`:default/acceptEdits/plan/yolo/custom);自定义规则 `ai_permission_rules` 也共用键。裁决顺序:自定义规则 → 只读直接允许 → 档位(plan 拒写、yolo 全允许、acceptEdits 只在删除类问)。删除类工具不提供「本对话都允许」(照参考版)。
- **事件链**:`delta / think / tool / tool_done / status / error / done` + `update_plan`/任务卡回调;页面按事件渲染步骤组、计划卡、任务卡、确认卡、选择题卡。
- **App 件**:`AiIcons`(参考版 25 个 SVG 常量 + 工具图标映射)、`ToolLine`/`StepGroup`(步骤行与折叠组,含进度条/失败计数/「用时」)、`AskCard`+`AskBlock`(单选/多选/「其他」补充)、`PlanCard`、`TaskCard`(完成给「启动游戏/打开文件夹」、失败给「重试」)、`ConfirmCard`(风险标签 + 预览 + 允许/本对话都允许/拒绝)、`AiPermissionPanel`(五档 + 规则增删)、`AiImages`(选图/粘贴/拖入,最多 4 张)、`AiFixView`(崩溃修复会话)。
- **`AiPage` 重写**:带工具的会话循环(同一 `_history` 跨轮保留 assistant/tool 消息)、步骤组/计划卡/任务卡渲染、底部停靠区放确认与选择题、图片附件行、权限档位标签。
- **崩溃界面接线**:`CrashUi` 的「交给 AI 修复」按钮(上一棒因缺 AiFixWindow 而暂缺)现在打开 `AiFixView`(Core 的 `AiFixChat.BuildCrashContext` 把实例/版本/退出码/摘要/详情/日志文件与「自己有工具、别拿没接口当借口、能修就动手」的指令一起给模型)。
- **自检**:`AiSelfTest.VerifyAsync` 32 项纯逻辑/功能检查(工具表、参数解析、风险分级、文案、选择题归一化、权限档位裁决、只读工具执行、写工具无确认被拒、未知工具、崩溃上下文、会话可构造),`--ai-selftest` 的 CLI 入口**尚未接**(当前由 xunit `SelfTest_AllChecksPass` 覆盖);参考版那个 WPF 界面自检无法照搬。
- **测试**(`tests/TipCL.Tests/App/AiToolsTests.cs` 15 项):自检全绿、schema 与元信息一一对应、关键词选工具、只读直接跑/写工具无确认被拒/「都允许」只问一次、权限档位与自定义规则、任务回调、计划工具、ask_user 归一化与答案回填、文案工具、崩溃上下文、卡片构造、图片附件限制。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;`dotnet test` **196 通过 / 1 跳过 / 0 失败**(181 → 196,新增 15 项);P5 收尾时复跑**全页冒烟矩阵:浅色 10 页 + 深色 10 页共 20 次会话全部 exit=0 出图**,11:30 之后日志 **WARN/ERROR 0 行**;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间仍是 `2026-11-08 17:13:58.504`。
- **遗留**:(1)真模型端到端未跑(需要真实 API key,属对外动作);(2)`--ai-selftest` CLI 未接;(3)会话记忆面板 / 上下文占用环 / 斜杠命令补全 / 附件预览缩略图未做;(4)`AiUiText` 与 `ToolRunner` 的权限判定尚无 Windows 侧对照数据(参考版在 Python 侧),按语义对齐而非逐行对照。
### 2026-11-12 M4-H P6 + P7 + P5 尾巴:插件宿主全链 + 统一拖放入口 + 自检入口(移植代理)

- **P0(主 agent 复核 A 节:CLI 未拒绝不存在的实例)**:现状复现成功 —— `-i bogus_inst launch 26.3` 与 `-i .minecraft ...` 输出逐行相同,**exit=3 来自「没有离线账号」**(与复核结论一致)。
  - 根因:`InstancesApi.EnsureInstance` 对未知名字「目录不存在就 `Create()`」;单根模式下 `Instances.ResolveName` 还会把未知名字直接吞成根实例。
  - 修法:**只在 CLI 入口**加前置校验(新增 `InstancesApi.FindInstance`,只查不改、不吞名字),不存在时打印「没有这个实例:<名字>」并以 `CliExit.Usage`(4)退出;`EnsureInstance` 的「不存在就创建」语义未动(安装/导入流程依赖它)。`--print-command` 也走同一校验(打印出来的命令必须是真能跑的)。
  - 实测:未知实例 **exit=4** 且不创建实例目录;`-i .minecraft launch 26.3 --print-command` 仍 exit=0;`-i` 单独出现 **exit=4**(原本就是 4,现在有测试锁死)。
  - 测试:`Cli_UnknownInstance_ExitsWithUsage`(断言 exit=4 + 输出含中文原因 + 目录未被创建)、`Cli_MissingInstanceValue_ExitsWithUsage`、`Cli_UnknownInstance_PrintOnly_AlsoFails`,替换掉旧那条「只要非零码就行」的用例。
  - 顺手清掉一个真实的编译警告(`AiToolsTests` xUnit2012),本轮 Debug/Release 均为 0 警告 0 错误。
- **P6 判定表(先判定再动手)**:`docs/PARITY.md` 新增 **§7 插件宿主全链逐项判定**,覆盖页面 11 件 + Core 17 件,逐项给「行数 / 结论 / 依据」。总判定:**文件级能力全真做;需要在本进程里跑插件代码或渲染插件网页的那一半不移植并写明理由**。
  - **更正一条前提**:简报里「DotNet 插件通常可以真做出来」不成立 —— SDK 契约 `TipCL.Plugins.*` 定义在 **net48 的 `TipCL` 程序集**里(`TipCL.csproj: AssemblyName=TipCL; TargetFramework=net48`),界面工厂签名是 `System.Windows.FrameworkElement`(`Sdk/PluginSdk.cs:4/481`)。Linux 侧既引用不到也不能加载按该契约编译的二进制,「真做」只能另立一套**不兼容**的新 SDK(没有现成插件可用),故判不移植。
  - **修掉一处假成功**:旧 `PluginHost.Start` 对 .NET 插件只做一次 `Assembly.LoadFrom` 校验就把状态标成 running(插件的 `Apply` 从未被调用)。现在 Node / .NET 两条路都返回 `ok=false` + 具体原因;启用开关改为「落盘 enabled + 回传 `runnable=false` + reason」,页面启用时用警告 Toast 如实说明。
- **P6 落地(文件级真做)**:
  - **Core 新增 `Plugins/PluginInstaller.cs`**:镜像候选下载 → sha256 → 包内清单 id/version 与索引一致 → engines(`SemVer.Satisfies(APP_VERSION, range)`)→ 依赖检查 → 解压 `.staging/<id>` → 旧版挪 `.backup/<id>` → 原子替换 → 写 `plugins.json` → 失败回滚。**去掉两步**:`npm install`(无 Node)与宿主加载(`SwapAndLoad`)。
  - `Plugins/PluginHost.cs`:新增 `Installer / InstallFromMarket / InstallLocal / Uninstall / Reload / SetEnabled / NoRuntimeReason`;`PluginMarket.ExtractWithPrefix` 由 private 改 public 复用(不再有第二份解压实现)。
  - **插件页四分段拆分**:`Pages/Plugins/PluginsPage.cs`(983 行单文件)→ `PluginsPage.cs` + `.Market/.Installed/.Settings/.Dev.cs`,与 Windows 同名同分段。
  - **市场分段**:改用 `PluginMarket.Rows`(带 installed/updatable/permissionRows),安装/更新按钮**真的装**(未审核门 → 权限确认 → 后台安装 → 刷新);市场地址读取失败会在搜索栏旁如实显示条数。
  - **已安装分段**:启停走 `SetEnabled`(如实提示)、卸载走 `PluginInstaller`(可选删数据)、新增「权限」面板与「从市场更新」;页顶固定一条「Linux 版没有插件运行时」的说明,不把这件事埋在开发者分段里。
  - **设置分段**:按 manifest 的 `config`(string/boolean/integer/number/enum)自动生成表单,值经 `PluginManifest.CoerceConfig` 校验后落 `plugins.json`;`secret` 与 `contributes.credentials` **不呈现**(凭据只有插件进程会读,且 Linux 无 SecretStore 实现)。
  - **开发者分段**:本地 zip/文件夹安装与开发链接改走 `PluginInstaller`(同一条暂存+原子替换链);运行环境卡如实写「Node 无宿主 / .NET 契约是 WPF / 无内置网页视图 / 文件管理可用」;删掉「添加供应商」假按钮(参考版那个列表由插件宿主消费)。
  - **壳侧与页面宿主**:新增 `Pages/Plugins/PluginUi.cs`(界面贡献快照 + `Changed`)、`Pages/Plugins/PluginHostPage.cs`(`plugin:` 页面);`Shell/MainWindow` 新增 `HookPlugins/RefreshPluginUi/OnPluginUiChanged/SyncPluginTabs` 与 `plugin:` 页面路由;**P8 动态顶部页签**由 `TitleBar.SetPluginTabs` 落地(`group:"top"` 按 Order 追加在 5 个内置页签之后)。
- **P7 统一拖放入口**:新增 `Common/FileDrop.cs` + `Common/FileKinds.cs`(对齐 Windows `Services/FileDrop` + `FileKinds`,kind 常量/文案/`Verdict` 形状一致):窗口级兜底(`MainWindow`)+ 目录页(带实例上下文)+ 插件页(偏好 `plugin`)+ 实例库 / 版本管理页;识别 → 分桶 → 认不准问一次 → 落到真实安装链(插件走 `PluginInstaller`,整合包确认后装成新版本,模组/资源包/光影/数据包/存档走 `install_*` 任务,皮肤走 `set_account_skin`)。**不列入壁纸**(Linux 启动页没有 `ui_background` 消费方),不做嵌套包递归探测 —— 见 `docs/PARITY.md` §8。插件页原来的私有 `HookDrop` 换成统一入口。
- **冒烟里又抓到一处小缺陷(已修)**:`UiContribution.Url` 只读贡献行顶层的 `url`,而 Linux 的贡献来自 manifest,地址在 `spec.url` 里 —— 导致插件页面框里「在浏览器打开」按钮不出现(参考版这一行是内核算好带 pageToken 的)。已补 `spec.url` 回落,并用「临时夹具 + 真冒烟」验证:`group:"top"` 的插件页签出现在标题栏「设置」之后,点进去是 `plugin:` 页面,网页地址给的是可点的浏览器入口。
- **P5 尾巴**:`--ai-selftest` CLI 入口接上(`Session/AiSelfTestCli.cs`, `Program.cs`),不起 GUI、不联网,报告打 stdout 并落日志,退出码 0/4;显式 `--ai-selftest-send` 也只打印「真模型端到端未跑(需要 API key)」。实测 32 项全过、exit=0。
- **测试**:新增 37 项(`Core/PluginInstallerTests` 16、`App/PluginUiTests` 7、`App/FileKindsTests` 9、`App/AiSelfTestCliTests` 2、P0 的 CLI 3 项),替换 1 项;全量 **232 通过 / 1 跳过 / 0 失败**(本轮起点 196)。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;冒烟 `plugins/launch/settings/library/ai` 明暗共 7 次会话全部 **exit=0 出图**,12:22 之后 `_cmp/logs` **WARN/ERROR 0 行**;`--ai-selftest` exit=0;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间仍为 `2026-11-08 17:13:58.504`。
- **遗留**:(1)插件代码仍然跑不起来(Node 宿主/.NET 契约两条硬约束,属判定为「不移植」而不是欠账,插件页已如实告知);(2)市场详情页的截图只列链接、不内嵌缩略图(无 WebView/缩略图解码链);(3)已安装页不显示「有更新」徽标(只在市场页显示),更新入口在卡片菜单里现取索引;(4)`PluginEvents` 的 `plugins.confirm/ui_request/error` 与 Overlays/ActionBar/DashCards/AiViewStrip 不移植(无宿主来源);(5)拖放未做嵌套整合包递归探测;(6)真机(Ubuntu 桌面)拖放与双击 `.desktop` 仍待盒子验证;(7)真模型端到端仍留给用户。

### 2026-11-12 M4-H R1~R4 收尾:AI 服务层 + AI 界面残留 + PhoneSyncPanel + 两处小尾巴(移植代理)

- **R1 AI 服务层(对照 Windows 同名件逐个补齐)**
  - **检查点与回滚**:新增 `Core/Launcher/Ai/Checkpoint.cs`(内容寻址快照落 `$TIPCL_HOME/cache/ai_checkpoints/<chat>/`,journal 记 seq/turn_id/files/dirs/bytes;回滚按 seq 逆序重放 + 删掉「当时不存在」的新增项 + 还原内容与 mtime;上限照参考版:单轮 512MB、单会话 1GB、单目录 20000 文件)与 `Rewind.cs`(回退上一轮:对话退到最后一条非插队用户消息之前 + 检查点还原 + 事件流标 `TurnRewound`,同一次退过的轮次不会重复退)。
  - **上下文压缩**:`Compact.cs` + `CompactTypes.cs`(`AutoConfig/MicroConfig/MicroResult/CompactState/CompactionResult` + `RapidRefillBlocked`):整段历史摘要(`[历史摘要]` 标记带 `compact_<id>` 与 keep)、微压缩(旧工具结果换占位串,够省才动手)、触发判定(窗口 - 预留余量)、连续失败与「压完又满」双熔断;切点不会落在 tool 消息上(否则接口会拒)。
  - **令牌与用量**:`Tokens.cs` + `TokenState.cs` + `Usage.cs`(CJK≈1 / 其余≈0.25 的估算;provider 回传 usage 就校准基准,之后只估算新增;按对话累计 input/output/requests 与 `real_requests`,页面据此画占用环)。
  - **MCP 客户端**:`Mcp.cs` + `McpClient.cs` + `McpError.cs`,**自己实现的 stdio JSON-RPC**(一行一条、initialize → notifications/initialized、tools/list、tools/call;连接 10s / 调用 60s,超时杀子进程;server 名只允许字母数字-_;工具名 `mcp_<server>_<tool>`,按最长 server 名反查);**不引第三方 MCP 包**。`McpServer`(把工具开放给外部 agent)判不移植,理由见 D-28。
  - **子代理**:`dispatch_subagent` 派一个**只读**子代理(子执行器固定 plan 档、最多 4 轮、不许再派),结论以 `{ok,answer,stop_reason}` 带回。
  - **产物回读**:`Artifacts.cs` + `AiFs.cs`,超长工具结果(>8000 字)落 `cache/ai_results/` 并只回「文件名 + 总行数 + 前 120 行」,模型用 `read_artifact` 分段读回;7 天 / 300 个的回收照参考版。
  - **其余按需件**:`Store.cs`(`ai_chats.json` + `cache/ai_sessions/*.jsonl` 会话事件流)、`Trace.cs`(`cache/ai_trace/*.jsonl`,14 天)、`StopReason.cs`;`Prompt/Diagnose/Permission/ModConfig` 已是等价实现(见 D-28),`Hooks/AgentPresets/ChatEventLog` 不移植。
  - **接线**:`AiAgent` 写操作前按 `Tools.AffectedPaths` 做快照、记 TurnStarted/ToolStarted/ToolCompleted/TurnFailed、每轮前判压缩(回传 `compact` 事件)、usage 事件带用量快照、每轮连/关 MCP;`Tools` 补两条 schema 与 `AffectedPaths`,`ToolRunner` 收 `read_artifact`/`dispatch_subagent`/MCP 路由(写档与超长结果落盘都在这一层)。
- **R2 AI 界面残留**
  - `AiChatOps.cs`(斜杠命令纯逻辑,原样搬):7 条命令 + 别名、前缀优先的匹配、上下移动、撤回轮次计算、工具结果文案解析;`SlashMenu.cs` 候选条 + `ChatInput` 的 `PreKey/TextChanged` 钩子(上下键/Tab/Esc/点击;Enter 直接执行)。
  - `AiMemoryPanel.cs`:记忆查看/编辑/删除/清空,走 Core `FileMemory`(与设置页「记忆」卡同一份 `ai_memory.md`);AI 页头部加「记忆」入口。
  - 头部**上下文占用环**(`AiIcons.Ring` + `Usage` + `AiUiText.ContextRatio`,窗口取 `ai_context_window`,tooltip 给输入/输出与「(估算)」标记)。
  - **对话持久化**:首次用到时读 `Store`,每轮结束写回,回页读回并重画;`/新对话`、`/清空`、**`/撤回`(真接 `Rewind`:对话截断 + 文件还原 + 重画)**。
- **R3 PhoneSyncPanel**:新增 `App/Pages/Settings/PhoneSyncPanel.cs`(205 行 Windows 版的世界同步/对比面板:电脑实例×手机存档根、逐行裁决、传到手机/传到电脑(覆盖前确认)、一键同步(冲突逐个问)、日志框),数据面复用 Core `PhoneLink`/`SaveSync`;设置页手机同步卡补「同步面板」入口(没连接只提示,不开空面板)。PARITY 第 85 行由 ❌ 改 ✅。
- **R4 两处小尾巴**:已安装插件卡片补**「有更新 → vX」徽标**(读市场索引的 `updatable` + 版本号,菜单项同步变「更新到 vX」;索引后台读一次,失败静默);市场详情**截图真的显示**(`Common/Thumbs` 远程图 + 内存缓存,横排缩略图,失败给「点击用浏览器打开」占位)。
- **测试**:新增 **67 项** —— `Core/AiServicesTests` 15(Tokens / Compact / Usage)+ `Core/AiServiceFilesTests` 29(Checkpoint / Rewind / Store / Artifacts / Mcp)、`App/AiChatOpsTests` 14(斜杠命令 + 记忆面板 + 占用环)、`App/PhoneSyncTests` 6、`App/PluginUpdateBadgeTests` 3。全量 **299 通过 / 1 跳过 / 0 失败**(本轮起点 232)。`--ai-selftest` 由 32 项扩到 **50 项**(新增压缩/检查点/回退/产物/用量/MCP/新工具),实测 exit=0。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;冒烟:AI 页明暗 2 次、设置页内层 3 次、插件页明暗 2 次全部 **exit=0 出图**,`_cmp/logs` **WARN/ERROR 0 行**;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间未变(冒烟夹具 `TIPCL_HOME=_cmp`)。
- **遗留**:(1)**真模型端到端**仍需真实 API key(对外调用,留给用户);(2)`McpServer` 不移植(依赖 `BackendApi`,且外部客户端没有用户点确认);(3)确认卡的**改前改后 diff 预览**(参考版 `Preview.cs`)未做,确认卡目前给工具名 + 中文动作说明 + 参数;(4)参考版 `ExtraTools` 的通用 fs 工具面不移植(只保留 `config/` 白名单的 `write_mod_config`);(5)手机同步面板的对比/传输要真机(连着手机)才能端到端验证,本轮只覆盖「未连接时的诚实提示 + 裁决文案 + 本地目标枚举」;(6)市场截图在真实网络下的显示效果需用户环境确认(本机冒烟时市场索引/图片可能取不到)。

### 2026-11-12 M4-H R5:权限确认卡的「变更预览」接通(移植代理)

- **问题(主 agent 复核发现)**:Linux 侧的确认卡**界面早就会画 diff**(`Pages/Ai/ConfirmCard.cs` 的 `PreviewBox` + `AiUiText.LooksLikeDiff`),但两个调用点都写死 `new List<string>()`,预览永远不会出现;根因是 **Core 侧缺 `Preview`**(参考版 `Core/Launcher/Ai/Preview.cs`,由 `BackendApi.ConfirmFn` 调用)。也就是「写文件前先看清改了什么」这个安全能力在 Linux 上是空的 —— 代码路径都在,只是永远收不到数据。
- **新增 `Core/Launcher/Ai/Preview.cs`**(照参考版等价改造,结构键名逐字对齐):
  - `ChangePreview(name, args, instance)` → `{kind, head, lines, too_large}`;实例目录按 Linux 既有的一条解析(`Instances.GetInstancePath`,与 `Tools.AffectedPaths` 同源,参数 `instance` 优先);
  - `write_mod_config` → 逐行 unified diff(自实现 `MatchingBlocks`/`Opcodes`,等价 `difflib`:含热门行剔除、`@@ -1 +1,2 @@` 区间写法、`--- a/` `+++ b/` 头);新建文件给「(新建文件)」;超 200 行落盘(`Artifacts.Save`)并写明去向;
  - `delete_mod` / `disable_mod` / `enable_mod` → 将被删除/改名的逐文件清单 + 总大小(文件不存在时如实写「没找到这个文件」);
  - `delete_instance` → 目录 + 文件数/总字节(超 5000 文件标 `>`)+ 不可恢复;`install_*` / `download_java` / `create_instance` → 安装目标 + 预计新增文件数;`launch_game` → 启动目标(info);
  - `Flatten(preview)` = 参考版界面那一步(head 以 `@@ ` 开头、丢空串),**两个页面共用这一处**,不再由调用点自己拼行。
- **接线**:`ToolRunner.Confirm` 回调增第三参(预览字典),`RunAsync` 在 `WAITING_PERMISSION` 之后、执行之前算好预览再回调(算失败就当没有,绝不挡这一步);`AiPage.ConfirmAsync` / `AiFixView.ConfirmAsync` 把 `Preview.Flatten(preview)` 交给 `ConfirmCard`。确认卡的风险标签、「本对话都允许」(删除类不给)、拒绝/接受的语义**一行未改**。
- **顺手清掉的同类断链**:`TaskCard` 的工具名两个页面原先都写死 `""`(卡片靠它决定后续动作),现在由 `TaskStarted(taskId, label, tool)` 带回,并加测试锁定;`ConfirmCard` 第三参(参考版从权限裁决带出的理由)在 Linux 侧仍留空,**原因写在调用点注释里**:`ToolRunner.Decide` 只给 allow/ask/deny、没有理由文本,不为此编一句假话。AI 页其余 `""` 占位是设计如此(斜杠命令的 prompt / local 二选一),不是断链。
- **测试:新增 18 项**(本轮起点 299 → 全量 **317 通过 / 1 跳过 / 0 失败**):
  - `Core/AiPreviewTests` 13 项:新建 / 追加 / 修改(含删行)/ 路径越界 / 大文件截断(200 行 + 落盘去向)/ 删除模组(含找不到)/ 启停改名 / 删实例 / 安装与启动 / 只读工具无预览 / `Flatten` 规则;每条都断言 **`AiUiText.LooksLikeDiff` 认得出**(认不出就不会着色,等于白算)。
  - `App/AiConfirmChainTests` 5 项:①`ToolRunner` 的确认回调真收到非空 diff,且**此时还没落盘**;②删除类收到清单;③只读工具不触发确认;④**驱动页面自己的确认回调**,在页面控件树里取到那张卡,断言 `PreviewLines` 非空可识别、且 `-a = 1` / `+a = 2` 两行各自框的**底色就是确认卡的 diff 红/绿**(连渲染一起验);⑤任务卡拿到工具名。④做过反证:把调用点改回 `new List<string>()`,它立刻变红。
- **验收**:Debug / Release 全量重编 **0 警告 0 错误**;`ai` 页冒烟 **exit=0 出图**(`_cmp/smoke.png`,15:21:57),`_cmp/logs` **WARN/ERROR 0 行**;真实 `%LOCALAPPDATA%\TipCL\config.json` 修改时间仍为 `2026-11-08 17:13:58.504`(`ai_chats.json` 亦未动)。视觉证据:`_cmp/R5-preview-card.png`(无头渲染的确认卡:红/绿着色逐行 diff + `@@ 将要写入的变更:` + 风险标签「写入」+ 允许/本对话都允许/拒绝)。
- **遗留**:(1)**真模型端到端**仍需真实 API key(对外调用,留给用户);(2)确认卡第三参(权限裁决理由)留空,原因见上,要补就得先在 `ToolRunner.Decide` 里给出理由文本;(3)`Preview` 只覆盖 Linux 侧真实存在的写工具,以后新增写工具要同步加一条分支(参考版同样是一张 switch),已由「认不出就返回 null」兜住;(4)`_cmp/` 仍未进 `.gitignore`(前几轮起就是未跟踪状态,本轮未动)。

### 2026-11-12 M4-H R6 真模型端到端验证(移植代理)

- **做法**:一次性探针(临时 xunit 文件,**验完即删、不入库**)在**隔离 HOME**(`%TEMP%\tipcl-r6-e2e\home`,进程内自建的空目录 + `Utils.SetRoot` + `Config.Reset()`)里按应用正常用法走真实链路 —— `ai_mode=builtin` → `Client.ResolveEndpoint` 取 `Defaults.DEFAULT_API_BASE` 与内置令牌(全程不打印、不落盘、不进提交)。真实 `%LOCALAPPDATA%\TipCL` 未读未改(见文末验收)。报告留在 `%TEMP%\tipcl-r6-e2e\report.md`,另存一份到 gitignore 的 `_cmp/r6-probe-report.md` 作证据。
- **Phase A 端点与连通**:`mode=builtin`、`model=deepseek-v4-flash`、`X-TipCL-Client=TipCL/1.0.10`、`GET /v1/models` → `内置网关正常,模型 deepseek-v4-flash`(238 ms)。
- **Phase B 流式对话**(`Client.ChatStream` 原样事件):delta 事件 **1 条**、最终文本 `收到`(**非空**)、**usage 事件带 provider 真值** `prompt_tokens=46 / completion_tokens=2`、`finish_reason=stop`;首增量 2062 ms,总耗时 2070 ms。
- **Phase C 工具链闭环**(`AiAgent` + `ToolRunner` 真跑一轮):本轮事件共 51 条 —— delta 43 条 + think 2 条,其余是 `tool` / `tool_done` / `status` / `usage` / `done`;`tool` 与 `tool_done` 都指向 `list_instances`,后端 `get_instances` 真被调用(1 次)→ 工具结果回填成 `role=tool` 消息 → **模型在下一轮把只存在于工具结果里的随机口令 `PROBE-6DA4AB4F` 原样说了出来** → 闭环**成立**。`stop_reason=no_tool_call`,`finish_reason=stop`,用量 `input=5804 / output=68 / real_requests=2`(`Usage.source=provider_usage`),耗时 3562 ms。
- **Phase D 上下文压缩**(把 `ai_context_window` 临时设成 8192 → 阈值 `max(0, 8192-13000)` = 0,必然触发):判定 `should=True / above_threshold`;`compact` 事件 1 条;**消息 26 → 9 条**,估算 token **2879 → 2500**,压缩后第 2 条是**真模型写的 `[历史摘要]`**(含 `<think>` 推理段;探针断言其长度 > 60 字,报告里只显示前 220 字),随后本轮照常出 34 条 delta 增量,`stop_reason=no_tool_call`,并新增一条 `CompactBoundary` 会话事件。**压缩在真链路上真的生效、不崩**。
- **Phase E 写操作 → 检查点 → 回滚**(写由**真模型发起**):模型调用 `write_mod_config`(`instance=probe`,`path=probe.toml`,`content=A=2`);确认回调**真收到预览** `diff/6 行` + 标签 `改配置 probe.toml @ probe`;工具落盘路径与 `Tools.AffectedPaths` 快照清单**完全一致**;`Checkpoint.TurnHasOps(本轮)=True`;本轮开始前 `A=1` → 写入后 `A=2` → 探针弄脏文件 → `Rollback={"ok":true,"restored_files":1,"restored_bytes":3,"failures":0}` → **回到 `A=1`**。另做一次不走模型的对照:快照路径 == 落盘路径 且 `B=1 → B=2` → 回滚 → `B=1`。**快照/回滚闭环成立**。
- **Phase F 会话事件流**:`cache/ai_sessions/*.jsonl` 与事件一一对上(`TurnStarted/ToolStarted/ToolCompleted/TurnCompleted`;压缩那轮多一条 `CompactBoundary`)。
- **网关侧观察(外部依赖,非本仓 bug)**:该网关对上游渠道限速很紧,实测报错原文 —— `HTTP 429 渠道 #42 达到限速上限(RPM=12 TPM=200000),排队 0.0s(max_wait=5s)仍无令牌,切换其他渠道 (request id: …) new_api_error`。第一轮探针(请求挨着发)Phase B/D/E 连续撞 429;把阶段间隔放到 12s、开头冷 15s、失败**只重试 1 次**后一次跑通。末尾那次「兜底再压一次」仍撞了 429(不影响 Phase D 本身已成立)。另有一次流式请求在 15s 内拿不到响应头,被 `STREAM_CONNECT_TIMEOUT=15` 判超时(`连不上接口: Read timed out. (read timeout=15)`),与限速排队同时出现。
- **验收**:探针文件已删除;`git status` 只有本轮两份文档改动;`dotnet build` Debug + Release 均 **0 警告 0 错误**;`dotnet test`(带 `DotNetHostPath`)**317 通过 / 1 跳过 / 0 失败**;真实 `%LOCALAPPDATA%\TipCL\config.json`(`2026-11-08 17:13:58`)与 `ai_chats.json`(`2026-11-08 17:12:29`)修改时间未变。
- **遗留**:真链路只覆盖了「只读工具 + 写配置」两条;**长任务**(`install_*` / `launch_game`,要真下载/真启动)、`dispatch_subagent`、MCP 外部 server 仍未在真链路上跑(分别需要真实游戏数据与外部进程);网关限速是复现真链路时必须考虑的外部变量。

### 2026-11-12 M4-H R7 限流 / 5xx 重试(移植代理;主 agent 实测发现缺口后追加)

- **缺口来源(实测)**:主 agent 直接打内置公益网关,`POST /v1/chat/completions` **第一次调用就 429**(网关原文:`渠道 #42 达到限速上限(RPM=12 TPM=200000)`),重试第二次才 200。对照参考版发现:`AIClientError.Retryable()` 与整套退避重发在 Windows 侧是有的(`Agent.cs:829` 的判据、`:1697` 的 `_sleep_backoff`),而 **Linux 的 `AiAgent` 一个重试都没有**(`Task.Delay`/`attempt` 全无,`rate_limited` 只被标记类别没人消费)→ Windows 遇限流自动重发,Linux 直接把错误抛给用户。
- **落地**(`src/TipCL.Core/Launcher/Ai/AiAgent.cs`):`StreamOnceAsync` 改成「重试驱动循环」,原发流式请求抽成 `StreamAttemptAsync`。触发口径照参考版 `Retryable()`:`429/500/502/503/504` 与 `Category == "rate_limited"`,以及参考版口径里的 `provider_timeout / provider_network_error / provider_stream_error`;401/403(认证)、上下文超长、参数错**一次都不重试**。每轮最多重试 3 次(合计最多 4 次请求),退避 `min(4, 2^(n-1))` 秒 × 0.8~1.2 抖动;退避用 `await Task.Delay(wait, ct)`,点「停止」立刻断。**已经吐出正文/思考段或拿到 `tool_calls` 就绝不重发**(`state.Text.Length == 0 && state.Calls.Count == 0 && attempt.PendingTools.Count == 0`),避免用户看到重复内容。
- **可观察**:重试时发 `status` 事件(状态行显示「接口HTTP 429,正在重试(第 1/3 次,约 1.2 秒后)」)+ 会话事件 `ModelRetry` + `Trace.Record("retry", ...)`,界面不会静默卡住。
- **三处有意偏离**(报告写明理由):1 不搬参考版的 `_maybe_fallback`(换模型兜底)——Linux 没有 bundled 备用模型配置,只搬「原地重发」这一半,用尽后仍 `stream_failed`;2 `Thread.Sleep` → `Task.Delay`(尊重取消);3 先算抖动再报,状态文案里的秒数与真实等待一致。
- **测试**:新建 `tests/TipCL.Tests/Core/AiRetryTests.cs`(6 项 + 本机 `TcpListener` 假网关、随机空闲端口,不联网):429→200 且请求数=2;连续 429 请求数=4、最终 `Category == "rate_limited"`;401 请求数=1(不重试);503→200 重试;已吐正文再报限流请求数=1(不重发);退避期间取消 <700ms 抛出且不再发第二次。
- **验收(主 agent 复跑)**:Debug / Release 全新重编 **0 代码警告 0 错误**(出现 8 条 `NU1900`——NuGet 拉华为镜像漏洞库失败,属既有环境噪声,文档此前已注明);`dotnet test` 连续 2 次 **323 通过 / 1 跳过 / 0 失败**(基线 317+1,新增 6);真实 `%LOCALAPPDATA%\TipCL` 数据未改。
- **已知遗留**:`StopReason.RATE_LIMITED` 仍无人消费(参考版同样只在定义处出现,不参与流程;要区分限流失败可读 `ModelRetry` 事件的 `category`);网关单渠道限流很紧(RPM=12),排队时 15s 的流式连接超时偏紧——现在这类超时已能重试,但仍有首次即超时的可能。

### 2026-11-12 M4-H R8 真机验证(Ubuntu 云盒子)(移植代理)

> ⚠️ **2026-11-13 更正**:本小节「点版本设置齿轮把应用打崩」的**归因有误** ——真正崩的是**实例详情页的首次布局**(`InstanceDetailPage` 的孤儿 Border 把 `_rows` 收成子级),而实例库那枚齿轮的提示文字写着「版本设置」、点击实际是打开实例详情页。根因与修法见 `M4-H R9`。

- **本轮目的**:把产物送到真机(盒子 `main`,Ubuntu/Xfce,`DISPLAY=:0`)跑三件只有真机能验的事 —— 发布产物能不能跑、桌面快捷方式双击能不能启动、拖放导入能不能进;做不了的如实写清为什么。全程**不改产品代码、不动版本号、不 commit / 不 push、不碰 Windows 参考仓库、盒子凭据不落任何文件**;证据统一放 `_cmp/`(gitignore)。
- **A 发布产物真的能跑(完成)**:用项目自己的发布命令 `tools/package.ps1 -SkipWin` 出 `linux-x64` 自包含单文件 `dist/TipCL-linux-x64/TipCL.App`(**44,965,425 B**,ELF,sha256 `881b9be9…`);tar 上传到盒子**新目录** `/home/user/tipcl/tipcl12`(既有 `tipcl` / `tipcl8`–`tipcl11` 与旧 `smoke.png`、`smokehome/` 一律没动),`chmod +x` 后以**隔离 HOME** `TIPCL_HOME=/home/user/tipcl/smoke12` 跑 `--smoke`:8 页(launch / library / download / plugins / settings / ai + library-dark / plugins-dark)**8/8 退出码 0 且都产出 PNG**,`$TIPCL_HOME/logs/tipcl-20261112.log` **0 WARN / 0 ERROR**(78 行全 INFO)。证据:`_cmp/box-smoke-*.png`(逐页)、`_cmp/box-smoke12-log.txt`。
- **A 的两个真机观察**:(1)**首批执行的 4 页截图是「上一帧残留」** —— tipcl12 头 4 次冒烟把 launch 页的帧原样写进了 library / download / plugins / settings 四个文件名里(四份 PNG 字节完全相同 `bbf203ca…`);随后 **20 次复跑(含清掉自解压缓存 `~/.net/tipcl12` 后按原顺序重跑)再没复现**,每次都是正确且各自不同的页面。残留帧存 `_cmp/box-smoke-stale-batch1-*.png`,正确帧存 `_cmp/box-smoke-*.png`。(2)**同一页面两次渲染会差 14~40 字节**(如 plugins 53637 / 53623),所以**PNG 字节哈希不能当「页面身份」判据**;要稳需显式加 `SMOKE_WAIT`。
- **B 桌面快捷方式双击(完成,但入口走的是等价路径)**:`.desktop → 应用自身 CLI → 启动预检`这条链**真的跑起来了、不是「点了没反应」** —— `gio launch` 后应用日志与 stdout 打出:`实例: 26.3 | 版本: 26.3`、`实例 Java 设置: 自动选择`、`启动游戏前请先创建一个离线用户(「账号」页 → 添加离线账号)`、`=== CLI 退出(Launch,退出码 3)===`。**但 GUI 自带的「创建桌面快捷方式」入口在真机上打不开**(见下),所以 `.desktop` 是用**应用自己的 Core 代码**在开发机上以 `TIPCL_SHORTCUT_POSIX=1` 真跑 `Shortcut.CreateLaunchShortcut` 生成,只把 `Exec=` / `Path=` 两行改成盒子上的真实值;`Icon=` 指向的 `$TIPCL_HOME/tipcl.png` 由 `ShortcutIcon.Render()` 真跑生成(839 B,sha256 `84a7a3e4…`)。落到盒子上的两份:`~/Desktop/26.3 - 26.3.desktop`(220 B,mode **755**,sha256 `6c5fb4b2…`)与 `~/Desktop/1.20.1 - 26.3.desktop`(226 B,sha256 `4b0623db…`),后者 `gio launch` 得到的是同一个链路的另一条预检结论 `版本未安装: 找不到 1.20.1 的版本 JSON`(退出码 3)。证据:`_cmp/box-gui12-log.txt`、`_cmp/box-desktop-*.png`。
- **B 的一个环境事实**:盒子桌面上**不显示 `~/Desktop` 里的图标**(截图 `_cmp/box-desktop-40-desktop-with-file.png` 里桌面是空的),所以没有「桌面上看得见图标」的截图;快捷方式文件本身改用「内容 + 权限位 + sha256」核实。
- **真机顺带暴露的三个问题(都已复现,本轮只记录不改)**:①**点版本行的齿轮(版本设置)直接把应用打崩** —— `System.InvalidOperationException: The control StackPanel already has a visual parent Border while trying to add it as a child of ScrollContentPresenter (Name = PART_ContentPresenter, Host = ScrollViewer)`,`unhandled(UI)` 后进程退出,**2/2 复现**(日志 `~/.tipcl/logs/tipcl-20261112.log`)。②**版本行右键菜单在真机上打不开** —— 同一坐标左键双击能切到启动页(证明命中该行)、悬停高亮也生效,但注入 button-3 后既不弹菜单、`xwininfo -root -tree` 里也没有新窗口(前后共 7 次,含按像素网格量准的行内坐标);而实例卡的「•••」按钮走**同一个** `ContextMenuFx` 能正常弹出。③**界面里看得见的版本,启动时报「版本未安装」** —— 界面「版本选择」列的是 `<TIPCL_HOME>/.minecraft/versions`(全局目录)里的 `1.20.1`,而 CLI 预检找的是实例目录 `<TIPCL_HOME>/.minecraft/26.3/versions`。
- **C 真机拖放导入(未完成,根因已定位)**:launcher 窗口**没有 `XdndAware` 属性**(`xprop` 实测;同一脚本查 Chrome 窗口 `XdndAware(ATOM) = BITMAP` 正常),按 X11 拖放协议**任何程序都无法向它发起拖放**;再用**真实拖放源**(Thunar 打开 `~/drop-test`,放 `example-mod.jar`,内含 `fabric.mod.json`,按 `FileKinds` 应判「模组 jar」)实拖一次:截图 `_cmp/box-c-52-dragover.png` 里能看到拖影落在应用窗口内、Thunar 图标变蓝选中,松手后**应用毫无反应**(实例 `mods/` 目录无变化、应用日志无新行,`_cmp/box-c-53-dropped.png`)。所以这条真机路径**不可用**,不是自动化脚本的问题;没有伪造任何数据。证据:`_cmp/box-c-50-setup.png`、`-51-before-drag.png`、`-52-dragover.png`、`-53-dropped.png`。
- **D 手机同步真机传文件(未验证 / 条件不具备)**:需要手机与盒子在同一网络、且手机侧同步服务在跑,本轮无手机、无该服务,**不验证、不编数据**(按方案的「未验证/条件不具备」记)。
- **验收**:`_cmp/` 里证据齐(文件名见上各条);本节保持 CRLF;`docs/DECISIONS.md` 追加 D-34~D-37 并保持 LF;未 commit / 未 push / 未改版本号;盒子用完 `sleep`。

### 2026-11-13 M4-H R9 崩溃根因修复(实例详情页)+ 版本列表语义(移植代理;主 agent 复核)

- **缺陷 A:真机必崩的根因不是「版本设置」对话框,而是「实例详情」页的首次布局。** `Pages/Library/InstanceDetailPage.cs` 构造函数遗留 `var card = UiClass.Card(_rows, 0);` —— 这个 Border **从未进可视树**,却把页面唯一的行 StackPanel `_rows` 收成自己的子级;随后 `ShowSeg()` 又把**同一个** `_rows` 赋给 `new ScrollViewer { Content = _rows }` → 一个控件两个父级。给未进可视树的 ScrollViewer 赋 `Content` **不当场报错**,要等它第一次 `Measure → ApplyTemplate → ScrollContentPresenter.AttachToScrollViewer` 绑 Content 才抛;异常从 `MediaContext.Render()` 的布局回调冒到 Dispatcher 就是 `unhandled(UI)` → **进程直接退出**(所以真机现象是「点完按钮进程突然没了」,不是弹错误框)。
- **触发路径(解释了此前的误判)**:实例库 `LibraryPage.cs:536-537` 那枚 Tooltip 写「版本设置」的齿轮,点击实际是 `OpenDetailAsync` → 打开实例详情页;版本管理页的同名齿轮才走 `VersionSetupDialog`(不崩)。真机那次点的正是前者 → 被误记为「版本设置对话框打崩应用」(已在 R8 小节与 D-36 处加更正标记)。
- **为什么以前的无头测试抓不到(两件事必须同时成立)**:1 无头会话不走渲染计时器,`await Task.Delay` 不触发 `Measure`,模板永不 ApplyTemplate,非法父级一直潜伏 —— 必须显式推一次渲染(`AvaloniaHeadlessPlatform.ForceRenderTimerTick()` + `Dispatcher.UIThread.RunJobs()` + `CaptureRenderedFrame()`,即冒烟截图那条路);2 旧复现台 `Navigate("instance")` 构造的是版本管理页,压根没构造 `InstanceDetailPage`。
- **修法(根因级)**:删掉孤儿 Border;`_rows` 的容器改为字段 `_rowsHost`(只创建一次、只挂一次),`ShowSeg` 只切分段状态与数据、不再重建容器 —— 顺带堵住「切分段第二发」时旧容器 presenter 仍持有面板的同类隐患。
- **缺陷 B:同一语义被算成两个路径。** `Instance("")` 落根实例,所以 `get_version_rows` 不传 `instance` 时返回的是**全局** `<TIPCL_HOME>/.minecraft/versions`;而页面兜底扫描、行操作、CLI 启动预检看的都是**实例目录** → 界面里看得见的版本、启动时报「版本未安装」。已修三个调用点(`LibraryPage` / `VersionManagePage` / `InstanceDetailPage`)并加测试。如实说明:3 条页面级渲染断言写后被删(共享无头会话下页面异步灌数据时机不稳),**不留假测试**。
- **缺陷 C 结论**:不是 XTest 注入伪象 —— `LibraryPage` 本来就没挂版本行菜单(菜单挂在实例卡上);主 agent 复核 Windows 参考版 `Pages/LibraryPage.cs` 后确认**它的版本行同样没有右键菜单**(行尾是 收藏/卸载/版本设置 三个内联按钮,右键菜单是实例卡的 `打开文件夹 / 设为默认实例 / 选择 Java... / 管理模组 / 存档管理... / 重命名... / 删除实例`,`:899` 起)→ 两边一致,**不是移植缺口**。
- **新增测试**:`tests/TipCL.Tests/App/InstanceDetailCrashTests.cs`(含「打开→切分段→再开」与强制渲染 pass)、`tests/TipCL.Tests/App/VersionListScopeTests.cs`;**负向对照**把孤儿 Border 那行注回 → 5 条回归 5/5 红,删掉即全绿。
- **验收(主 agent 复跑)**:Debug / Release 全新重编 **0 代码警告 0 错误**(8 条 `NU1900` 为 NuGet 镜像联网噪声);`dotnet test` 连续 2 次 **329 通过 / 1 跳过 / 0 失败**(基线 323+1,新增 6);`library` / `instance` 冒烟 exit=0 出图、日志 0 WARN/0 ERROR;真实 `%LOCALAPPDATA%\TipCL` 未动;上一棒的 `scratch-out.txt` 与 `ScratchReproTests.cs` 已删除。
- **遗留**:真机**差分复验**(旧产物 `tipcl12` 应崩、含修复的新产物应不崩)由 R11 在盒子上执行;本轮未上盒子。

### 2026-11-13 M4-H R11 真机差分验收(实例详情页崩溃:修复前必崩 / 修复后不崩;主 agent)

- **目的**:R9 已在宿主侧用无头测试证明根因并做了负向对照,但**没上真机**;本轮补的是同一台真机上两个产物的差异。
- **环境**:盒子 `main`(Ubuntu 24.04.5 / XFCE4 / `DISPLAY=:0` / 1280×800),`TIPCL_HOME=/home/user/tipcl/smoke13`;两个自包含单文件产物 `tipcl12`(修复前,**44,965,425 B**)与 `tipcl13`(修复后,**44,965,362 B**)。
- **路径**:`xdotool` 点顶栏「实例库」(370,158)→ 点版本行行尾那枚 tooltip 写「版本设置」的齿轮(1026,350)——就是 `LibraryPage` 里执行 `OpenDetailAsync` 的那一枚(`:539-540`)。
- **结果**:`tipcl12` **进程直接没了**(`alive=0`),日志 `17:55:17.867 [ERROR] unhandled(UI)` + `System.InvalidOperationException: The control StackPanel already has a visual parent Border while trying to add it as a child of ScrollContentPresenter (Name = PART_ContentPresenter, Host = ScrollViewer)`,堆栈一路到 `Program.Main`;`tipcl13` **`alive=1` 且 0 条 unhandled**,同一坐标打开的是实例详情页(头部「26.3 / 1个版本」+ 分段条 + 空态)。R9 的根因归因在真机上得到同型日志确认。
- **判据**(不看 PNG 哈希):进程是否存活 + 日志 `unhandled` 计数 + 截图内容。同页两次渲染字节可差 14~40 B,哈希不能当页面身份判据。
- **顺带的独立佐证**:同一个实例面板,`tipcl12` 列的是全局目录里的 `1.20.1`,`tipcl13` 列的是实例目录里的 `26.3` —— 与 R9 对 `Instance("")` 落根实例的分析一致(缺陷 B)。
- **顺带发现**:两个产物**每次启动**都有一条 `[WARN] 启动提示失败: Cannot show window with non-visible owner.` → 立 R12。
- **归档**:`progress/M4-H-R11-真机差分验收.md`(含坐标怎么量准、`pgrep` 该用产物路径、rsh 脚本行尾必须 LF、取图别用跨行宽正则这些教训);证据 `_cmp/r11i-*.jpg`、`_cmp/r11i-out.txt`。

### 2026-11-13 M4-H R12 启动提示时序 + 版本行齿轮对位(移植代理;主 agent 复核 + 真机验收)

- **缺陷 1(启动提示在窗口可见之前触发)**:`App.OnFrameworkInitializationCompleted` 在 `desktop.MainWindow = win` 之后**立刻**调 `RunStartupPromptsAsync()`,此刻窗口还没 `Show()`;现场每次启动都带一条 `[WARN] 启动提示失败: Cannot show window with non-visible owner.`。真机差分(`first_run=true` 的全新 HOME)把精度钉死了:抛的是**第一个**提示(首启向导,无延迟),异常中断整个 `RunStartupPromptsAsync`,于是排在后面的同意门(自带 400ms 延迟,单独跑其实弹得出来)一次都轮不到 ⇒ **真实首启时向导和同意门双双没出现**,用户只看到界面正常、日志一条 WARN。照 Windows 参考版(`MainWindow.xaml.cs:362-369`)是在窗口显示 + bridge 连接完成之后才 await 这两个提示。
- **修法**:`RunStartupPromptsAsync` 先等主窗口可见(`Opened` 或 `Visual.IsVisible` 变真,上限 15s)再依次跑两个提示;窗口一直不可见时记一条**文案不同**的 WARN(「主窗口 15000ms 内没有可见,启动提示已跳过」),以便与「弹窗仍然抛异常」区分。`--smoke` 语义不变(冒烟路径根本不进这里)。
- **真机验收(盒子 `main`,`first_run=true` 的全新 HOME)**:修复前 `tipcl12` → 日志 1 条 WARN、「欢迎使用 TipCL」向导**没出现**;修复后新产物 `tipcl14`(**44,966,962 B**,sha256 `a95423e2…`,上传后双向核对一致)→ **0 WARN**、向导**正常弹出**(第 1/4 步,含「跳过向导」)。另用 `first_run=false` 的 fixture 做对照:两版都会弹同意门(说明那条 400ms 延迟对旧实现是有效的,问题在向导那一步把整串中断了)。
- **缺陷 2(版本行齿轮挂羊头卖狗肉)**:`LibraryPage` 版本行齿轮 tooltip 写「版本设置」,点击却执行 `OpenDetailAsync`(Windows 参考版 `:713-720` 是 `VersionSetupDialog.ShowAsync(inst, id)` + `LoadAsync()`)。这不只是文案问题 —— 真机上正是它把用户送进实例详情页撞上 R9 的崩溃,并在排查初期造成归因错误(R8)。已改为与 Windows 对位;实例详情页仍由「实例详情」chip 与实例卡片右键菜单进入。
- **测试**:新增 `tests/TipCL.Tests/App/StartupPromptVisibilityTests.cs`(4 条:未 Show 的窗口不可见 / 未 Show 时提示一次都不跑、Show 后才跑 / 已可见立刻跑 / 永不显示时在上限内收摊且不跑提示);`InstanceDetailCrashTests` 的入口改用「实例详情」chip(同一个 `OpenDetailAsync`),并新增齿轮断言(弹的是版本设置对话框、`Dlg.AnyOpen`、`Detail(win)==null`)。
- **主 agent 复核**:Release 重编 **0 CS/CA 警告**(2 条 `NU1900` 为镜像噪声);`dotnet test` 独立复跑 **334 通过 / 1 跳过 / 0 失败**(基线 329+1,新增 5);真机上向导确实弹出。
- **遗留(下一棒)**:冒烟截图的「首批执行残留帧」问题(R8 观察,之后 20 次复跑未再现)。

### 2026-11-13 M4-H R12 补验 + R13 冒烟确定性(主 agent + 移植代理)

**R12 缺陷 2(齿轮归位)真机验收**:最终产物 `tipcl14` 上点实例库版本行齿轮(窗口相对坐标 `(1026,350)`)→ 打开的是 **「版本设置 · 26.3」对话框**(版本隔离 / 独占内存 / JVM 参数 / 垃圾回收器 / 直连服务器 / 端口 / 启动前命令 + 取消/保存),不再是实例详情页;`unhandled=0`、`ERROR=0`。截图 `_cmp/r14-gear.jpg`。

**实例详情页的另一个入口也真机验过**:齿轮归位后,实例详情页由「实例详情」chip 进入 —— **窗口相对坐标 `(780,88)` 命中**(`xdotool mousemove --window $WID` + `import -window $WID`),详情页正常打开(「26.3 / 1个版本」+ 分段条 + 空态),`unhandled=0`。截图 `_cmp/r14y-after.jpg`。**方法论教训**:之前几轮用整屏截图反算坐标,误差 20~50px 导致连点 4 轮都没命中(窗口客户区原点在 X11 下与 `getwindowgeometry` 的 X/Y 并不一致);**只用窗口相对坐标**(窗口自身截图量位置 + `--window $WID` 点击)才可靠。

**盒子 8 页 ×2 批冒烟(冷启动,`rm -rf ~/.net/tipcl14`)**:16/16 次 exit=0,同批 8 张 PNG 两两不同,`$TIPCL_HOME/logs` **0 WARN / 0 ERROR**;R8 那条「冷启动首批把上一页帧写进新文件名」**未复现**(与 R8 自己 20 次复跑未复现一致)。

**R13(冒烟捕获确定性,移植代理;主 agent 逐字节复核)**:只改 `src/TipCL.App/Session/SmokeRunner.cs`(+58/−11)——

- 导航 / `SMOKE_SEG` / `SMOKE_SETTINGS_TAB` 之后显式推一次渲染 pass(`AvaloniaHeadlessPlatform.ForceRenderTimerTick(1)` + `Dispatcher.UIThread.RunJobs()`,即 D-39 那条先例);
- `SMOKE_WAIT` **显式给了**就仍等这么久(原语义),**未给**时补 400ms 最小 settle(每页 +~0.4s,8 页 5.3s → 8.7s,远低于 30s 上限);
- 捕获前再推一次渲染 pass,然后**捕获两次、丢弃首帧、只保存第二帧**;首帧捕获失败只记 stderr,不让冒烟崩。

**R13 的关键副产物(改前代码在本机就会抓到未重合成帧)**:把 R13 改动临时 stash 后重跑同一批并逐像素比 —— **plugins / plugins-dark 差 2301 px(0.465%,x318..573 y249..318),改前那帧该区域整片空白,缺了插件页空状态**(`U.Empty("◇","还没有安装插件",…)`);改后与 11/12 盒子参考帧同区域一致。这把「capture 早于渲染完成」从猜测变成了本机因果证据。**但 R8 那次「与上一页完全相同」仍未复现,不能声称已修掉它**:本机是框架依赖产物,没有单文件自解压那一段。

**主 agent 复核 R13**:Release 重编 **0 条 CS/CA 警告**;自己连跑 8 页 ×2 批,**16 张 PNG 的 sha256 与字节数逐页、逐批与 R13 报告完全一致**(launch `27bc9fe4…` / 563098B,library `4e0c364a…` / 45829B,download `30f195d2…` / 23655B,plugins `856adbc1…` / 35012B,settings `318920d4…` / 37893B,ai `ecb78e19…` / 37553B,library-dark `2d075f90…` / 43859B,plugins-dark `6390b2c0…` / 33574B),同批 8/8 互不相同 ⇒ 证据为真且流程确定。

**事故与处置(必读)**:R13 与主 agent 的冒烟脚本里用了 `$home` 变量名,与 PowerShell **只读变量 `$HOME`** 撞名(赋值失败但不报错退出),于是 `TIPCL_HOME` 实际指向 `C:\Users\Administrator`,两次冒烟各在**用户目录根**写下 `config.json` / `ai_chats.json` / `ui-theme.json` / `logs\tipcl-20261113.log`。已按「CreationTime 为当天 + 路径精确匹配」的守卫逐个删除并复核;**真实用户数据目录 `%LOCALAPPDATA%\TipCL` 未被触碰**(`config.json` 仍是 `2026-11-08 17:13:58`、`ai_chats.json` 仍是 `2026-11-08 17:12:29`)。以后冒烟/无头运行一律显式给**隔离的 `TIPCL_HOME`**,且变量名不要叫 `$home`(见 D-43)。

**新发现:测试套件偶发失败(与本次改动无关,立 R14)**:当天在**未改动测试**的情况下连跑,出现两次不同的用例失败,栈都是无头会话初始化竞态:

- `ApiContractsTests.Cleaner_Language_Themes_Accounts_AreWired`:`System.InvalidOperationException: Call from invalid thread`,栈在 `AvaloniaHeadlessPlatform.Initialize` → `Compositor..ctor` → `RenderLoop.Add`;
- `AiPageResidualTests.SlashMenu_ShowsAndHides`(同一栈,`tests/TipCL.Tests/App/TestApp.cs:50`)。

两者都不经过 `SmokeRunner`(测试里只有 `Skip` 的 `SmokeIntegrationTests` 提到它),所以不是 R13 引入的;但它让「全绿」这个验收判据本身不可靠,必须修。

### 2026-11-13 M4-H R13 数字口径(便于以后对齐)

- 8 页冒烟总时长:改前 5330ms → 改后 8642 / 8685ms(每页 +~410ms,来自 400ms 最小 settle)。
- `SMOKE_WAIT=1` 时实测 1640ms ≈ `1050 − 400 + 1000`,即显式等待仍是原语义、没有被叠加。
- 参数兼容性抽查全部 exit=0:`SMOKE_TASKS=1 + SMOKE_PAGE=tasks`、`download + SMOKE_SEG=2`、`settings + SMOKE_SETTINGS_TAB=1`(31957B ≠ 默认 37893B,切页生效)、`library + SMOKE_PROBE=1`(239 行 PROBE)。

### 2026-11-13 M4-H R14 测试套件偶发 `Call from invalid thread`:根因与修复(移植代理;主 agent 复核)

- **现象**:不动任何测试连跑 `dotnet test`,偶发**单条**失败。主 agent 当天亲见 1 次 `AiPageResidualTests.SlashMenu_ShowsAndHides`;代理统计改动前 32 次运行里 **4 次失败、4 个不同用例**,栈同型:`TestApp.Run(TestApp.cs:50)` → `EnsureApplication/SetupUnsafe` → `AvaloniaHeadlessPlatform.Initialize` → `Compositor..ctor` → `RenderLoop.Add` → `VerifyAccess` → `Call from invalid thread`;另一形态是 `PushFrame` → `PlatformNotSupportedException`。
- **先排除并行(重要)**:`tests/TipCL.Tests/AssemblyInfo.cs:6` **早已** `[assembly: CollectionBehavior(DisableTestParallelization = true)]`,探针在 10 次运行 ~1820 次派发里记录到 **0 次并发 `TestApp.Run`** ⇒ 「加集合 / xunit.runner.json / assembly 特性」三种并行改法都是 no-op,**根因不在并行**。(主 agent 起初就是按并行假设开的单,被这一条否掉了。)
- **真根因(Avalonia IL + 最小复现证实)**:`Dispatcher.UIThread` 是**进程级缓存的静态实例**(`s_uiThread ??= CreateUIThreadDispatcher()`),其线程亲和来自构造它的那份 `ManagedDispatcherImpl`(`_loopThread == new 它的线程`);而 `HeadlessUnitTestSession` **每执行一次派发**都会 `EnterScope → Dispatcher.ResetForUnitTests()`(把该静态置空、旧调度器就地改成 Dummy)+ `AppBuilder.SetupUnsafe()`,派发结束再置空 ⇒ **每个派发边界都存在一段 `UIThread == null` 的窗口**。窗口里先读到它的线程就成为「UI 线程」:最常见是会话线程自己(`SetupUnsafe → Application.RegisterServices → SetValue → VerifyAccess` 在 headless 绑实现之前就读),其次是产品码后台线程(`src/TipCL.App/Common/Api.cs`、`Common/TaskStore.cs` 在任意线程 `CheckAccess/Post`)。谁抢到,装进去的调度器就归谁 ⇒ 会话线程随后在 `RenderLoop.Add`/`VerifyAccess` 上报 `Call from invalid thread`;窗口里若解析不到实现则装 `NullDispatcherImpl`(不是 `IControlledDispatcherImpl`)⇒ `PushFrame` → `PlatformNotSupportedException`。**毒源**:`IconLibTests` 原静态构造在**测试线程**上另做了一次无头初始化,把一份「归测试线程所有」的实现留在**根** locator 作用域(`AvaloniaLocator.Current/CurrentMutable` 是进程级静态、非线程本地)。
- **修复(只动 `tests/**`)**:① `tests/TipCL.Tests/App/IconLibTests.cs:13` 删掉那次多余的第二次无头初始化(该类 4 个用例本来就 `TestApp.Run` 落在会话上,`Geometry.Parse` 在会话里已就绪);② `tests/TipCL.Tests/App/TestApp.cs` 新增 `StartSession()` + `PinSessionDispatcher()`:起会话后先做一次**同步预热派发**,在会话线程上把自己那份 `IDispatcherImpl` 发布到**根** locator 作用域当兜底 ⇒ 窗口里无论谁抢先创建 UI 调度器,创建出来的都归**会话线程**,`VerifyAccess/PushFrame/Post` 全部照常。用例语义不变(每派发仍 `EnterScope + Reset + SetupUnsafe`,子作用域优先级更高),预热失败被吞掉、退化为原行为。
- **验收**:代理连跑 **22/22 全绿**;主 agent **独立连跑 8/8 全绿**(每次 `失败: 0,通过: 334,已跳过: 1,总计: 335`、exit 0,平均 wall **24.2s**;改动前平均 30.7s ⇒ **没有变慢**,修复不含任何串行化)。累计 30 次连续全绿,对照改动前 4/32 ≈ 12.5% 的失败率,「纯靠运气」的概率约 **1.8%**。用例总数前后一致 **335 = 334 passed + 1 skipped**(仍是 `SmokeIntegrationTests.SmokeArg_Renders_MainWindow_To_SmokePng` 的 `[Fact(Skip=…)]`),**没有删用例、没有加 skip、没有放宽断言**。Release 构建 0 条 CS/CA 警告。
- **证据**:`_cmp/r14-report.md`(现象表 / IL 摘录 / 探针日志 / 最小复现 / 22 次逐次表)、`_cmp/r14-{pre,probe,fix}-test*.txt`、`_cmp/r14-fix-summary*.txt`、`_cmp/r14-repro-{baseline,fixed}.txt`(基线 13/13 失败、修复 9/9 通过,100μs 时间线显示 ~50μs 窗口与调度器归属被纠正)、`_cmp/r14-probe-log-FAIL2.txt`(`FOREIGN-OWNER owner=#10 (session=#0)`)。
- **留下的权衡/风险**:兜底用反射访问 Avalonia 内部(`Avalonia.AvaloniaLocator.Current` / `_parentScope` / `_registry` / `GetService`);将来升级 Avalonia 若改名会**静默失效**,视作退回「偶发失败」而不是新增失败。`PushFrame` 那一形态只复现出同族机制、未逐帧复现原现场。

### 2026-11-13 M4-H R15 UiPrefs 持久化:补上 D-19 的「缺口 B」(移植代理;主 agent 复核)

- **做了什么**:新增 `src/TipCL.Core/Launcher/UiPrefs.cs`(语义照 Windows `src/TipCL/UiPrefs.cs`,落点改为 `config.json` 的 `ui_prefs` 键)+ 三处接线:`LibraryPage`(折叠态 `lib:`、版本收藏)、`VersionManagePage`(折叠态 `vm:`、与实例库共用同一张收藏表)、`CatalogPage`(当前实例)。两页原先各有一对**进程内静态表(折叠态 + 收藏)已删净**;`Config.cs` 的默认配置补 `ui_prefs`(老配置下次启动按既有迁移逻辑补键并重写一次)。
- **键布局**:`ui_prefs.expanded`(`lib:` / `vm:` 前缀 → bool)、`ui_prefs.vm_favorites`(实例 → 版本 id 数组,两页共用)、`ui_prefs.catalog_instance`。真落盘片段见 `_cmp/r15-json-home/config.json`(`vm_favorites` + `expanded` + `catalog_instance` 三块都在)。
- **不重复造的项(避免两个真源)**:`last_user` / `ui_notes` / `ui_dark` / `ui_motion` 本就落同一份 config.json;`AnimScale`(Linux `Motion` 只有 `Enabled`,全仓无全局缩放因子)、`SideWidth`/`SideFrost*`(v2 外壳无侧栏)判为**不适用**。
- **健壮性**:缺键 / 空字典 / 类型不符 / 坏 JSON 一律取默认值不抛(有专门用例,含真·坏 JSON 文件);写失败只记一行日志。
- **测试**:335(334+1)→ **343(342+1)**,净增 8 条(prefs 层 6 条 + 页面接线 2 条);**负控**:把 `Load` 临时改回进程内静态缓存 → 3/6 失败(含「收藏必须来自磁盘」那条),按字节还原后 6/6 通过 ⇒ 回归用例有牙。
- **主 agent 复核**:Release **0 条 CS/CA 警告**;`dotnet test` 独立连跑 2 次均 **343(342+1) 全绿**;磁盘 JSON 片段、负控/正控日志与报告一致;`last_user` / `ui_notes` 的既有键已逐行核对(`LaunchPage.cs:616/927/1031`、`:338/341`);两页静态表 grep 计数 0。
- **遗留(如实)**:① 每次用户手势都会同步整份重写 config.json,极端占锁最坏约 2.5s 会阻塞 UI 线程(未做防抖/后台写,见 D-45);② **没有点击级 UI 测试** —— 「点星 → 重启 → 收藏还在」是「prefs 往返(用全新 Config 实例从磁盘读回)+ 页面接线 + harness 实操」拼证,不是 GUI 端到端;③ 页面接线测试用反射调私有方法(改名即编译失败,属有意契约)。

### 2026-11-13 M4-H R21 AppImage 组装流程实机打通(主 agent;最终归档待收尾)

- **卡在哪**:`tools/package.sh` 第一步是 `dotnet publish`,而盒子(Ubuntu 24.04.5)**没有 dotnet** ⇒ 这条脚本在盒子上根本走不通,`dist/` 里因此一直只有 `TipCL-linux-x64/` 与 zip、**没有 `.AppImage`**(脚本里 `linuxdeploy` 那段从未被执行过)。
- **打通后的流程**:本地 `tools/package.ps1 -SkipWin` 出单文件 → 拷到盒子 → 盒子上组装 AppDir(AppRun / desktop / icon 照 `tools/package.sh` 的布局)→ `APPIMAGE_EXTRACT_AND_RUN=1 linuxdeploy-x86_64.AppImage --appdir ... --output appimage`。两个前置条件都是本轮踩出来的:**盒子必须装 `file` 包**(缺了 `appimagetool` 直接报 `file command is missing but required`,已 `apt-get install -y file`),**运行侧用 extract-and-run 免 FUSE**(已验证可用)。
- **干跑结果(用的是当时的 `tipcl14`)**:`TipCL-x86_64.AppImage` = **38,959,608 B**;`TIPCL_HOME=<隔离沙箱> APPIMAGE_EXTRACT_AND_RUN=1 ./TipCL-x86_64.AppImage --smoke` → **exit 0** + `smoke.png` 60,101 B + 应用日志 **0 WARN**。
- **归档**:`progress/M4-H-R21-AppImage组装与实机验证.md`(可复现步骤 + 两条前置条件);证据 `_cmp/box-appimage-out.txt`、`_cmp/box-appimage2-out.txt`。最终产物出来后重做一遍,并补一次「不带 extract-and-run 的裸跑」看这台盒子的 FUSE 到底能不能挂。

## M4-H R16:启动页「分辨率」+ 线上新闻(2026-11-13,移植代理;主 agent 独立复核)

两件事一起做,因为都落在启动页;顺手修掉一个把新入口挡死的既有 bug。

### 一、启动页「分辨率」(补上 §2 第 52 行那个 🔷)
- 新 `src/TipCL.Core/Launcher/LaunchResolution.cs`(90 行):`Parse`(设置里的 `[宽,高]` → 宽高;缺键 / 不是两元序列 / 元素非数字或 ≤0 **逐槽位**回落 854×480)、`ParseText`(输入框文本,同样回落)、`Read()` / `Write()`(写后立即落盘)、`ToPositive`。
- `Config.cs:107`:DEFAULT_CONFIG 增 `default_resolution = [854,480]`;Windows 侧的 `width` / `height` 键**保留但 Linux 不读不写**(只为兼容老 config.json)。
- `LaunchPage.cs`:`_wBox` / `_hBox`(74 宽,与 Windows 同);`ApplyResolution()` 在 `OnActivate`(:594)与首次填充(:630)把设置灌进框;`SaveResolution()` 在 **LostFocus + Enter** 时写回设置并归一化回框;`LaunchAsync`(:960-973)不再写死 854 / 480。
- 入口位置照 Windows:`LaunchPopups.BuildConfig` 的「更多设置」折叠区,排列 **Java → 内存 → 分辨率 → 直连**(与 Windows `BuildConfig:1504` 同序);没塞进 chip 行(那行是只读摘要,Windows 也没有分辨率 chip)、也没塞进设置页(缺「启动前顺手改一下」的位置)。
- 兜底:`LaunchCore.cs:121-131` 对**不带** width / height 的入口(联机大厅直连、崩溃页重试)按 `default_resolution` 补 —— Windows 是每条调用链各自传(`BackendApi._launch_into_server:4854`),Linux 收在唯一一处。

### 二、线上新闻(`cached_news` / `fetch_news` 从空桩接上真数据)
- 新 `src/TipCL.Core/Launcher/News.cs`(163 行):两条源 `launchercontent.mojang.com/v2/javaPatchNotes.json` → `.../javaPatchNotes.json`;缓存 `<ROOT>/cache/news.json`(= `$TIPCL_HOME/cache/news.json`,与 Windows `PPath.Join(Utils.ROOT,"cache","news.json")` 同名同层);最多 12 行;正文 >160 字截到 160 + `...`;行字段 `{title, body, version, image, date}`(title←title|version|id,body←shortText|body|subtitle,image←image.url|image|cardBackground,date←date|updated_at 前 10 位)。HTTP 走仓库自带 `DownloadManager.FetchJson(url, 15)` → `Net.Request`,**没引新包**。
- `Api.cs:498-503`:`cached_news → News.LoadCached()`、`fetch_news → News.Fetch()`;`fetch_news` 跑在 `CallAsync` 的线程池线程上,不占 UI 线程。页面侧 `LaunchPage.FillNews` 一行没改(数据结构与参考版一致)。
- **与 Windows 的有意差异(见 D-47)**:Windows 在「两条源都失败且缓存为空」时把最后一个异常抛出(`News.cs:89-92`);Linux 侧调用方是启动页那条 fire-and-forget 的新闻行,抛出会把整页带崩,故改为**只记日志 + 返回空**(页面显示「暂无新闻」)。`_rows_from` 遇坏载荷同样返回空而不抛 KeyError / TypeError。

### 三、顺手修掉的既有 bug(挡在分辨率入口前面的那个)
`LaunchPopups.OpenConfigPopup` 原本是 `_configBody = (Border)BuildConfig();`,而 `BuildConfig()` 返回 `Control`(实际 `StackPanel`)→ 一点齿轮就 `InvalidCastException`,**整个「启动配置」浮层(实例 / 版本 / 用户 / 内存 / 分辨率)在 Linux 上根本打不开**。处置:字段改 `Control?`、去掉强转(`LaunchPopups.cs:33` / `:76-79`),并加回归用例(先写失败用例拿到 `Unable to cast object of type 'Avalonia.Controls.StackPanel' to type 'Avalonia.Controls.Border'`,见 `_cmp/r16-test-popup-red.txt`)。**不改 `BuildConfig` 的返回类型**,避免动到那条链上的其它调用点。

### 四、主 agent 独立复核(不采信自证)
| 项 | 主 agent 实测 |
|---|---|
| Release 构建 | exit 0,**0 条 CS/CA**(4 行 NU1900 华为云镜像噪声) |
| `dotnet test` ×2 | 每次 **355 = 354 通过 + 1 跳过 + 0 失败**(R15 的 343 → +12 条新用例) |
| 冒烟 **12 场**会话(比移植代理的 8 场更宽:6 页 + 2 明暗 + `tasks` + 下载 3/5 分段 + 设置 0 号内层) | **12/12 exit=0 出图、WARN 0、ERROR 0** |
| 新闻真实网络(**主 agent 自己抓**) | HTTP 200、260,536 B、首条 `Minecraft 26.4 Snapshot 8`(date `2026-11-10`);产品代码在**全新 sandbox** 里现抓写出 `cache/news.json` 3,918 B / 12 行 / 首条 body 长度 163(=160+「...」) |
| 视觉 | `_cmp/lead-r16-smoke/launch/smoke.png` 底部真显示「新闻 Minecraft 26.4 Snapshot 8 ›」 |
| 真实用户数据 | `%LOCALAPPDATA%\TipCL` 全部 mtime 未变(`config.json` 仍 `2026-11-08 17:13:58`,profiles 内无任何今日文件) |
| Windows 参考仓库 | 6 小时内 **0 个文件**被改 |
| 依赖白名单 | 无 csproj 改动 |

### 五、如实说明的边界
- 兜底源 `.../javaPatchNotes.json` 未被单独走到(主源成功时不会请求它);「不可达」路径是移植代理用 `TIPCL_HTTP_REPLAY` 指向死端口真跑出来的,不是拔网线。
- 启动页「内存」滑条仍然只 `Set` 不 `Save`(既有行为,本轮未动)。
- 分辨率只有「同一个键 + 激活时重读」,**没有**双向监听:设置页与启动页同屏同时改仍会后写覆盖前写(Windows 同样如此)。
- 未做真机(盒子)验证;盒子上的端到端验证并入 R21 的最终 AppImage 那一步。

## M4-H R19:权限确认卡补上「为什么需要你确认」(2026-11-13,移植代理;主 agent 复核并补做 R19b)

### 一、断的是哪条链
参考版 `ConfirmCard` 有两个信息槽:**label**(做什么,来自 `Tools.ConfirmLabel` / Linux 的 `Tools.Label`)与 **reason**(为什么这一步要你点,来自 `Permission.Decide` 的 `PermissionResult.reason` —— 12 句中文文案在参考版 `Permission.cs:187-252`,界面侧在 `Pages/AiPage.cs:2583-2620` 取出显示)。Linux 侧 `ToolRunner.Decide` 只返回 `allow / ask / deny`,**没有理由**;`AiPage.ConfirmAsync` 把从 `Tools.Label` 拿到的**标签**塞进了卡片的 label 槽、第三参恒为 `""` —— 于是 `ConfirmCard` 里「非空才渲染」的那行永远不渲染。R19 把这条链接上。

### 二、改了什么
| 文件 | 改动 |
|---|---|
| `Core/Launcher/Ai/ToolRunner.cs` | 新增 `record struct PermissionVerdict(decision, reason)`;`Decide` 返回「裁决 + 理由」(不留无理由重载,调用点全部同步 —— 分开返回正是断链成因);`McpVerdict` 同样带理由;`Confirm` 回调签名加 `reason`(`(call, label, reason, preview)`);`RunAsync` 里那个命名错误的局部变量 `reason`(其实是标签)改名 `label` |
| `App/Pages/Ai/AiPage.cs` | `ConfirmAsync(call, label, reason, preview)` → `new ConfirmCard(call.name, label, reason, ...)`;**删掉**「第三参在 Linux 侧留空」的过期 doc 注释 |
| `App/Pages/Ai/AiFixView.cs` | 同上(同一个毛病、同一处过期注释) |
| `Core/Launcher/Ai/AiSelfTest.cs` | 断言跟新签名,并 +2 条理由断言(自检 50 → **52** 项) |
| 测试 | 新增 `App/AiConfirmReasonTests.cs`(5)+ `Core/AiPermissionReasonTests.cs`(7);`AiConfirmChainTests.cs` / `AiToolsTests.cs` 跟随签名 |

文案逐字对位核过:11 句与参考版逐字节相同(只读操作 / 免确认模式 / 当前是「只看不动」模式,不能执行这类操作 / 删除操作仍需确认 / 写操作直接执行 / 高风险操作需要确认 / 写操作需要确认 / 规则允许 / 这条操作被你的规则禁止 / 规则要求先询问 / 外部 MCP 工具能力未知,需确认);`default / custom` 档按 `risk == "high"` 分句(判据同参考版 `:250` / `:252`),**裁决本身没变**。本轮主 agent 又抽验了一遍这 12 个字面量确实都在 `ToolRunner.cs` 里。

### 三、主 agent 补的两处收口(R19b)
1. **`ai_permission_dont_ask` 从「写了没人读」变成真生效**:Linux 的 `Config` 一直写着这个键的默认值(`Config.cs:122`),而全仓没有消费点;参考版在 `Agent.cs:571` + `:1149-1152` 消费它 —— 需要确认的写操作**直接拒绝**,理由「用户开启了「不询问」模式」。现在 `ToolRunner.ApplyDontAsk` 按同一语义叠加(只作用于 `ask`;`allow` / `deny` 保持原样,自定义规则说 allow 也不会被改写)。
2. **拒绝的理由进步骤行**:被拒时 `call.error` 从泛泛的「当前权限档位不允许」改成「已拒绝:&lt;理由&gt;」,`AiPage.Summarize` 对被拒的调用显示它(照参考版把 reason 写进 denied 工具状态)。模型可见的文本**没动**(仍是 `permission_denied` 的结构化错误),改的只是界面那格。

### 四、主 agent 独立复核(不采信自证)
| 项 | 主 agent 实测 |
|---|---|
| Release 构建 | exit 0,0 条 CS/CA |
| `dotnet test` ×2 | 每次 **371 = 370 通过 + 1 跳过 + 0 失败**(R16 的 355 → +16:移植代理 12 条 + 主 agent 4 条) |
| `--ai-selftest` | **通过 52 / 失败 0 / 跳过 0**,exit=0 |
| 冒烟 8 场(Release,隔离 `TIPCL_HOME`) | **8/8 exit=0 出图、WARN 0、ERROR 0** |
| 红证据(移植代理) | `_cmp/r19-app-red.txt`(改前 3 失败,`Expected "写操作需要确认" / Actual null` —— 卡片那行根本没渲染)、`_cmp/r19-core-red.txt`(改前 `CS0426` 无 `PermissionVerdict`)、`_cmp/r19-core-mutation-red.txt`(负控:清空两句理由 → 3 失败,已还原) |
| 红证据(主 agent 的 R19b) | 变异掉 `ApplyDontAsk` 后,主 agent 那 4 条里**正好 2 条红**(不询问开关那条 + 步骤行理由那条),还原后按 SHA256 校验**字节级一致** |
| 边界 | `ConfirmCard.cs` 一行未改;`docs/` / `docs/dev/PROGRESS.md` / `docs/DECISIONS.md` / `progress/` 由主 agent 写;无 csproj / 依赖改动 |

### 五、如实说明
- **`PermissionNote`(把当前档位写进系统提示)仍未做**,而参考版是**真的消费**它的(`Agent.cs:348` / `:368`,6 句「[权限设置] …」,见 `Permission.cs:256-276`)。这是本轮新发现的真缺口,已记进 `docs/PARITY.md` §9.4,仍未做 —— 属独立条目(要把档位随每轮注入系统消息,会改模型可见文本)。
- `PermissionVerdict` 只带 `decision + reason`,**不带**参考版的 `rule_id`:Linux 的「一直允许」是按**工具名**记的(`_alwaysAllowed`),没有「按规则记住」的界面入口,补 `rule_id` 是无消费方的死重。
- 主 agent 新增用例的第一版里,有一处**半角/全角逗号抄错**(实现与参考版都是全角 `U+FF0C`),已改成断言关键片段;整句逐字符对位由 `Core/AiPermissionReasonTests` 负责。

## M4-H R17:Markdown 链接真的能点了(2026-11-13,主 agent)

**背景**:参考版 `MdView.cs:367` 用 WPF 的 `Hyperlink` —— 天生可点、点开浏览器。P5 移植时 Avalonia 的 `Span` 不是 `Control`(没有 `Cursor` / `ToolTip` / 事件),于是链接只能画成「主题色 + 下划线」,`docs/DECISIONS.md` D-22 把它记成一条平台限制(「不可点、不弹 URL 提示」)。

**改法**:Avalonia 里 **`Inline` 可以是控件宿主** —— `InlineUIContainer`。链接改用 `InlineUIContainer`,里面放一个真 `TextBlock`(同样的下划线 + `B.AccentText` 主题色,字号 13.5 与段落一致),挂上:
- `Cursor = Hand`(悬停能看出可点)、`ToolTip` = URL(悬停看到地址);
- `PointerReleased` → `MdView.OpenLink(url)` → `MdView.UrlOpener`(默认按平台走 `xdg-open` / `open` / Windows `ShellExecute`;测试里换成收集器,**不会真弹浏览器**)。

空 URL 直接忽略;打不开浏览器只当没打开,不抛(与各页私有的 `OpenUrl` 同一套做法)。**视觉不变,只增加交互。**

**测试**:`tests/TipCL.Tests/App/MdViewLinkTests.cs` 4 条 —— ①链接渲染成 `InlineUIContainer`(不是 `Span`),显示人读文字、tooltip 是 URL、光标/下划线/字号都在;②点击走 `OpenLink` → `UrlOpener`,空 URL 不进打开器;③粗体/斜体/删除线/纯文本没被带偏(且没有链接时不出现宿主控件);④**粗体里与列表里的链接**同样可点。

**我自己在这里踩的两个坑(如实记)**:
1. 测试第一版的收集器**只扫段落顶层**的行内元素 —— 粗体里的链接、列表项里的链接都扫不到,于是那两条用例假红(移植代理跑全量时先看到,我自己复核也复现了)。改成递归收集(控制树 + 行内树);
2. 断言写了 `inner.Text == "文档"`,但文字是加在 `Inlines` 里的 `Run` 上(`Text` 属性为 null),同样假红。改成拼接 `Run.Text`。

**未覆盖(如实)**:
- 用例断言的是「结构与打开链」,**没有**真的构造 `PointerReleasedEventArgs` 抬一次事件 —— 那 2 行接线靠代码阅读确认;
- **链接在段落里的像素级排版没有截图证据**:全仓没有任何页面在冒烟态下渲染 Markdown 链接(冒烟态 AI 页是空态),所以只能靠「字号 13.5 一致 + `BaselineAlignment`」这类数值/结构断言兜住,不能声称「真机看着没问题」;
- 链接的悬停态(变色/下划线常亮)没做 —— 参考版的 `Hyperlink` 自带,这里保持静态样式。

## M4-H R18:导入多选 + 数据包装进存档(2026-11-13,移植代理;主 agent 复核并核实三条参考版缺陷)

### 一、导入多选(参考版能多选,Linux 只能单选)
- 参考版有 `Dlg.PickFiles`(`Multiselect = true`,`Services/Dlg.cs:452-474`),被三处调用:下载页「导入本地」(`CatalogPage.cs:952`)、反馈页「添加附件」(`FeedbackPage.cs:167`)、模组对话框「导入模组」(`ModsDialog.cs:36`)。
- Linux 侧三处都是单选 `Dlg.PickFile`。本轮补齐:`Common/Dlg.cs` 新增 `PickFiles`(返回 `Task<string[]>`,**取消 = 空数组**、`AllowMultiple = true`、过滤器与 `PickFile` 同形;另加测试注入点 `PickFilesOverride`,照 `PageLayoutIO.PickFileDialog` 的既有做法,生产从不设置),`PickFile` 一字未动;新增 `Common/ImportBatch.cs` 统一汇总口径。
- 三处入口改成多选循环,并把「导入一个文件」抽成单文件方法(`CatalogPage.cs:859-913`、`FeedbackView.cs:226-290`、`ModsDialog.cs:170-201`)。**口径**:取消 → 什么都不做、不报错;**单选(N=1)逐字沿用改动前的提示 / 状态 / 重载**;只有 N>1 才追加「导入 N 个:成功 X,失败 Y」+ 逐条「文件名:原因」(`Total <= 1` 直接返回空串,物理上不可能给单文件加提示)。**既有测试一条断言都没改。**

### 二、数据包装进存档:三条参考版缺陷(不照抄,按真实语义实现)
移植代理先做了逐条路径对位,发现 Core 这段与参考版**逐行相同**(去掉 Linux 头注释后 diff = 0 行),差异都在共享实现里;三条都判定为**参考版缺陷**,已按仓库纪律在 Linux 侧修正并登记:

1. **「装进哪个存档」等于白选**:页面把选择写成 `extra["save"]`(`CatalogPage.cs:753`),而 Core 侧**没有任何地方读这个键**。主 agent 独立核实:全仓库搜 `["save"]` / `Get("save")` 只有这一处**写入**,没有读取(与 `docs/dev/PROGRESS.md:154` 遗留(2) 那句一致)。→ Linux 侧落地:装完就地复制进该存档的 `datapacks/`;进不去只记一条带原因的日志(数据包本身已装好),不把已成功的安装报成失败(`Api.cs:1442-1467`)。
2. **隔离版本下「列表里有、点下去说没有」**:源路径硬编码 `<实例>/datapacks`,无视 `version_id`(参考版 `Saves.cs:85-86`;主 agent 已核对该行原文),而带 `version` 的 `get_installed_datapacks` 列的是 `<实例>/versions/<版本>/datapacks`。→ 改为**版本目录优先、实例根回退**(`Saves.cs:99-104`),防路径穿越的判据(`_find_datapack`)保留。
3. **凭空造空壳存档**:存档目录不存在时无条件 `EnsureDir(<游戏目录>/saves/<存档>/datapacks)`(参考版 `:92-93`),游戏里那是个打不开的假世界;同文件的 `DeleteSave`/`OpenSave` 是会检查存在性的。→ 改为显式抛 `存档不存在: X`,一个目录都不建(`Saves.cs:105-109`)。

**保持不动(两版一致)**:同名文件就地覆盖不产生副本;目标 `datapacks` 目录不存在就创建;目标路径与版本隔离游戏目录算法两版逐行相同。

### 三、主 agent 独立复核(不采信自证)
| 项 | 主 agent 实测 |
|---|---|
| Release 构建(App + Core) | 均 exit 0,**0 条 CS/CA**(`TipCL.Linux.sln` 全量编译时另有一条 **既有** `CS8625`(`tests/.../UiPrefsTests.cs:157`),该文件未被本轮触碰,非本次引入) |
| `dotnet test` ×2 | 每次 **397 = 396 通过 + 1 跳过 + 0 失败**(R16 的 355 → +42:R19/R19b 16 + R17 4 + R18 22) |
| 冒烟 **10 场**会话(含下载页数据包分段 `SMOKE_SEG=3`、设置页 6 号内层「反馈」、明暗两页) | **10/10 exit=0 出图、WARN 0、ERROR 0** |
| 三条参考版缺陷的判定 | 主 agent 逐条回参考仓库核对:`Saves.cs:85-86` 源路径写死、`:92-93` 无条件 `EnsureDir`、全仓 `["save"]` 无读取 —— **三条均属实** |
| 边界 | 未碰 `docs/` / `docs/dev/PROGRESS.md` / `docs/DECISIONS.md` / `progress/`、未碰 `Pages/Ai`(含主 agent 正在改的 `MdView.cs`)与 `LaunchPage*`、无 csproj 改动 |

### 四、如实说明
- **系统文件对话框本身没在真机点过**(无头环境点不了 GTK/portal 对话框),`AllowMultiple = true` 只有代码与注入点测试覆盖;真机只验证到「多选循环把每个文件都处理了」这一层。
- 存档管理页的「装数据包」列表**仍按实例根**列(与参考版一致,未改):隔离版本下只能从实例共享数据包里选。要让列表也列版本目录,需要给 `get_installed_datapacks` 带上 `version`,属独立条目。
- 测试暴露的一条**主 agent 自己的问题**:同一轮里 R17 的 `MdViewLinkTests` 有 2 条假红(**收集器只扫段落顶层** → 粗体/列表里的链接扫不到;断言写 `inner.Text` 而文字在 `Inlines` 的 `Run` 上),已改成递归收集 + 拼接 `Run.Text`,R17 提交前已是 397 全绿。

### 2026-11-13 M4-H R21b 真机最终验收:两条只在真机暴露的 P0 + 最终 AppImage(主 agent;移植代理修,主 agent 复核)

**一、真机验收发现两条 P0(都已修,都在真机复验)**

| # | 现象 | 根因 | 修法 | 真机验收 |
|---|---|---|---|---|
| 1 | 首启「同意门」点「同意」/「暂不同意」**窗口纹丝不动**(此前只能 `xdotool windowclose` 硬关,调用方还把结果当成「取消」写进配置) | `Dlg.Ask / Choose / Prompt` 只 `TrySetResult`、**没有人关窗**(Windows 参考版是 WinForms 图层,`DialogResult` / `layer.Close()` 会顺带关掉图层) | 私有 `Finish<T>`:先落结果(用 `TrySetResult` 的返回值判「已收尾」)、再 `win.Close()`;`Alert` 改单按钮「知道了」;`Prompt` 补「取消」 | 点「同意」→ 对话框消失 + `config.json` 写 `feedback_consent: true` + 进程存活 + 无功能异常 |
| 2 | 启动配置浮层里**除文字外一片空白**(实例/版本/用户/Java/内存滑块/分辨率输入框全看不见),而主窗口里同一批控件正常 | `MakePopup` 造的 `Popup` **没挂进页面树** → 隐式 `ControlTheme` 的宿主链断掉(显式主题与 `Application` 级 `Res.Bind` 不受影响,所以呈「显式主题能画、隐式主题画不出」) | `MakePopup` 把 Popup 加进页面根面板;拿不到面板时记 WARN,不静默退化 | 浮层完整渲染(实例 `.minecraft` / 版本 / 用户 `Player` 占位 / Java `自动选择` / 内存滑块 + `4096 MB` / 分辨率 `854 × 480` / 直连 `ip:port` 占位);**在浮层里改分辨率真的落盘** |

**二、最终 AppImage 与真机端到端**

- 本地 `tools/package.ps1 -SkipWin` → 盒子上组装(流程见 `progress/M4-H-R21-AppImage组装与实机验证.md`):`TipCL-x86_64.AppImage` = **38,967,800 B**,sha256 **`1176a917607d8b16fca60c600a09c71a5c2a7d74957ea04a430e27b38ca1ee8e`**。
- **裸跑(FUSE,不带 `APPIMAGE_EXTRACT_AND_RUN`)**:`TIPCL_HOME=<隔离沙箱> ./TipCL-x86_64.AppImage --smoke` → **exit 0**、`smoke.png` 574,076 B、应用日志 **0 WARN / 0 ERROR**。
- **组装这一步现在是一条脚本命令**(不再是手工敲的说明):`tools/package.sh` 新增 `--appimage-only`(本机发布、盒子组装的分工),在盒子上真跑一次 → `linuxdeploy` 末尾 `Success`、产物 **38,967,800 B**(与归档件同尺寸,sha256 不同属预期:squashfs 写 mtime)、随后裸 FUSE `--smoke` **exit 0** / `smoke.png` 574,566 B / 0 WARN 0 ERROR。**这一跑当场揪出这条分支从来没对过**:linuxdeploy 的 `--desktop-file` / `--icon-file` 只写了文件名,而脚本是 `cd dist` 之后调它的(那两个文件在 AppDir 里)⇒ `ERROR: No such file or directory: tipcl.png`;改成 AppDir 内路径后出包成功(见 D-55)。
- **GUI 端到端(隔离 HOME:`first_run=false`、无 `feedback_consent` 键)**:同意门弹出 → 点「同意」关窗并落盘 → 主窗口正常(启动游戏 / 齿轮 / 联机 / chips `Java 自动`+`4 GB` / 新闻行「Minecraft 26.4 Snapshot 8」)→ 齿轮打开「启动配置」→ 展开「更多设置」→ 分辨率字段改成 1600 × 900 → `config.json` 的 `default_resolution` 逐次变化 → 复原 854 × 480;全程无功能异常(唯一噪声是 Avalonia X11 的 AppMenu DBus 无主任务异常,见下方遗留第 1 条)、进程存活。
- **R16 的「分辨率」在真机上是真的能改**(两条路径分别证到):设置页「通用 → 默认分辨率」(独立于浮层缺陷)`[854,480] → 1920×480 → 1920×1080 → 复原 854×480`;浮层内 `[854,900] → 1600 → [1600,480] → 900 → [1600,900] → 复原 [854,480]`。两处写的是**同一个** `config.json` 键。
- **主 agent 的独立复核(不只信移植代理的报告)**:`dotnet test` 403 = 402 通过 + 1 跳过 + 0 失败(上一轮基线 402);`SMOKE_PROBE=popup-theme` exit 0(真实浮层 10/10,反证组 C 仍 0/5)、`SMOKE_PROBE=dialog-close` exit 0;Release 构建 0 CS/CA(只有 2 条 NU1900 镜像噪声);**布局不动**用单变量对照证:还原两个文件构建跑 4 次 + 装回修复版跑 4 次,8/8 张 launch 页 `smoke.png` 逐位相同(`070d6ad6682d6a86…`,564,149 B)。

**三、本轮顺带立下的两条真机测试纪律(已进 DECISIONS D-52)**

1. 盒子是非 UTF-8 locale 时 `xdotool search --name '<中文>'` **静默返回空**(不是没有窗口):改用 `xdotool search --onlyvisible --name ''` 枚举 + shell `case` glob 做字节匹配。
2. 点「非可聚焦区域」(浮层标题、设置页标签)**不会**把焦点从 TextBox 上移走 ⇒ 验证「离开输入框即落盘」必须点**另一个输入框**,否则会得出「保存没生效」的假结论。

**四、验收把第二遍测试跑绿的过程里,抓到一处真竞态(参考版同款,Linux 侧先修)**

上面「主 agent 的独立复核」写着 `dotnet test` 403 全绿 —— 那是**第一遍**。最终验收把全量测试连跑两遍,第二遍炸在一条看起来完全无关的用例上(`MultiPickImportTests.Catalog_ImportLocal_TwoFiles_ImportsEach`),异常是 `System.InvalidOperationException: Collection was modified; enumeration operation may not execute`,栈是 `TaskStore.RunningCount` ← `TasksPage.Sync` ← `TaskStore.Handle` 的 UI 回调。根因:`TaskStore._rows` 是普通 `List<TaskRow>`,工作线程在半路增删、UI 线程同时遍历,**两边都没锁**;Windows 参考版是**同一份无锁写法**,所以是参考版同款缺陷(记进 PARITY §6 第 11 行)。处置:Linux 侧改成「私有锁 + `ToArray()` 快照」,`TaskRow.Append` 的 `StringBuilder` 一并加行内锁并给页面一个 `LogText` 快照;新增并发回归用例,把 `TaskStore.cs` 单独还原时 **3/3 红**、装回加锁版 **3/3 绿**,全量连跑 3 遍全绿(404 = 403 通过 + 1 跳过 + 0 失败)。见 PARITY §9.9 与 DECISIONS D-54。

> 方法上的收获和这一轮的两条真机纪律一样重要:**「一次绿」不等于稳**,概率性缺陷只有连跑两三遍才露头;而且**看异常栈的行号**才能确认自己跑的到底是哪份代码(这一轮踩过一次 MSBuild 因 mtime 判定「最新」而跳过编译的坑,详见 D-54)。

**五、收尾时踩到的工具坑(已进 DECISIONS D-53)**

`tools/package.ps1` 是**带 BOM 的 UTF-8**,而 BOM 正是它在 Windows PowerShell 5.1 下能按 UTF-8 解码的前提。收尾时用编辑工具给它补两行提示,**工具静默丢掉了 BOM** —— 同一份脚本立刻从 0 个语法错误变成 18 个(`[Parser]::ParseFile` 实测:HEAD 0 错 → 掉 BOM 18 错 → BOM 放回去 0 错),而 `git diff` 看起来只是「加了两行」。改用追加式写入(`[IO.File]::AppendAllText`)后复验:PS 5.1 默认解码 0 错、`powershell -File tools/package.ps1 -SkipWin -SkipLinux` exit 0 且三行收尾提示中文不乱码;并把本轮全部改动文件(3 个源码 + 1 个测试 + 1 个脚本 + 3 个文档)逐个与 HEAD 比过 BOM,确认一个都没掉。

**六、遗留(如实,不写成已做)**

- **真机 GUI 会话里有「无主任务异常」噪声(9 条)**:盒子的 XFCE 没有 `com.canonical.AppMenu.Registrar` 这个 DBus 服务,而 Avalonia 的 X11 / FreeDesktop 集成**每开一个新窗口**都会去注册它(是 Avalonia 自己的调用:Linux 侧代码里没有任何 DBus / AppMenu / FreeDesktop 引用),于是每开一次浮层就落一条 `unhandled(Task)` + `AggregateException(DBusException: The name com.canonical.AppMenu.Registrar was not provided)`,后来这个会话累积到 24 条同一条消息。进程与功能都不受影响,**无头冒烟(不开窗口)是 0 条** ⇒ 「0 WARN / 0 ERROR」只对冒烟会话成立,不能拿它代表 GUI 会话。处置:如实记账、**不改代码** —— 要消掉它得在 `AppLog` 的无主任务异常处理器里按异常类型过滤,那属于日志降噪而不是修 bug,留给后续决策(证据:`_cmp/r22-gui.log`)。
- 「启动游戏」只做到「按 `default_resolution` 拼出启动命令并过 CLI 预检」这一层,**没有真的拉起游戏进程**(盒子上无账号、也不该真下 JVM;判据口径见 D-35)。
- **浮层的关闭行为三条都测过(先证「浮层确实开着」+「按键确实送得到」,再下结论)**:**按 `Esc` 不关闭**(4 次独立按键全部 `POPUP_AFTER_ESC=1`,且同一次会话里正向对照成立:把 `zzz` 打进浮层的「用户」输入框有 72px 字形变化、Esc 之后再输 `Q` 仍有 91px 变化 ⇒ 键确实送到了浮层,只是没人处理它;源码侧交叉 `LaunchPopups.MakePopup` 只设 `IsLightDismissEnabled = true`,全仓 `Escape` 只在 `AiPage.cs:273`);**浮层标题栏的 `×` 会关闭**(悬停出「关闭」tooltip,点击后 `POPUP_AFTER_X=0`,4 次可复现);**点浮层外 light-dismiss 会关闭**(`OUTSIDE_CLICK_AT=420,700` 经 `getmouselocation` 证实落在主窗口上,`POPUP_AFTER_OUTSIDE=0`,页面仍停在「启动」页未误切)。与 R21 记录一致,本轮未改 Esc。
  > 「让浮层自己持有 X 输入焦点再按 Esc」这个变体**测不出**:浮层是 override-redirect 窗口,xfwm4 不接管,`xdotool` 无法把 X 焦点交给它(强行 `windowfocus` 会先把焦点给 WM 的隐藏窗并让浮层失焦自关,属混淆,不计证据)。
  >
  > 上一轮那条「按 Esc 不关」的结论当时其实**没有证据**(检测脚本报浮层窗口数=0,而截图里浮层根本没打开);这一轮重做时还纠掉了两个取证方法错误:`xdotool getwindowfocus --shell` 在本机 xdotool 上不支持(之前的 `FOCUS_*` 打印的其实是「指针下的窗口」),以及 **PNG 的 md5 不能判画面**(`import` 会写 tEXt 时间戳,静止画面 md5 也不同;像素比较必须逐像素差)。
- 本地归档 `dist/TipCL-linux-x64.AppImage` 走 rsh 分片拉取:**6 MB 分片会 `h2 protocol error`,2 MB 可用**(与 push 侧的经验一致)。

### 2026-11-13 M4-H R21c:Markdown 两条 UI 欠账收口(行内码底色 + 链接悬停态;子代理改,主 agent 复核)

**背景**:PARITY §9.5 表里还挂着两条「仍未做」—— 行内码底色、链接悬停态。本轮由子代理(`deepseek-v4.1-flash:free`)实现,主 agent 独立复核。

**一、行内码底色:顺带推翻了一条前提**

- P5 的注释与 D-22 第 2 条都写着「Avalonia 的 `Run` 没有 `Background`」,于是行内码一直只有「等宽 + 主题色」。**实测这句不成立**:Avalonia 11.3.2 的 `TextElement` 有 `BackgroundProperty`(Run 是 Inline → TextElement),**而且真会被画出来**(无头 Skia 抓帧数像素:改动前整帧 `B.Hover` 像素 **0**、挂上绑定后 **100+**)。
- 最终实现照参考版原样:同一个属性、同一个键 `B.Hover`(浅 `#F2F2F2` / 深 `#2A2A2A`;上压 `B.AccentText` 的对比 **4.7:1 / 7.3:1**);字体仍是 `Mono` / 12、文字仍是 `" " + x.Text + " "`(连续空白一字未动)。
- **没走 `InlineUIContainer` 包 Border**(那条路能做圆角药丸,子代理先做通了又换掉):`InlineUIContainer` 里的控件被按**无限宽** measure、再按 natural 尺寸 arrange —— 320 宽段落里 80 字符标识符的外壳宽 **536 px 且被裁**,还不参与折行;而 `Run` 的底色只画、不参与布局 ⇒ 段落行距与折行与改动前**逐位相同**。

**二、链接悬停态**

`PointerEntered` / `PointerExited` 在 `B.AccentText` ↔ `B.Accent` 之间换前景色(浅色档 5.3:1 → 3.5:1、深色档 8.4:1 → 6.1:1,两套主题都看得出变化又都还看得清)。用**重新挂 `Res.Bind`** 而不是直接赋画刷 —— 实测重挂会顶掉旧绑定,所以离开悬停能干净回到主题色,不会把浅色画刷钉在深色主题里。R17 的三条行为(手型光标 / URL tooltip / 点击开浏览器)未动。

**三、主 agent 的独立复核(不只信子代理的报告)**

| 项 | 结果 |
|---|---|
| 红证据(主 agent 自己摘掉那一行 `run[!TextElement.BackgroundProperty] = ...` 再跑) | `--filter ~MdView`:**3 失败 / 7 通过**(两条 `Value is null` + 像素用例「只数到 0 个 #F2F2F2 像素」) |
| 绿证据(装回) | `--filter ~MdView`:**10/10 通过** |
| 全量 | `dotnet test` **连跑 2 遍:409 = 408 通过 + 1 跳过 + 0 失败**(上一轮基线 404,本轮 +5 用例) |
| Release 构建 | 0 CS/CA(只 2 条 NU1900 镜像噪声),与基线一致 |
| 冒烟 | `SMOKE_PAGE=ai` exit **0**、`smoke.png` 37,553 B、应用日志 **0 WARN / 0 ERROR**;真实 `%LOCALAPPDATA%\TipCL` 未动 |
| 编码 | 三个文件均 UTF-8 **无 BOM / LF**(`MdView.cs` bare_lf=452、`MdViewLinkTests.cs`=273、`MdViewInlineCodeTests.cs`=207) |
| 轮次标签 | 子代理自报「R18」(那是「导入多选」那轮) ⇒ 已由主 agent 统一改成 **R21c**(3 个文件共 6 处) |

**四、遗留与覆盖缺口(如实)**

- **AI 页冒烟帧改动前后逐位相同**(`smoke.png` 37,553 B,sha256 一致)⇒ 那份冒烟内容里**没有行内码**,这条特性只有单测 + 抓帧用例覆盖,冒烟覆盖不到。
- 悬停每次进/出都会重新 `Res.Bind`(即每次向 `Application.GetResourceObservable` 新订阅一次);视觉行为验证过,**旧订阅是否释放没测**(与仓库现成的 `Ui.Dyn` / Hover 用法同一套路)。
- `Run` 的底色是**整行高矩形**(不圆角、无内边距)—— 这就是参考版 WPF `Run` 的样子。
- 超长、无折行点的行内码(如 80 字符无空格标识符)在窄段落里仍会排出可视区(普通文本也一样,`TextBlock` 不在词内断行);本轮加了「段落 `DesiredSize.Width` 夹在可用宽内」的断言锁住布局层,但**被裁掉的观感没解决**,属文本排版固有行为。
- 子代理实验期间有一次真调用了默认 `MdView.UrlOpener`(可能尝试开过浏览器窗口);此后测试一律先替换 `UrlOpener`。

> **复核时的附带发现(方法层面,一并记)**:这十场冒烟的帧**并非逐位稳定** —— 同一份代码连跑两次,`settings-tab6` 取到 38,573 / 38,579 B 两个值、`plugins-dark` 取到 33,574 / 33,576 B 两个值(而 `launch` 564,149 B 与 `ai` 37,553 B 稳定)。本轮改动只碰 AI 页的 Markdown 渲染(`MdView` 全仓只被 `AiBubble` 使用),用 **A/B 单变量对照**验证:把 `MdView.cs` 还原到改动前重建再跑,`settings-tab6` 两侧 sha256 **完全相同**、`plugins-dark` 两侧互有大小 ⇒ 那点抖动**不是本轮引入的**,是这两页的帧自带少量运行间差异(动画相位 / 抗锯齿一类)。规矩:**拿冒烟帧当回归判据前,先确认那一页是逐位稳定的**;不稳定的页要比像素差或结构断言,别拿 PNG 字节数当等号(本轮主 agent 就是靠这条对照才没把抖动误判成回归)。
>
> 本轮最终验收(冻结树上):构建 App/Core exit 0、`dotnet test` **两遍**都 exit 0、`--ai-selftest` exit 0、**十场冒烟全 exit 0 且 0 WARN / 0 ERROR**、真实 `%LOCALAPPDATA%\TipCL` 未被触碰(`config.json` mtime 未变)。

### 2026-11-13 M4-H R21d:权限档位注入系统提示(`PermissionNote`)—— 收掉 R19 明确留的那一条(子代理改,主 agent 复核)

**背景**:PARITY §9.4 从 R19 起挂着一条「仍未做(如实)」:参考版会把当前档位写成 6 句 `[权限设置] ...` 注入系统消息(`Permission.cs:256-276`,消费点 `Agent.cs:348` / `:368`),Linux 侧只有裁决那一面。本轮补上。

**一、做了什么**

| # | 项 | 结果 |
|---|---|---|
| 1 | 归一化入口 | 把 `ToolRunner.Mode` 里的档位归一化**原样提出**成 `public static string NormalizeMode(object?)`;裁决 / 提示 / 自检共用一份(**不再有第二个真源**);`Mode` 仍是「实例档位优先、否则读 config、空则 default」,裁决行为未变 |
| 2 | 6 句提示 | `ToolRunner.PermissionNote(mode, dontAsk)` 与参考版 6 分支逐字对位;核对方式是**从参考仓源码正则抽字面量再比 SHA256**(6/6 相等) |
| 3 | 注入位置 | `AiAgent.SystemMessage`:**运行时上下文之后、长期记忆之前**的独立段落(参考版是三条 system 消息,Linux 侧向来合并成一条,位置对位);`AiFixView` 的崩溃修复会话抽出 `FixSystemMessage` 同位置注入 |
| 4 | 自检 | `--ai-selftest` 52 → **54** 项(「权限档位写成一句话」「权限提示进了系统消息」) |
| 5 | 回归 | 新增 `tests/TipCL.Tests/Core/AiPermissionNoteTests.cs`(7 个 Fact:档位→句子矩阵、位置、**裁决不变**) |

**二、边界(本轮刻意没做)**

- **只补「告知」,不动「裁决」**:`Decide` 的裁决 / 理由 / 拒绝文案一律未动(D-48 冻结),并有用例锁住。
- **别名档位只影响提示文本**:参考版的归一化结果也用于裁决(`auto` / `acceptEdits` / … = 写操作直接执行),Linux 的裁决只认本地五档 ⇒ 手改配置或 Windows 迁来的配置会出现「提示说会直接执行、实际每次问」。修它 = 改裁决,**等批**(已记进 PARITY §9.4 与 D-57)。
- **`ai_confirm_writes` 刻意不读**:Linux 的裁决不看这个键,读了这句提示就会与真实裁决对着说。
- 子代理路径(`AiAgent.cs:404` 强制 plan)读到的是用户配置档位、不是它自己的 plan 档 —— 与参考版同源(读 settings),未改。

**三、主 agent 的独立复核(不只信子代理的报告)**

| 项 | 结果 |
|---|---|
| 6 句逐字节 | 我自己从参考仓 `Permission.cs` 与 Linux `ToolRunner.cs` 各正则抽 6 个字面量比 SHA256:**6/6 相等**,且两侧都只有这 6 句(无多无少) |
| 全量测试 | **416 = 415 通过 + 1 跳过 + 0 失败**(基线 409,本轮 +7) |
| 自检 | `--ai-selftest` exit 0,**通过 54 / 失败 0**(那句提示在第 2089 字、系统消息共 2166 字 ⇒ 位置断言成立) |
| 构建 / 冒烟 | Release 0 CS/CA(仅 2 条 NU1900 镜像噪声);`SMOKE_PAGE=ai` exit 0 / PNG 37,553 B / 0 WARN 0 ERROR;真实 `%LOCALAPPDATA%\TipCL` 未动 |
| 编码 | 五个文件均 UTF-8 **无 BOM / LF**(bareLF:ToolRunner 727 / AiAgent 695 / AiSelfTest 370 / AiFixView 476 / 测试 246) |
| 轮次标签 | 子代理自报「R20」⇒ 已统一改成 **R21d**(测试文件 2 处) |

**四、遗留(如实)**

- 上面那条**别名档位与裁决不一致**:只在手改配置 / Windows 迁来的配置里出现,修它要改裁决(未批)。
- 子代理(被强制 plan 的子执行器)看到的是用户配置档位 —— 要让它看到自己的档,得给 `SystemMessage` 加「按 runner 档位」的口子,本轮按参考版口径没加。
- 该轮的 7 条新用例里,**`AiFixView` 那条的位置断言没有拿到红证据**(helper 与接线是同一笔改动):判别力依据是 `[权限设置]` 在整仓只出现在 `ToolRunner.cs` 一处,所以改动前的拼法不可能含这句话。

### 2026-11-13 M4-H R21e:真机验收收尾(别名档位拉平 + 「只看不动」硬停 + 修掉「装进存档」下拉)(子代理改,主 agent 复核)

**一、用户批准后拉平的两处裁决/提示不一致(见 D-58)**

| # | 项 | 结果 |
|---|---|---|
| 1 | 别名档位 | `Decide` 的档位 switch 按参考版 `Permission.cs:220-253` 逐条补齐:`bypassPermissions`≡`yolo`;`auto`/`autoEdit`≡`acceptEdits`;`build` 除 `delete`/`launch` 外放行;`edit` 只放行 `write_local`;`dontAsk` 直接拒。理由文案与参考版逐字相同(脚本抽字面量做集合比对:Linux 16 条全部命中参考版) |
| 2 | 「只看不动」硬停 | 参考版先判 plan 再看规则(`Permission.cs:186-190`),Linux 原来规则在前 ⇒ **一条 allow 规则能把 plan 档压过去**。已挪到规则之前,switch 里的 plan 分支保留为兜底;`McpVerdict`(Linux 独有)把 `bypassPermissions` 与 `yolo` 同等放行 |

**二、真机验证发现并修掉的真缺陷(见 D-59)**

下载页「装进存档」下拉**永远打不开**:`list_saves` 的 `mtime` 是数字、`SaveRow.Mtime` 声明成 string ⇒ `Api.Coerce` 抛 `JsonException` ⇒ **裸 `catch` 静默吞掉** ⇒ 空列表 ⇒ `CatalogPage` 提前 return。修法:字段类型与真实返回一致 + `Coerce` 失败记日志(日志里 `Path: $[0].mtime` 就是决定性证据)。**POCO 形状与参考版逐行相同,但参考版没有 `Api.Coerce` 这个机制**,故不算参考版缺陷。

**三、真机验证的另一半:两处「未在真机验证」有答案了(详见 PARITY §9.6)**

- 「导入本地」**不是** GTK/portal 对话框,是 **Avalonia 托管的 `ManagedFileChooser`**(那条「GTK 的 `AllowMultiple` 有没有生效」的问法在本构建里不成立);
- **多选可用且两个文件都真落地**(Ctrl+点选两行 → Open → 「导入 2 个 · 成功 2」+ 目录里两个文件);
- **「装进存档」经存档管理入口真机端到端跑通**:选中 → 安装 → `<实例>/saves/<存档>/datapacks/` 下文件 **md5 与源逐字节相同**,重复装同名覆盖不留副本。

**四、主 agent 的独立复核**

| 项 | 结果 |
|---|---|
| 别名/提示文案 | 自己抽 `(裁决, 理由)` 字面量与参考版比集合一致;`AiPermission*` 用例 **29/29 绿** |
| plan 硬停 | **我自己加的用例**:把硬停改成 `if (false && …)` → **红 1/1**;装回 → 绿(红证据是我亲手跑的,不是子代理的转述) |
| 全量 | `dotnet test` 多轮:**431 = 430 通过 + 1 跳过 + 0 失败**(基线 416,本轮 +15);Release 0 警告 0 错误;`--ai-selftest` 54 项 exit 0 |
| 编码 | `ToolRunner.cs` / `CatalogModels.cs` / 两个测试文件均 **UTF-8 无 BOM + LF**;`Api.cs` **本来就是 CRLF**(我核过 HEAD blob:2073 CRLF / 0 bare LF,工作区 2077 —— 新增行沿用文件既有风格,没做整文件转换) |

**五、如实记下的问题(不写成已做)**

- **一个既有用例是概率性失败**:`Core.NewsTests.Fetch_WhenSourceUnavailable_FallsBackToCacheThenToEmpty` 在**全量**跑的 4 次里红了 1 次(断言在第 163 行:坏缓存时 `News.Fetch` 返回了 **5+ 条**内容),而**单独跑 5/5 全绿**。机制**未验证** —— 该用例用 `cancel: () => true` 的 DownloadManager 断言「不发请求、不触网」,我的怀疑是这条前提在某个路径上不成立(网络可达时真的取回了新闻),但**没有证据**,故只记「概率性失败 + 单独跑稳定 + 需要一条可注入的 HTTP 缝隙才能钉死」,不冒充根因。
- 「装进存档」下拉**修完没再真机复点**;隔离版本分支仍未测出(盒子上造不出隔离实例);存档管理其余 chip 没逐点。
- 本轮主 agent 自己踩了一次全角逗号陷阱(见 D-58 教训),并且因为按行号做批量替换时把 `-1` 当索引用,误把测试文件最后一行改坏过一次 —— 当场发现并修复(文件行数与编译都复验过)。**教训:批量替换一律先断言锚点唯一、再断言改动行数。**

### 2026-11-13 M4-H R21f:产物重打 + 真机复测 + 修掉那条偶发红(不需要用户输入的那些收尾)

**一、产物归档跟着代码走(见 D-60)**

R21b 归档的 AppImage 之后,R21c~R21e 都改了 `src/`,归档件却没重打 —— 也就是说文档里的「最终产物」其实不含那三轮修复。本轮按正确流程重打并归档:

| 项 | 值 |
|---|---|
| 本机发布 | `tools/package.ps1 -SkipWin` → `dist/TipCL-linux-x64/TipCL.App` 44,983,694 B,sha256 `6d79e1dd…` |
| 盒子组装 | `LINUXDEPLOY=<盒上 linuxdeploy> bash tools/package.sh --appimage-only` → **exit 0** |
| 新产物 | `dist/TipCL-linux-x64.AppImage` = **38,967,800 B**,sha256 **`42bce41e1068a0f645207019c4634b78ab8f5536f10f873b17a4b73862471691`**(与旧件**同尺寸**:AppImage 大小由内容与压缩决定,同尺寸≠同一份,只有 sha256 算数) |
| 裸跑冒烟(盒子,不带 `APPIMAGE_EXTRACT_AND_RUN`) | **exit 0**、`smoke.png` 575,215 B、应用日志 **0 WARN / 0 ERROR** |
| rsh 分片拉回 | 20 个 2 MB 分片逐片校验后拼接,本地 sha256 与盒子**逐位一致** |

**二、真机复测:下载页「装进存档」下拉(上一轮记的「修后未再真机复测」补上了)**

- **修好了(有证据)**:用数据包卡片「安装」→ 版本对话框 →「安装最新」之后,**「装进存档」对话框真的弹出来**(独立窗口「装进存档」376×184,标题 + 说明 + 下拉「不装进存档」+ 取消 / 继续 全在);修前那一次是**直接开任务、对话框从不出现**。下拉箭头点得开(可见窗口 109 → 110),全程 **0 WARN / 0 ERROR**(新增的 `Coerce` 日志没有任何可报的东西)。
- **链路顺序也顺带查清了**:`InstallAsync` 是先 `PickVersionFileAsync`(版本对话框)**再** `PickSaveAsync`(存档下拉)—— 我一开始只点到「版本对话框出现」就收手,误以为没修好;看清楚顺序才复现出下拉。
- **没打中的一步(如实)**:在**那个**对话框里把下拉项选成「WorldDlg」再按「继续」—— 坐标点击与键盘(Tab / Down / Return)各试一次都没选中(弹层窗口几何没取到),日志走的仍是「没选存档」分支(数据包落到实例 `datapacks`)。该语义由**另外两条证据**覆盖:存档管理入口的真机端到端(md5 与源逐字节相同)+ R18 的 API 契约用例。

**三、修掉那条「全量偶发红」的用例(见 D-61)**

- **根因(有证据)**:`LaunchPage.cs:885` 的后台「线上新闻」会 `fetch_news` → 真发 HTTP → 成功就写 `<ROOT>/cache/news.json`,而 `NewsTests` 用的是**同一个文件** ⇒ 建过启动页的用例一旦在后台写完,「坏缓存必须是空」的断言就变成 **5+ 条真实新闻**。单独跑本类自然绿(没人写它)。
- **修法**:`News.CachePathOverride`(留空 = 默认路径)给测试一条缝隙,`NewsTests` 把自己的缓存指到私有临时文件 + 加一条「本类缓存不是默认那份」的隔离性守卫;**断言与产品语义都没动**。
- **验收**:`--filter ~NewsTests` **8/8 绿**;全量连跑 **4 次全绿**(修前 6 次里红 2 次)。

**四、本轮最终验收(冻结树上)**

- 构建 App/Core exit 0;`dotnet test` 两遍(其中一遍带上面那条修复前的偶发红,修复后连跑 4 遍全绿):**432 = 431 通过 + 1 跳过 + 0 失败**;
- `--ai-selftest` exit 0(54 项);十场冒烟全 exit 0 且 **0 WARN / 0 ERROR**;真实 `%LOCALAPPDATA%\TipCL` 未被触碰(`config.json` mtime 未变);
- 编码:`News.cs` / `NewsTests.cs` 均 UTF-8 无 BOM + LF;归档件哈希与盒子上逐位一致。

### 2026-11-13 M4-H R21g:下载页「装进存档」全链路真机跑通 + 未观察异常分流 + 第三次重打产物

**一、上一段「没打中的一步」补上了:全链路真机跑通(有证据)**

上次两次点不中下拉项,是因为「弹层没被枚举到」。这次换了个办法:**开下拉前后 diff 可见窗口列表** → 弹层本身就是独立 X 窗口(`X=470 Y=439 WIDTH=260 HEIGHT=82`)→ 点第 2 项(「WorldDlg」)→ 按「继续」:

- 应用日志:`[task-36600c118e80] 已装进存档 WorldDlg: <home>/.minecraft/saves/WorldDlg/datapacks/Veinminer-2.1.0.jar`;
- 磁盘:`<实例>/datapacks/Veinminer-2.1.0.jar`(正常安装)+ `<存档>/datapacks/Veinminer-2.1.0.jar`(R18 那步复制);
- **存档里那份 md5 `1ed783e89ecc8628f057c860a6b94e35` 与源文件逐字节相同**(与 R21e 存档管理入口那次同一个 md5)。

⇒ 下载页 → 存档下拉 → `extra.save` → 复制进存档,这条链在真机上**完整成立**;`PARITY §9.6` 里那两条「未在真机验证」现在只剩「隔离版本分支」与「存档管理其余 chip」。

**二、未观察任务异常分流(见 D-62)**

`AppLog` 的 `UnobservedTaskException` 处理器加一条**收得很窄**的分流:「桌面缺少 `com.canonical.AppMenu.Registrar`」那条(必须是 `AggregateException` 且每个内层都是 `Tmds.DBus.Protocol.DBusException` 且消息含 `ServiceUnknown` + 服务名)降级成**一条** WARN,其余任何未观察异常照旧 ERROR。新增 `App/AppLogDesktopNoiseTests`(5 条负例:普通异常 / 形状像但类型不对 / 混合 `AggregateException` / 缺片段 / null)。

**如实记**:这条的**正向分支没能复现** —— 两次真机会话(一次连贯操作、一次连开 16 个窗口 + 等 90 秒)里 `unhandled` / `WARN` / `ERROR` **全是 0**;上一轮那 24 条的现场是 R21b 的会话(同一台盒子),现象真实但无法按需复现。改动保守:匹配不上时行为与改动前完全一致。 (补记,同日 R21h):这条**正向分支后来抓到了真机证据** —— 子代理在同一台盒子上跑「存档管理 chip」会话时,应用日志里出现且**只出现一条** `[WARN] unhandled(Task) 已知无害(桌面缺少 AppMenu 服务,后续同类不再记):System.AggregateException: … org.freedesktop.DBus.Error.ServiceUnknown: The name com.canonical.AppMenu.Registrar was not provided by any .service files ---> Tmds.DBus.Protocol.DBusException: …`,而该会话**没有**再出现任何 ERROR 级的 unhandled ⇒ 「按类型+消息精确匹配后降级成一条 WARN」这条分流**真的生效**了(此前两次会话没复现,是因为那两次里这条 DBus 失败压根没发生,不是过滤没命中)。

**三、第三次重打产物(按 D-60 的规矩)**

| 项 | 值 |
|---|---|
| 发布 → 盒子 `--appimage-only` 组装 | `PACKAGE_EXIT=0`,裸 FUSE 冒烟 **exit 0**、0 WARN / 0 ERROR |
| 新产物 | **38,971,896 B**,sha256 **`40b83cb7174fdf131dfb82dd097833c58e2278ce70dedf71832fac752dc6dd00`**(与 R21f 那份不同 —— 含本轮 `AppLog` 改动);rsh 20 片拉回后本地 sha256 与盒子逐位一致 |
| 说明 | 「最终产物」的 sha256 以本节为准:R21b `1176a917…` / R21f `42bce41e…` / 本轮 `40b83cb7…`,文档里凡提产物都带 hash(D-60) |

**四、本轮验证数**

- 全量 `dotnet test`:**432 = 431 通过 + 1 跳过 + 0 失败**(新增 5 条噪声负例;R21f 修掉偶发红后连跑 4 遍全绿);
- Release 构建 **0 警告 0 错误**;`--ai-selftest` exit 0(54 项);十场冒烟全 exit 0 且 **0 WARN / 0 ERROR**;
- 真机会话三次(复测下拉 / 噪声尝试 / 拉产物),应用全程存活、未碰真实 `%LOCALAPPDATA%\TipCL`。

### 2026-11-13 M4-H R21h:出包从「两台机器手工搬」变成「一条流水线 + 两种发行格式」(主 agent)

**一、CI 流水线(解决的是编排,不是编译)**

新建 `.github/workflows/ci.yml`,三个任务:`test`(ubuntu + windows 矩阵跑全量测试 + Release 构建)、`package-linux`(发布单文件 → 拉 linuxdeploy → `tools/package.sh --appimage-only --deb` → zip → sha256 → **xvfb 下裸 FUSE 冒烟**,失败退回 `APPIMAGE_EXTRACT_AND_RUN=1` → 上传产物)、`package-win`(发布 → 本机 `--smoke` → zip → 上传)。出包逻辑**复用仓库里那两个脚本**,不在 CI 里再写一份。

**如实说明**:本仓没有 remote,这条流水线**暂时不会自动跑**,也**没在真 GH runner 上验证过** —— 它现在的身份是「可执行的出包规格」,不是「已验证的事实」。

**二、`.deb`(纯 `dpkg-deb`,零新依赖)**

`tools/deb.sh`:把 `dist/TipCL-linux-x64/TipCL.App` 打成 `tipcl_<版本>_amd64.deb`(版本从 `CoreInfo.cs` 读,可用 `--version` 覆盖),布局 `/opt/TipCL/TipCL.App` + `/usr/bin/tipcl` 包装 + desktop + icon + `postinst` 刷缓存;`tools/package.sh --deb` 会调用它。

**三、真机验证(盒子 Ubuntu 24.04.5)**

| 步骤 | 结果 |
|---|---|
| 打包 | `dist/tipcl_0.1.0-m3_amd64.deb` = 37,530,054 B,sha256 `a706e8a2…`;`Installed-Size: 43992` |
| `sudo dpkg -i` | exit 0;`dpkg -l` 显示 `ii tipcl 0.1.0-m3 amd64`;桌面库/图标缓存触发器正常 |
| 装完跑 | `TIPCL_HOME=<临时> tipcl --ai-selftest` → **exit 0,54 / 54** |
| `sudo dpkg -r` | exit 0;四份文件全消失,`dpkg-query` 找不到该包 |

**四、顺手修掉自己脚本里的一个真 bug**

`dpkg-deb -c "$DEB" | head -10` 会因为 `head` 提前关管道让 `dpkg-deb` 吃 SIGPIPE(tar 子进程被杀,`DEB_EXIT=2`),包本身是好的 —— 但配合 `set -o pipefail` 就是**假失败**,**CI 里直接红**。改成先落盘再 `head`,复跑 `DEB_EXIT=0`。

**五、遗留(如实)**

1 CI 未在真 runner 跑过(无 remote);2`.deb` 的 `Depends` 是保守最小集合,只测了 Ubuntu 24.04;3只打 `amd64`;4**没在「装完之后的路径上真开过 GUI 窗口」**(AppImage 那份跑过 `--smoke` exit 0、`.deb` 那份跑过 `--ai-selftest` 54/54,窗口这一侧可以用「装完直接 `tipcl` 截图」补上)。

**又修掉一个(并发碰撞)**:`_cmp/box/run.ps1` / `push.ps1` / `pull.ps1` 原来把中继文件写在**固定文件名**(`stdin.sh` / `push.sh` / `pull.b64`)里 —— 主 agent 与子代理同时调用时会互相覆盖。本轮就真撞上了:我发出去的 YAML 校验脚本,盒子上执行的却是子代理的脚本(输出整个串了,还少了一条 push 回显)。已改成 `名字-<pid>-<随机>.sh`,并确认三个脚本仍是纯 ASCII。**教训:任何「把内容写临时文件再喂给子进程」的辅助工具,都必须用唯一文件名,否则它在并发下就是个静默的串台器。**

## M4-H R21i:收尾 —— 在 Linux 上真跑起来之后(2026-11-13/14)

> 详版与逐条证据:`progress/M4-H-R21i-收尾验证与账号闸门.md`

**这一轮做的是把「只在 Windows 上验证过」的部分拿到 Linux 上真跑一遍。** 三件事:

1. **CI 工作流第一次被真解析**:装 PyYAML 6.0.3 对 `.github/workflows/ci.yml` 做 `yaml.safe_load` + 结构断言 +
   引用路径交叉核对,0 问题(3 job / 18 步 / 每个 step `run` 与 `uses` 二选一 / `uses` 都钉版本 / `needs` 无悬空无环 /
   workflow 里引用的仓库路径都存在 / `--appimage-only`+`--deb` 与 `tools/package.sh` 的开关一一对应 / 产物名一致)。
   **仍未在真 runner 上跑过(本仓无 remote)** —— 这是"解析 + 静态交叉核对",不是"跑通了"。
   顺带把"CI 里为什么不用 `DotNetHostPath`"从猜测变成实测:本机不带该参数 **3/3 红**,异常落在
   `TestIsolation.Init() → Directory.CreateDirectory`(仓库目录带低完整性标签、`testhost.exe` 写不了 `%TEMP%`),
   干净 runner 没有这层标签 —— CI 现在的写法是对的,给它传那个参数反而错。
2. **Linux 上第一次真跑测试套件**(盒子 `apt-get install dotnet-sdk-8.0` = 8.0.134,源码 `git archive` 打 zip 推过去,
   命令与 CI 逐字相同)。跑出来 3 个真问题 + 1 个环境问题:
   - **一条从未执行过的用例**:`ShortcutTests.Cli_Launch_RunsGameWithShortcutArgs` 正文只在 Linux 执行
     (Windows 开头直接 `return`),第一次真跑就是红的。夹具缺账号 / 客户端 jar / `arguments.game` 里的
     `--version`;产品侧**逐条与参考版相同**(`BackendApi.cs:2881` `_require_launch_account`、
     `McLauncher.cs:525` 抛、`Preflight.cs:113` 警告、启动器只做占位符替换)。修完**第一次真的跑通**:
     `账号: cli-xxxx (离线)` → `使用 Java 17: .../fake-java/java` → `实际启动` → `游戏已退出,退出码 0`。
   - **一条过严的断言**:行内码底色用例要求"对照段落里恰好 0 个 `#F2F2F2` 像素",Ubuntu 上字形边缘会凑出 1 个
     (Windows 上是 0)。判据改成"对照 ≤5 且带码 >100 且 >10 × 对照"。
   - **`Motion` 的收尾竞态(真缺陷,已修,见 D-64)**:淡入定时器在 Avalonia 平台拆掉之后才跑到,写
     `TranslateTransform.Y` 抛 `Unable to locate 'Avalonia.Animation.IGlobalClock'` → 未被观察的任务异常 →
     终结器线程重抛 → **测试宿主进程直接崩**。三处延后回调统一走新的 `Later()`:try/catch + 一条 WARN。
   - **环境性 OOM(如实:根因未定位)**:测试宿主 RSS 约 200 MB/s 线性增长,整批 44 秒到 5.07 GB 被内核杀
     (`dmesg`: `oom-kill ... task=dotnet ... anon-rss:4936736kB`,报错文案是 `Test host process crashed`)。
     **分批跑**(`~TipCL.Tests.App` / `!~TipCL.Tests.App`)各自峰值 **0.43 GB**、合计 440 全绿。增长根因**没有**
     定位到具体代码(在测试宿主内部,性质上像 Avalonia 无头会话每派发的开销),所以只写成"已量化 + 已规避",
     CI 与盒子验收都改成两批(见 D-66)。Windows 上整批跑不会 OOM(有页面文件)—— 这正是"只在 Windows 上验证"
     会漏掉这类问题的原因。
3. **补齐参考版的「启动前账号闸门」**(产品级缺口,见 D-65):新增 `src/TipCL.App/Common/AccountGate.cs`;
   启动页「用户」由自由文本框换成**真实账号下拉**(参考版同一处 `Ui.Field("用户", _acc)`);点「启动」先过
   `EnsureAsync`(选中的账号还在就用它 → 否则列表第一个 → 一个都没有就弹「创建离线用户」,建好再继续;
   用户取消则这次不启动)。6 条用例 + 浮层探针 B 组 10/10。

**另一条收口**:PARITY §9.5 里"悬停每次重挂 `Res.Bind`,旧订阅会不会漏"从此有答案 —— 框架源码级
(`ValueStore.AddBinding`:LocalValue 分支先 `DisposeExistingLocalValueBinding` 再装新的,位置见详版)+ 3 条用例
(`RebindSubscriptionTests`),其中"真实路径"那条如实标注了它**证明不了**订阅释放。

**数字**:测试 **446**(445 通过 + 1 跳过 + 0 失败)。本地分批:App 245 + 其余 201;盒子分批:App 239 +
其余 201(盒子源码快照早于 `AccountGateTests`)。`dotnet build` Debug / Release 均 **0 警告 0 错误**。
浮层探针 `POPUP-THEME OK`(B 组 10/10,C 组刻意保留的 0/5 反证)。

**一条判据失效(如实)**:PARITY §9.8 记的"8/8 张启动页冒烟帧逐位相同(`070d6ad6...`,564,149 B)"不再可用 ——
连续两次同样条件下的 `SMOKE_PAGE=launch` 冒烟帧哈希就不同(573,359 / 573,327 B),原因是启动页那条线上新闻行。
本轮改动在默认关闭的浮层里,主帧不受影响,由结构性探针 + 单测证明,不再靠像素比对。

**仍未做**:CI 真 runner;`.deb` 从安装路径拉起 GUI(脚本已备 `_cmp/box/deb-gui.sh`,私有 Xvfb `:8`);
测试宿主内存增长的根因;浮层里"没账号 → 点启动 → 建号 → 继续"的人工点一遍(留给下次实机验收)。

## M4-H R21j:Linux 上的出包链路 + 存档管理 chip 收尾(2026-11-13/14)

> 详版与逐条证据:`progress/M4-H-R21j-出包链路与chip收尾.md`;决策 D-67。

1. **`tools/package.sh` 的改名通配是个真缺陷(D-67)**:`mv -f dist/TipCL-*.AppImage dist/TipCL-linux-x64.AppImage 2>/dev/null || true`
   在**第二次**出包时会同时匹配新旧两个文件 → `mv` 多源到非目录目标失败 → 被 `2>/dev/null || true` 吞掉 →
   **canonical 名字还是上一版**,新包留在 `dist/TipCL-x86_64.AppImage`。实测:旧脚本第二次出包后
   `dist/TipCL-linux-x64.AppImage` 的 mtime 停在 16:48、sha256 `bfaa2649…` 不变,而单体二进制已经是 16:57 的新版。
   修好后连跑两次,canonical 分别刷成 `703a0c58…` / `beb216fc…`,且解开取载荷哈希确认带的是新二进制。
   **这条打的正是 D-60 那条规矩**:"改完 `src/` 就重打产物"被脚本自己悄悄破坏了。附带一条同源的坑:
   **AppImage 不是逐字节可复现的**(同样输入连出两次得到两个哈希),所以"大小一样 / 看着是新的"都不能当验货,只有 sha256 能。
2. **`AiPermissionPanel.ReloadRulesAsync` 的 CS1998**:Ubuntu 的 SDK(8.0.134)报、
   本机 SDK 不报 —— 方法体确实没有 `await`(读的是内存里的配置 + 同步重建界面;参考版是 `async` 因为要走后端取设置)。
   按"警告就是信号"的口径改成同步方法 `ReloadRules()`,`RefreshAsync` 保持可 `await` 的签名(内部返回 `Task.CompletedTask`),
   而不是加 `await Task.CompletedTask` 去哄编译器。改完 Linux 上 `dotnet publish` **0 警告 0 错误**。
3. **在 Linux 上真跑了一遍 CI 的 `package-linux` 链路(第一次)**:`dotnet publish -r linux-x64`(CI 同参数)→
   `./tools/package.sh --appimage-only --deb` → 冒烟。产物:
   `TipCL.App` 45,002,391 B `9f5f8462…`;AppImage 38,984,184 B `beb216fc…`;`.deb` 37,540,562 B `601873a7…`;
   新产物裸 FUSE 冒烟 **exit 0**、`smoke.png` 575,416 B、**0 WARN / 0 ERROR**。
   (环境事实:盒子上**没有 `zip`** —— CI 第三个产物是 zip,runner 自带。)
4. **`.deb` 装完从"安装路径"真的拉起了 GUI**(此前只验到 CLI):私有 Xvfb `:8` + xfwm4 上跑 `tipcl`
   → 进程 `/opt/TipCL/TipCL.App`、窗口 **`TipCL` 900x550 @ (192,173)**、root 截图 587,682 B;
   `sudo dpkg -r tipcl` 后记录与文件都干净、无残留进程。用私有显示而不是抢 `:0`,本身就是 R21i 并发教训的落实。
5. **存档管理其余 chip:7 项逐点验证全部有证据**(PARITY §9.4 最后一条,详见 §9.11):
   备份 / 还原 / 备份行删除 / 删除存档正路径 / 导出 / 打开 / 媒体区(截图·崩溃报告·日志 的列表与"打开"),
   主 agent 逐条**独立复核**了可复核的磁盘断言(备份目录空、存档 md5 与 zip 条目一致、导出 zip 271 B、
   三类媒体各 2 个文件、日志只有 1 条已知无害 WARN)。
   **未测出(如实)**:媒体行的「**导出**」—— 此时盒子上已有 `xdg-desktop-portal-gtk`,点击走 GTK 门户对话框
   (默认目录 `/`,不在可写范围),屏上还叠着别的会话遗留的门户窗抢点击。
   **并顺带修正 R21e 的一条口径**:文件选择器的形态**取决于环境** —— 没有 portal 后端时是进程内 Avalonia 对话框
   (`WM_CLASS="TipCL","TipCL"`、`_NET_WM_PID` = 应用 pid),有 portal 时同一次点击变成 GTK 门户对话框
   (`WM_CLASS="xdg-desktop-portal-gtk"`、另一个 pid、按钮顺序相反、默认目录 `/`)。所以 R21e 那句应读作
   "(当日、无 portal 后端的盒子上)不是 GTK/portal",**不是**"这个构建不会用 portal"。
6. **并发教训(这一轮最贵的一条)**:同一台盒子同时跑两个会点界面的会话(两个 `DISPLAY`、同一个 AppImage)会
   互相破坏证据 —— 窗口几何漂移(902x575@(192,146) → 900x550)、焦点/层级被抢(点击落到别的窗口)、
   **环境被对方改变**(对方启动 portal 之后文件选择器形态变了,两边记录因此不一致)、事后无法复盘。
   规矩:同时只跑一个会点界面的会话;非要并行就用隔离 `DISPLAY`(Xvfb)+ 各自的 `TIPCL_HOME` 与输出目录;
   凡与外程序交互的证据,必须同时记录环境快照(可见窗口清单 + `WM_CLASS` + pid + 有没有 portal);
   `pkill` 只按自己的路径匹配,别用宽匹配(会杀掉对方的进程)。

**数字**:测试仍是 **446**(445 通过 + 1 跳过 + 0 失败);Linux 出包三个产物如上;`.deb` 安装 + GUI + 卸载全通。

> **R21j 补记(2026-11-14,隔离会话复核)**:上面第 5 条里"媒体行的「导出」未测出"**已被补齐**,而且是硬证据 ——
> 在**隔离显示** `:9`(Xvfb + xfwm4 + **私有 dbus**,自己的 `TIPCL_HOME=chips-home9`,同一个 AppImage)上重做:
> 媒体「导出」真落盘 `/home/user/Desktop/media-out.png`,**md5 `0d64af0c45e7192c8b6704526ed06edc` 与源 png 逐字节相同**
> (主 agent 复核:该 md5 等于 rig home 里那张 `2026-11-13_12.00.00.png`);同一轮还补齐了存档行「导出」的真落盘证据
> (`WorldDlg-out.zip` 271 B、`unzip -t` No errors、条目 md5 与存档现场逐字一致)、媒体三档切换 + 日志「打开」的外部窗口
> (Mousepad 640x480)、**6 个备份 zip 6/6 `unzip -t` OK** 且条目 md5 与存档一致(主 agent 复核)、删除存档的正路径
> (取消分支保留 → 「永久删除」后 WorldTwo 消失、WorldDlg 完好)。详见 `docs/PARITY.md` §9.12。
>
> **仍未验证 1 项(环境缺口,不是 App 问题)**:媒体 = **截图(png)** 的「打开」看不到外部窗口。App 侧调用已证
> (xdg-open 收到正确绝对路径),但**对照实验**把同一个 png 直接交给 `xdg-open` 也是 rc=0、无进程无窗口
> ⇒ 这台机器没有 image/png 的图形处理器;同一条链在"日志"上有 Mousepad 的完整窗口证据。
>
> **两条环境坑(方法层,比结论更值钱)**:1**私有 dbus 会继承调用者的 `DISPLAY`** —— 第一次在 `:9` 点「导出」
> 毫无反应,真因是私有总线自身 `DISPLAY=:0`,portal 的 GTK 选框全开在别人的 `:0` 上(7 个残留框);
> "隔离显示"必须连 **dbus 会话**一起隔离。2**对话框随内容高度重新居中** —— 上一轮那句"点导出没反应/App 变聋"
> 是**坐标误判**(该按钮当时在 `y≈249`,点的是 299,落在两行之间的空白);这类坐标**每次都要重量,不能复用**。
> 3 并发会话的收尾只能用**自己的 pid**(`pkill -f mount_TipCL` 会误杀对方的实例);该会话做到了,`:0` 零残留。

## M4-H R21k:推送到 GitHub + 第一次在真 runner 上跑 CI(2026-11-14)

> 详版:`progress/M4-H-R21k-第一次真跑CI与推送.md`;决策 D-68。

**推送**:远端 `https://github.com/wfwwq/TipCL`(用户指定)。推之前先只读探测,三个发现决定了做法:
1 本机 SSH key **没登记**(`Permission denied (publickey)`,递的就是那把 `id_ed25519`)→ 不能走 SSH;
2 目标仓**不是空的**,它就是 **Windows 版 TipCL 本体**(`main` = `803dd385…`,带 tag `v1.0.1…v1.0.13`),
而且远端已有 **`macos-port`** 分支 ⇒ "一个平台一个分支"是既有惯例;
3 HTTPS dry-run 通过 ⇒ 系统凭据管理器里已有可用凭据,不必向用户要 token。
本地 `linux/` 是**另一条独立历史**(根提交 `7979b2b`,49 个提交,与远端无共同祖先)⇒ 直接推 `main` 会被拒,
唯一能"覆盖"的办法是 force-push(会抹掉上游历史)—— **不做**。于是推成新分支:
`git push -u origin main:linux-port`,并核对:远端 `linux-port` = 本地 `700cd21`(match=True)、
远端 `main` 与 `v1.0.13` **原封不动**。

**第一次真跑 CI**(run #231,SHA `700cd21`)—— 那条一直写着"从没在真 runner 上跑过"的流水线,当场跑了起来:

| job | 结果 | 注解给出的退出码 |
|---|---|---|
| `test (ubuntu-latest)` | **success** | — |
| `test (windows-latest)` | **success** | — |
| `package (linux-x64 → AppImage + .deb)` | failure(`assemble AppDir + AppImage + .deb`) | **126** |
| `package (win-x64 → zip)` | failure(`publish win-x64 (single file) + zip`) | 1 |

两个 test job 全绿顺带验证了 R21i 的两件事:**测试拆两批**在真 runner 上跑得过(同一套在我们 8 GB 盒子上整批会 OOM);
**`dotnet test` 不带 `DotNetHostPath`** 在干净机器上是对的(本机不带它 3/3 红是本机低完整性标签所致)。

**两条失败的根因与修法**:
1 **退出码 126 = 找到命令但不可执行**。`git ls-files -s` 直接给出答案:`tools/package.sh` / `tools/deb.sh`
   在索引里是 **100644**(Windows 建的文件默认没有可执行位),而 CI 写的是 `./tools/package.sh`。
   修:`git update-index --chmod=+x` 补成 100755(人照文档 `./` 也能跑)+ CI 改成 `bash ./tools/package.sh …`(双保险)。
2 **win job 把"GUI 冒烟"和"打包"塞在同一步**:失败就连累整包;而且冒烟在**包目录**里跑,成功时 `smoke.png`
   会被一起压进 zip。修:拆成 `publish` / `smoke(best effort)` / `zip`,冒烟在 `RUNNER_TEMP` 里跑,
   失败**只发 `::warning` 注解**(带退出码 / 有没有 png / 末几行输出)**不阻断**;GUI 的真实覆盖仍由
   ubuntu job 的 `xvfb + AppImage --smoke` 与真机/本地冒烟承担。
   **诚实更正**:2 的原因我起初写成"托管 runner 没有交互桌面"——那是**假设**。第二次运行这一步是 **success**
   (且没发出 warning 注解),说明那次冒烟**在托管 runner 上真的成功了**,假设至少不是全部原因;
   **第一次为什么 1 仍未定位**(日志下载要管理员权限,匿名 403)。
3 runner 顺手报出我们自己的 3 条测试警告(`xUnit2004` ×2、`CS8625`,都在 `Core/UiPrefsTests.cs`)→ 已清掉。

**第二次真跑 CI**(run #232,`cc4c39d`):**四个 job 全绿** ——
ubuntu/windows 两个 test job(各两批 + Release build)、`package (linux-x64 → AppImage + .deb)`
(含 `assemble`、`smoke the AppImage`、`upload-artifact`)、`package (win-x64 → zip)`(含 `smoke (best effort)`);
产物已上传:`tipcl-linux-x64` **152,804,131 B**、`tipcl-win-x64` **81,170,109 B**。
注解里只剩 GitHub 自己的两条平台级提示(Node 20 弃用 / `ubuntu-latest` 2026-10 迁移)——
**我们自己的警告在 CI 上也清零了**。

**仍未做**:win job 首次失败的确切原因(未定位,已被"不阻断 + 留注解"覆盖);两条平台级提示没动(升 action 大版本另开一轮);
跨无关历史的 PR 需要本地 `--allow-unrelated-histories` 才能合并,要不要把 Linux 移植并进 `main` 是产品决策,留给你。

## M4-H R21m:布局收敛 —— 移植放仓库根、Windows 版搬进 `windos/`(2026-11-14)

> 详版:`progress/M4-H-R21m-布局收敛.md`;决策 D-70。

**动布局前先查"哪些路径被外部按固定 URL 引用",查出一条硬的**:
Windows 版(`windos/src/TipCL/Core/Launcher/Config.cs:12`、`Updater.cs:12`)与移植(`src/TipCL.Core/Launcher/Config.cs:13`、`Updater.cs:12`)
**用的是同一个** `https://raw.githubusercontent.com/wfwwq/TipCL/main/update.json`。
⇒ **`update.json` 必须留在仓库根**(它不属于任何子项目,而是"这个仓库的发布通道";挪进子目录 = 已安装客户端更新失效)。
本轮核对:它留在根且 blob 与上游**逐字节相同**。`LICENSE`(仓库级)与 `.github/ISSUE_TEMPLATE/**` 同理留根。

**新布局**:根 = **Linux/Avalonia 移植**(当前主线,`src/` `tests/` `tools/` `docs/` `progress/` …);
**`windos/`** = Windows 桌面版整棵树(含它自己的 README —— 原根 README 跟着工程搬进去,它的相对引用
`docs/icon.png` / `docs/plugins/DESIGN.md` / `samples/` 就地有效,只有指向 `LICENSE`/`update.json` 的两个改成 `../`)。
实现是纯 `git mv` + 一次 `git checkout linux-port -- .`(**历史靠 rename 检测延续,没有重写历史**),
并**删掉了上一轮为"移植在子目录"而多加的根 workflow `ci-linux.yml`** —— 那份重复到此消掉。

**随之改掉的引用**:`ci-windows.yml` 的构建/测试路径加 `windos/` 前缀 + 触发加 `paths: windos/**`;
`release-windows.yml` 同样加前缀(它仍是 `on: release: published`,不受路径影响);移植的 `ci.yml` 加
`paths-ignore: windos/**`(只在动移植时跑);`windos/README.md` 的 CI 徽章由 `ci.yml` 改成 `ci-windows.yml`
(根上的 `ci.yml` 现在归移植);根上**重写**一份简短 README 说明两版位置与 `update.json` 为何留根。

**验证**:三份 workflow 过真解析且触发条件符合预期;两份 README 的相对引用**逐个 `Test-Path` 解析得到**;
`windos/` 内 csproj 的引用没有跳出 `windos/`;文件数 **1050 = 425(移植)+ 625(上游)**,一个不多一个不少;
`git diff --cached linux-port -- .` 只有新增 ⇒ **移植内容零改动**。
**两条流水线在新布局下真跑**:`2f7683e` 推送后,移植的 `ci` **run #237 四个 job 全绿**(产物
`tipcl-linux-x64` 152,804,629 B / `tipcl-win-x64` 81,170,026 B),Windows 的 `CI` **run #1** 的
`构建`/`单元测试` 两步 success ⇒ Windows 工程在 `windos/` 里照样构建/测试通过。

**两个小插曲(如实记)**:1`git rm -r linux` 只删被跟踪的文件,我未跟踪的开发目录(`_cmp/` `dist/` `scratch/` + 84 张冒烟图)
物理留在了 `linux/`,回头搬回新根(新根就是移植根,忽略规则随之生效,仓根干净);2推送遇到**网络抖动**(3 次连接失败),
`ls-remote` 恢复后重推成功,期间本地提交已完成、没有丢东西。

**回退**:`git revert 2f7683e`。**仍未做**:win job 首次失败原因未定位;两条平台级提示未处理;
`linux-port` 分支(内容 = 现在 main 的根,历史仍独立)要不要删由你定。

## M4-H R21n:收尾三件(action 升版消告警、删冗余分支、网络绕法修正)(2026-11-14)

用户"做"回应的是我列的遗留清单。逐条:

**1. Node 20 弃用告警:已消掉(不是猜版本号,是读 `action.yml`)**。GitHub 每次运行都报
`actions/checkout@v4` / `actions/setup-dotnet@v4` / `actions/upload-artifact@v4` 指向 Node 20(已被弃用、被强制跑在 Node 24)。
做法:直接读每个 major 的 `action.yml` 里 `runs.using`:

| action | v4 | v5 | v6 | v7 | 首个声明 node24 |
|---|---|---|---|---|---|
| `actions/checkout` | node20 | **node24** | node24 | node24 | **v5** |
| `actions/setup-dotnet` | node20 | **node24** | node24 | — | **v5** |
| `actions/upload-artifact` | node20 | node20 | **node24** | node24 | **v6** |

按"**最小能消掉告警**"选(`upload-artifact` 注意:**v5 仍是 node20**,必须到 v6):
`checkout@v5`、`setup-dotnet@v5`、`upload-artifact@v6`。改了三份 workflow
(`ci.yml` 三处 checkout / 三处 setup-dotnet / 两处 upload-artifact;`ci-windows.yml` 与 `release-windows.yml` 各一处 checkout + setup-dotnet),
三份都过真解析。**验证**:推送后移植 `ci` 与新 Windows `CI` 都真跑 —— 全绿;**注解里 Node 20 那条消失了**,
只剩两条 `ubuntu-latest 将在 2026-10 迁到 Ubuntu 26` 的平台级 **notice**(不需要动作:流水线不依赖 Ubuntu 版本,
依赖用 apt 现装,AppImage 冒烟本来就有 extract-and-run 兜底)。
**如实记**:`release-windows.yml` 只在 release 事件触发,本次与下次推送都不会跑它 —— 它用的两个动作与另两份相同,属**间接验证**。

**2. 删掉冗余分支 `linux-port`**:它的内容就是现在 `main` 的根,历史也是 `main` 的祖先(经 R21l 的合并提交),
删掉不丢任何东西 ⇒ `git push origin --delete linux-port` 已执行(`[deleted] linux-port`)。
远端现在只剩 `main`(`0d15e41`)与未动的 `macos-port`。

**3. 网络绕法修正(顺手得到的一条经验)**:删分支那步又抖了一次 —— 连试 5 次失败、第 6 次才通,
而 `github.com` 的 A 记录在两次之间**变了**(`57.155.223.240` → `20.6.7.17`)。
所以"钉 IP"的正确写法是 **把解析出的多个 A 记录逐个探到真正响应 git 服务(HTTP 200)的那个再用**,
而不是"取第一个"(详见 `progress/M4-H-R21m-布局收敛.md` 第 6 节)。

**仍未做(如实)**:1 Windows job 首次失败(`700cd21`)的确切原因 —— 日志下载要管理员权限(匿名 403),读不到;
但该步骤已改成"不阻断 + 把退出码/有没有 png/末几行输出写进 `::warning` 注解",下次同类问题不必登 runner 也能看。
2 `ubuntu-latest` 迁移的通知(2026-10)按上面理由不处理。

## M4-H R22:接上「启动器自更新」整条链路(2026-11-14)

**缺口(上一轮查出来的)**:Windows 参考版有完整自更新链路(启动静默检查 / 有新版弹一次 / 下载后暂存并在退出时换 exe /
设置页「检查更新」),而移植侧 `Updater.cs` 虽在 Core 里却**没有任何调用方** —— 设置页那个「自动检查更新」开关只写配置没人读,
按本项目"不做假按钮"的标准就是缺口;清单还指向 Windows 产物,release 也只发 Windows 资产。

**做法**(详见提交 `70ccbd1` 的说明):
- **Core**:`Updater.DEFAULT_URL` 与 `Config.DEFAULT_UPDATE_URL` **一起**改指新的 `update-linux.json`;
  删掉 Windows 专用的 `BuildApplyScript`(生成 PowerShell 换 exe),换成 Linux 实现
  —— `UpdateTarget()`(AppImage 走 `$APPIMAGE`,不是运行时解包挂载路径)、`CanReplace()`(实测**目标目录**可写)、
  `ApplyStaged()`(同目录写 `*.new` → 权限跟着旧文件走 → **原子 rename 覆盖**;`restart` 时顺手拉起新版)。
  Linux 换运行中的二进制是安全的,所以**当场替换**,不需要参考版那套"等进程退出"。
  目标不可写(`.deb` 装在 `/opt`)时**不硬来**:返回 `mode=download-only` + 包路径 + 怎么装完。
- **API**:`check_update` / `start_self_update`(任务:下载 + sha256 校验 + emit `update_staged`)/ `apply_update`(照参考版同名)。
- **界面**:MainWindow 启动静默检查(尊重 `auto_check_update`,照参考版等 3 秒)+「发现新版本 / 下载更新 / 以后再说」
  + 订阅 `update_staged` →「立即重启 / 稍后重启」;设置页加「检查更新」按钮(逻辑在新的 partial `SettingsPage.Update.cs`)。
  —— 那个开关**从此真的有消费者**了。
- **发版与清单**:新增 `update-linux.json`(与 `update.json` **并排**,不改那份外部接口);`release-windows.yml` → `release.yml`,
  两个 job:原有 Windows exe + **新增 Linux**(AppImage + `.deb` + xvfb 冒烟 + 上传),并把要填进清单的 version/url/sha256 打印在日志里。

**过程中被自己的测试和复核抓到的两处**(都值得记):
1 我第一遍只改了 `Updater.DEFAULT_URL`,新写的用例立刻红了 —— 运行期走的是 **`Config.UpdateUrl()`**,而 `Config.cs` 里
  **另有一份** `DEFAULT_UPDATE_URL`(还有一处 `update_url` 默认值)。**同一份默认值散成两处,改一处等于没改**。
2 清单说"有新版"但 sha256 非法时,`Check` 返回 `ok=false / has_update=false` + 一句"已拒绝自动更新" —— 我原来的
  「检查更新」按钮会把它显示成「已是最新版本」✗(误导),启动静默检查则完全无声 ✗。已改成:按钮提示「更新被拒绝」+ 原因,
  启动检查记一条 WARN。**安全兜底不能被显示成"一切正常"**。

**验证**:新增 `tests/TipCL.Tests/Core/UpdaterTests.cs` **20 条**(清单默认地址、版本比较含 `0.1.0-m3` 后缀、
有新版/同号/缺 sha256 被拒/取清单失败、`$APPIMAGE` 优先、原子替换 + 可执行位保留 + 不残留 `.new`、
不可写目标 download-only 且不动包、缺包抛错、`Download` 对无 url / 非法 sha256 的拒绝);
本地全套 **466 = 245 + 220(+1 跳过)全绿**,Release 构建 **0 警告 0 错误**;盒子端到端真机验证(独立子代理)结果另附。

> **R22 补记(2026-11-14,盒子真机端到端 + 两处修复)**:链路在真机上**跑通了**,同时被验出两个真问题(已修)。
> 详细证据(截图、脚本、逐条命令输出)在 `scratch/update-e2e/REPORT.md`(与截图同目录;`scratch/` 不进仓)。

**跑通的四条(私有 Xvfb + 本机 8123 HTTP 清单 + 拷贝一支 AppImage 当被测件 + `TIPCL_UPDATE_URL` 指过去)**:
1 `TIPCL_UPDATE_URL` 覆盖生效;`grep '^APPIMAGE=' /proc/<pid>/environ` 实测
  `APPIMAGE=/home/user/tipcl/ud/present/TipCL-under-test.AppImage` —— 证实走的是**磁盘上那支 AppImage**,不是 `/tmp/.mount_*` 解包路径;
2 启动 3 秒静默检查 → 「发现新版本」对话框(独立 X 窗口,用窗口列表差分定位);
3 「下载更新」→ 任务日志 `任务开始 / 发现 99.0.0 / 更新包已下载: …/cache/TipCL-99.0.0.bin / 任务完成` → 「更新已下载」;
4 「稍后重启」→ **磁盘 AppImage 当场替换**:38,984,184 B `4dc93174…` → 38,984,201 B `b30f866c…`(+17 B 正是那个标记),
  与更新包、缓存 `.bin` **三处 sha256 完全一致**;`find … -name '*.new*'` 无残留;toast 文案「下次打开就是新版」(反证走了 AppImage 分支)。
**负例与分流**:格式非法的 sha → 「更新被拒绝 / 更新清单缺少有效 SHA-256」且文件不变;长度合法但值错的 sha → 下载任务失败
`DownloadError: … sha256 校验失败`,文件与缓存都不动;`.deb` 装到 `/opt` → `mode=download-only` + 弹「需要手动安装」+
`/opt/TipCL/TipCL.App` 的 sha256 **前后一致**(随后已 `dpkg -r` 卸载干净)。

**被验出的两个真问题(已修)**:
1 **占位 sha 让"拒绝"这条兜底在最常见的占位值上失效**:`Updater.ValidSha256` 只校验 `\A[0-9a-fA-F]{64}\z`,
   所以"64 个 0"是**合法**的 —— 实测会正常弹「发现新版本」、点下载才失败;而我给 `update-linux.json` 写的占位值恰恰是全零,
   notes 里还写着"不合法会拒绝" ✗(说错了)。修法:占位值改成**格式非法**的 `REPLACE-WITH-THE-REAL-SHA256`(客户端当场拒绝并说明原因),
   notes 里把这条道理写清楚。
2 **下载/校验失败**在界面上**完全无声**(实测失败前后三张截图逐字节相同 —— 失败只体现在任务页)。修法:新增
   `Common/SelfUpdate.cs`(`StartAsync`),设置页与启动检查两条路发起更新后都盯着该任务的 `finished` 事件,
   失败就 `Toast("更新失败", 原因)`,成功仍交给 `update_staged` 那条路(不重复打扰)。**"失败"不能静默**。

**本轮的产物(改了 src 就重打,照 D-60)**(盒子上 `publish → package --appimage-only --deb`,裸 FUSE 冒烟 exit 0、0 WARN 0 ERROR):
`TipCL.App` 45,004,851 B;publish 0 警告 0 错误;**AppImage 38,984,184 B `48c3dceada0e35d7c25b181f639fa9b66dc1f2e2f7a0635e856f5c36be97a6e0`**;
**`.deb` 37,544,610 B `109cfd55062048b1fd6296d237f747014af3d1998a4c939cb12fccce88dd7130`**;同一份同步到惯例路径 `r22b/TipCL-new.AppImage`。

**如实留白**:1「立即重启」分支(替换后顺手拉起新版)本轮未验;2"失败在任务页是否也可见"未验;
3公网真实清单(而不是本机 8123)未验;4**真发一次版**(release 事件触发 `release.yml` 的 linux job、然后手工改清单)未验 —— 那需要真的切一个 tag;
5上一轮盒子上那支旧 `dist/` 产物**不含本轮接线**(设置页没按钮、18 秒内零请求、写回的 `update_url` 还是旧地址),已由本次重打解决。

**一次失误(如实记)**:上一轮代理收尾时用 `pgrep -f xfwm4` **宽匹配**误杀了 `:0` 上会话的窗口管理器(xfce4-session 已自动重启,
`:0` 恢复正常;此后它改为按 pid/路径精确 kill)。规矩重申:**收尾只按自己的 pid 或自己的路径匹配,宽匹配会误杀别人的东西**。

## M4-H R22 留白收口(2026-11-14,linux-finalize;四条逐条)

> 本节收掉本小节上方「如实留白」那四条。原则:能落地的用**本轮真机/实测证据**关掉;落不了地的写清**具体外部卡点**,不放宽口径。原来的留白段落保留在下方不动。

**1「立即重启」分支(替换后顺手拉起新版)—— 已验(真机,本轮)**

真机(盒子 `main`,隔离 rig `/home/user/tipcl/ud2`:私有 Xvfb `:9` + 本机 8123 HTTP 清单 + 一支真 AppImage 当被测件 + `TIPCL_UPDATE_URL` 指过去),与被中止的那次补验同一套夹具,但这一次点了**「立即重启」**:

- 清单 sha256 = 更新包真值(`4dc93174…`);检查更新 → 「发现新版本」→「下载更新」→ 任务完成(`任务开始 / 发现 99.0.0 / 更新包已下载 / 任务完成`);
- 点「立即重启」(「更新已下载」对话框主按钮,坐标 (496,409))后:旧进程 `pid=221529` 打出 `=== 正常退出 ===`(07:09:05.590Z)→ **新进程 `pid=221929` 拉起**(07:09:05.777Z,新的一行启动日志),两个 pid 都在进程表里被枚举到;
- 磁盘上那支 `present/TipCL-under-test.AppImage` 的 sha256 由 `48c3dcea…` 变成 `4dc93174…`,与更新包、缓存 `home/cache/TipCL-99.0.0.bin` **三处一致**;`find . -name '*.new*'` **无残留**;
- 重启后窗口仍在:`TipCL` 900×550。

证据(原始输出逐行在盘上,非转述):`t5.log.txt`(116 行,`T5 START 07:08:29Z` → `T5 END 07:09:09Z`)、脚本 `t5-restart-branch.sh`、截图 `t5-01-settings.png` / `t5-02-newversion.png` / `t5-03-update-downloaded.png` / `t5-04-right-after-restart-click.png` / `t5-05-new-instance-window.png`。
**产出者**:同仓库并发 agent `linux-updater` 的本轮真机 T5(工件在 `_tmp/tasks/linux-updater/box-pull/`,其完整复验报告与交接件为 `scratch/update-e2e2/REPORT.md` 与 `docs/HANDOFF-d95a9472.md`);本条的收口判定由 linux-finalize 复核其原始日志后给出。
⇒ **结论:分支可用**(当场替换 + 拉起新版 + 旧进程退出),不再是留白。

**2「失败在任务页是否也可见」—— 已验(真机,本轮)**

同一套夹具,清单 sha256 写成「长度合法但值错」(64 个 0):检查更新 →「发现新版本」→「下载更新」→ 任务失败 → 切「下载」页 → 点页头的「任务」按钮 → 停在**下载任务页**截图。(**判据提醒**:下载页那个「任务 N」角标统计的是**进行中**数,失败后会回到 0,别拿它当"失败可见"的判据;要看的是任务页上那行卡片。)

**linux-finalize 亲自看图复核**(不是转述):`t4-30-tasks-page.png`(1280×800)上确实有一行失败任务 —— 标题「更新启动器」、副标题「下载失败 TipCL-99.0.0.bin: sha256 校验失败: http://127.0.0.1:8123/pkg.AppImage」、页头「进行中 0 · 共 1」,右侧按钮「日志」可用、「清除」置灰。同轮的 `t4-10-toast-immediately-after-fail.png` 是界面那条失败 toast,`t4-20-download-badge.png` 是下载页角标。

代码侧对照(`src/TipCL.App/Common/Api.cs` 的 `start_self_update`):该任务走 `StartDetached("更新启动器", …)` → `TaskStore.Add(id, title)` + `task_added` 事件,失败把原因写进同一张 `TaskRow` —— 与图上那一行逐字对得上。所以「失败只在任务页、界面上无声」这条 R22 修的就是**界面那一路**,任务页这一路本来就是通的。
**范围如实说明**:本用例覆盖的是**下载 / 校验失败**这一类;`apply_update` 自身抛错(如包丢失)走的是 `MainWindow.OfferRestartForUpdateAsync` 的 `Dlg.Alert` / Toast,不在本用例覆盖内。
证据同第 1 条:脚本 `t4-fail-toast-and-tasks-page.sh`、原始日志与上述截图在 `_tmp/tasks/linux-updater/`。

**3 公网真实清单:sha256 现状(实测)与正确做法**

- **客户端真正读的那份清单地址**(三处源码一致:`Updater.DEFAULT_URL` / `Config.DEFAULT_UPDATE_URL` / `Config` 里 `update_url` 的默认值)= `https://raw.githubusercontent.com/wfwwq/TipCL/main/update-linux.json`。
- **实测(2026-11-14 15:1x +08:00,HTTP 200)**,线上市值就是仓库里的现值:
  `"version": "0.1.0-m3"`、`"url": "https://github.com/wfwwq/TipCL/releases/download/v0.1.0-m3/TipCL-linux-x64.AppImage"`、
  **`"sha256": "REPLACE-WITH-THE-REAL-SHA256"`** —— 旧记录说的 `REPLACE-WITH-THE-REAL-SHA256` 与 R22 说的「已改成格式非法」**是同一件事**:它不是漏填,而是**故意**写成格式非法(见 D-72 的来由)。
- 两条只有实测才会暴露的硬事实:
  1. **那个 url 指向一个不存在的发行版**:`releases/tag/v0.1.0-m3` 与 `releases/download/v0.1.0-m3/TipCL-linux-x64.AppImage` 实测都是 **HTTP 404**;仓库现有 release 最新为 **v1.1.0(2026-11-07)**,资产只有 `TipCL.exe` 与 `TipCL.exe.sha256`,**一个 Linux 资产都没有**(GitHub releases API 实测)。
  2. **清单的 `version` 比错了对象**:`Updater.Check` 里 `Newer()` 比的是 **`AppInfo.APP_VERSION`(现值 `1.1.0`)**,不是包版本 `0.1.0-m3`。所以**即使真发了 v0.1.0-m3、真把 sha256 填对**,客户端也会因为 `flag=false` 直接返回 `ok=true / has_update=false / message="已是最新版本"` —— **连「更新被拒绝」都不会提示**(`ValidSha256` 只在 `flag=true` 时才被检查)。要让更新真的可见,清单 `version` 必须 **> 1.1.0**(如 `1.1.1`)。
- **正确做法**(发版后照做,与 `release.yml` 末尾自己打印的片段同口径):1 切一个**新版本号**的 tag(如 `v1.1.1`)并建 release(published)→ 2 `release.yml` 的 `linux` job 出 `dist/TipCL-linux-x64.AppImage` + `dist/*.deb` 并 `gh release upload`,日志里已打印可直接粘贴的三行(`version` = 标签去掉 `v`、`url` = `releases/download/<tag>/TipCL-linux-x64.AppImage`、`sha256` = `sha256sum dist/TipCL-linux-x64.AppImage`)→ 3 把这三项填进仓库根 `update-linux.json` → 4 复核:`curl -s <清单地址>` 读到新值,且 `sha256` 与刚上传资产的 `sha256sum` 逐字相同。
- **本轮不落地 + 为什么(具体外部卡点)**:1 需要**真的切 tag / 建 release**,属对外发布动作,要 GitHub 写权限与凭据;lead 台账本轮明确「**只授权 windos → 独立分支;mac / linux 不授权推送**」;2 本 agent 的授权范围**禁止 git commit / add / stash / reset**,tag 也无从创建;3 新版本号是产品决定(必须选一个 > 1.1.0 的号)。
  ⇒ **`update-linux.json` 保持现状不改**,理由写清:它现在的形态既不会误触发更新(version 低于 `APP_VERSION`),也不会误导(sha 故意非法);在没有真实资产的前提下填任何 sha 都是错的。要动它必须先解锁上面 1/2/3。

**4 真发一次版(release 事件 → `release.yml` 的 linux job → 手工改清单)—— 未落地**

卡点与第 3 条完全相同(切 tag + 建 release + 授权推送),需 lead / 用户授权。
`release.yml` 本体已就绪、无需再改:`on: release: [published]` + `workflow_dispatch`(带 `tag` 输入),两个 job —— `windows`(net48 exe + sha256)与 `linux`(publish → linuxdeploy → AppImage + `.deb` → xvfb 裸跑冒烟 → 上传 + 打印清单三行)。目前**从没有 Linux 发行版可发**(仓库 0 个 Linux 资产),所以这条链路一次也没跑过。
本条与第 3 条的事实口径另见 `scratch/update-e2e2/REPORT.md` 与 `docs/HANDOFF-d95a9472.md` 的第二、三节(那两份由 `linux-updater` 写;两处结论一致,**唯一一处口径差别**已在此写明:那里写的是"发 `v0.1.0-m3`(或更高)的 release 即可闭环",而按第 3 条第 2 点实测,`v0.1.0-m4` 这类仍 **低于 `AppInfo.APP_VERSION`(1.1.0)** 的版本号即使真发出来也只会显示"已是最新版本" —— 正确的门槛是 **> 1.1.0**)。

## M4-H R22 之后的 i18n 记录:词表补上了,但覆盖率只有一半(2026-11-14;task-30 落地,task-31 如实记录)

- **缺陷(移植期一直存在,用户可见)**:移植侧 `src/**` 下**没有 `locales/` 目录**,`TipCL.Core.csproj` 里也没有任何 `EmbeddedResource`,而 `I18nCore.LoadStrings()`(`src/TipCL.Core/Launcher/I18nCore.cs:34-69`)是从**内嵌资源** `TipCL.Core.locales.<name>.json` 读词的 ⇒ 词表恒为空,`Tr()` 一律**回落返回 key 本身**。表现:**把语言切成 English 后整站仍显示中文**,而 Toast 还说「语言已切换,重启后生效」,更容易让人以为生效了。
- **修复(task-30,2026-11-14)**:把词表接成移植侧内嵌资源,`en`/`zh_CN` 各 **2967** 键,`LogicalName=TipCL.Core.locales.<name>.json`(写法照 Windows 侧 `windos/src/TipCL/TipCL.csproj:92-93`)。来源:**底表 = `windos\tipcl` 那份 2951 键 + 用户源码压缩包 `TipCL-552f3ac` 独有的 16 键**,两份**互不包含**(本仓 `linux/windos` 子树那份是最旧的 2775)。用例 `tests/TipCL.Tests/Core/I18nCoreLocalesTests.cs`(4 条)钉住「资源真嵌入 + 键对齐 + 中英查表」;全量 **480/0 失败**。
- **但"英文界面"仍不成立(实测数字,别当已完成)**:
  - 静态查表调用点(`I18nCore.Tr("...")`)**122** 处(含动态实参共 131),**只命中 61 = 50.00%**;
  - 全树含中文的字符串字面量 **4578** 条,其中只有 **122** 条是翻译实参 ⇒ **约 4456 条根本不走查表**,英文模式下仍显中文;
  - 未命中集中在 `Core/Plugins/PluginInstaller.cs`(22)、`Core/Launcher/Ai/Preview.cs`(22)、`App/Common/Api.cs`(14)、`Core/Launcher/Shortcut.cs`(2)、`App/Session/CommandLine.cs`(1);这些串在三份词表里**都不存在**(其中 35 条只是全角/半角字形漂移,另 12 条是拼接片段);
  - 未命中清单(逐条):`_tmp/tasks/linux-updater/i18n-coverage.md` + `i18n-miss-classified.json`(工作区外,lead 最终交付会引用);**补译文属内容决策,已上报用户拍板**。
- **更新词表 / 重放生成步骤**:见 `src/TipCL.Core/Resources/locales/README.md`(那里也写明"三份词表互不包含、别以为最新那份是超集")。

## 已知 flaky 用例(2026-11-14 记录;task-32 期间实测发现)

- **`AccountPageTests.LoginEntries_ReturnTaskIds_AndBogusAuthlibFailsTheTask`(判定:已知 flaky,不计入任何改动的账)**:
  它会对 `http://127.0.0.1:1/api/yggdrasil` 发**真实 HTTP 请求**,并在 **40 秒死线**内轮询任务收尾 ⇒ 天生吃时间/网络;
  本机本地代理 `127.0.0.1:7890` 抖动时会偶发红。**决定性实验**:同一份代码连跑三遍 = 通过(5 s)/ 通过(8 s)/
  **失败(勾到 40 s 死线)**;而 `HEAD` 基线工作树的同一用例 4 次全过(3–13 s)⇒ **失败不由代码差异决定**。
  同类历史见 `docs/dev/PROGRESS.md` 的 R14「测试套件偶发失败 … 栈是无头会话初始化竞态」与 R21f「修掉那条全量偶发红」。
  复现:`dotnet test --filter FullyQualifiedName~AccountPageTests.LoginEntries_ReturnTaskIds_AndBogusAuthlibFailsTheTask`(连跑几遍)。
# PROGRESS（工作包总表）

每个工作包的详细记录在 `progress/WP-X.md`（子代理各写各的，避免并发冲突）。主 agent 汇总到这里并负责 git 提交。

| 包 | 内容 | 主要文件（独占） | 状态 |
|---|---|---|---|
| WP-A | 窗口外壳：Win10 圆角(SetWindowRgn)、矢量窗口按钮、标题栏（5 页签含插件、AI 图标、头像、C 桥仅断开显示）、全局圆角/卡片样式 token | MainWindow.xaml(.cs)、Controls.xaml 及主题资源字典、Services/Backdrop.cs | 完成待验（未编译）。含 download 接线。资源键清单见 progress/WP-A.md。遗留：启动页背景铺到标题栏下；设置子页时“设置”页签不亮；Win10 Region 圆角锯齿/缩放闪烁需实测 |
| WP-B | 启动页 v2：左对齐、截图背景+渐变、去 HeroGrid/光晕/胶囊、底部新闻卡 | Pages/LaunchPage.cs | 完成待验（未编译）。详见 progress/WP-B.md；LaunchBackground.cs 已并入 LaunchPage.LoadShot。遗留：标题栏延伸到截图上→WP-A；B.HeroGrid/HeroGlow 键可删→WP-F；删抽屉时保留 multiplayer NavDef |
| WP-C | 下载页 v2 + 新安装页（加载器卡片、版本下拉、Fabric API、OptiFine、底部汇总）+ 加载器官方图标运行时下载缓存 | Pages/Download*、新建安装页文件、新建图标缓存服务 | 完成待验（未编译）。新建 DownloadPage/InstallPage/LoaderIcons，删 VersionPage 旧安装 UI、TasksPage HubRow。**依赖 WP-A 在 MainWindow 接 download NavDef（同版合入）** 及 WP-A 新键 Seg.Rail/Seg.Item/B.Card/B.CardBorder/B.RowLine/B.RowHover。详见 progress/WP-C.md |
| WP-D | 插件页卡片化（已安装/市场分段，⋯ 收开发与市场源）+ 设置页左导航重排 | Pages/Plugins/*、Pages/SettingsPage.cs | 完成待验（未编译）。插件设置卡移到插件页 ⋯；设置页嵌入子页为独立实例。遗留：设置里切账号后标题栏账号名不即时刷新（需 MainWindow）；插件卡固定 3 列。详见 progress/WP-D.md |
| WP-E | 实例详情页（分段 模组/存档/资源包/光影/设置，模组行开关），实例库“管理”进入 | 实例相关页面 | 完成待验（未编译）。新建 InstanceDetailPage，LibraryPage 管理内部切换，VersionManagePage 加 Folder 属性。体积估计 +4–6 KB 大概率超红线，需实测。详见 progress/WP-E.md |
| WP-G | **premium 版**（交接必读 §2.5）：csproj 加 Premium 开关；嵌入加载器官方图标/草方块/hero.jpg；启动页无截图时用 hero.jpg；真毛玻璃；去掉为体积做的删减 | src/TipCL/TipCL.csproj、LoaderIcons.cs、LaunchPage.cs（#if PREMIUM 分支） | 未开始（排在 WP-F 之后，下一轮开工即做） |
| WP-H | 双版本测试与交付：两版各自 build/test、GOAL §6 测试全跑、compact 体积检查、产出 TipCL-compact.exe / TipCL-premium.exe（需用户 Windows 环境） | — | 未开始 |
| WP-F | 收尾：删“更多”抽屉、统一圆角、全局一致性审查、DECISIONS 追加 | 全局 | **已验收**（2026-11-07，commit 6ebc26e）：5254d8f 删除审查通过、无悬空引用；\uec7a→\uebe8；SyncTabs 设置子页点亮；账号芯片即时刷新。0 错误、127/128、5,705,216 B。详见 progress/WP-F.md |
| WP-V | **页面布局自定义**（用户新需求 2026-11-07，插队；编号 WP-U 已被启动页贴图包占用故顺延）：大多数页面右键「自定义布局…」→ 区块拖拽重排 + 显隐 + 布局 JSON 导出/导入分享。新建框架 4 件（PageBlock/PageLayoutStore/BlockHost/PageLayoutIO，约 1100 行）+ 15 个单测；接入 11 页：设置(3 子页)/下载/任务/账号/Java/时长/服务器/联机/反馈 套 BlockHost，启动页英雄区固定+新闻/任务/时长/便签/日志块，实例库双栏 Store 直写实现文件夹栏显隐。默认布局逐像素等价于现状 | Pages/PageBlock.cs、PageLayoutStore.cs、BlockHost.cs、PageLayoutIO.cs、tests/PageLayoutTests.cs、11 个页面文件 | **已验收**（2026-11-07，三代理并行交付）：快照构建 0 错误 + PageLayout 测试 15/15；全量集成构建 0 错误、测试 143/144（唯一失败=基线 PhoneLinkTests.FullFlow）。用户明确本功能不受 compact 体积红线约束，实测 5,743,616 B。详见 progress/WP-V.md |

## 中断记录
- 2026-11-06 13:52（UTC-10）：日额度达到 80%，用户叫停。WP-A/B/C 三个子代理被取消，均**未写 progress/WP-X.md**。已落盘的半成品改动已提交为一个 commit（"WIP 中断"），未经验收、未编译。
- 接手顺序建议：先审 WP-A 主题改动（其它包依赖其资源键）→ 补完 WP-A → 审/补 WP-B → 重新做 WP-C → WP-D → WP-E → WP-F。
- 开工前及每派一批子代理后用 billing_status 查日额度；70% 警戒，80% 停工打包。

## 2026-11-06 第二轮（接手）
- 13:58（UTC-10）日额度 0%。仓库移到项目 repo/tipcl。并行派出 WP-A、WP-B（审补半成品）、WP-C（重做）。WP-D/E 待 WP-A 资源键落定后再派。

## 额度记录
- 2026-11-06T13:58-10:00 日额度 0%
- 2026-11-06T14:08-10:00 日额度 52%（三个并行子代理 ~10 分钟耗掉约一半；60% 后只派单个小任务）
- 2026-11-06T14:10-10:00 日额度 54%（WP-A 完成；接下来单派 WP-D）
- 2026-11-06T14:15-10:00 日额度 61%（WP-D 完成，耗约 7%；单派 WP-E）
- 2026-11-06T14:20-10:00 日额度 67%。用户追加双版本交付（交接必读 §2.5），登记为 WP-G/WP-H。
- 2026-11-06T14:23-10:00 日额度 74%，用户叫停。WP-F 子代理取消，半成品提交为 WIP，打包交接 TipCL-handoff-2026-11-06-02.zip。

## 下一轮接手顺序（2026-11-06 第二轮结束时）
1. 审 WP-F 半成品 → 补完 WP-F（含 DECISIONS D-11+）。
2. WP-G premium 版（交接必读 §2.5）。
3. 请用户在 Windows 上编译两版、跑测试、量体积；compact 若超红线，按 progress/WP-*.md 里各包给出的“超了先删什么”回收。
4. WP-H 双版本测试与交付。
已知整体风险：本轮全部未编译；compact 体积大概率超 5,707,264 B（WP-A/D/E 各自估计增加数 KB，WP-F 删除约 1000 行可能抵消）。

## 2026-11-07 第三轮（用户 Windows 机接手，环境：本机可编译）
- 环境：zip 解包到 `windos\tipcl`（git 完整）。dotnet SDK 10.0.403 可用——本轮起所有改动真编译验证。zip 内陈旧 obj 曾造成 68 个假 CS0103，净 obj 后 HEAD 编译通过。
- WP-F 审查+补完（**commit 6ebc26e**）：删除安全；字形修复；SyncTabs/账号芯片补完。compact 5,705,216 B、127/128。
- WP-G premium（**commit ceb7061**）：PREMIUM 开关 + PremiumAssets 6 件嵌入 + hero 回退 + WallHost 标题栏沉浸。compact 字节不变，premium 6,000,128 B。
- WP-H/WP-I 双版 --smoke 全绿（22 页/44 控件/19 弹窗/0 异常，两版一致）；交付物首切 `windos\dist\`。
- WP-K 启动页实例内版本选择（**commit 2ae6221**）：实例浮层展开版本子行，选中即按该版本启动。compact 5,706,240 B（**余量 1,024 B**）。
- WP-N premium 完整化：用户两次叫停，**停置未完成**（Fabric API 版本号/路径提示/加载器卡视觉/模组行增强）——留待后续。
- WP-J/WP-L（视觉对照报告、交互 E2E）：按用户指示撤下（"写文档的换下来"）。磁盘产物：`_wph_run\shots\` 20 张矩阵 + `shell\` 真窗截图，可供后续实修对照。
- 进行中（实修，2026-11-07）：WP-T = AI 入口改右侧玻璃药丸钮「✳ AI」+Ctrl+K（D-16）；WP-U = 启动页贴 launch2 实修（按钮内嵌版本/▶/联机图标）；WP-V = 实例库/下载/插件/设置四页贴图实修。三者文件不重叠。
- 额度监控按用户 2026-11-07 指示**停用**；子代理并发上限 2 → 后放宽（实测 3 并行可行）。
- 构建标准参数（D-14）：`dotnet build-server shutdown && dotnet build TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1`（premium 加 `-p:Premium=true`）。
- 待办：WP-T/U/V 验收 → 全部落定后重切 dist（D-18）→ 总结报告。

## 2026-11-07 第四轮（WP-S2 记录）
本轮 10 个工作包实修并验收（详见docs/dev/交接必读.md §5）：

| 包 | 内容 | commit | 状态 |
|---|---|---|---|
| WP-F | 半成品审查+补完（删抽屉/死代码、字形、页签点亮、账号刷新） | 6ebc26e | 已验收 |
| WP-G | premium 版（PREMIUM 开关+嵌入图标/hero+毛玻璃） | ceb7061 | 已验收 |
| WP-K | 启动页实例内版本选择 | 2ae6221 | 已验收 |
| WP-T | AI 入口右侧玻璃药丸钮 ✳AI + Ctrl+K（D-16） | ebacae5 | 已验收 |
| WP-U | 启动页贴 launch2（按钮内嵌版本/▶/联机图标） | 99aec85 | 已验收 |
| WP-V | 四页贴图实修（实例卡 v2/标题 21 ExtraBold/圆点） | 486071d | 已验收 |
| WP-W | 窗口按钮规格复核+Win10 Region 防闪烁 | b539c19 | 已验收 |
| WP-X | 安装页贴图实修（头部/加载器卡/底栏） | 853a296 | 已验收 |
| WP-Y | 设置页分组卡片贴图实修 | 97a4c8a | 已验收 |
| WP-Z | 插件页卡片细部贴图实修 | 4518a56 | 已验收 |
| WP-N | premium 完整化（Fabric API 版本号/路径提示/加载器卡视觉/模组行增强） | — | 进行中（以 git log 为准） |

额度监控按用户 2026-11-07 指示停用，本轮不再记录百分比。

### 下一轮接手顺序
WP-N 落定确认 → 终版 smoke 回归 → 重切 dist（D-18）→（可选真窗验收）。

## 2026-11-07 第四轮收口（终态）
- 实修 14 包全部验收：WP-F 6ebc26e / WP-G ceb7061 / WP-K 2ae6221 / WP-T ebacae5 / WP-U 99aec85 / WP-V 486071d / WP-W b539c19 / WP-X 853a296 / WP-N 4b3af82 / WP-Y 97a4c8a / WP-Z 4518a56 / WP-S1 28b640e（build-both.ps1）/ WP-S2 0c326d6（第四轮文档+打包预演）/ WP-S3 bdf40bb（可达性调研）。
- 收口：R1 终版 smoke 回归全绿 f05e79a；dist 终版重切 f8e0a06（progress/dist-final.md 有哈希）。
- **交付物**：dist\TipCL-compact.exe 5,707,264 B（余量 50,000）/ TipCL-premium.exe 6,003,712 B。
- 待拍板遗留：WP-S4 中清理（12 死入口+Ctrl 数字键复活路径+WarmUp，约 120-165 行，需同步 NavCompatTests）；深清理 500+ 行留体积回收弹药；build-both.ps1 -Dist 覆盖 bug；真窗验收（Ctrl+K 实按/安装页实拍/主题切换实走）待用户放行。

## 2026-11-07 第五轮追加（实例库重做 + 隔离恢复 + 清理）
- WP-S5 77bdb0e（build-both 覆盖修复）/ WP-S4 d89d142（12 死入口清理，-2048B）/ WP-S6 198e00a（实例库双栏重做贴图2）/ WP-S4续 a7c08d1（版本管理页恢复隔离开关+大锅饭标签，根因见 WP-S7 调查：S4 删 version NavDef 致 VersionPage 孤儿化）。
- **终版交付物（dist）**：TipCL-compact.exe **5,729,280 B** SHA256 9568debf…2b78；TipCL-premium.exe **6,026,240 B** SHA256 6e668d43…2f29f。两哈希不同（脚本修复生效）。
- 终验：dotnet test 127/128（PhoneLink 既有）；dist compact --smoke 全绿（27/27 页 ok，0 异常；coverage 提示因 S4 删页后 17 点击/9 弹窗低于旧阈值 20/10——页数从 22 减到 10 所致，非回归，阈值需按新 IA 调整）。
- 遗留：真窗验收待用户；深清理（VersionPage 392 行）留体积回收。

## 2026-11-07 第六轮收口（反馈修复全落定）
- WP-S8b 27045cf：T1 头部两行+左栏 300~380 自适应（修正参数序 bug）；T2 详情页版本下拉+isolated=false 隐藏资源分段（含 DevShot --detail/--forceshared）。
- 全部已推送 GitHub main（9f56aaf→27045cf，远端核对一致；分支由 master 改名 main）。
- 终版交付物(dist):**该轮只保留了 premium 那件** —— `TipCL-premium-20261107-1308-头部共享修复.exe` **6,038,528 B** SHA256 `e23ad3f4...`,至今仍在 `windos/dist/`(完整哈希见 `_tmp/dist-archive/MANIFEST.md`)。**原文同时记的 compact 件「`TipCL-compact-20261107-1308-头部共享修复.exe` 5,741,568 B SHA 580a71fb...」在 `dist/` 里从来不存在、全盘也找不到实物** → 已按"原文误记"更正(2026-11-14 由 win-verify 归档旧件时 grep 发现、win-docs 逐项核对;同名的 premium 件确实在盘上,所以是产物名写错、不是文件缺失)。
- 终验：128/129（PhoneLink 环境性）；dist compact --smoke 27/27 页全 ok、0 异常（coverage 17/9 低于旧阈值 20/10 为 S4 删页后页数变化所致，非回归）。
- 待拍板：InstanceDetailPage 无真实 UI 入口（「管理」走对话框 vs 详情页）；PhoneLink 环境复跑；真窗验收。

## 2026-11-08 第七轮（UI 质量评价 → 全量修复）
- 起因：用户要求评价 UI 质量。实拍 12 张明暗截图 + 代码审查 + test/smoke，给出 7.5–8/10 评价与问题清单；用户指示「把你找出来的全部修复」。
- 修复清单（决策见 DECISIONS D-20…D-24）：
  | 项 | 内容 | 验证 |
  |---|---|---|
  | 窗口最小尺寸 | WndProc 改读 XAML Min（720×480），消除三处矛盾 | build |
  | 设置 hint 断行 | 三条 hint 缩短单行 + 词表成对更新 | 实拍明暗 |
  | 可访问性 | 5 模板焦点环、页签/标题栏 Tab 可达、图标按钮自动化名 | build/smoke |
  | 对比度 | 明暗 InkMuted/InkFaint 成对调整，全档 ≥4.5:1 | 脚本实测 + 实拍 |
  | 规范 | design-spec.md 重写 v2.0；圆角收敛 {8,12,999}+微元素豁免 | 实拍 |
  | 警告 | 1169→0（Nullable annotations / `_ =` / 删未用变量 / xUnit1012） | build 0 警告 |
  | ImageSharp | 5 条 CVE 不可达分析 + NuGetAuditSuppress + 4 个守卫测试 | test（含真解码） |
  | i18n | I18nCheck 路径修复 + 词表回退 + 补 254 缺失键（en 人工翻译） | missing_en/zh=0 |
  | DevShot | consent 弹窗确定性点掉（暂不同意），截图不再被污染 | 12 张干净截图 |
  | 巨型文件 | 3 个 partial 提取（Themes/Popups/Images），零逻辑改动 | build/test/smoke |
- 终验：build 0 错误 0 警告；test 157/158（唯一失败=基线 PhoneLink）；smoke 10/10 页 ok、17 点击、10 弹窗、0 异常；i18n missing=0；明暗 12 图视觉回归通过。
- 产物：截图 `windos/_eval_shots/final/`；smoke 报告 `_eval_smoke_home/_wpf_smoke/run-20261108-153018/`；分析 `docs/security/imagesharp-audit.md`。
- 遗留（记录不修，属另一轮）：① unwrapped 中文字面量 2897（Core 2555 / Pages 193，多为 AI 提示词与自检串，需逐条判断）；② 体积超 D-19 红线（镜像提交先超 ~370KB + 本轮词表 ~110KB），dist 重切与回收待排期；③ PhoneLink 基线失败（Core 业务，D-4 在案）。

## 2026-11-14 第八轮(布局 v2:「高度自定义布局」全链路)

用户 2026-11-14 需求:给 TipCL 增加自定义程度更高的自定义布局;范围 A–G、全部页面统一,硬约束 = **布局 JSON 必须向后兼容(不丢用户已有布局)**。设计与契约冻结在 `docs/layout-v2-design.md`(含 §0.1 决策记录),本轮决策见 DECISIONS **D-25…D-33**。构建一律 D-14 全参数;测试一律先把 `TEMP/TMP` 指到 `D:\项目\tipcl\_tmp`(否则 40 个用例因建不了临时目录假失败)。**本轮全部改动尚未 commit**;git 提交由监工统一做。

### 工作包总览

| 包 | 内容 | 关键文件(独占) | 验证(证据在树里) | 状态 |
|---|---|---|---|---|
| L0 | 契约骨架:v2 模型 / 校验 / 存储 + v1 双向兼容 | `Pages/Layout/LayoutDocV2.cs`、`LayoutSchema.cs`、`LayoutStoreV2.cs`、`LayoutJson.cs`;`tests/LayoutV2ModelTests.cs`、`LayoutV2CompatTests.cs` | 新增 35 例(Model 24 + Compat 11)全绿;`LayoutDefaultTests`/`PageLayoutTests`/`NavCompatTests` 保持全绿 | 完成 |
| L1 | 引擎 + BlockHost 接入 v2(stack 等价迁移 + `span` 跨列 + 内容工厂钩子) | `Pages/Layout/LayoutEngine.cs`、`LayoutEditor.cs`;`Pages/BlockHost.cs`;`tests/LayoutEngineTests.cs`、`LayoutBlockHostTests.cs` | 6 站点改动前后截图:`artifacts/l1/before/`、`artifacts/l1/after/`、`artifacts/l1/after-final/`(`artifacts/l1/README.md`;改动前 exe 备份 `artifacts/l1/exe/TipCL-before.exe`) | 完成 |
| L2 | grid / canvas 三模式 + 手柄 / 吸附 / 对齐辅助线 + 撤销重做 / 多选 / 键盘 + 外观参数(style / title / pad / density)+ 响应式 variants | `Pages/Layout/GridCanvasPanel.cs`、`GuideLayer.cs`、`LayoutEditor.cs`、`LayoutEngine.cs`;`tests/LayoutCanvasTests.cs`、`LayoutEditorTests.cs` | `artifacts/l2/after/`(含 `edit/` 编辑态)、`artifacts/l2/variants/`(900 / 800 / 700 宽对照)、`artifacts/l2/imgdiff.py` | 完成(期间 5 个失败用例已由本包修复) |
| L4 | 分栏比例持久化(13 处)+ `PageLayoutHost` + 双击复位 | `Pages/Layout/PageLayoutHost.cs` + LibraryPage / SettingsPage / InstanceDetailPage / DownloadPage / CatalogPage / InstallPage / VersionManagePage / AiPage / FeedbackPage / AccountPage / PluginsPage;`tests/LayoutSplitTests.cs` | 默认比例 = 现状的逐页截图:`artifacts/shot-{library,instance,account,ai,plugins,settings}-dark.png`;拖后 / 复位 `artifacts/shot-*-ratio-dark.png`、`-reset-dark.png` | 完成 |
| L5 | 设置页「布局」视图(7 小节)+ 整机方案增删改 / 导入导出 | `Pages/SettingsLayoutPage.cs`;`tests/LayoutProfileTests.cs` | `artifacts/shot-settings-layout-{dark,tall-dark,clean-dark,full-dark}.png`;方案与导入导出 14 例 | 完成 |
| L6 | 自建区块(note / shortcut / clock / divider / playtime)+ 危险类型默认关闭 + 插件 kind `block` + AI 布局工具 | `Pages/Layout/WidgetRegistry.cs`、`Pages/Layout/Widgets/*.cs`(7 个);`Core/Plugins/{PluginManifest,PluginHostApi,PluginManager}.cs`;`Core/Launcher/Ai/LayoutTools.cs`;`tests/LayoutWidgetTests.cs` | `artifacts/l6/widget-fixture.ui_layout_v2.json`、`artifacts/l6/tasks-widgets*.png`、`artifacts/l6/README.md`;44 例 | 完成 |
| L7a | 顶栏页签数据驱动(`shell.tabs`)+ 标题栏元素开关(`shell.titlebar.*`) | `Pages/Layout/ShellTabs.cs`;`MainWindow.xaml`、`MainWindow.xaml.cs`;`tests/LayoutShellTests.cs` | 默认等价 = 改动前后 PNG **SHA256 相同**;27 例;证据 `artifacts/shot-tabs-dark.png`、`artifacts/shot-tabs-dark-topdiff.png`、`artifacts/l7a_topstrip_diff.py` | 完成(**冒烟未跑通**,见遗留) |
| D1 | 接线包:跨阈值 `variants` + 布局变更热重排 + `CanEdit` 门槛收口 | `Pages/Layout/LayoutEditor.cs`;`Pages/BlockHost.cs`;`MainWindow.xaml.cs` | 默认等价逐字节相同(D-26);变体对照 `artifacts/l2/variants/`;见下文 D1 节 | 完成 |
| D4 | 插件端到端:插件区块 `plugin:<plugin>:<blockId>` 的落地与「不可用」降级 | `samples/hello-plugin`;`Pages/Layout/Widgets/PluginBlocks.cs` | `artifacts/l6/widget-fixture.ui_layout_v2.json`、`artifacts/l6/tasks-widgets-dark.png`、`tasks-widgets-dangerous-dark.png`、`artifacts/l6/README.md` | 完成(取证限制见下文 D4 节) |
| D2 | 词表成对补齐(审计驱动)+ 工程记录(本包) | `Resources/locales/en.json`、`zh_CN.json`;`docs/dev/PROGRESS.md`;`docs/DECISIONS.md` | 见「D2 实测」 | 完成 |
| L5b | 单块页入口收口:区块入口表纳入 `settings:network` / `settings:about` | `Pages/SettingsLayoutPage.cs`(`LayoutBlockEntryCatalog`);`tests/LayoutProfileTests.cs` | `artifacts/shot-settings-layout-blocks-dark.png`(12 行含两个单块页)、`shot-settings-layout-full-dark.png` | 完成 |
| D3 | 最终验收:构建 / 全量测试 / 冒烟 / 双 flavor 字节 / 默认等价 / 提交清单 | — | 见下文「D3 · 最终验收」 | 完成 |

### L0 · 契约骨架 + v1 双向兼容

- **做了什么**:新增 v2 文档模型(信封 / `shell` / `pages` / `splits` / `widgets` / `variants` / `profiles`)、唯一契约真相 `LayoutSchema`(白名单 + 钳位表 + `Sanitize`)、`LayoutStoreV2`(读写 `ui_layout_v2.json`、`FromV1` 迁移、**由 v2 单向写通 v1**、`DirOverride` 测试注入、`LayoutChanged` 事件)。读失败一律回落 v1 子集再回落默认,**绝不抛、绝不清空用户数据**。
- **关键文件**:`src/TipCL/Pages/Layout/LayoutDocV2.cs`、`LayoutSchema.cs`、`LayoutStoreV2.cs`、`LayoutJson.cs`;`tests/TipCL.Tests/LayoutV2ModelTests.cs`、`LayoutV2CompatTests.cs`。
- **验证**:新增 35 例全绿(Model 24 / Compat 11),覆盖契约逐字段默认值/钳位、迁移逐项保留、写通后用**冻结的 v1 解析器**读回全等、旧版重写 v1 后 v2 新字段不丢、损坏回落、导入校验;本轮收口时这两个文件仍是 35 例全绿。
- **遗留/风险**:v2 与 v1 双写分叉风险由「v2 唯一真源 + 单向写通」压住;`LayoutSchema.NavKeys` / `DefaultNavOrder` 是刻意复制的字面量(避开 NavModel 的静态初始化),契约若变需要人工对齐(设计文档已标注)。

### L1 · 引擎 + BlockHost 接入 v2

- **做了什么**:抽出 `LayoutEngine`(stack 模式的几何/排布/命中,支持 `blocks[].span` 跨列)与 `LayoutEditor`(编辑态框架:拖拽、显隐、托盘、工具条、提交时 `LayoutStoreV2.Save`);`BlockHost` 内部改为「创建引擎 + 选模式」,**公共契约 `BlockSpec` / `BlockHost(pageId,specs,margin)` / `Root` / `Changed` 一字不改**(12 个站点零改动);给自建区块/插件块留下内容工厂钩子(`custom:` / `plugin:` 查不到显示「不可用」)。
- **关键文件**:`src/TipCL/Pages/Layout/LayoutEngine.cs`、`LayoutEditor.cs`;`src/TipCL/Pages/BlockHost.cs`;`tests/TipCL.Tests/LayoutEngineTests.cs`、`LayoutBlockHostTests.cs`。
- **验证**:`dotnet build`(D-14 全参数)+ 逐站点 `--shot` 改动前后对照,产物 `artifacts/l1/before|after|after-final/`(含 `launch/tasks/settings/account/download/multiplayer`,另有编辑态 `edit-*.png` 与 `control/edit-*.png`);`LayoutEngineTests` 18 + `LayoutBlockHostTests` 18 例全绿。
- **遗留/风险**:默认布局的「逐像素等价」在老代码里只能人眼比,本包为此保留了改动前 exe 与截图(D-26 起改为 SHA256 机器判等);`PageLayoutStore` 的进程内缓存由 L1 加了 `Reload()`,写通后旧路径才立刻看到新值。

### L2 · 三模式画布 + 外观参数 + 编辑体验

- **做了什么**:`grid`(12 列可吸附列数,跨列跨行、行高自适应)/ `canvas`(归一化矩形 + 8 向手柄 + 栅格吸附)两种新模式与 `StackMode` 并存;新增 `GridCanvasPanel`(自绘排布)+ `GuideLayer`(对齐辅助线);编辑器补多选 / 框选 / 撤销重做 / 键盘(`Ctrl+Z/Y`、方向键微调、`Esc`、`Delete`)/ 复制粘贴;外观参数 `style`(plain / card / divider)、`title`、`pad`、全局 `density`;响应式 `variants`(跨窗口宽度阈值切换)。
- **关键文件**:`src/TipCL/Pages/Layout/GridCanvasPanel.cs`、`GuideLayer.cs`、`LayoutEditor.cs`、`LayoutEngine.cs`;`tests/TipCL.Tests/LayoutCanvasTests.cs`、`LayoutEditorTests.cs`。
- **验证**:`--shot` 逐页 + 编辑态截图(`artifacts/l2/after/`、`artifacts/l2/after/edit/`);响应式三档宽度对照 `artifacts/l2/variants/`(900 / 800 / 700 px,`imgdiff.py` 判等);`LayoutCanvasTests` 41 + `LayoutEditorTests` 23 例全绿。收口前本包曾有 5 个失败用例,已由本包修完(本轮收口 0 失败)。
- **遗留/风险**:块高度不定靠「行高自适应两趟测量」解,`canvas` 只对声明了 `row_h` 或固定高的块开放;编辑态才接管滚动手势,非编辑态行为不变(设计 §4.A 的硬障碍表逐条对应)。

### L4 · 分栏比例持久化(13 处)

- **做了什么**:新增 `PageLayoutHost`(在每处两栏之间插 `GridSplitter`、比例读写 `splits[pageId][splitId]`、双击复位、保留各页既有 Min/MaxWidth),逐页接入 13 处;内嵌态(版本管理页嵌在详情页时)隐藏分隔条且不写比例;默认比例 = 现状硬编码值。
- **关键文件**:`src/TipCL/Pages/Layout/PageLayoutHost.cs`;`src/TipCL/Pages/{LibraryPage,SettingsPage,InstanceDetailPage,DownloadPage,CatalogPage,InstallPage,VersionManagePage,AiPage,FeedbackPage,AccountPage,PluginsPage}.cs`;`tests/TipCL.Tests/LayoutSplitTests.cs`。
- **验证**:逐页 `--shot` 对照(默认态与改动前一致)、拖后与复位各一张:`artifacts/shot-{library,instance,account,ai,plugins,settings}-dark.png`、`artifacts/shot-{library,account,ai}-ratio-dark.png`、`artifacts/shot-{library,account,ai}-reset-dark.png`;`LayoutSplitTests` 16 例全绿。
- **遗留/风险**:`SettingsPage.cs` 是 100KB 大文件且有 `StaticInitOrderTests` 守卫,只做「左导航分栏」这一件事,新「布局」视图由 L5 承担;比例夹 `0.15..0.85`,细则见设计 §4.E。

### L5 · 设置页「布局」视图 + 整机方案

- **做了什么**:设置页新增第 8 个视图「布局」(外观与密度 / 页签与标题栏 / 页面区块 / 分栏比例 / 自建区块 / 方案 / JSON 编辑器),含整机方案的新建 / 应用 / 重命名 / 删除 / 复制 / 导出(整机 v2 或兼容 v1 的页面布局)/ 导入;JSON 编辑器按字段给中文校验原因,校验通过才落盘。
- **关键文件**:`src/TipCL/Pages/SettingsLayoutPage.cs`;`tests/TipCL.Tests/LayoutProfileTests.cs`。
- **验证**:`artifacts/shot-settings-layout-dark.png`、`-tall-dark.png`、`-clean-dark.png`、`-full-dark.png`;`LayoutProfileTests` 14 例全绿(方案的增删改、应用=原子替换、导入导出校验)。
- **遗留/风险**:单块页(下载与网络 / 反馈与关于)的编辑入口由后续包补(设计 §4.C 的 R9);本包自报新增 108 条中文串,**以 D2 的独立审计差集为准**(布局相关文件合计缺 178 条)。

### L6 · 自建区块 + 插件 kind `block` + AI 工具

- **做了什么**:`WidgetRegistry` + 5 种首期自建区块(note / shortcut / clock / divider / playtime)与危险类型(web / button);插件 UI 贡献新增 kind `block`(块 id = `plugin:<plugin>:<blockId>`),插件卸载后保留并显示「不可用」;AI 侧注册布局工具(读/写带确认元数据)。
- **关键文件**:`src/TipCL/Pages/Layout/WidgetRegistry.cs`、`Pages/Layout/Widgets/{BasicWidgets,ShortcutWidget,PlaytimeWidget,DangerousWidgets,PluginBlocks,WidgetCommon,WidgetUI}.cs`;`src/TipCL/Core/Plugins/PluginManifest.cs:77`、`PluginHostApi.cs:232`、`PluginManager.cs:1259`(三处白名单同值 `page / aiView / dashCard / block / overlay / settings / action`);`src/TipCL/Core/Launcher/Ai/LayoutTools.cs`;`tests/TipCL.Tests/LayoutWidgetTests.cs`。
- **验证**:插件区块夹具与危险类型截图 `artifacts/l6/widget-fixture.ui_layout_v2.json`、`artifacts/l6/tasks-widgets-dark.png`、`artifacts/l6/tasks-widgets-dangerous-dark.png`、`artifacts/l6/README.md`;`LayoutWidgetTests` 44 例全绿(含危险类型默认关闭)。
- **遗留/风险**:设计 §5.1 里列的 `Core/Launcher/LayoutV2Core.cs` 与 `Core/BackendApi.Layout.cs` **在树里没有对应文件**(RPC / AI 工具走的是 `Core/Launcher/Ai/LayoutTools.cs`),若后续要对外开放布局 RPC 需要补;`web` 禁止 `file://`、`button` 只允许内部动作白名单(`page / launch / folder / rpc`)见 D-30。

### L7a · 顶栏页签 + 标题栏元素开关(本成员交付)

- **做了什么**:页签文案与顺序从 XAML 写死改为 `shell.tabs` 数据驱动。`ShellTabs.cs` 是纯逻辑层(禁 WPF):出「顺序 + 显隐」计划(白名单 / 去重 / 空回落 `LayoutSchema.DefaultTabs`)、`Label()` 显式走 `I18n.L`、`HighlightKeyOf()` 逐项等价改写 `SyncTabs` 五行;`MainWindow.RebuildShellTabs` 重建 `TopTabPanel`(隐藏的不进可视树),插件动态页签仍由 `MainWindow.Plugins.cs` 追加在末尾;`shell.titlebar.*` 只改 `BridgePill / AiBtn / ThemeBtn / AccBtn` 的 `Visibility`(AI 入口形态 D-16 与窗口按钮一律不动);写回只走 `ShellTabs.SetTabs / SetTabVisible / SetTitlebar` → `LayoutStoreV2.Save`。
- **关键文件**:`src/TipCL/Pages/Layout/ShellTabs.cs`;`src/TipCL/MainWindow.xaml`、`MainWindow.xaml.cs`;`tests/TipCL.Tests/LayoutShellTests.cs`。
- **验证**:命令 `dotnet build`(D-14 全参数)→ `TipCL.exe --shot launch --out artifacts\shot-tabs-dark.png --theme dark`,与**改动前 exe**(`artifacts/l1/exe/TipCL-before.exe`,字节搜索确认不含 `_shellTabMap` / `RebuildShellTabs`)产出的 `artifacts/l1/before/launch-dark.png` 对比:两张 **SHA256 同为 `D212F4287AA08FDB5F146CA6FFC05358F8F2B0B9304E12AB1F4E1256CE8B97FD`**、900×550、**整图 0 像素差异**(`artifacts/l7a_topstrip_diff.py` + Pillow;顶栏 46px 带 41,400 像素 0 差异,`artifacts/shot-tabs-dark-topdiff.png` 全黑)。`LayoutShellTests` 27 例全绿(默认五项、顺序显隐、13 条高亮映射、文案成对、v1 冻结、XAML 无中文字面量)。
- **遗留/风险**:1 **冒烟未跑通**(见「本会话环境事实」);2 插件动态页签末尾追加只有代码推理(当前数据目录无 top 组插件页,截不到);3 隐藏 `BridgePill` 时「TipCL」字标自带 8px 左边距保留;4 页签全隐藏时 `Sanitize` 回落默认五项(「界面永远有入口」);5 设置页里的页签/标题栏复选框 UI 属 L5。

### D1 · 接线包(变体 + 热重排 + 编辑门槛收口)

- **做了什么**:1 **布局变更热重排**:`BlockHost` 订阅 `LayoutStoreV2.LayoutChanged`(静态事件,委托对称 `-=`/`+=`,`BlockHost.cs:37,75-76`),回调统一回 UI 线程后调 `Editor.ReloadFromStore()`(`BlockHost.cs:79,106,110`;`LayoutEditor.cs:249`)—— 于是 L5 的「应用方案 / 应用 JSON」与 L4 的分栏写入之后,页面区块**当场重排**,不必等切页;编辑器自带「自己提交触发的那一次不要自重排」守卫(`LayoutEditor.cs:81,682`)。2 **响应式变体**:`LayoutVariantHost.Apply(width)` 只在真的跨过阈值(变体名变化)时回调 `VariantChanged`(`MainWindow.xaml.cs:207-209,1674-1681`)→ `OnLayoutVariantChanged` → `host.Editor.ApplyVariant(width)`(`:1703`);编辑器按 `LayoutVariants.PageOf(doc.Layout, pageId, width, LayoutVariantHost.Threshold)` 取 `variants.narrow`(`LayoutEditor.cs:320-324`),窗口来回拖动不会每帧重建。3 **编辑门槛**:`LayoutEditor.CanEdit` 由 `_specs.Count >= 2` 放宽到 `>= 1`(`LayoutEditor.cs:232`),单块页也能进编辑态调外观 / 标题 / 隐藏 —— L5b 据此把单块页纳进入口表。
- **关键文件**:`src/TipCL/Pages/Layout/LayoutEditor.cs`;`src/TipCL/Pages/BlockHost.cs`;`src/TipCL/MainWindow.xaml.cs`。
- **验证**:默认等价截图逐字节相同(与 L7a 同一口径,见 D-26);变体三档宽度对照 `artifacts/l2/variants/`(900 / 800 / 700 px,`imgdiff.py` 判等);热重排由 L5 的方案用例 + L1/L2 的区块用例(共 236 例)兜底;收口后全量 413/413(见「D3 · 最终验收」)。
- **遗留/风险**:`LayoutChanged` 是静态事件,宿主与编辑器都必须成对 `-=`,否则页面重建会泄漏订阅(已按既有范式处理);变体只有 `narrow` 一档阈值,多档断点未做(设计 §0.1 Q6 的范围)。

### D4 · 插件端到端(插件区块的落地与降级)

- **做了什么**:插件 UI 贡献新增 kind **`block`**(三处白名单同值,见 D-31),块 id = `plugin:<plugin>:<blockId>`(与老画布 `plugin:<plugin>:<cardId>`、自建 `custom:<widgetId>` 分命名空间);插件块的装配与渲染语义与 `dashCard` 一致(WebView 或原生 WPF),编辑态临时隐藏 WebView(照 `PluginDashCards.cs:122-158` 的既有做法);插件被卸载 / 禁用后,块**保留在布局里并显示「不可用」**并提供说明文案(照 `PluginDashCards.cs:160-172` 的既有语义),不静默删用户数据。
- **关键文件**:`src/TipCL/Pages/Layout/Widgets/PluginBlocks.cs`;`src/TipCL/Core/Plugins/{PluginManifest,PluginHostApi,PluginManager}.cs`(三处白名单);`samples/hello-plugin`(真实插件夹具)。
- **验证**:夹具与截图 —— `artifacts/l6/widget-fixture.ui_layout_v2.json`(截图用的布局文档原文,可复现)、`artifacts/l6/tasks-widgets-dark.png`(900×1500:五类自建块 + 默认关闭的 web + 合法按钮 + 非法动作按钮 + 插件块不可用)、`artifacts/l6/tasks-widgets-dangerous-dark.png`(900×1700:显式开启后的 `folder:data` 按钮)、`artifacts/l6/README.md`(逐块对应表 + 取证限制);`LayoutWidgetTests` 44 例(含危险类型默认关闭、插件 id 解析、动作白名单)。命令:`$env:TIPCL_HOME='D:\项目\tipcl\_smoke_home'` + `--shot tasks --size 900x1500`,**不写用户真实数据目录**(取证后确认 `%LOCALAPPDATA%\TipCL` 下没有 `ui_layout_v2.json`)。
- **遗留/风险(照 README 的诚实记录)**:1 本环境**没有声明 kind=block 的真实插件** → 只拍到「插件不可用」分支,「插件已安装」分支由单测 + 代码路径覆盖;2 已开启的 `web` 区块是 HwndHost(WebView2),`RenderTargetBitmap` 拍不到内容,只能证明「确实创建了 WebView2」(stderr 有生命周期);3 DevShot 走 `Environment.Exit` 结束进程:退出时若仍有活的 WebView2,终结器里会抛 `E_NOINTERFACE`(进程退出码 -532462766)—— 已改为「离开可视树时主动 Dispose + `Application.Exit` 兜底」,正常关窗路径干净退出,只有 dev 截图这条路径仍会看到该栈(截图本身在此之前已落盘)。

### L5b · 单块页入口收口

- **做了什么**:D1 把 `LayoutEditor.CanEdit` 放宽到 `specs ≥ 1` 之后,设置页「布局」→「页面区块」的入口列表原本仍按「只列 specs ≥ 2」过滤,**单块页(`settings:network` / `settings:about`)始终没有入口**。本包把入口表从 `SettingsPage` 的私有数组搬成**公开纯数据类 `LayoutBlockEntryCatalog`**(12 条:`PageId / NavId / SettingsView / Label / SingleBlock`,附 `Find` / `SingleBlockPageIds`),把两个单块页纳入(设置页视图 3 / 6,`SingleBlock = true`);运行期仍以 `host.Editor.CanEdit` 作最终门槛,那两句过时注释改成事实。底部说明也改成事实(单块页能调外观 / 标题 / 先隐藏)。
- **关键文件**:`src/TipCL/Pages/SettingsLayoutPage.cs`;`tests/TipCL.Tests/LayoutProfileTests.cs`(新增 1 例 `BlockEntryCatalogCoversSingleBlockPages`)。
- **验证**:`artifacts/shot-settings-layout-blocks-dark.png`(1100×1500:页面区块 12 行,第 2 行「下载与网络」、第 3 行「反馈与关于」)、`artifacts/shot-settings-layout-full-dark.png`(7 小节全貌);全量 413/413(基线 412 + 本包 1 例)。命令:`$env:TIPCL_DEV_SETTINGS_VIEW='7'` + `--shot settings --size 1100x1500`。
- **遗留/风险**:词表增量 = 新增 1 条、作废 1 条(原「单块页(下载与网络 / 反馈与关于)的编辑入口由后续包补上」);入口不做前置可编辑性预判(点进去由 `CanEdit` 判定并 Toast 提示),若将来有宿主改成懒加载,这条「视觉树 → 逻辑树」查找路径要重评。

### D3 · 最终验收(2026-11-14,布局 v2 全链路)

- **对象**:第八轮布局 v2(L0 / L1 / L2 / L4 / L5 / **L5b** / L6 / L7a / D1 / D4)收口后的兼容分支。
- **构建**:`dotnet build TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1` → **0 错误 0 警告**。
- **测试**:`dotnet test TipCL.sln -c Release --no-build --filter "FullyQualifiedName!~PhoneLinkTests"`(先把 `TEMP/TMP` 指到 `D:\项目\tipcl\_tmp`)→ **413/413 通过、0 失败**。口径沿革:349(本轮开工基线)→ 407(L0–L7a)→ 412(+D1)→ **413**(+L5b),每一次增长都是**新增用例**,既有用例零回归。
- **布局相关用例 237 例**:LayoutV2ModelTests 24 / LayoutV2CompatTests 11 / LayoutEngineTests 18 / LayoutBlockHostTests 18 / LayoutEditorTests 23 / LayoutCanvasTests 41 / LayoutSplitTests 16 / LayoutProfileTests **15** / LayoutWidgetTests 44 / LayoutShellTests 27。
- **冒烟**:干净 `TIPCL_HOME` 下 `TipCL.exe --smoke --smoke-timeout 600` → **exit_code=0**;**报告 `issues: []`**;**25 项 ok / 0 项 false**;**17 张图**(监工实测)。本会话早些时候冒烟跑不动的原因与解法见「本会话环境事实」一节(把 `TIPCL_HOME` 指到工作区内目录即可,已复现)。
- **默认等价**:改动前后截图**逐字节相同**(D-26 口径);唯一例外是**联机页**:差异只在局域网地址的枚举顺序 / 内容,与布局无关,已记为 **D-35** 的判等归一化规则。
- **体积**:compact **6,443,520 B** / premium **6,462,464 B**(红线 5,757,264 B,compact 超 686,256 B;D-28 已按 D-11 先例豁免布局功能;P2 逐候选复核后**维持不改**,数字与前置条件见 **D-36**)。
- **提交(5 个)**:
  1. `e44e1d6` feat(layout): L0 布局契约 v2 骨架 + v1 双向兼容(LayoutDocV2/LayoutSchema/LayoutStoreV2 + 兼容测试)
  2. `55f63f6` feat(layout): L1+L2 布局引擎(三模式 stack/grid/canvas)+ 编辑体验 + BlockHost 接入 v2
  3. `2a79027` feat(layout): L4+L5+L7a 分栏比例、设置页布局管理视图、顶栏页签自定义 + D1 variants/热重排接线
  4. `a351cef` feat(layout): L6+D4 自建区块与插件 kind block、AI 布局工具、词表补齐、PROGRESS/DECISIONS 记录
  5. `e55046e` i18n(layout): 补 L5b 新增串(单块页也能进编辑态:可调外观/标题/先隐藏)到 en 与 zh_CN
- **结论**:范围 A–G 全部落地并通过验收;向后兼容由 L0 的 35 例 + 413 全量兜底;未做项与遗留债务见下一节。
- **归位之后的复核(2026-11-14,P1 包,不在本轮范围)**:模型层搬进 `Core/Launcher/Layout/` + v1 注入缝(`ILayoutV1Bridge` / `LayoutV1Json` / `LayoutV1Projection`,`FromV1` 改收 `IReadOnlyList<LayoutV1Block>`)之后,归位包与本包各自复跑:**构建 0 错 0 警、全量 418/418 全绿**(418 = 413 + 归位新增 5 例;exe 6,448,128 B,比 D-36 记的 6,443,520 B 多 4,608 B,是归位新增 IL 的体量)。归位途中曾有 2 条既有用例变红(`LayoutBlockHostTests.ReloadRefreshesV1CacheAfterWriteThrough`、`LayoutV2CompatTests.CorruptV2FallsBackToV1SubsetWithoutThrowing`),根因是注入缝 `SaveV1()` 顺手清了 `PageLayoutStore` 的进程内缓存(重构前 `LayoutStoreV2.Save` 从不碰它);已把「清缓存」拆成独立能力 `RefreshV1Cache()` 并只在明确时点调用,两条用例一个字没改就复绿 —— 与布局交付无关,记在此处免得后人把它当回归。

### D2 · 词表成对补齐 + 工程记录(本包)

- **审计方法(不采信转述条数)**:脚本扫 `Pages/Layout/**`(含 `Widgets/`)、`BlockHost.cs`、`SettingsLayoutPage.cs`、`SettingsPage.cs`、`MainWindow.xaml.cs`、`ShellTabs.cs`、`Core/Launcher/Ai/LayoutTools.cs`、`Core/Plugins/**` 里全部 `I18n.L(...)` / `I18nCore.Tr(...)` 的中文字面量,与 `en.json` + `zh_CN.json` 求差集。结果 = **557 条去重 key,178 条两边都缺**(转述的 108 / 11 / 1 条加起来对不上)。
- **补齐**:`en.json` 2774 → **2952**(+178,人工英文);`zh_CN.json` 2773 → **2952**(+179,含 HEAD 就缺的 `自定义布局` 补恒等映射)。逐行文本插入在文件顶部(沿用文件里「新键在前」的既有做法),**既有行一字未动**。
- **复核**:JSON 合法;两文件**键集合完全一致**;**既有键的值 0 处改动**、既有行逐行原样保留;新增 zh 条目全部自映射;新增 en 条目无空值、无直接抄中文;**差集归零(en 缺 0 / zh 缺 0)**;UTF-8 无 BOM、LF、末尾换行不变。落盘后字节:en 196,270 B / zh 188,967 B。
- **顺带发现(记录不修)**:1 两处**既有近似重复键**,源码字面量与词表既有 key 只差标点宽度 —— `已导入 {0} 个页面的布局(下次打开对应页面生效)`(`(` U+0028 vs 词表 `（` U+FF08)与 `布局已应用,可直接「另存为方案」保留`(`,` U+002C vs 词表 `，` U+FF0C),会让这两条在 en 下查不到译文,本包按源码原样补了新 key;2 两个文件**既有**键顺序自第 365 键起就不一致(集合一致、顺序分叉),本包未动既有顺序。

### 本会话环境事实(均已复现,留给后续轮次)

- **`--smoke` 在本会话环境跑不动**:两次(`--smoke-timeout 600` 与 180)都卡在 `Smoke.cs:273` 要新建的报告目录 `<数据目录>\_wpf_smoke\<run>`(工作区外)—— 进程约 0.6s CPU 后长期空闲、`_wpf_smoke\run-20261114*` 在仓库 / LocalAppData / Roaming 全都不存在、`Watchdog` 因此从未启动(它在建目录之后才 arm)。这与 **DECISIONS §183 记的进程级「工作区外不能建目录」限制**同类(`%TEMP%` 那次的表现一致)。**未验证的推测解**:把 `TIPCL_HOME` 指到工作区内目录(如 `windos\_l7a_smoke_home`)再跑 —— 2026-11-08 那批跑通的冒烟用的正是 `TIPCL_HOME=D:\项目\tipcl\windos\_eval_smoke_home`。
- **`--i18n-check` 在本会话环境也跑不起来**:不设 `TIPCL_HOME` → `没有源码树: ...\wpf\TipCL`(exit 2);设 `TIPCL_HOME=仓库根` → 进程零输出且不退出(疑似走提权重启路径)。替代做法 = D-33 的差集审计脚本。
- **构建位互锁(D-14)**:构建前必须 `Get-Process dotnet` **并**确认没有 `TipCL.exe` 在跑 —— 本轮实测过一次 `MSB3021/MSB3027`:另一位成员的 GUI 进程锁住 `bin\Release\net48\TipCL.exe`,输出的 exe 复制失败(编译本身 0 错 0 警,exe 不变)。

### 收口实测数字(2026-11-14,D2 包)

- 构建:`dotnet build TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1` → **0 错误 0 警告**;`src\TipCL\bin\Release\net48\TipCL.exe` = **6,439,936 B**(含本包词表增补;超 D-19 红线按 D-28 豁免并如实记录)。 **P2 复核(D-36):compact 6,443,520 B**(见 D3/D-36)。
- 测试:`dotnet test TipCL.sln -c Release --no-build --filter "FullyQualifiedName!~PhoneLinkTests"` → **412/412 通过、0 失败**(监工复核口径为 349 → **407** 全绿;此后 D1 又补了用例,故收口为 412 —— 口径一致,无回归)。 **P2 收口为 413/413**(+L5b 1 例,见 D3)。
- 布局相关用例(按 `--list-tests` 枚举,共 **236** 例):LayoutV2ModelTests 24 / LayoutV2CompatTests 11 / LayoutEngineTests 18 / LayoutBlockHostTests 18 / LayoutEditorTests 23 / LayoutCanvasTests 41 / LayoutSplitTests 16 / LayoutProfileTests 14 / LayoutWidgetTests 44 / LayoutShellTests 27。 **P2 补 L5b 后为 237 例(LayoutProfileTests 15)。**

### 待办(下一轮)

1. ~~D1 接线包与 D4 插件端到端落定后各补一节~~ **已办**(见上文 D1 / D4 / L5b / D3 四节)。
2. ~~冒烟~~ **已办**:监工在干净 `TIPCL_HOME` 下跑通(`exit_code=0`、`issues: []`、25 ok / 0 false、17 张图,见 D3);本会话里跑不动只是数据目录落在工作区外的进程级限制。
3. ~~体积:compact 6,443,520 B 超红线(豁免见 D-28)~~ **已销账(2026-11-14,task-11)**:用户拍板实施两条口子,A + B1 均已落地并实测 —— **compact 6,447,616 → 5,533,184 B(累计 -914,432 B),回到 D-19 红线 5,757,264 B 内,余量 224,080 B**;premium 6,467,584 → 5,553,152 B;每档 0 错 0 警。A = Core 资源(locales/ai/plugin-host 15 个源文件 543,877 B → gzip 157,080 B)构建期 gzip 后内嵌,读取侧 `CoreResources` 按魔数透明解压(**Payload/Python/Node 零改动**),含 15 例漂移守卫; B1 = 移除 ImageSharp 的传递依赖 `System.Text.Encoding.CodePages`(527,029 B,单 exe 隔离目录实测 WebP 仍可解且 CodePages 从未加载)。用例口径 422 → **437/437**。**未做的三条**:ImageSharp 本体 628,416 B(**全仓无 WebP 解码器、唯一样本是有损 VP8、等价替换要自写一整套编解码 → 做不了**)、353 KB 图片降质(用户可见画质变化)、268 KB 架构 loader(等于放弃 32 位/ARM64)。完整数据、证据与 8 条偏离提示见 **D-38**。

4. 两处既有近似重复键(标点宽度)由维护者决定归并方式(改 .cs 字面量或改词表 key,二者影响面不同)。
5. ~~移植 mac/linux 前先还 D-32 记的依赖方向债务(4 个纯模型文件移入 `Core/Launcher/Layout/`)~~ **已还**:由 `2fc5e3c`(P1 包)办完 —— 4 个纯模型文件(`LayoutDocV2` / `LayoutJson` / `LayoutSchema` / `LayoutStoreV2`)已落在 `src/TipCL/Core/Launcher/Layout/`,并新增 `ILayoutV1Bridge` 注入缝切断 Core→Pages;实测 `Core/**` 里对 `TipCL.Pages` 的引用数 = 0,Pages 侧装配在 `Pages/Layout/LayoutV1BridgePages.cs`。见 D3 节的「归位之后的复核」。
6. ~~**P1 依赖归位**(模型层 `Pages/Layout/` → `Core/Launcher/Layout/` + `ILayoutV1Bridge`):收口时需修 `LayoutBlockHostTests.ReloadRefreshesV1CacheAfterWriteThrough`、`LayoutV2CompatTests.CorruptV2FallsBackToV1SubsetWithoutThrowing` 两条配套用例(见 D3 节的「归位进行中的实测」),并把 §待办 5(D-32 的依赖方向债务)标记为已还。~~ **已办(`2fc5e3c`)**:两条守门用例均已复绿,而且**用例一个字没改** —— 根因是注入缝 `SaveV1()` 顺手清了 `PageLayoutStore` 的进程内缓存(重构前 `LayoutStoreV2.Save` 从不碰它),已把「清缓存」拆成独立能力 `RefreshV1Cache()` 并只在明确时点调用;构建 **0 错 0 警**、全量 **418/418 全绿**。§待办 5 已标记为已还(见上条)。
7. **P3(插件 block 机器证据)+ 最终 418 口径**:`2fc5e3c` 同批带入 `tests/TipCL.Tests/LayoutNativeBlockTests.cs`(5 例:按 `(plugin, "block", id)` 注册 / 查找 / 释放后消失、同三元组重复注册替换旧句柄、整插件注销只清自己、白名单含 `block` 且副本同步、原生插件上下文经注册表注册 `block`),把 L6 的「插件不可用」分支从代码审查级提升到注册表用例级。**测试口径沿革**:349(本轮开工基线)→ 407(L0–L7a)→ 412(+D1)→ 413(+L5b)→ **418**(+P1 归位 5 例),每次增长都是**新增用例**、既有用例零回归;exe = **6,448,128 B**(比 D-36 记的 compact 6,443,520 B 多 4,608 B,是归位新增 IL 的体量)。**仍未证(勿当已完成)**:1 真插件端到端(仓库里没有声明 `kind=block` 的真实 .NET 插件样例,只拍到「插件不可用」分支);2 `PluginManager.RequirePermission` 授权闸口与 `ui.register` 的真实 RPC 往返;3 `tipcl-plugin.d.ts` 的 `tsc --strict` 结论(探针目录 `_tmp/tsc-probe`、`_tmp/p3-probe` 确实存在,但正向 exit 0 / 反向 TS2741 的输出摘要只在会话记录里,**本轮未复跑核实**)。

### dist/ 现状(2026-11-14 核对,win-docs;含 A+B1 之后的最终重切)

- **交付目录 `D:\项目\tipcl\windos\dist\` 现有 4 件**(逐件 SHA256 见 `docs/DELIVERY-2026-11-14.md` §3.1;归档件哈希以 `_tmp/dist-archive/MANIFEST.md` 与维护者重切回执为准):
  - `TipCL-compact-20261114-1546.exe` **5,533,184 B** 与 `TipCL-premium-20261114-1546.exe` **5,553,152 B** —— **A+B1 之后的最终档**,与 `docs/DECISIONS.md` D-38 记录的实测字节**逐字节一致**(两条独立构建互为交叉验证);
  - `TipCL-compact-20261114-1349.exe` 6,448,128 B 与 `TipCL-premium-20261114-1349.exe` 6,467,072 B —— **体积回收之前的"改动前参照件",勿当最终件**(维护者定:**保持不归档**)。
- **已归档到 `D:\项目\tipcl\_tmp\dist-archive\` 的 8 件**:
  `TipCL-{compact,premium}-20261114-1308.exe`、`TipCL-{compact,premium}-20261107-1333-左栏与详情入口.exe`、
  `TipCL-{compact,premium}-20261107-1408-遗留清理.exe`、`TipCL-premium-20261114-1522.exe`(task-15 的中间交付件,已归档、**不回迁**)、
  `TipCL-premium-20261107-1308-头部共享修复.exe`(原 `dist/` 的历史留存件,同日移入)。
- **完整 SHA256 清单见 `_tmp/dist-archive/MANIFEST.md`。**

## R30:新版正式发布准备(2026-11-15,主 agent 监工;「1 + 5」模式)

> 任务书:工作根 `D:\项目\TipCL` 下交付的《TipCL 新版正式发布准备(自主执行任务书)》(下称「任务书」)。
> 工作模式:**主 agent 只拆活/派活/裁决/写本节/写待拍板清单,不亲手写业务代码、不亲手验收**;同一时间最多 5 个子代理在线。
> 各包详细报告落**工作根** `D:\项目\TipCL\progress\R30-<包号>.md`(注意:它们**不在本仓库内**,是本轮交付物的一部分)。

### 阶段 A:WP-0 仓库与基线(子代理 `wp0-baseline`;主 agent 验收通过)

- **报告**:`progress\R30-WP0.md`(工作根下);证据 `progress\evidence\wp0\`。**本包无代码改动、无提交**,两仓库收尾时工作区干净、HEAD 未变。
- 仓库 HEAD:`TipCL` = `25c4e64c0104d83514dfbcf31b684f7e302f0349`(`main`);`TipCL-Android` = `b2b1e22d9507d228508ac37edc0ca53b85eda677`(`main`,**浅克隆 `--depth 1`**)。
- **构建 0 错误**:`dotnet build windos/src/TipCL/TipCL.csproj -c Release`、`dotnet build TipCL.Linux.sln` 均成功;全部警告是 `NU1900`(华为镜像不可达),与代码无关。两仓库**都没有 `global.json`**,默认 SDK 10.0.403。
- **测试基线(实测,非转述)**:两个 `dotnet test` 工程合计 **930 条** —— Linux 侧 `tests\TipCL.Tests` **480**(479 通过 + 1 固定跳过);Windows 侧 `windos\tests\TipCL.Tests` **450**。**没有稳定红,但有 2 处顺序相关 flaky**:Linux 侧 `PhoneSyncPanelTests.SyncPanelEntry_RefusesWhenNotConnected`(3 轮 2 红)、Windows 侧 `AiFixChatStoreTests` ×2 + `PhoneLinkTests.FullFlow`(3 轮 1 红,相关 5 条隔离复跑必绿)。
- **主 agent 的验收裁定(口径)**:任务书写「桌面全量 ≥476 条(476 = 248 + 227 + 1)」,与实测对不上 —— 那个数字是 `docs/HANDOFF-d95a9472.md` 里 **Linux 侧的历史值**,现已涨到 480。⇒ **本轮验收口径 = 两个测试工程各自全量跑通、稳定红为 0、flaky 单列并附说明**;报告一律给**实测**条数。476 不作为判据。
- **新发现的高风险缺陷(仅记录,WP-0 未修,主 agent 已派单)**:Windows 测试工程的 `TestHome` 只设 `TIPCL_HOME` 环境变量、**不调 `Utils.SetRoot()`**,而 `Utils.ROOT`(`windos\src\TipCL\Core\Launcher\Utils.cs:263-277`)是惰性缓存的静态量 ⇒ 一旦有用例先碰到 `Utils.ROOT`,整个进程的 ROOT 被钉在**真实用户目录** `%LOCALAPPDATA%\TipCL`,之后所有隔离失效。本轮实测真实用户数据 mtime 未被改写(那几次写被拒),但**这是运气不是设计**。Linux 侧有 `TestIsolation.cs` 的 `[ModuleInitializer]` 兜住,Windows 侧没有。→ 派给 WP-2 修(限测试工程内)。
- WP-0 另外交回 4 张返工单(报告 §5.5):R1 上述隔离缺陷、R2 `Utils.WriteJson` 的 6 轮重试覆盖不到 `MkStemp` 抛的 `UnauthorizedAccessException`(`windos\src\TipCL\Core\Launcher\Utils.cs:790` 在 `try` 之外)、R3 Linux 侧 flaky、R4 口径核对(已由上文裁定销账)。
- **安卓两条线都「条件不具备」**:本机无 JDK 17+(`where java` 退出码 1、`JAVA_HOME` 空)、无 Android SDK、无 NDK r26+;`gradlew.bat` exit 9009。WP-0 主动**没有**运行自举脚本 `scripts\build_rewrite_release.bat`(会下载数百 MB + 需 NDK),把决定权交回主 agent。
- **主 agent 的处置**:R1 → 派 WP-2(只在 `windos\tests\` 内修,要求修前红/修后绿对照 + 连跑 ≥3 轮);R2 → **本轮不改**(产品行为变更,发版前不动),只登记进报告与 `docs/RELEASE-DRAFT.md` 的已知问题;R3 → 派 WP-3(只改那一条用例,不放宽断言、不加 skip);自举脚本 → **不跑**(保守口径),让 WP-4 把「需跑什么、下载多少、写到哪里、怎么清理」写清楚交用户拍板。
- **红线核对**:WP-0 未 push、未打 tag、未发 release、未改 `update.json` / `update-linux.json` / `LICENSE` 的内容与位置;唯一越界副作用(`dotnet test --logger trx` 默认在仓库内建 `TestResults\`)**已回滚**并复核 `git status` 为空。

### 主 agent 本轮补充的工作约定

1. **并发构建用锁**:阶段 B 有 4 个包同时在同一个仓库里动手,所有 `dotnet build` / `dotnet test` / 出包脚本一律持 `D:\项目\TipCL\progress\.build.lock`(目录即锁),避免 MSBuild 争用造成假红。
2. **跨包在途不算谁的账**:看到**不是自己地盘**的文件造成的红,标「跨包在途」并重试,不许替别人改。
3. **报告落点固定为工作根** `D:\项目\TipCL\progress\`,不要写进本仓库的 `progress\`(那里是历史包 M1–M4 的报告)。
4. **共享文件归主 agent**:各包不得改 `docs/dev/PROGRESS.md` / `docs/DECISIONS.md`,只在自己的报告里给材料,由主 agent 统一落「主 agent」小节。

### 阶段 B:并行施工(4 个包 + 3 个追加小包;子代理施工,主 agent 只裁决)

各包报告在**工作根** `D:\项目\TipCL\progress\`(`R30-WP0/1/2/2b/3/3b/4.md`),本仓库内不落报告。本轮**全部业务改动都由子代理完成**,主 agent 只写了本节的 `docs/dev/PROGRESS.md` / `docs/DECISIONS.md` 小节与工作根下的汇总文件。

| 包 | 做了什么 | 提交 | 关键结论 |
|---|---|---|---|
| **WP-1** 版本号与发版工程 | 版本号占位 `1.2.0` 铺满 13 个落点 + 两个"隐身字面量"改成派生 + 守卫用例 + `docs/RELEASE-DRAFT.md`(312+26 行)+ README 版本段 | `d496025` `de7d1a0` `7f7cab9` | 推荐号 **`1.2.0`**(MINOR、两树同号)。实测:远端 version 严格大于客户端才 `has_update=true`,等于时不更新;格式非法 sha 当场被拒。**清单刻意未闭环**(未发版就填真 sha = 伪造发布状态,`UpdaterManifestGuardTests` 会判红) |
| **WP-2** Windows 验证 | R1 测试隔离缺陷修复 + 默认布局逐像素等价 + Windows CI 根因 | `59f1c91` | R1 **已修**(`TestIsolation.cs` 的 `[ModuleInitializer]` + `TestHome` 增 2 处 `SetRoot`;修复前 4 条 3 红 → 修复后 4 绿;9 轮 × 454 全绿;跑测前后真实用户目录 9328 个文件的 路径\|长度\|mtime 逐条不变)。**像素等价 = 0 像素**(D-37 同包隔离 A/B,7 页 × 2 批 × 2 exe = 28 帧逐字节相等) |
| **WP-2b** CRLF 门槛 | 新建仓库根 `.gitattributes` | `25c44a1` | 定位**发布门槛**:`windows-latest` 的 `core.autocrlf=true` 把文本结帐成 CRLF,而 `winos` 资源的 `.gz` 是在 LF 工作区重打的 ⇒ `CoreResourcesPackTests` 一 push 就红。规则**刻意窄**(15 个非 `.gz` 源文件 `text eol=lf` + `*.gz` 标 `binary`,**没有** `* text=auto`);已证零重新规范化、范围外仍 CRLF、模拟 CRLF clone 上守卫 15/15 绿且整个 Windows 工程 454/454 绿 |
| **WP-3** Linux 验证与口径 | 8 帧冒烟矩阵钉死 + i18n 精确口径 + R3 flaky 修复 + 布局 v2 移植评估 | `97458e6` | 8 帧 **24/24** 退出码 0、0 WARN / 0 ERROR(`docs/PARITY.md` §9.15 钉死;补了原脚本漏掉的 `SMOKE_PAGE=ai` 与两帧深色)。启动页底部「下载任务」区块失败任务**确实可见**(但不显示失败原因) |
| **WP-3b** 语言断链 | 修 Linux `language` 设置不生效 | `e273e5c` | `App.axaml.cs` **+8 行**(唯一逻辑 = 1 次 `I18nCore.InitLanguage()`,`I18nCore.cs` 零改动);默认语言帧 7/8 逐字节相同 ⇒ 无副作用 |
| **WP-3c** 守卫用例 | 锁住「配置 → `CurrentLang`」接线 | `a2f29d7` | 4 条用例;**变异验证**:注释掉那行 `InitLanguage()` → 守卫立红 |
| **WP-3d** 工具口径 | 收掉 `tools/i18n-audit.py` 的 `WRAPPERS` 误判 + 改 PARITY 1 行 | `9042ef0` | 见下「i18n 口径」 |
| **WP-4** 安卓端对齐 | 现状摸底 + 主线判断 + 协议对照 + 版本/品牌建议 | **无代码改动**(工作根不是 git 仓库,安卓仓库零改动) | **手机端同步服务在 `TipCL-Android` 里根本不存在**;主线 = `android-app`,旧线建议冻结;两条安卓线构建都「条件不具备」 |

### 主 agent 的关键裁决(详见 `docs/DECISIONS.md` D-73 ~ D-77 与 `progress/R30-DECISIONS-PENDING.md`)

- **口径**:任务书的「桌面全量 ≥476 条」是交接文档里 Linux 侧的历史值,按**实测**为准 ⇒ **最终 Linux 484**(483 通过 + 1 固定跳过)/ **Windows 454**(454 通过),**稳定红 0**,flaky 单列。
- **修 / 不修的分界线**(本轮自定的裁定原则):**测试基建缺陷与"已实现、已翻译、已暴露却因断链而失效的功能"→ 修**;**异常路径下的健壮性硬化 → 只登记不修**(发版前不动产品行为)。据此:R1 修、R3 修、语言断链修;`Utils.WriteJson` 的 `MkStemp` 重试缺口(R2)、`Dlg.AnyOpen` 无 try/finally、`.deb` 下「立即重启」的按钮文案 **只登记**,已写进 `docs/RELEASE-DRAFT.md` 的已知问题。
- **文件级冲突的解法**:WP-1 与 WP-3 都在 `tests/TipCL.Tests/` 里有过授权,故按**文件/行**划死(`SmokeTests.cs` 只给 WP-1 那一行;`PhoneSyncTests.cs` 归 WP-3),并让 WP-1 先落地版本号再让 WP-3 跑全量。
- **`.gitattributes` 越界授权**:该文件是仓库根共享文件,平时各包不许动;因其是**发布门槛**的修法,由主 agent 显式授权 WP-2b 单独创建,并附「零重新规范化 + 模拟 CRLF clone 复现」的强自证。
- **i18n 口径(勘误,发布说明不要用错)**:Linux 树 4607 条中文字面量里,**只有 122 条(2.65%)走词表,4485 条(97.35%)不走**;未接线去重 3346 个,其中 **1027 个已有译文、只差接线**。任务书那对数字的**真实出处**是 `docs/PARITY.md:151` —— 「约 50%」是**命中率**(61/122),「约 4456」是 4578−122;**任务书把命中率当成了覆盖率**,不是两棵树混用(这一点 WP-3 先是猜错了,自己查证后更正)。
- **发布说明口径**:布局 v2 标 **Windows-only**(设计文档 §1.2/§3.3 本就把 mac/linux 排除在外,v1 冻结是契约不是欠债);**「中英双语界面」不能写**(Linux 界面文案根本没接线);**「手机同步」不能写成可用功能**(手机端不存在)。
- **踩过的两个环境坑(已记进 DECISIONS)**:①PS 5.1 按 cp936 读 UTF-8 无 BOM 的 `.ps1`,把 `D:\项目` 写成乱码目录 `D:\椤圭洰`(WP-1/WP-4 都中招;主 agent 已清理该乱码树的 `progress\` 子树,内容先核实);②`$home` 变量名撞 PowerShell 只读变量 `$HOME`,把 `TIPCL_HOME` 静默变成 `C:\Users\Administrator`,在用户主目录建了 `config.json`/`logs`/`cache`(**正是 D-43 那个老坑**)。WP-3b 当场发现并删除,**主 agent 已独立复核**:6 个 D-43 特征文件全部 absent、`logs\` 与 `cache\` 都不存在。
- **红线核对(截至阶段 B 收尾)**:`origin/main..HEAD` 上的每一笔都是子代理的,`git diff origin/main..HEAD -- update.json update-linux.json LICENSE` **为空**、三文件仍在仓库根;无 tag、无 push、无 release。

### 阶段 C/D:总验收与返工(2026-11-15 12:00–13:0x;1 个总验收成员 + 4 个独立核对成员 + 6 个返工成员)

- **总验收**:`wp5-accept`(没参与过任何施工)交回 `progress\R30-ACCEPT.md`——任务书 §6 八条**逐条 PASS**(第 7 条只给到"可证程度"),另开 **7 张返工单**;交件后按 lead 追加要求把 §3 的未验项补齐到 **19/19 全覆盖**(已验 6 / 环境性无法验证 6 / 条件不具备 7)。
- **独立核对(用户指令「并行所有任务」后加派,四个方向互不重叠)**:`veri-docs`(§6.2/§6.3)、`veri-handoff`(§6.4)、`veri-redline`(§6.7/§6.8 + 红线硬证)、`veri-android`(§6.6),报告在 `progress\evidence\wp5c\`;再加 `veri-notes` 对**发版说明逐条事实核对**。合计交回 40 余张票,由 lead 逐条处置并落进 `progress\R30-REWORK.md`(返工台账)。
- **返工波次(全部子代理施工,lead 只裁决)**:`36d98d1`(flaky 机制级修复)、`f8af08f`(i18n 工具漏计 152 条 + PARITY 双分母)、`4171011`(发版草案口径与 22 处硬编码登记)、`506efe7`(locales 合成表 2967→2995)、`aa1864f` + `3fdee8a`(两张版本/更新判据守卫,含变异验证)、`e8342b3`(三处注释旧数字)。**产品代码本轮全程零改动。**
- **返工后的稳定口径(全量、稳定红 0)**:Linux **487 = 486 通过 + 1 固定跳过** / Windows **461**(454 基线 + 7 条新守卫);已知 flaky 名单**只剩历史名单里那一条未复发项**(本轮新发现的两条都被机制级修掉,另两条被同一修法覆盖)。
- **⚠️ 口径更正(2026-11-15 复算,权威值)**:Linux 树中文字面量 **4759** 条、走词表 **122(2.56%)**、未接线 **4637(97.44%)**、去重 **3455**、其中已有译文 **1071(31.00%)**;词表两表各 **2995** 键(键集差 0)。
  ⇒ **本文件里更早的段落(§M1–M4 与 R30 阶段 B 小节)写的 `2967 / 4578 / 4607 / 4485 / 3346 / 2.65% / 97.35% / 1024 / 「122 只命中 61(50.00%)」全部是当时口径,已作废**;那些行是历史记录,**按共享文件纪律不由本次改写**,引用时请以本小节与 `docs/PARITY.md` §5 第 8 条 / §9.17 为准。
- **发版说明的诚信口径(D-78)**:`veri-notes` 核出 9 条对外断言无依据或与实现不符(最危险的一条:草案写「网页/按钮区块要在设置里显式开启并二次确认」,而 HEAD 上**没有那个开关也没有那次二次确认**,同页「添加自建区块」按钮还是灰的)。处置:**只改文案、不补功能**(产品行为变更一律不在本轮做),缺口写进发版说明的已知限制。**布局 v2「仅 Windows」这条是证实的**(Linux 树 0 命中)。
- **发布日必做(独立核对成员 F3)**:出包 → 发布 → 对**已上传资产**实算 sha256 → 回填 `update.json` 三行 → `curl` 复核。现在那份清单里唯一的真 `url`+`sha256` 指向 **`v1.1.0` 的 exe**(已被下载复算证实是真资产哈希,不是伪造),忘了改就会静默不更新或指向旧包。

### 阶段 D 收尾:返工复验与最终结论(2026-11-15 13:0x–13:5x)

- **返工复验**(同一名没参与施工的总验收成员做第二遍独立复跑,报告 `progress\R30-ACCEPT.md` 末尾「修订 2:WP-6 返工复验」):**除 `R-WP5-03/07` 判「部分闭环」外全部「已闭环」**;复验者自跑工具/自跑 4 轮全量/逐笔 `git show`/行级比对,**未发现新缺陷**,只挑出 3 处纯文字瑕疵(已由 `f1f5a94` 收口)。
- **复验更正了总验收自己的一处判定**:`R-WP5-07` 的「导出 `app` 是四段号 `1.2.0.0`」**被证伪** —— `LayoutStoreV2.AppVersion()` 在 `Revision == 0` 时返回三段,本版实测 `Revision == 0` ⇒ **定案三段 `1.2.0`**,发版说明不许再按四段写。
- **最终签字的判据**:「版本号定好就能**进发版流程**」= **能**;「定好号就能**一次成功发布**」= 仍不签字,差的 3 件 = 1 发版构建与 sha256 的绑定方式(已落成流程约定:最终件必须在冻结且干净的 commit 上出);2 Linux 真机首次安装(环境性,**不阻塞切 tag**);3 `.gitattributes` 的真实 CI(需一次 push)。**已销掉的那件**:影响"稳定绿"口径的 flaky(机制级消除)。
- **本轮返工波次提交(全部子代理,产品代码零功能改动)**:`36d98d1` `f8af08f` `4171011` `506efe7` `aa1864f` `3fdee8a` `e8342b3` `09ea6eb` `9ac7621` `f1f5a94`。
- **发布说明诚信口径(D-78)落地**:草案 §4 按 `veri-notes` 的 9+1 条逐条复核后重写 —— 删掉「设置里显式开启并二次确认」「13 处分栏全部可拖」「可编辑窄窗变体」这类查不到依据的断言,补上三条**真实的**自建区块创建路径与两条新的已知问题(入口未启用、`variants` 无编辑入口),体积口径改成带出处的自洽写法,`PASS 10/0` 更正为 **13/0**,Linux 自更新降级为代码级口径。
- **红线(截至收尾)**:本地 main 领先 `origin/main`(`25c4e64`)**20+ 笔**且**从未 push**;tag 仍 16 个(最新 `v1.1.0`);`update.json`/`update-linux.json`/`LICENSE` 内容与位置**零变化**;两仓库工作区干净。

## 2026-11-18 布局第三批（Linux，platform-linux）
- 33c9cb5 任务0：22 条逐条核对。补修 14（拖动手柄换 Grip 图标）、20（FitBox 缩放原点固定左上，Avalonia 默认居中）、22（重置本页：新增纯函数 LayoutEngine.FactoryPage，内置块回出厂，custom:/plugin: 只清几何保留数据；LayoutPageState.Reset 与 Windows 6c520ca 同构）。15 不适用。
- feb7426 任务A：ai / install / version-manage（嵌入 instance:versions）/ settings:layout 拆成区块；LayoutFill.FillsViewport 保 AI 对话吸底；新增 CollapseIdleBottom（新页去掉 24px 空托盘条）。
- 任务B：网格拖动像素跟手 + 落点占位框 + FLIP 让位（160ms）+ 松手落位（180ms）+ 改大小像素跟随与尺寸标签；canvas 磁吸 110ms。修复：起终点差 <0.5px 时不做 FLIP 却残留拖动平移（卡片停在槽位+位移处）。
- 测试：App 355（6 条 Feedback/SelfUpdate 基线失败），其余 423（6 条 AiRetry 基线失败），无新增失败。未真窗运行。

## 2026-11-20 界面帧率角标(FPS,用户需求:默认关 + 埋进设置角落)
- 需求原话「加个功能,显示当前帧率,默认关闭,埋到设置的角落里面」。落地:`src/TipCL.App/Common/FpsOverlay.cs`(新)+ `Config.BuildDefaults()` 的 `ui_show_fps = false` + MainWindow 一行 Attach + 设置页左导航栏最底部一行小开关(不进 BlockHost 区块、不进布局方案/主题包)。
- 计帧走 `TopLevel.RequestAnimationFrame`(每帧一回调,与合成器同节拍),500ms 采样出 `NN FPS`;不用 DispatcherTimer 数自己跳了几次(界面卡死时定时器照样准点跳,读数恒为名义值)。角标 `IsHitTestVisible=false`,不吃窗口右下角命中。详见 `progress/R33-FPS.md` 与 `docs/DECISIONS.md` D-80。
- 自证:build 0 警告 0 错误;`--filter TipCL.Tests.App` **358 通过 / 0 失败 / 0 跳过**(新增 `App/FpsOverlayTests.cs` 3 条:出厂默认关 / 默认不可见且钉右下角且跟着开关走 / 开关真落盘);`--smoke` 三张真渲染图逐张核过 —— 关:左栏底部开关为关、右下角无角标;开:开关变绿 + 右下角出现 `5 FPS`;深色照片壁纸下白字深底仍可读。
- 遗留:界面完全静止时 Avalonia 不出帧,读数会偏低/停住(恒定刷新要每帧 `InvalidateVisual`,代价是常态 CPU,不做);该行文案未走词表(英文界面下仍中文,与本页既有写法一致);只挂主窗口,对话框不显示。


## 2026-11-21 AI 助手功能补齐:五包并行 + 集成合并(主 agent 编排;AI-integration 合并与复验)
- 分支:`ai/logs-fs`(1c596e8)、`ai/perf-saves`(3b67771)、`ai/acct-layout-mp`(2c1159a)、`ai/engine-mcp`(c028c7e)、`ai/new-features`(c2362b0),按此顺序 `--no-ff` 合入 `ai/integration`(基于 main@4277a02);尚未并入 main。
- 落地:P0 补注册 get_latest_log / get_crash_report(提示词与崩溃修复上下文早就让模型调用它们,Linux 却没注册)+ 自检改为「提示里点名的工具必须都已注册」;ExtraTools 全套(文件 / 卡顿 / 存档 / 账号皮肤 / 联机)与 AI 排版;只读工具并行、工具前后钩子、规则按参数匹配、Linux 版 MCP Server;Linux 独有的升级 / 预检 / 服务器 / 光影推荐 / 诊断报告。工具表 36 → 65 项。
- 合并冲突:全部是共享文件的追加点(Tools.cs / AiToolTypes.cs / ToolRunner.cs / AiData.cs / AiSelfTest.cs / ConfirmCard.cs / SettingsPage.cs / 两份 locales),两边保留;需要手工处理的是「本对话都允许」那一行(三包各加一个条件 → 合成一个判定)、Tools.cs 两处转发块的大括号、AiData.cs 提示词拼接处的分号、locales 追加块之间的逗号。每合一包都先构建通过再合下一包。
- 合并后修两处只在合并后才暴露的问题 + 三处调整,详见 DECISIONS D-81 与 docs/PARITY.md §10。
- 复验与遗留:见本轮 AI-integration 汇报;遗留同 PARITY §10.4。

## 2026-11-21 AI 助手第二轮:整合包 / 无代码内容 / 模组测试环境 / i18n / 稳定性(主 agent 编排;AI2-integration 合并)
- 分支:`ai2/stability`(a451dd5)、`ai2/modpack`(a270991)、`ai2/content`(40642c1)、`ai2/moddev-mcp`(04b087b)、`ai2/i18n-ux`(e9a78cd),按此顺序 `--no-ff` 合入 `ai2/integration`(基于 main@f1c070b),复验通过后快进进 main;未 push。
- 落地:P1 整合包制作(分发许可检查 / 一句话造包 / 批量安装 / mrpack 与 CurseForge 导出);P2 数据包 / 资源包 / KubeJS 脚本与加载错误检查;P3 经 MCP 给外部编程工具用的模组测试环境 + MCP 遗留三条;上一轮的 i18n 与界面遗留;测试偶发失败根治与底层遗留。工具表 65 → 78。按用户决定,内置助手不写、不编译 Java 模组。
- 合并冲突:共享文件追加点两边保留;手工处理确认判定一行、转发块右括号、提示词拼接收尾、两份 locales 的逗号(合并后两表各 3377 键,JSON 合法)。每合一包都先构建通过。
- 合并后修:install_* 丢参数与 task_id 为空(既有缺陷);App 打开链接 / 文件夹统一入口 `ShellOpen` + 源码守卫(测试进程里一律不真打开)。新增测试 13 条。
- 复验(本机,全程隐藏窗口):Debug `--no-incremental` 构建 0 错误,警告只有基线 3 条 xUnit;全量测试连跑 3 次,每次 **1358 通过 / 7 跳过 / 0 失败**(共 1365,基线 1128);`--ai-selftest` **108 / 0 / 0**;`windos/` 无改动。
- 文档:README(AI 场景表 +3 行、MCP 小节、指南链接)、新增 `docs/MCP接入指南.md`、PARITY §10 更正 + §11、DECISIONS D-82。
- 遗留:见 PARITY §11.4。


## 2026-11-21 AI 助手第三轮:补遗留 + 真 Linux 验证 + 无窗口视觉巡检(主 agent 编排;AI3-integration 合并)
- 分支:`ai3/stability`(9f1cce9)、`ai3/moddev`(507269f)、`ai3/content`(921f19c)、`ai3/i18n`(2f72a64)、`ai3/linux-real`(40cf8a4)、`ai3/visual`(1f50077),按此顺序 `--no-ff` 合入 `ai3/integration`(基于 main@b6df4bb)。集成代理合完六包、补挂测试集合后因服务错误中断,主 agent 接手写文档、复验、快进进 main;未 push。
- 落地:见 docs/PARITY.md §12(§11.4 遗留逐条解决、WSL2 真 Linux 验证、`--visual-tour` 无窗口巡检与对比报告)。
- 合并时补:stability 的全局状态守卫拦下其他包新增的 6 个测试类,补挂 `GlobalStateCollection`。
- 视觉巡检首轮:306 步 / 298 OK / 8 FAIL,80 张截图,41 条差异 → 5 份修复清单 76 条,交第四轮按 D-84 修。
- 复验(本机,全程隐藏窗口):Debug `--no-incremental` 构建 0 错误,警告只有基线 3 条;全量测试连跑 3 次,每次 **1491 通过 / 7 跳过 / 0 失败**(共 1498,上轮 1365);`--ai-selftest` **110 / 0 / 0**;`windos/` 无改动。



## 2026-11-30 插件运行时（阶段四：启动加载 + 启用即运行 + 启用前权限确认）

- 分支 `feat/plugin-startup`（基于 #18 合并后的 `main@0e50280`）；只动 `src/`、`tests/`、`docs/`、`progress/`，`windos/` 未改。
- 修掉的真实缺口：开关只写 `plugins.json`、启动时没人拉宿主 —— 用户看到「已启用」其实什么都没发生。
- 落地：`PluginHost.LoadEnabled()`（按 `manifest.dependencies` 拓扑序拉起已启用插件，依赖缺失记错误不硬启）+ `SetEnabled(id, true, granted)`（启用即真启动、禁用即真卸载、确认过的权限落盘）+ App 启动 `Task.Run(LoadEnabled)` + `desktop.Exit` 收起宿主 + 启用前逐项权限确认对话框（含 system 红色警示、取消回弹开关）。
- 测试：`PluginHostTests` 新增/改写 4 条（假 `/bin/sh` 宿主），`--filter FullyQualifiedName~Plugin` 143/143 连跑 3 次全绿；App Release 构建通过。
- 文档：`docs/PARITY.md` §3/§7.2/§6/7.3 的过时结论按真实状态改写，`docs/ai-agent-parity.md` §4.4/§5、`docs/DELIVERY.md` 第 1 条加更正；详见 `progress/plugin-startup.md`。
- 未做：.NET(WPF) 插件原生界面、原生 Wayland 下插件网页（走降级）、插件 npm 依赖自动安装。

## 2026-11-30 Node 插件运行时（Linux 第一阶段：运行时内核）
- 分支 `feat/plugin-runtime-node`；只动 `src/`、`tests/`、`docs/`、`progress/`，`windos/` 未改。
- 落地：内嵌宿主机脚本（`Core/Resources/plugin-host`，12 个明文文件）+ `NodeRuntime`（定位/下载/`tar` 解压/释放）+ `JsonRpcPeer` + `NodeHostProcess` + `PluginRuntime`；`PluginHost.Start/Stop` 对 `runtime:"node"` 真的拉起 `node host.mjs`，`.NET` 插件仍如实报错。宿主 API 最小集（hello/ping/log/config/ui/event），未知方法回 `-32601`；UI 贡献合并运行时 `ui.register`。
- 测试：新增 `tests/TipCL.Tests/Core/PluginRuntimeTests.cs` 13 条；`--filter FullyQualifiedName~Plugin` 58 通过 / 0 失败（连跑 8 次稳定）；全量测试见本轮汇报。两条旧用例（断言「Node 插件永远跑不起来」）已改语义并在报告点名。
- 真机证据：系统 Node 24 启动真插件（日志/UI 注册/Stop 卸载），并用 `NodeRuntime.Download` 实下 `node-v22.20.0-linux-x64.tar.gz` 校验通过。
- 未做：插件网页界面、`llm/credentials/sessions/tools/hooks` 等宿主 API、`npm install`、secret 配置项、启用开关→自动 Start/启动时自动加载。详见 `progress/plugin-runtime-node.md` 与 PARITY §7.2。
