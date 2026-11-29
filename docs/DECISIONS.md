# DECISIONS — TipCL Linux 版

> 技术决定记录。D-1 起编号；各包只追加自己的小节（Edit 在文件末尾追加）。
> 已定结论（GOAL §2）不重新讨论，此处仅登记出处与落地细节；新增偏离需报备。

## D-1 · 框架与运行时（GOAL §2，A1 登记）

- UI 框架：Avalonia UI 11（C#），MVVM 不强制，允许 code-behind 贴近 Windows 版。落地包版本 11.3.2（Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Headless；Diagnostics 仅 Debug 引入）。
- TFM：net8.0（App、Core、Tests 统一；如 Core 遇 API 缺口可降 netstandard2.0，由 A4 报备）。
- 版本号冻结 0.1.0-m1（csproj `Version` 已写入）。

## D-2 · Core 复用策略（GOAL §2，A1 登记）

- 从 Windows 版 `src/TipCL/Core/` 与 `src/TipCL/Services/` **复制**可跨平台文件进 `src/TipCL.Core/`，文件头注释注明来源路径。
- Windows 专属 API（注册表、WPF 类型、Win32）不搬；缺口用 `#if WINDOWS_DESKTOP` 条件编译或桩实现，由 A4 在 PROGRESS 记录。
- 复用清单交付物见 GOAL §4.4。

## D-3 · 方案与工程布局（A1 登记）

- `TipCL.Linux.sln`（经典 .sln 格式，非 slnx；SDK 10 的 `dotnet new sln` 默认生成 slnx，已用 `--format sln` 重造）。
- 三工程：`src/TipCL.App`（WinExe，Avalonia 主工程）、`src/TipCL.Core`（类库）、`tests/TipCL.Tests`（xunit）。三者均已预登记入 sln 并配了最小可编译骨架，A4/A5 在各自 csproj 与目录内充实，不与 sln 冲突（sln 编辑权归 A1）。
- csproj 一律默认 glob：新 .cs/.axaml 自动编入，后续代理不碰 csproj（A4/A5 各自新建/维护的除外，见 GOAL §5）。

## D-4 · 冒烟方案（A1 登记，A5 充实）

- `--smoke`：Avalonia.Headless 无头平台启动 → `MainWindow.CaptureRenderedFrame()` → 存 `smoke.png` 退出。骨架在 `src/TipCL.App/Session/SmokeRunner.cs`，输出路径/退出码约定由 A5 定稿。

## D-5 · 字体（GOAL §2，A1 登记）

- 不嵌字体；窗口 FontFamily 系统回退 `"Microsoft YaHei UI, Noto Sans CJK SC, WenQuanYi Micro Hei, sans-serif"`，当前在 App.axaml 临时样式内，A2 主题库就位后可迁移至 Themes/。

### D-6 · M1 集成期修复（主 agent 验收，2026-11-08）
- **ResourceInclude 运行时挂载**：Avalonia 11.3 的 `ResourceInclude(Uri)` 构造参数是 baseUri 而非 Source，运行时重挂主题字典必须写 `new ResourceInclude((Uri?)null){ Source = new Uri(...) }`（MainWindow.SetDark）。
- **跨字典 StaticResource 在运行时重挂不可靠**：A3 的 ShellTokens 转发层（StaticResource 转发 A2 的 B.* 键）在 SetDark 重挂时抛 KeyNotFoundException，DynamicResource 别名又会让消费者拿到扩展对象——最终删除转发层，外壳直接引用 B.* 键（全部 DynamicResource，明暗切换即时生效），ShellTokens.*.axaml 删除。
- **模板 ContentPresenter 必须显式 `Content="{TemplateBinding Content}"`**（WPF 隐式绑定在 Avalonia 不存在）：Shell 4 处 + A2 Controls.axaml 6 处补齐。曾导致全部按钮内容不渲染（探针显示 ContentPresenter cls=[:empty]）。
- 冒烟增强：`SMOKE_DARK=1` 深色帧、`SMOKE_PROBE=1` 可视化树探针（含每元素 classes 与 bounds）。
- 冒烟截图 `smoke.png`/`smoke-dark.png` 与 `_screen.png` 不入库（.gitignore 由本次提交补充）。

### D-7 · M3 收尾裁决（2026-11-09，主 agent，用户指示禁用子代理）
- 版本统一 `0.1.0-m3`：App/Core csproj + CoreInfo 常量 + SmokeTests 断言四处同步（C2 只改了 App，Core 一处会漏造成测试红）。
- 不 trim 发布：`PublishTrimmed` 产生成片 IL2026（Core 的 System.Text.Json 反射序列化），Linux 产物本机无法验证运行，M3 优先交付正确性；瘦身路径 = Core JSON 迁 JsonSerializerContext 后再评估。
- 单文件真单文件：必须加 `IncludeNativeLibrariesForSelfExtract=true`，否则 Skia/HarfBuzz 原生库散落在旁（实测 11 MB）。
- 插件页启停改走 `PluginRuntime.Start/Stop`（宿主单例）：页面不再自建 store/dirs，避免页面与宿主两份状态。

### D-8 · 主题切换必须同步 Fluent 变体（2026-11-09，真机复现）
- 现象：浅色下构建页面 → 切深色后，未显式设前景色的文字与默认 Button 仍是浅色变体（深字压深底），真机 Ubuntu 上清晰可见。
- 修复：`MainWindow.SetDark` 同时设置 `Application.RequestedThemeVariant`；启动时从 Config.CONFIG 读 `ui_dark` 恢复主题。仅换 B.* 色板不足以覆盖 Fluent 内部主题资源。

### D-9 · M3 回归修复约定(2026-11-09,主 agent)
- 事件一律回到 UI 线程:后端工作体跑线程池,`InProcessApi.RaiseEvent` 与 `TaskStore` 公共事件统一 `Dispatcher.UIThread.CheckAccess()/Post`;页面订阅者不再各自做封送(LaunchPage 保留二次 Post 无害,新页面不要复制)。
- 页面首载只放生命周期钩子:外壳 `Navigate` 负责 ShellDetach/ShellAttach,页面不得再用 OnAttachedToVisualTree 等隐式时机自触发,否则外壳换页后行为不可预期。
- `FetchTimeoutMs` 是 UI 兜底而非硬超时:core 侧每个镜像自带 4s/20s 连接/读超时并会换源重试;UI 超时后继续等结果,禁止用 CancellationToken 假装能中断(API 层不透传 ct 到下载器)。
- 文件日志固定 `$TIPCL_HOME/logs/tipcl-YYYYMMDD.log`(UTF-8,按日 append,不自动清理);排障优先看它,其次是 stdout。

### D-10 · 任务体不得触碰控件 + 进度事件不得自环(2026-11-09,真机栈溢出)
- `IApi.StartTaskAsync` 的 work 回调跑在线程池:任何 Avalonia 控件属性(IsChecked/IsVisible/Text...)都必须先在 UI 线程取出成普通值再进回调;同类规矩适用于 `Task.Run` 里读控件(SettingsPage 手机同步卡)。后台回调要更新 UI 一律走 `Dispatcher.UIThread`。
- 页面订阅 BridgeEvent 做「事件转任务进度」时必须忽略 `TaskId` 非空的事件:`TaskProgress.Report` 自己会再抛出带 taskId 的事件,不过滤就是无限递归(实测栈溢出杀进程)。
- 任务生命周期必须落日志(`AppLog`):任务开始/完成/失败(含异常栈)。此前 GUI 安装失败在所有通道上都不可见,只能靠猜。

### D-11 · 外壳以 Windows v2 为准:删侧栏、900×550、标题栏补 AI/账号钮(2026-11-10,主 agent)

**背景(推翻上一轮的差距判断)**:上一轮 handoff 记录「Linux 必须替换成顶栏 启动/游戏/AI助手/更多/下载任务 + 6 分组侧栏」,依据是 `NavModel.cs`。该判断**有误**:`NavModel.TopKeys/GroupedNav` 只服务于页面排序(`VisibleFlatOrder`)与 `NavDump` CLI,不是 UI 结构。

**证据(三重吻合)**:
1. `windos/tipcl/src/TipCL/MainWindow.xaml`(main @ 803dd38):标题栏 = Logo + **5 页签 启动/实例库/下载/插件/设置** + 右侧 `AiBtn(AI 药丸钮) / ThemeBtn / AccBtn(账号) / 分隔线 / 最小化·最大化·关闭`;内容区全幅,**无侧栏**。`Width=900 Height=550 MinWidth=720 MinHeight=480`、CaptionHeight=46。
2. `windos/tipcl/docs/design-spec.md` §11 v1→v2 差异表:`导航 侧栏分组 6-7 项 → 顶部 5 页签`;`窗口 1180×740 → 900×550,Min 720×480`;§10 裁决 1「v2 收敛为顶部 5 页签 + 设置子导航」。
3. 参考截图 `windos/_eval_shots/final/*.png`(明暗 × launch/library/download/plugins/settings/ai 共 10 张)全部无侧栏。
- 另:`git log -S 'SideNav' -- src/TipCL/MainWindow.xaml` 为空(Windows 外壳从未有侧栏);`docs/mockups-hark/` 的「侧栏分组」是 **v1 旧设计线**。

**落地(M4-A 外壳收官)**:
- 删 `Shell/SideNav.axaml(.cs)`;`NavRegistry` 只留 `TopTabs`(5 项,文案与 Windows 同)。
- `MainWindow.axaml`:900×550 / Min 720×480 / 标题栏 46px / 单列全幅内容 + `B.PageWash` 垫底。
- `TitleBar.axaml(.cs)`:46px;右侧簇 = AI 药丸钮(`Button.titleChip`,玻璃底 + ✳ 线条图标 + "AI") → 主题 → 账号钮(24px 首字母圆 `B.AccentStrong` + 名称,默认「未登录」)→ 分隔线 → 46×46 窗口钮;`Tab.Top` 去掉悬停底色块(Windows 只换前景色)。
- `MainWindow.axaml.cs`:接线 `AiClicked→Navigate("ai")`、`AccountClicked→Navigate("account")`(对应 Windows `AiBtn/AccBtn`);`GetPage` 键对齐 Windows NavDefs:`launch/library/download/plugins/settings/ai/account/tasks`。
- `Java`、`关于` **不是顶级页** → 已在 `SettingsPage` 内层 7 项导航里(通用/账号/Java/下载与网络/服务器/游戏时长/反馈与关于),先前已就绪,本轮未改。
- 删除死占位 `PlaceholderDashboard/Java/About`;新增 `PlaceholderAi`;保留 `PlaceholderAccount`、`PlaceholderTasks`(后者由下载/安装页内跳 `Navigate("tasks")` 进入,对齐 Windows)。
- 验收:`dotnet build` 0 警告 0 错误;`dotnet test` 109 通过 / 1 跳过 / 0 失败;无头冒烟 `smoke-shell-light.png` 与参考 `_eval_shots/final/launch-light.png` 结构逐项一致(5 页签 + 选中下划线 + AI 药丸 + 月牙主题钮 + 账号钮 + 窗口钮 + 全幅壁纸)。

### D-12 · 代码侧取色失效:主题资源必须挂到 Application 级(2026-11-10,主 agent)

**现象(整站性)**:`Ui.Dyn(control, prop, "B.X")` / `Res.Bind("B.X")` / `Ui.Theme("Btn.*")` / `Ui.Res(...)` 全部解析为 null。可见表征:

- 启动页「启动游戏」按钮不变绿(透明底)、kicker 前绿点不可见、实例标题右侧下拉箭头不可见、新闻标签没有底色;
- 设置页滑块仍是 Fluent 蓝(不是主题绿);
- 库页版本行图标显示成字面文字 `Star Trash Gear`。

**根因(三个叠加缺陷)**:

1. **没人挂 Application 级资源**:A2 的 `Ui.ApplyTheme(dark)`(= `EnsureMounted()` 挂 `Themes/Controls.axaml` + 换 `Palette.*`)是代码侧取色的唯一真源,但全app只有 `SettingsPage` 切主题时才调它 → 启动时 `Application.Resources` 是空的。而 `Ui.Dyn`/`Res.Bind`/`Ui.Theme` 都锚定 `Application.Current`,于是全部落空(页面里 XAML 写的 `{DynamicResource B.*}` 走的是窗口级合并,所以「大部分地方看着正常」)。
2. **D-6 的坑复发**:`EnsureMounted`/`ApplyTheme` 用的是 Avalonia 11.3 的 `ResourceInclude(Uri)` 构造(= baseUri 而非 Source),一调用就抛 `ResourceInclude.Source must be set`。因为从没人调用过,这个缺陷一直潜伏,直到本轮首次调用才炸出来。
3. **`Controls.axaml` 自身加载不了**:ComboBox 主题里有跨两层模板的选择器 `^:pointerover /template/ ToggleButton#PART_Toggle /template/ Border#Ov` → `ControlTemplate styles cannot contain multiple template selectors`。Avalonia 选择器一次只能跨一层 `/template/`,且 `ControlTemplate` 既没有 `Styles` 属性也不接受多个内容子元素。

**落地**:

- `MainWindow.SetDark` 现在调 `UiClass.ApplyTheme(dark)`(App 级)后仍保留窗口级合并(向后兼容),两处同步换板。
- `Ui.ApplyTheme`/`EnsureMounted` 改为**幂等 + 加锁**(`ThemeGate`):挂载的是全局字典,并行测试/多窗口构造会并发进来;已是目标色板时直接返回,不再重挂(避免全量资源失效与字典撕裂)。
- `Controls.axaml` ComboBox:内层 `Border#Bd` 改为绑定 `ToggleButton` 自身 `Background`/`BorderBrush`,悬停/展开态改为只跨一层的 `^:pointerover|:dropdownopen /template/ ToggleButton#PART_Toggle`。
- 滑块:Fluent 未自绘,改为在调色板里覆盖 Fluent 的 `SliderTrackFill` / `SliderTrackValueFill*` / `SliderThumbBackground*` 键(明暗两套),不动模板 → 不碰拖拽行为。
- `Ui.IconBtn` 同时接受 `IconLib` 图标名(渲染矢量 Path,描边跟随按钮前景色)与字体字形字符(`"↑"`/`"✕"`/`"\uE712"`),修掉「传图标名却渲染成文字」的整类问题。
- 启动页:`launchBtn` 前景显式设 `B.OnAccentStrong`(按钮主题前景会盖掉英雄区白字,不设就是深字压绿底);背景层 `Grid.SetRowSpan(_bgImage/_bgShade, 2)` 铺满整页(原先只铺英雄区那一行,新闻行落在页面底色上却是白字 → 白纸白字)。

**测试基建(顺带根治既有的顺序依赖)**:测试体原先直接在线程池线程上碰 Avalonia,而 `AvaloniaObject` 构造有线程亲和、`TaskStore`/`InProcessApi` 按 `Dispatcher.UIThread.CheckAccess()` 决定同步执行或 Post → xUnit 换线程就跑出「Call from invalid thread」/「事件还没跑断言拿到 null」两类随机失败(被本轮改动放大)。现改为 `TestApp.Run/RunAsync`:经 `HeadlessUnitTestSession.StartNew(typeof(App))` 把测试体派发到会话专属 UI 线程,31 个测试方法改造完毕;`AssemblyInfo.cs` 关闭并行(全局态共享)。**连续 3 次 `dotnet test` 均 113 通过 / 1 跳过 / 0 失败**。

### D-13 · 两处「静默失效」的调用约定缺陷(2026-11-11,主 agent)

**A. `ToDict` 不递归 → 所有设置的保存都是空操作**

页面普遍用匿名对象传参:`Api.CallAsync("save_settings", new { data = new { ui_dark = true } })`。原 `ToDict` 只做一层属性反射,嵌套的匿名对象仍是普通对象,于是 `CallCore` 里 `args.Get("data") is PyDict` 判定失败 → 设置**既没进配置也没落盘**(重启即丢)。另外 `save_settings` 分支只 `CONFIG.Set` 不 `Save()`,Windows 版是 `CONFIG.Update` + `CONFIG.Save`。

修:`ToDict` 新增递归 `Deep()`,把嵌套匿名对象 / `IDictionary<string,*>` / `IEnumerable` 一律落成 `PyDict` / `List<object>`;`save_settings`/`update_settings` 合并后显式 `Config.CONFIG.Save()`。

**B. `CallAsync/TryCallAsync` 不做结构转换 → 按 POCO 取结果的地方永远拿默认值**

`CallCore` 统一返回 `PyDict`,而页面有的地方按 `List<object>` 取(能对上)、有的按 POCO 取(`CleanerPreviewStub`/`SmartRecStub`/`Dictionary<string,string>` 的语言表)→ `result is T` 不成立 → 一律回默认值,TryCall 甚至静默返回 fallback。

修:新增 `Coerce(Type, object)`,`is T` 未命中时把 `PyDict` 序列化成 JSON 再按 `PropertyNameCaseInsensitive` 反序列化到目标类型(`Plain()` 负责 PyDict → 纯字典/数组)。`is T` 命中的老路径不受影响。

**同批修正的同类问题**:`Ui.IconBtn` 与 `Ui.Empty` 收图标名却按字体字形渲染 → 传 `"Star"`/`"User"` 会把名字原样画成文字。新增 `Ui.Icon(nameOrGlyph)`:命中 `IconLib` 键走矢量 Path,否则回落字体字形;`IconBtn`/`Empty` 都改用它。

### D-14 · 反馈链路必须「真发得出去、且不被服务器拒」(2026-11-11,主 agent;用户点名要求)

**背景**:设置页「反馈与关于」的提交卡原先用 `TryCallAsync("feedback_submit", new { text })`。这条路有两个致命问题:① `Feedback.Submit` 在**未同意上传诊断数据时会直接抛错**(同意门),而 UI 从没问过同意 → 点了发送根本没发出去;② `TryCallAsync` 吞异常,UI 把任何失败都显示成「反馈通道后端 M3 接入」→ **403/400 被伪装成「后端没做」,无从排查**。

**对真实服务器的探测结论**(`http://114.66.28.184:53611`,只做无副作用探测,未写入任何数据):

| 请求 | 响应 |
|---|---|
| `GET /health` | 200 `{"ok":true,"service":"pymcl-ingest","role":"ingest"}` |
| `POST /api/v1/feedback` **不带** `X-PyMCL-Client` | **403** `{"ok":false,"error":"缺少客户端标识"}` |
| `POST /api/v1/feedback` 带 `X-PyMCL-Client: PyMCL/1.1.0` + 同 UA、空载荷 | **400** `{"ok":false,"error":"请填写标题或内容"}`(过了标识门,载荷校验被拒) |

即:服务端先卡 `X-PyMCL-Client`(与 Android 端共用;`X-TipCL-Client` 会被 403),再过载荷校验。客户端 `Feedback._headers()` 与 `AuthHttp.Send(..., userAgent: "PyMCL/" + APP_VERSION)` 已经正确,`APP_VERSION=1.1.0` 与桌面端一致。

**落地**:
1. 反馈卡改为:先过同意门(`feedback_has_consent` → 未同意则 `Dlg.Confirm` 说明上送内容 → `feedback_consent`)→ 再发;
2. 发送用 `CallAsync`(会抛)并把**服务器原话**显示在卡片与 Toast 上(403/400 可见),不再假报「后端没做」;
3. 补 `category`(问题/建议/其他 → bug/feature/other,服务端只认 bug/feature/crash/other,桌面端特有分类由 Core 归并为 other)与 `include_sysinfo`(sysinfo 按服务端约定转「key: value」多行文本);
4. 新增 `feedback_submit_crash` 契约(崩溃报告走同一通道,category 固定 crash)。

**验证**:`tests/TipCL.Tests/App/FeedbackTests.cs` 用本机 TCP sink(免 Windows HttpListener URL ACL)顶替 ingest,**复刻服务器那两条规则**,断言:路径 `/api/v1/feedback`、`X-PyMCL-Client == User-Agent == PyMCL/1.1.0`、`Content-Type: application/json`、必需字段齐全、category 归并、sysinfo 多行「key: value」、整链路 200 + id;并锁住「未同意不发送」与「403 原样抛出」。

### D-15 · API 边界数值归一 + 反馈分类键(2026-11-11,主 agent)

- **数值**:`InProcessApi.ToDict/Deep` 把参数里的 `int/short/byte/sbyte/ushort/uint` 一律转 `long`,`float` 转 `double`。Core 按 Python 语义移植,只认 `long` / `double`(如 `Servers.IndexArg` 见到 `int` 直接抛 TypeError);页面用匿名对象传 `int` 是常态,统一在 API 边界归一,不在各 Core 函数里各自兼容。
- **反馈分类**:服务端只认 `bug/feature/crash/other`,桌面端分类键是 `FeedbackDefaults.CATEGORIES`(含 `suggest`、`download`、`ui` 等)。设置页反馈卡把标签映射到桌面键(问题反馈 → `bug`、功能建议 → `suggest`、其他 → `other`);`Feedback.Submit` 上送前再转服务端键:`suggest → feature`,其余桌面特有分类 → `other`;调用方直接传 `feature` 也兼容(先归到 `suggest`)。

### D-16 · 测试基建三条硬约束(2026-11-11,主 agent)

1. **测试体必须真的跑完**:`TestApp.Run/RunAsync` 阻塞等待 `HeadlessUnitTestSession.Dispatch` 返回的 Task。`Dispatch` 只是把工作排进会话队列,不等它就是「测试体还没执行就判通过」——`TestApp` 自 M4-C 引入起即如此,真正执行后立刻暴露 4 个失败(见 PROGRESS M4-G)。
2. **测试会话用真 Skia**:`TestApp` 自带 `BuildAvaloniaApp()`(`UseSkia()` + `UseHeadlessDrawing = false`,与 `SmokeRunner` 一致),`HeadlessUnitTestSession.StartNew(typeof(TestApp))` 按名字反射调用它。默认的无头绘图是桩:`Bitmap.Save` 写出 0 字节、任何 PNG 都解码成 1×1,凡是读写位图的断言都无从成立。
3. **测试数据根隔离**:`TestIsolation` 模块初始化器在任何用例读 `Utils.ROOT` / `Config.CONFIG` 之前,把根目录切到本进程自建的临时目录(`TIPCL_HOME` + `Utils.SetRoot`),进程退出时删除。不隔离时 ROOT 就是与 Windows 版共用的真实 `%LOCALAPPDATA%\TipCL`。
- Windows 开发机上仓库目录带低完整性标签,`testhost.exe` 会以低完整性启动而写不了 `%TEMP%`:用 `dotnet test ... -- RunConfiguration.DotNetHostPath=<dotnet.exe>` 跑(见 PROGRESS M4-G 环境注意)。

### D-17 · 明暗以配置 `ui_dark` 为唯一真源(2026-11-11,主 agent)

- 外壳构造与设置页加载都从配置读 `ui_dark`;改明暗的入口必须同时写回配置,否则下一次加载就会把界面改回去。标题栏月牙钮照 Windows(`SetDark` → `PushDarkAsync` → `save_settings`)异步写回,失败弹 Toast;设置页开关走自己的自动保存。
- 冒烟的明暗只由 `SMOKE_DARK` 决定:构造窗口前把 `ui_dark` 写进**内存**配置(不落盘,不污染 `TIPCL_HOME` 夹具),而不是构造后只调 `SetDark`。

### D-18 · 下载页六分段与 CatalogPage 移植口径(2026-11-12,移植代理)

- **Core 补搬**:`Modpack.cs` / `ModUpdate.cs` 从 Windows 版原样搬(纯 C#,无 WPF/Win32 依赖),文件头注明来源;`CatalogFiles._hit_row` 增补 `icon_url` / `website_url` 两个键——Windows 侧这两项由 `BackendApi._content_row` 在 API 层补齐,Linux 侧在行构造处一次带出,少一层重复映射。
- **收藏键与落盘**:照 Windows 用 `source|slug(id)|name` 拼键(大小写不敏感),存进 `config.json` 的 `catalog_favorites`,与 Windows 版共用同一配置键;`toggle_favorite` 返回合并后的完整列表(页面据此刷星)。
- **安装类一律「后台任务 + 立刻返回 task_id」**:`install_mod / install_shader / install_resourcepack / install_datapack / install_world / install_modpack` 走 `StartDetached`(登记 TaskStore、事件流回灌进度),页面拿到 id 后跳「任务」页——与 Windows `BackendApi.StartTask` 语义一致,也与 Linux 侧既有的 `terracotta_prepare` / `launch_game` 一致。
- **项目介绍页地址按真实类别拼**:Windows `_content_row` 一律按 `kind="mod"` 拼 `modrinth.com/mod/<slug>`,对资源包 / 光影 / 数据包是错地址;Linux 侧按真实 kind 拼(`modpack` / `resourcepack` / `shader` / `datapack` / `world`),CurseForge 侧优先用 `website_url`,否则按 `mc-mods|modpacks|worlds` 段拼。只影响点击行打开的网页,不影响任何布局。
- **批量导出的返回结构**:**这是一个 Windows 侧的静默缺陷**——`ContentExport.ExportMany` 返回 `{dir, exported[], failed[{name,error}]}`,而 Windows 页面的 `ExportResult` POCO 把 `failed` 当 `List<string>` 取,反序列化失败 → 整块判空 → 「全部导出」点了没有任何反馈。Linux 侧按 `PyDict` 直读实际结构并把失败项逐条列出来,不再造一个对不上的 POCO。
- **启停模组后重新列一遍**:禁用会把文件改名为 `*.disabled`(Core 语义),行里显示的文件名随之变化;Windows 不刷新,连续点两次会拿着旧文件名报「模组文件不存在」。Linux 侧启停成功后重载已装列表。属修正,不属视觉偏离。
- **降级项(明确不呈现)**:(1)Windows 的 `SPanel / VirtualList / SmoothScroll / Ui.Skeleton / Dlg.Busy / FileDrop` 在 Linux 侧无对应件——用 `StackPanel + ScrollViewer + 圆角占位块` 等价实现,拖放安装(EnableDrop)不呈现;(2)「游戏版本」筛选在 Windows 是可编辑下拉,Avalonia 侧保持不可编辑(候选表固定,行为等价);(3)取版本文件时的忙碌遮罩(`Dlg.Busy`)不做,进度由任务页呈现。
- **冒烟**:新增 `SMOKE_SEG=1..6`(下载页分段选择),配套新增 `DownloadPage.SelectSegment(int)` 与 `MainWindow.CurrentPage` 两个公开入口——无头冒烟要能停在任意分段才做得了视觉回归。

### D-19 · 版本管理移植口径与「不移植」裁决(2026-11-12,移植代理)

- **NavDefs 对齐**:Windows `MainWindow.NavDefs` 有 10 个键,其中只有 5 个是顶部页签;`instance`(标题「版本管理」)不在页签里,由启动页版本浮层的「管理」内跳。Linux 侧 `GetPage("instance")` 补上同一语义;`VersionManagePage` 落在 `Pages/Version/`(Windows 平铺在 `Pages/` 下,Linux 按功能分子目录,PARITY 已标注改名)。
- **PreferInstance 语义**:Windows 直接 `Win.GetPage("launch") as LaunchPage` 调 `PreferInstance`;Linux 侧页面是懒建的,改为 `LaunchPage.Prefer(inst, ver)` 静态待办 + `MainWindow.PreferLaunch` 负责「先 Navigate、页面填充数据时消费」,避免页面还没建就问它要状态。
- **`create_desktop_shortcut` 明确不移植**:Windows 用 WScript.Shell 建 .lnk,指向启动器并带上实例/版本参数;Linux 侧没有任何 CLI 启动入口(`Program.cs` 只认 `--smoke`),写出来的 `.desktop` 只会是点了没反应的死按钮。菜单里**不呈现**这一项,PARITY 记为「不移植」并写明理由;等 M3 真机阶段补 `--launch <实例> <版本>` 之后再评估。
- **`export_launch_script` 换脚本方言**:同一调用链(`build_launch_command` 抽出的 `BuildLaunchCmd`),Windows 由 `VersionOps.ExportLaunchBat` 产 `.bat`,Linux 侧改写 `#!/bin/sh` + `cd` + `exec` 并 `chmod +x`。属平台适配,不是行为偏离——导出脚本是排障工具,不参与启动。
- **按 Core 的真实返回结构取值,不造假列**:Windows 的 `SaveRow` POCO 期望 `Size/LastPlayed/Mode`、`BackupRow` 期望 `Size/Date`,而 Core 实际返回 `{name,path,icon,bytes,mtime}` —— Windows 侧那几列一直是空的。Linux 侧直接读 PyDict 的实际键(字节数格式化 + mtime 本地时间),不假装有「上次游玩 / 模式」。同类问题还有 `ExportResult`(见 D-18)。
- **隔离默认值**:`Config` 的默认配置里 `default_isolation = "all"`(新版本默认隔离),测试断言按这个真实默认写,不硬编码 "none"。
- **降级项(明确不呈现)**:Windows 的 `SPanel / SmoothScroll / Dlg.Busy / wpf-ui.json(UiPrefs) / PluginActionBar` 在 Linux 侧无对应件——滚动用 `ScrollViewer`+`MaxHeight`,忙碌遮罩不做(进度由任务页呈现),折叠态与版本收藏先进程内静态表,插件动作栏等 P6 插件宿主落地后再接;拖放导入整合包(FileDrop)不呈现。

> ⚠️ **2026-11-13 更正(见 D-45)**:这条里的「折叠态与版本收藏先进程内静态表」已不再成立 —— UiPrefs 已按 Windows 语义补齐并落 `config.json` 的 `ui_prefs` 键(`lib:`/`vm:` 折叠态、`vm_favorites` 版本收藏、`catalog_instance` 下载页当前实例)。其余(SPanel / SmoothScroll / Dlg.Busy / PluginActionBar 不移植、拖放导入不呈现)仍按原判定。

### D-20 · Java 子页按 Windows JavaPage 对齐 + `Coerce` 的 POCO 陷阱(2026-11-12,移植代理)

- **宿主方式**:Windows 的 `JavaPage` 是独立 PageBase,由设置页内层导航第 3 项挂进内容区;Linux 侧沿用既有做法,把它实现为 `SettingsSubView` 的子类 `JavaView`(标题/副标题由基类给出),页面结构与 Windows 一致。
- **子视图标题只能有一个**:`SettingsSubView` 基类构造时就插了「标题 + 副标题」,子类若再 `UiClass.Section(同标题)` 会出现两个重复标题(本轮冒烟里可见)。修法:基类把标题行 `Grid`(两列 `*,Auto`)暴露成 `Header`,子类只往右列补自己的操作区。
- **`CallAsync<List<PyDict>>` 是陷阱,不要用**:`Coerce` 走的是「PyDict → 纯字典 → JSON → 目标类型」,`PyDict` 本身不可 JSON 反序列化,于是**整块回默认值/抛 InvalidCastException**。取对象列表一律 `List<object?>` + `OfType<PyDict>()`(或 `Py.D` 逐项转);`TryCallAsync<List<PyDict>>` 更隐蔽——它静默回 null,页面表现为「什么都找不到」(本轮 `java_combo_options` 会让「选择 Java」直接说「没找到 Java」)。已在本轮全部改正并加测试。
- **`export_launch_script` 之外的平台差异**:Java 运行时下载(`download_java` / `install_java`)是纯下载链路,Linux 与 Windows 共用 Core 实现,无平台分支;「打开所在目录」在 Linux 交给 `Crash.OpenPath`(内部 xdg-open)。
- **冒烟**:新增 `SMOKE_SETTINGS_TAB=0..6`(设置页内层导航项选择),配套 `SettingsPage.SelectTab(int)`;与下载页的 `SMOKE_SEG` 一起构成「页面 + 内部视图」两级冒烟能力。

### D-21 · P4 反馈/向导/崩溃界面的接线与降级(2026-11-12,移植代理)

- **同意门以 config 文件为判据**:Linux 侧照 Windows 语义实现「`config.json` 里没有 `feedback_consent` 键才问一次」(文件优先于内存里的后端值),而不是简单看配置有没有值——Core 默认里该键就是 `null`,只看值会每次启动都问。用例表搬成 `FeedbackConsentTests`。
- **崩溃事件接线**:Core 的启动链在崩溃时抛 `GameCrashError`(报告字典随异常回传),Linux 侧没有 Windows 的 `crash` 事件总线,遂在 `InProcessApi.StartDetached` 捕获该异常时**缓存报告(按 task_id)+ 补发一个 `crash` 事件**,`MainWindow` 订阅后弹 `CrashUi`。这样崩溃界面与 Windows 一样「自动弹」,而不是只在任务卡上留一行错误。
- **`apply_crash_action` 的平台化**:Windows 的 `repair_version` / `need_java` 两个分支会直接起后台任务;Linux 侧改为返回 `ok=true` + 一句指向「版本管理 → 修复」/「设置 → Java」的指引(不在崩溃界面里偷偷起长任务),`disable_mods` / `bump_memory` / `open_mods_folder` / `open_crash_file` / `reset_jvm_args` / `open_gpu_hint` 行为与 Windows 一致。
- **暂不呈现**:崩溃界面的「交给 AI 修复」(依赖 AiFixWindow,属 P5 AI 子系统)、首启向导里的「拖放安装」亮点文案改写为 Linux 已有的能力(版本管理/轮播壁纸/AI 药丸钮),不写做不到的功能。
- **`Dlg.OpenPanel`**:Windows 的 `Dlg.Panel` 是非模态浮层(带 `layer.Close()`),Linux 侧新增 `OpenPanel` 返回句柄(`Close()` + `Closed` Task),向导据此在「开始使用 / 跳过 / 直接关窗 = 跳过」三种结束方式下都能正确收尾。
- **启动提示**:首启向导与同意门在 `App.OnFrameworkInitializationCompleted` 里异步触发(不到阻塞首屏),`--smoke` 下跳过——无头截图不该被模态窗口挡住。

### D-22 · AI 子系统移植口径(M4-H P5,2026-11-12,移植代理)

- **Markdown 渲染换宿主**:Windows 的 `MdView` 是 WPF `RichTextBox` + `FlowDocument`(段落/列表/表格都是文档对象);Avalonia 没有对应物 → 改为「解析成块 → 逐个渲染成控件」:段落用 `TextBlock.Inlines`(Avalonia 11 支持 `Run/Bold/Italic/Span/LineBreak/InlineUIContainer`),列表按 `ItemDepth` 缩进、引用用左边框容器、表格用 `Grid`。**只换渲染宿主,不改 Markdown 语义**——`MdParser` 原样搬运,行为由 10 个 xunit 用例锁定。
- **行内元素的两处差距**:①`Span` 在 Avalonia 里不是 `Control`,没有 `Cursor`/`ToolTip`/`Click` → 链接目前只有主题色 + 下划线,URL 不弹提示、不可点(AI 页把整条回复的纯文本复制留给气泡的复制钮;**2026-11-13 更正:R17 已用 `InlineUIContainer` 把链接做成可点,见 D-49**);②`Run` 没有 Background → 行内码没有底色,用等宽 + `B.AccentText` 近似。两条都记在 PROGRESS 遗留里,不假装做过。
- **`InternalsVisibleTo`**:给 `TipCL.App` 加 `<InternalsVisibleTo Include="TipCL.Tests" />`(Core 侧早已有同样一条)。AI 子系统整族都是 `internal`(与 Windows 一致),不开这条就没法给解析链/气泡写测试。只放宽可见性:不加依赖、不改行为、不改打包产物。
- **思考段**:Core 的流式把推理内容包成 `<think>…</think>`(`AssembleStreamWrapsReasoningInThinkTags` 已锁),页面按这两个标签切分增量:标签内进「思考」折叠块,标签外进正文 Markdown。
- **端点键名以 Core 为准**:`Client.ResolveEndpoint` 返回 `mode`(builtin|custom)/`model`/`url`/`headers`,没有 `label`/`configured`;页面按 `mode` 显示「内置网关 / 自定义端点」,并用「能否解析出端点」判断是否已配置(解析抛 `AIClientError` → 显示引导而不是点了没反应)。这类「按想象中的键读后端」是本轮第二次踩(前一次是 `List<PyDict>`),统一按 Core 真实输出取键。
- **本轮不做的**:工具调用 / 权限确认 / 计划卡 / 步骤组 / 自检 / 附件与图片输入 —— 见 PROGRESS M4-H P5 的遗留清单;宁可留着占位说明,不做假按钮。

### D-23 · Linux 移植与 Windows 参考版的四处有意偏离(P3.5,2026-11-12,移植代理)

- **Shortcut 只保留 Linux/macOS 分支**:Windows 参考版 `_create_windows` 用 PowerShell + WScript.Shell 写 `.lnk`(而且生成的参数无人消费,见 PARITY §6「参考实现缺陷」)。Linux 版把这条「本机平台不适用」的分支换成抛 `ShortcutError("当前平台不支持创建桌面快捷方式")`,不搬 PowerShell 脚本。
- **`TIPCL_SHORTCUT_POSIX=1`**:Windows 开发机上跑本工程的无头测试时,.desktop 分支永远走不到(而 .desktop 才是交付物),该环境变量把 Shortcut 的「Windows 路径判定」关掉,让测试能断言 .desktop 的键值与可执行位。只影响 `Shortcut` 内部的路径/后缀判定,不影响产品行为(Linux 上本来就走这条)。
- **`.desktop` 的 Exec/Path/Icon 一律做 Unix 路径规整**:参考版自带的 `_create_linux` 直接把 `ProcessPath` 与工作目录写进去,本机是 Windows 路径时(交叉验证/测试)写出的就是反斜杠,Linux 上不可执行。Linux 版把这三处 `\` → `/`(参数不动,`-i foo` 里的分隔符不是路径)。
- **图标改为程序化生成的 PNG**:参考版给的是 `icon.ico` / exe 自身(Windows 认 exe 内嵌图标),Linux 桌面环境不认。Linux 侧 `ShortcutIcon` 用 `System.IO.Compression.ZLibStream` 直接生成 128×128 PNG 落在 `$TIPCL_HOME/tipcl.png`,不引入图片资源也不加依赖;生成失败则省略 `Icon=` 键,不写指向不存在文件的图标。
### D-24 · AI 工具链的移植口径(P5,2026-11-12,移植代理)

- **Agent 在进程内重实现,不搬 Python 侧那套依赖**:参考版 `Core/Launcher/Ai`(~8000 行)的 Agent 依赖 Mcp / Checkpoint / Compact / Store / Trace / Scheduler / Rewind / Artifacts 等 20 余个模块,而这些能力在 Linux 侧(无 Python 桥、无 MCP 客户端)没有等价物。Linux 版按**同一批工具名 + 同一批事件名**(`delta/think/tool/tool_done/status/error/done`)实现最小可用的会话循环:流式 → 有 `tool_calls` 就逐个执行 → 把 `assistant(tool_calls)` 与 `tool(结果)` 追加进对话 → 再发起下一轮。轮数上限 12,超了就让模型不带工具收尾。
- **工具集只写 Linux 真正有的**:`tune_jvm / backup_save / dispatch_subagent / read_artifact / MCP 工具` 不写进 schema —— 与 P7「逐项判定」同一口径:宁可工具少,不做点了报未知工具的死入口。
- **权限键与 Windows 共用**:`config.json` 的 `ai_permission_mode`(default/acceptEdits/plan/yolo/custom)与 `ai_permission_rules`,值也一致,便于两边共用/迁移配置。裁决顺序:自定义规则 → 只读直接允许 → 档位(plan 拒写 / yolo 全允许 / acceptEdits 只在删除类问);删除类工具不给「本对话都允许」。规则匹配只按工具名(参考版还有 `content` 参数限定,Linux 侧记在规则里但暂不参与判定,已在面板文案里避免暗示支持)。
- **确认 / 选择题改成「停靠区」而不是浮层**:Windows 用 `Dlg.Layer` 在窗口上叠浮层;Avalonia 侧没有等价的模态浮层,改成**贴在输入区上方的非模态停靠区**(输入区禁用),用户在卡上决定后工具才继续执行 —— 交互结果与参考版一致,视觉位置不同。`AiFixView` 同理由参考版的独立 Window 改为 `Dlg.OpenPanel` 非模态面板。
- **图片输入的可用路径**:Avalonia 11.3 的 `IClipboard` 只有文本/文件两组格式(没有位图 API),所以只支持「剪贴板里是图片文件」与「拖入/选择文件」;复制一张截图再粘贴这种场景**暂不可用**,不写提示假装支持。
- **`Conflict.cs` 原样搬运 + 调用点改名**:参考版里它调 `Agent.DGet`(Agent 的静态工具函数),Linux 侧 Agent 是会话语义,故把该纯函数落到 `Tools.DGet`,搬来的文件只改 3 处调用点,其余不动。
- **自检换形态**:参考版 `AiSelfTest` 是 WPF 界面自检(要开窗、点按钮、截图);Linux 侧改成不依赖界面也不联网的功能自检,由 xunit 与 `AiSelfTest.VerifyAsync` 覆盖,`--ai-selftest` 的 CLI 入口留待后续。
- **不做的**:会话记忆面板、上下文占用环、`/斜杠命令`补全、附件缩略图预览、子代理(dispatch_subagent)与 MCP 插件工具 —— 见 PROGRESS P5 遗留,不造假按钮。
### D-25 · 插件宿主全链的移植边界:文件级真做,运行时不假装(P6,2026-11-12,移植代理)

- **两条运行路径都要宿主**:参考版的插件体系里,Node 插件是「内核拉起 Node 子进程 + stdio 上的 JSON-RPC + 本地服务 + WPF WebView2 承载网页界面」,.NET 插件是「把插件程序集 `Assembly.LoadFrom` 进启动器进程,直接调它的 WPF 界面工厂」。两者在 Linux 侧都没有宿主,且都不允许用第三方包补(不引 CEF/WebKitGTK/Node 宿主,与 P7 判 `WebViewHost` 同一条红线)。
- **判定口径(逐项表见 `docs/PARITY.md` §7)**:凡是**文件级**能力(市场索引与镜像、安装/更新/卸载、清单与 engines/依赖校验、启停落盘、日志、权限展示、开发链接、数据目录)一律**真做**;凡是需要在进程里跑插件代码或渲染插件网页的能力一律**不移植并写清理由**,不做「看起来像」的空壳。
- **`DotNetPluginContext` 判不移植的依据(更正一条交接假设)**:SDK 契约 `TipCL.Plugins.*` 定义在 **net48 的 `TipCL` 程序集**里(`TipCL.csproj`: `TargetFramework=net48` / `AssemblyName=TipCL`),界面工厂签名是 `System.Windows.FrameworkElement`(`Sdk/PluginSdk.cs`:4/481)。Linux 上既引用不到这套类型,也不可能加载按它编译的插件二进制(程序集标识 + WPF 依赖都不满足);要「真做」只能另立一套与参考契约**不兼容**的新 SDK,而那样没有任何现成插件可用 —— 那属于新造生态,不是移植。
- **安装器去掉两步**:`PluginInstaller` 对齐 `PluginMarket.InstallFromMarket/InstallPackage/SwapAndLoad`,但不做 `npm install`(无 Node/npm)与宿主加载/重启。装完之后插件状态是「已安装、已启用、不会被执行」,页面用固定说明 + 启用时的 Toast 如实告知。
- **修掉参考版遗留的一处「假成功」**:`PluginHost.Start` 原先对 .NET 插件只做一次 `Assembly.LoadFrom` 校验就把状态标成 `running`,而插件的 `Apply(ctx)` 从未被调用。现在 Node/.NET 都返回 `ok=false` + 具体原因;`SetEnabled` 只改落盘状态并回传 `runnable=false` + `reason`(文件级管理是真的,运行不是)。`NoRuntimeReason()` 是这条口径的唯一出处(页面与测试都读它)。
- **壳侧等价物**:`PluginUi`(进程内快照 + 变更通知)替代参考版从 RPC 拉的 `plugins_ui/plugins_list`;`plugin:<plugin>:<id>` 页面 + `group:"top"` 动态顶部页签(P8)照搬参考版结构;`PluginHostPage` 在插件被禁用/卸载后标成「不可用」(与参考版 `MarkGone` 同语义:当前页保留提示、非当前页从缓存删掉)。

### D-26 · CLI 的实例存在性前置校验(P0,2026-11-12,移植代理)

- **问题**:桌面快捷方式写的是 `-i <实例> launch <版本>`,而 `-i <不存在的实例>` 既不报错也不拒绝 —— `InstancesApi.EnsureInstance` 的语义是「目录不存在就 `Create()`」,单根模式下 `Instances.ResolveName` 还会把未知名字吞成根实例,于是游戏会在**另一个实例的游戏目录**里启动(存档/模组全不对)。主 agent 复核里看到的 exit=3 其实来自「没有离线账号」。
- **修法**:新增 `InstancesApi.FindInstance`(只查不改、不吞名字、绝不创建),**只在 CLI 入口**(`Session/CommandLine.cs`)做前置校验:不存在时打印「没有这个实例:<名字>」并以 `CliExit.Usage`(4)退出。`--print-command` 同样先校验(打印出来的命令必须真能跑)。UI 路径上的 `EnsureInstance`「不存在就创建」语义**保持不动**,安装/导入流程依赖它。
- **测试口径**:直接断言「未知实例 → exit=4 且输出含该中文原因,且没有凭空创建实例目录」,不再用「没有离线账号」这类别的失败间接换一个非零码。`-i` 缺值那条路也显式断言 exit=4。

### D-27 · 统一拖放入口(P7,2026-11-12,移植代理)

- **做成统一入口**:`Common/FileDrop.cs` + `Common/FileKinds.cs`,形状对齐参考版 `Services/FileDrop.cs` / `FileKinds.cs`(kind 常量、中文标签与动作说明、`Verdict(路径/名字/候选/是否确定/说明)`、`DropContext{Instance,Version,PreferKind}`)。接入点:主窗口兜底、目录页(带实例上下文)、插件页(偏好 `plugin`)、实例库与版本管理页;`Attach` 幂等(页面可在 `OnActivate` 里挂)。
- **落到真实链路**:插件包 → `PluginRuntime.InstallLocal`;整合包 → 确认后 `install_modpack`(装成新版本);模组/资源包/光影/数据包/存档 → 同名 `install_*` 任务(装完跳「下载任务」);皮肤 → `set_account_skin`(只对离线账号)。
- **不列入壁纸**:参考版把图片/视频识别成 `wallpaper` 并写 `ui_background`;Linux 启动页用的是「实例截图 / 内置 hero」背景,这个配置键没有消费方(§5 已判 Wallpaper 的 mp4/轮播不做)。写一个没人读的入口等于假按钮,故 `wallpaper` 不进 `AllKinds`,拖图片时按「可能是皮肤」处理并给候选让用户选。
- **不做嵌套包递归探测**:参考版会逐层解包找清单(`MaxNest=3`/`ScanLimit=4000`);Linux 侧只读包内成员名与三个关键清单标记(mrpack / CurseForge / tipcl-plugin.json),认不准就问一次,不静默猜。
### D-28 · AI 服务层的移植口径(M4-H R1,2026-11-12,移植代理)

- **服务层按参考版的形状真做**:`Checkpoint`(内容寻址快照 + journal + 回滚)、`Rewind`(回退上一轮)、`Store`(`ai_chats.json` + `cache/ai_sessions/*.jsonl`)、`Compact` + 五个配置/结果类型、`Tokens/TokenState/Usage`、`Artifacts`、`AiFs`、`Trace`、`StopReason` 全部照参考版语义落地,常量(512MB/1GB/20000 文件、200 条消息、40 个对话、14 天/30 天保留、8000 字落盘阈值)与落盘结构逐项对齐 —— 这样两边的数据目录可以互相搬,排查问题的口径也一致。
- **MCP 客户端自己实现**:`McpClient` 用 `Process` + stdin/stdout 上的 JSON-RPC 2.0(一行一条、Windows 上 \r\n)、握手 `initialize` → `notifications/initialized`、工具面 `tools/list` / `tools/call`,连接 10s / 调用 60s,超时就杀子进程并抛 `McpError`。**不引第三方 MCP 包**(依赖白名单外);配置键沿用 `ai_mcp_servers`(与参考版同一处、同一形状,参考版也没有 UI,是手改 config 的键)。
- **`McpServer`(把启动器工具开放给外部 agent)不移植**:它把自己的工具面接到 `BackendApi`(Linux 无 RPC 桥,D-2 已判不移植);更要紧的是 Linux 的写工具在执行前要过界面的确认回调,外部 MCP 客户端没有用户点确认,只会得到一串 `permission_denied` —— 与其开一个只能读不能改的半残接口,不如如实不做。
- **子代理只读**:`dispatch_subagent` 派生一个独立会话跑调研,子执行器固定 `plan` 档(只能查、不能改玩家目录)、最多 4 轮、**不许再派子代理**(sub-runner 的 `Subagent` 回调留空),结论以 `{ok,answer,stop_reason}` 回给主对话(照参考版 `RunSubagent` 的返回形状)。
- **写操作前建检查点**:`AiAgent` 在跑写工具前用 `Tools.AffectedPaths(name,args,instance)` 算出可能被改的路径(改配置→config 下那个文件;启停模组→`x.jar` 与 `x.jar.disabled` 两个名字;装模组/光影/资源包/数据包/地图→对应目录;删实例/装整合包→实例根;装游戏→`versions`;下 Java→`java_dir`),再 `Checkpoint.Snapshot`;快照失败不阻断操作,但会在步骤行如实写「这一步的改动无法回退:…」。
- **等价实现不再另建同名类**:`Prompt` → `AiData.SYSTEM_PROMPT`(P5 已逐字搬);`Diagnose` → `Crash.AnalyzeInstance` + `ToolRunner.Diagnose`;`Permission` → `ToolRunner.Decide` + 五档 + `ai_permission_rules`;`ModConfig` → `ToolRunner` 的 `list/read/write_mod_config`;`AiRule` 不单独建类型(Linux 的规则就存在 config.json 的数组里,用同一批键,面板直接读写 PyDict)。`Hooks/AgentPresets/ChatEventLog` 不移植(无插件宿主;会话事件流已由 `Store.LogEvent` 覆盖),`Preview`(确认卡 diff 预览)与 `ExtraTools` 的通用 fs 工具面记在 PROGRESS 遗留(不放开任意路径读写)。

### D-29 · AI 界面残留:斜杠命令 / 记忆面板 / 占用环 / 对话持久化(M4-H R2,2026-11-12,移植代理)

- **斜杠命令**:`AiChatOps` 照参考版原样搬(名字、别名、提示词、匹配规则),界面侧不做浮层,改成输入区上方的**候选条**(与确认卡/选择题卡同一套「停靠区」思路,见 D-24):上下键移动、Tab 或点击选中、Esc 收起、Enter 直接执行;本地命令只有三种(`new_chat / clear / rewind`),其余把提示词灌进输入框发出去。
- **对话持久化**:AI 页第一次用到对话时才读 `Store`(页面打开本身不落盘),每轮结束 `UpsertMessages` 写回,回到页面时读回并重画气泡 —— 这样 `/撤回`、`/新对话`、`/清空` 才有真实语义。标题仍按参考版规则取第一句用户消息前 24 字。
- **`/撤回` 接 `Rewind`**:先落盘当前对话,再 `Rewind.RewindLastRound(chat_id)`(对话截断 + 检查点还原文件 + 标 `TurnRewound` + 清计划),然后按存档重画;Toast 如实报「已还原 N 个改过的文件 / 这一轮没有磁盘改动」,退不动时明确说原因。
- **上下文占用环**:头部一个 18px 的环 + `百分比 · token 数`,数据是 `Usage.Get(chat_id)`(provider 给过真值就按真值,否则标「(估算)」),窗口取 config 的 `ai_context_window`(经 `Compact.AutoConfigFromSettings` 夹到 8192..2000000),比例按「每轮平均输入 / 窗口」算(照参考版 `AiUiText.ContextRatio`)。
- **记忆面板**:`AiMemoryPanel` 用 Core `FileMemory` 的 `Entries/Remember/Update/RemoveAt/Clear`(与设置页「AI 助手 → 记忆」卡同一份 `ai_memory.md`),编辑走 `Dlg.Prompt`、删除/清空前确认,写完重新渲染;编辑/删除前核对下标(文件可能刚被别的窗口改过)。

### D-30 · 手机同步面板与两处小尾巴(M4-H R3/R4,2026-11-12,移植代理)

- **`PhoneSyncPanel` 做成真面板**:数据面全部复用 Core 已有的 `PhoneLink`/`SaveSync`(没有第二份实现),面板只做界面与流程:电脑位置(实例/版本)× 手机存档根选择、逐行裁决标签(一致 / 电脑较新 / 手机较新 / 两边都改过 / 只在电脑 / 只在手机)、「传到手机/传到电脑」(覆盖前确认,被覆盖的一边 Core 会先备份)、「一键同步」(冲突项用 `Dlg.Choose` 逐个问:跳过/保留手机的/保留电脑的)、日志框。承载面与 AI 权限面板一致:`Dlg.OpenPanel` 非模态面板。
- **没连接手机时不打开空面板**:设置页的「同步面板」按钮先查 `PhoneLink.Current`,没连接只给提示 —— 空面板会让人以为能用,而对比/传输全都要先有连接(照参考版 `open.IsEnabled = PhoneLink.Current != null` 的同一意图,Linux 侧改成「点了给原因」而不是把按钮置灰,灰按钮用户不知道去哪)。
- **插件「有更新」徽标**:已安装卡片读市场索引(`updatable` + 版本号)显示「有更新 → vX」,菜单项同步变成「更新到 vX」;索引只在进已安装分段时后台读一次(失败静默,不拿网络问题打扰用户),读不到就不显示徽标(与参考版「徽标只在市场页」相比是更进一步的实做)。
- **市场详情截图真的显示**:用 `Common/Thumbs`(远程图 + 进程内缓存)横排 200×118 缩略图,点击在浏览器打开;下载失败或防盗链时显示「图片加载失败 / 点击用浏览器打开」的占位,不显示破图、也不静默留空。

### D-31 · 确认卡的「改前改后」预览:算在 Core、摊平在 Core、页面只转发(M4-H R5,2026-11-12,移植代理)

- **为什么移植 `Preview`**:R1~R4 把它记成「不移植」的遗留,但确认卡**界面早就支持 diff**(`ConfirmCard.PreviewBox` + `AiUiText.LooksLikeDiff`),两边都在、中间没人传 —— 结果就是「写文件前先看清改了什么」永远是个空框。这是安全能力的断链而不是可选装饰,故本轮补齐,并把 `Preview` 从「不移植」清单里摘掉(`docs/PARITY.md` §2/§3/§4 已更新)。
- **没有 BackendApi 怎么等价**:参考版由 `BackendApi.ConfirmFn` 算预览再发事件;Linux 侧算在 `ToolRunner.RunAsync`(权限裁决之后、真正执行之前),回调签名扩成 `Confirm(call, label, preview)` 把结构体带下去。选这里是因为:只有一份实现(页面拿不到「另一种算法」)、与参考版「后端算好再给界面」同一条口径、测试能直接驱动回调。
- **结构键名照抄**:`{kind, head, lines, too_large}` 与参考版逐字一致,两边判据可以复用;`head` 到界面时统一以 `@@ ` 开头(照参考版 `ShowConfirm`),这一步做成 `Preview.Flatten` 由两个页面共用 —— **界面要的行不再由调用点自己拼**,杜绝「一个页面记得拼、另一个忘了」再犯。
- **预览不能挡路**:算预览抛异常就当没有(参考版也用 try 包住);预览只读不写(`write_mod_config` 的旧内容用 `AiFs.ReadText(replace: true)` 读,读不出来按空文件处理);大 diff 落盘走 `Artifacts.Save`(注意 Linux 的 `Artifacts.Store` 返回的是「回给模型的那段话」,要路径得用 `Save`,参考版等同 `Save` 的路径返回)。
- **页面第三参为什么留空**:参考版那句 `reason` 来自 `Permission` 的裁决理由(「写入本机文件需要确认」之类),而 Linux 的 `ToolRunner.Decide` 只给 allow/ask/deny、没有理由文本。宁可留空并在调用点写明原因,也不为卡片编一句看似权威的假话;卡片仍有风险标签 + 工具标签 + 预览三样真实信息。
- **测试要盯「链」不是盯「件」**:只测 `Preview` 正是这次断链能藏住的原因(界面逻辑与 `Preview` 都「有」,中间没人传,两边测试全绿)。故回归用例从执行器一路断到卡片:先断言回调真的拿到非空预览,再**驱动页面自己的 `Confirm` 回调**、在页面控件树里取卡、断言其中一行与它的**底色**(连渲染一起验)。为让测试能驱动,两个页面加 `internal ToolRunner Runner`、`ConfirmCard` 加 `internal IReadOnlyList<string> PreviewLines` —— 只放可见性,不加依赖、不改行为、不改打包产物。
- **顺手清掉的同类项**:`TaskCard(tool)` 在两个页面原先都写死 `""`(任务卡靠它决定后续动作),现由 `TaskStarted` 回调补带工具名(参考版的任务事件本来就带 tool),并加断言锁定。

### D-32 · 真模型端到端用「一次性探针 + 隔离 HOME」验,验完即删(R6,2026-11-12,移植代理)

- **怎么验**:不新增长期测试、不改产品代码 —— 写一个**临时 xunit 文件**,在进程内自建的空 HOME(`TIPCL_HOME=%TEMP%\tipcl-r6-e2e\home`,配 `Utils.SetRoot` + `Config.Reset()`)里跑真实往返。这样既满足「走应用正常用法」(`ai_mode=builtin` 走 `Defaults` 的端点与令牌),又不碰用户的真实数据目录(实测两份真实文件的 mtime 未变)。用完**删除**,避免给 `dotnet test` 留下需要联网/额度的用例。
- **不打印任何密钥**:内置令牌只在进程内被 `Client` 使用;报告里连网关主机名都做了掩码(`http://<已掩码>/v1/chat/completions`),只留 scheme + 路径 + 状态码 + token 数。没有反混淆、没有打印、没有写进任何提交或日志。
- **什么才算「真链路 OK」**:**(1)** 流式增量 > 0 且最终文本非空;**(2)** `usage` 事件带 **provider 真值**(不是本地估算);**(3)** `finish_reason` 正常;**(4)****工具链闭环** —— 让只读工具(`list_instances`)返回一个**只存在于工具结果里的随机口令**,模型必须在下一轮把这个口令说出来才算数(只看 `tool`/`tool_done` 事件会被「事件发了但结果没回填」骗过);**(5)****压缩**要看到真模型写的摘要真的替换了旧历史(只看到 `compact` 事件不算 —— 该事件在摘要请求之前就发了);**(6)****回滚**要看见文件被还原成**本轮开始前的内容**(「新建文件回滚成不存在」虽然也是正确行为,但那是「没留脏改动」,证明不了还原能力,所以探针先把文件写成 `A=1` 再让模型改成 `A=2`)。
- **结论**:六项**全部成立**(证据见 `docs/dev/PROGRESS.md` 的 R6 节)。唯一失败源是网关对上游渠道的限速(原文 `HTTP 429 渠道 #42 达到限速上限(RPM=12 TPM=200000)…`),属外部依赖:如实记下状态码与原文后按约定停手 —— **没有换 key、没有换端点硬试**;把阶段间隔放长(12s)+ 开头冷 15s + 失败只重试 1 次即可跑通。
- **顺手证到的一件事**:`Checkpoint` 的快照清单由 `Tools.AffectedPaths` 给出、写操作由 `ToolRunner` 落盘,两处各算一次路径 —— 真链路上实测**两者完全一致**(`…\.minecraft\probe\config\probe.toml`),这个「两处会不会算岔」的隐患本轮用真链路排掉了。

### D-33 · 限流/5xx 重试必须与参考版同口径,且「已产出内容绝不重发」(M4-H R7,2026-11-12,移植代理)

- **背景**:内置公益网关会给上游渠道限速(实测原文 `RPM=12 TPM=200000`),首次调用就可能 429。参考版有完整的原地重试(`AIClientError.Retryable()` + `Agent.cs:829` 判据 + `:1697` 退避),Linux 侧在 P5/R1 搬运时**漏掉了这一层**——不是判定不移植,是漏搬。
- **触发口径照抄参考版**:`429/500/502/503/504` 与 `Category == "rate_limited"`,以及参考版 `Retryable()` 里的 `provider_timeout / provider_network_error / provider_stream_error`;`Fatal()`(401/403 认证)与上下文超长、参数错一律不重试。
- **硬约束:已经产出内容就不重发。** 判据是「本轮正文与思考段为空、没有 `tool_calls`、没有待执行工具」。一旦开始吐字给用户,重发会让用户看到重复内容;此时宁可失败,也不重发。
- **必须可取消**:退避等待走 `Task.Delay(wait, ct)`,用户在「停止」按钮上的取消立刻生效,不允许睡满退避。参考版的 `Thread.Sleep` 写法不搬。
- **必须有上限并可见**:每轮最多 3 次重试;重试要发 `status` 文案 + `ModelRetry` 会话事件 + 轨迹记录,不允许静默卡住。
- **不搬「换模型兜底」**:参考版 `_maybe_fallback` 依赖 bundled 备用模型配置,Linux 没有这套配置,只搬原地重发;用尽后按 `stream_failed` 收尾,并在文档写明这是有意偏离。

### D-34 · 真机验证怎么驱动、冒烟判据盯什么(R8,2026-11-12,移植代理)

- **怎么驱动盒子**:人不在机器跟前,一律经 `rsh --box main bash -s` 送脚本执行。两个坑写在这里备用:①`rsh` 会在命令行上吃掉双引号 → 只用 `bash -s` + stdin 送脚本;②PowerShell 管道给原生进程会补 CRLF(远端报 `bash: line N: $'\r': command not found`)→ 本地先把脚本规范成 LF,再用 `cmd /c "… < file"` 喂进去。偶发 `tls handshake eof (through proxy 127.0.0.1:7890)` 属传输抖动,重试即可。工具与脚本留在 `_cmp/box/`(gitignore),盒子凭据不写进任何文件或报告。
- **冒烟判据不看字节哈希**:同一页面两次渲染会差 14~40 字节(文本次像素、时间戳等),所以「两次 PNG 字节不同」**不等于**「页面不同」。本轮判据改成三条:逐页人眼看截图 + `--smoke` 退出码 0 + `$TIPCL_HOME/logs/*.log` 0 WARN / 0 ERROR。要在 CI 里做字节级断言,必须显式给 `SMOKE_WAIT` 留出布局时间。
- **「首批结果不可信」要当成制度**:tipcl12 头 4 次冒烟把上一页的帧写进了别的页面文件名(4 份 PNG 字节全等,`bbf203ca…`),之后 20 次复跑(含清自解压缓存 `~/.net/tipcl12`、按原顺序重跑)再没出现。故真机冒烟要么跑两轮,要么第一批结果丢弃 —— 首轮「看起来对」不等于对。
- **真机验证不改产品代码**:遇到问题只记录事实 + 证据(见 D-36),把定性和修复留回主 agent,避免在「已验收产物」上顺手改东西。

### D-35 · 桌面快捷方式真机验证:入口打不开就走「应用自己那套 Core 代码」的等价路径,判据是 CLI 预检输出(R8,2026-11-12,移植代理)

- **首选路径**:按方案先试 GUI(实例库页 → 版本行右键 → 「创建桌面快捷方式」)。**真机上右键菜单打不开**(证据见 D-36 ②),GUI 自动化做不到这一步 —— 如实记录,不硬凑。
- **等价路径(明确写清走的是哪条)**:`.desktop` 由**产品自己的代码**生成,不是我手抄 —— 在开发机上以 `TIPCL_SHORTCUT_POSIX=1` 真跑 `TipCL.Core.Shortcut.CreateLaunchShortcut`,只把 `Exec=` / `Path=` 两行改成盒子上的真实值(`/home/user/tipcl/tipcl12`、`/home/user/tipcl`);`Icon=` 指向的 `tipcl.png` 由 `ShortcutIcon.Render()` 真跑生成。于是「字段顺序、`Name=`/`Comment=` 文案、引号规则、`Terminal=false`、`Categories=Game;`、LF 结尾、755 权限」全部来自产品代码;`-i <实例> launch <版本>` 这段参数还另外用**应用自己的 CLI** `--print-command` 对过一遍(`启动参数: -i 26.3 launch 1.20.1`)。
- **判据选「链路 + 结论」而不是「游戏起来没起来」**:盒子上没有账号、也不该真去下 JVM,所以「游戏没起来」不是失败。真正的判据是 **`.desktop → CLI → 预检` 真的执行并给出可执行结论**:实测 `实例: 26.3 | 版本: 26.3` → `实例 Java 设置: 自动选择` → `启动游戏前请先创建一个离线用户(「账号」页 → 添加离线账号)` → `=== CLI 退出(Launch,退出码 3)===`。**只有「点了没反应」才算不通过。**
- **没验到的部分必须写明**:「GUI 自己把文件写出来」这一步真机没做到(入口打不开),所以结论只能写成「等价路径下的链路已验证」,不能写成「GUI 生成的快捷方式已验证」。

### D-36 · 真机上发现的三个界面问题:本轮只记录与留证,不改代码(R8,2026-11-12,移植代理)

> ⚠️ **2026-11-13 更正**:第 1 条的归因有误 —— 崩的不是「版本设置」对话框,而是**实例详情页首次布局**(`InstanceDetailPage` 的孤儿 Border);实例库那枚齿轮提示写「版本设置」、实际打开实例详情页。见 D-39 与 `M4-H R9`。

- **①点版本行齿轮(版本设置)打崩应用**:`System.InvalidOperationException: The control StackPanel already has a visual parent Border while trying to add it as a child of ScrollContentPresenter (Name = PART_ContentPresenter, Host = ScrollViewer)`;`[ERROR] unhandled(UI)` 后进程直接退出,**2/2 复现**(日志 `~/.tipcl/logs/tipcl-20261112.log` 内有完整栈;异常发生在模板应用/布局阶段,`ScrollContentPresenter.AttachToScrollViewer` → 某个 `StackPanel` 已经是别处的 `Border` 子节点)。
- **②版本行右键菜单真机打不开**:同坐标左键双击能切到启动页(证明命中该行)、悬停高亮也生效,但注入 button-3 后既不弹菜单、`xwininfo -root -tree` 也无新窗口(7 次,含按像素网格量准的行内坐标);而实例卡的「•••」按钮走**同一个** `ContextMenuFx.Show` 能正常弹出 → 菜单门面本身没问题,问题在「谁能触发它」。**定性未完成**:不能排除 Avalonia/X11 侧对右键 `PointerReleased.InitialPressMouseButton` 的处理,也不能排除是 XTest 注入的差异(盒子上 `xev` 不可用,没能在应用内取证),故只记录现象,不下结论。
- **③界面「版本选择」与 CLI 预检看的版本目录不一致**:界面列的是 `<TIPCL_HOME>/.minecraft/versions`(全局目录)里的 `1.20.1`,CLI 预检找的是实例目录 `<TIPCL_HOME>/.minecraft/26.3/versions` → 界面里看得见的版本,启动时报「版本未安装」。代码里 `Instance.VersionsDir()` 是两处同源(`PPID` 路径 + `"versions"`),所以**根因本轮没定**,只把现象与目录证据留下(盒子实例 `26.3` 自己的版本是 `<…>/26.3/versions/26.3/`,含 41 MB 的 `26.3.jar`,并不在界面列表里)。
- **为什么不在本轮修**:R8 的任务是「真机验证 + 如实记录」,而这三处都涉及「哪个行为才算对」的取舍(②要先定判据归属,③要先定全局/实例 versions 的语义),在已验收的产物上顺手改会污染验证结论。故只记录。

### D-37 · 拖放导入真机不可用:根因是窗口没有 XdndAware,不写含糊话(R8,2026-11-12,移植代理)

- **代码侧是接了的**:`FileDrop.Attach`(`DragDrop.SetAllowDrop` + `DragOver`/`Drop` → `FileKinds.Identify` → 导入链)挂在 MainWindow / 实例库 / 版本管理 / 下载 / 插件页。
- **真机上为什么不行**:`xprop` 查 launcher 窗口**没有 `XdndAware`**(同一脚本查 Chrome 窗口 `XdndAware(ATOM) = BITMAP` 正常,说明检查本身有效)。X11 拖放协议要求**目标窗口先声明 XdndAware**,源端才会发 `XdndEnter`;缺这个属性,任何程序都拖不进来 —— 这不是我脚本的问题。
- **实测补证**:用真实拖放源 Thunar(打开 `~/drop-test`,里面有 `example-mod.jar`)做了一次真拖:按下 → 16 步移动到应用窗口内 → 松开;截图里能看到拖影落在应用窗口内、Thunar 图标变蓝选中,松手后应用**毫无反应**(`26.3/mods/` 目录无变化、应用日志无新行)。
- **写法要求**:这条只能写成「**未完成 + 根因是缺 XdndAware**」,**不能**写成「拖放已在真机验证通过」,也不能含糊成「自动化不可靠」;证据文件 `_cmp/box-c-50-setup.png`、`-51-before-drag.png`、`-52-dragover.png`、`-53-dropped.png`。

### D-38 · Linux/X11 无 XDND:拖放不可用是平台限制,不许含糊成「接线问题」(R8 复核,2026-11-12,主 agent)

- **事实**:Avalonia 11.3.2 的 X11 后端**没有实现 XDND 协议**。取证:对 `~/.nuget/packages` 下 **149 个 Avalonia 程序集**做 UTF-16 字符串搜索,`XdndAware / XdndEnter / XdndPosition / XdndDrop / XdndSelection / XdndStatus / XdndFinished / XdndTypeList / XdndActionCopy` **全部 0 命中**;方法有效性由同目录 `Avalonia.X11.dll` 内 `_NET_WM_STATE` 命中 9 次佐证。
- **真机现象与之吻合**:launcher 窗口 `xprop` 无 `XdndAware`(Chrome 窗口有),因此拖放源不发 `XdndEnter`,任何程序都拖不进去;用真实拖放源(Thunar)实测松手后应用毫无反应。
- **结论与措辞要求**:P7 的 `FileDrop / FileKinds` **代码已经写好且逻辑有测试**,但**入口在 Linux 上不可用**;文档与汇报一律写成「代码已实现,**Linux/X11 平台不支持**」,禁止写成「已做成统一入口」或「自动化不可靠」。Windows 参考版不受影响(那边是 WPF/Win32 的 OLE 拖放)。
- **不做的事**:不为了实现拖放去引 X11 互操作手写 XDND,也不升级 Avalonia(版本冻结在 11.3.2)。要恢复这个能力,只能等 Avalonia 在 X11 后端实现 XDND 后重新评估。
- **可用替代**:各页已有的显式入口(插件页「从文件安装」、「链接安装 / 导入本地文件」、AI 页的剪贴板粘贴与文件选择器),这些是真机可用的路径;若后续要加一句界面提示引导用户用按钮,属可选改进。

### D-39 · 一个控件一个父级:容器单持有,且无头测试必须真跑一次布局 pass(R9,2026-11-13,移植代理;主 agent 复核)

- **规则**:页面/对话框里的「行容器」(StackPanel 等)只能有**一个**宿主,并且**只赋值一次**。禁止「每次渲染 `new` 一个 `ScrollViewer` 把同一个 StackPanel 塞进去」——旧宿主被换下时它的 `ScrollContentPresenter` 仍持有该子级,下一次布局就抛 `already has a visual parent`。正确形状:`_rowsHost` 字段创建一次 → `_rowsHost.Content = _rows` → `_host.Content = _rowsHost`;切换分段只改状态与数据。
- **Avalonia 的报错时机很阴**:给**尚未进可视树**的 `ScrollViewer` 赋 `Content` 不报错,要等它第一次 `Measure → ApplyTemplate → AttachToScrollViewer` 才抛;异常从 `MediaContext.Render()` 的布局回调冒出,Dispatcher 视为 `unhandled(UI)` → **进程直接退出**(用户看到的是「点完按钮进程没了」,没有错误框,极难自查)。
- **所以无头测试要挡住这类回归,必须显式推一次渲染**:`AvaloniaHeadlessPlatform.ForceRenderTimerTick()` + `Dispatcher.UIThread.RunJobs()` + `TopLevel.CaptureRenderedFrame()`(冒烟截图用的同一条路)。只 `await Task.Delay(...)` 不会触发 `Measure`,非法父级可以在测试里一直潜伏 —— 这就是「宿主机全绿、真机一布局就崩」的根因,以后写任何布局相关回归测试都要照这条来。
- **版本列表的实例上下文必须显式传**:`Instance("")` 会落到根实例,于是「不传 `instance`」= 读**全局** `<TIPCL_HOME>/.minecraft/versions`;凡是要展示或操作某个实例的版本,一律显式 `instance = <实例名>`,不要依赖这个隐性兜底。
- **真机归因纪律**:出现「点 X 崩了」时,先确认 X 这个按钮**实际**做了什么。本轮就是提示文字写「版本设置」、点击实际打开「实例详情」,导致归因跑偏到对话框上;提示/标题与实际行为不一致**本身就是缺陷**,要单独记录。

### D-40 · 启动提示必须等主窗口真正可见(Avalonia 对不可见 owner 的 ShowDialog 直接抛)(R12,2026-11-13,移植代理;主 agent 复核 + 真机验收)

- **事实**:`ShowDialog(owner)` 与 `Dlg` 系列对话框对 `IsVisible == false` 的 owner 抛 `InvalidOperationException: Cannot show window with non-visible owner.`;而 `App.OnFrameworkInitializationCompleted` 里 `desktop.MainWindow = win` 之后窗口还没 `Show()`,任何在这一刻发起的提示都会失败。
- **真机现象与精度**:修复前每次启动一条 `[WARN] 启动提示失败: …`;更重要的是**真实首启时首启向导与同意门都不出现** —— 抛的是第一个提示(向导,无延迟),异常中断了整个 `RunStartupPromptsAsync`,同意门(自带 400ms 延迟,单独跑其实弹得出来)因此永远轮不到。所以「同意门在 Linux 上弹不出来」只在 `first_run=true` 时成立;`first_run=false` 时旧产物也弹得出来(实测两版都弹)。
- **规则**:凡启动阶段要弹的窗口(向导 / 同意门 / 更新提示…)都必须先等主窗口可见,判断用窗口状态(`Opened` 或 `IsVisible` 变化),并给等待上限;窗口一直不可见时记一条**文案不同**的 WARN,别把「没等到可见」和「弹窗失败」混成同一条日志。无头路径(`--smoke`)不进启动提示。
- **不许的写法**:固定 `Sleep` 硬等;把 owner 传 null 改成非模态绕开(会丢模态语义);或在 `ShowDialog` 外面 catch 一下就当前面没发生 —— 这次事故就是「异常被吞成 WARN」把首启向导悄无声息地吃掉的。

### D-41 · 版本行齿轮归位:文案与行为以 Windows 参考版为准(R12,2026-11-13,移植代理;主 agent 复核)

- **事实**:Linux 侧版本行齿轮 tooltip 写「版本设置」,点击执行 `OpenDetailAsync`(切到实例详情页);Windows 参考版同一位置(`Pages/LibraryPage.cs:713-720`)执行 `VersionSetupDialog.ShowAsync(inst, id)` + `LoadAsync()`。
- **代价**:真机上用户点「版本设置」被送进实例详情页,撞上 R9 的崩溃,还让 R8 把崩溃归因到了「版本设置」对话框 —— 归因跑偏的直接原因就是文案与行为不一致(规则已在 D-39 立下)。
- **规则**:同一入口的文案 / 图标 / 动作三者必须一致,以 Windows 参考版为准;确要偏离必须同时改文案并在 `DECISIONS.md` 立条目,禁止「借壳」。
- **实例详情页的正当入口**:版本选择区头部的「实例详情」chip(`LibraryPage.cs:130`)与实例卡片右键菜单(`FolderMenu`),两者都走同一个 `OpenDetailAsync`,不因本次归位而丢失。

### D-42 · 冒烟捕获:捕获前必须推一次渲染 pass,并丢弃首帧(R13,2026-11-13,移植代理;主 agent 逐字节复核)

- **事实**:无头会话里只跑 `Dispatcher.UIThread.RunJobs()` **不会**触发 `Measure/Arrange/重合成`(与 D-39 同源);`CaptureRenderedFrame()` 因此可能抓到「尚未重合成的上一帧」。R13 用 stash 前后逐像素对照证明:改前那一帧的插件页空状态整片缺失(2301 px,0.465%),改后与真机参考帧一致。
- **规则**:冒烟类截图必须在**捕获前**显式推一次渲染 pass(`AvaloniaHeadlessPlatform.ForceRenderTimerTick` + `RunJobs`),再**捕获两次、丢弃首帧、只保存第二帧**;`SMOKE_WAIT` 未显式给时要有最小 settle(现为 400ms),显式给了就仍按原语义等,不许叠加。
- **不许**:把「截图看着对」当成渲染完成的证据;也不要因为哈希抖动就把 PNG 字节相等当页面身份判据(见 R11 小节:同页两次渲染可差 14~40 B)。
- **仍未解释的现象**:R8 在真机冷启动首批见过「连续 4 页写成上一页(launch)的帧且字节完全相同」,之后 20 次复跑 + 本轮冷启动 16 次都**没复现**。本轮只把它降级为「已加防御性确定性」,不声称已修掉。

### D-43 · 真机定位控件只用窗口相对坐标;无头/冒烟运行必须用隔离的 TIPCL_HOME(R11/R12/R13,2026-11-13,主 agent)

- **窗口相对坐标**:X11 下 `xdotool getwindowgeometry` 报的 X/Y 与窗口客户区在整屏截图里的位置**并不一致**(实测差 18~50px),所以「整屏截图量位置再反算绝对坐标」连点四轮都可能全部落空。正确做法:`import -window <WID>` 只截窗口 → 在窗口图像里量位置 → `xdotool mousemove --window <WID> x y click 1`。本轮用这套方法一次命中(Y 方向偏 10px 以内)。
- **隔离 HOME**:跑 `--smoke` / 无头验证必须显式给一个**隔离的 `TIPCL_HOME`**;脚本里别用 `$home` 这类会与 PowerShell 只读变量 `$HOME` 撞名的名字(赋值失败不报错,`TIPCL_HOME` 会静默落到用户目录根,把 `config.json` / `logs` / `ai_chats.json` 写进 `C:\Users\Administrator`)。出事后按「CreationTime 当天 + 路径精确匹配」逐个清理,并复核真实数据基线(`%LOCALAPPDATA%\TipCL\config.json` 的 mtime / sha)。
- **测活与判据**:进程测活用**产物自己的路径**(改名后的单文件产物 cmdline 里没有 `TipCL.App` 子串,用 `pgrep -f TipCL.App` 会得出「进程没了」的假结论);页面身份看内容/像素,不看 PNG 字节哈希。

### D-44 · 测试套件偶发 `Call from invalid thread` 的真根因:进程级 `Dispatcher.UIThread` 被跨线程抢占(R14,2026-11-13,移植代理;主 agent 复核)

- **别先怀疑并行**:`tests/TipCL.Tests/AssemblyInfo.cs` 早已 `DisableTestParallelization = true`;「关并行 / 加 Collection / runner.json」对本问题全是 no-op(探针在 ~1820 次派发里 0 次并发)。遇到这类 flaky,先查**进程级静态状态**,再查并发。
- **机制**:`HeadlessUnitTestSession` 每次派发都 `Dispatcher.ResetForUnitTests()`(置空进程级 `Dispatcher.UIThread`)+ `AppBuilder.SetupUnsafe()`,于是每个派发边界都有一个「谁先读谁赢」的窗口;而 `Dispatcher.UIThread` 的线程亲和由**构造它的那份 `IDispatcherImpl`** 决定。赢家可能是会话线程(正常),也可能是**测试里自己另起的一次无头初始化**留下的实现(归测试线程 ⇒ 之后必失配),或产品码的后台线程。
- **纪律**:① 测试里**禁止**再自己 `AppBuilder.Configure<…>().UseHeadless(...).SetupWithoutStarting()` 另起初始化 —— 必须统一走 `TestApp` 的会话,否则会把「归错误线程所有」的实现留在**根** locator 作用域(`AvaloniaLocator` 是进程级静态,不是线程本地);② 会话起来后把「会话线程自己那份 `IDispatcherImpl`」钉进根作用域当兜底(测试代码内、失败可退化为旧行为);③ 修 flaky **必须给机制级证据**(IL / 探针时间线 / 最小复现对照,如基线 13/13 失败 vs 修复 9/9 通过),**不许**用「跑了几次没失败」当结论。
- **代价与风险**:兜底走反射访问 Avalonia 内部类型与私有字段(`AvaloniaLocator.Current` / `_parentScope` / `_registry`、`GetService`);升级 Avalonia 后改名会**静默失效**,后果是退回偶发失败、不会新增失败。若将来 Avalonia 给出公开入口(或 headless 会话自身保证 UIThread 归属),应改回公开 API。
- **判据(以后照用)**:验收这类修复要同时给「改动前后的失败率/机制」与「用例总数不变(335 = 334 + 1 skip)、耗时不变差」,三者缺一不可。

### D-45 · UiPrefs 落 config.json(补上 D-19 那条「缺口 B」:折叠态 / 版本收藏 / 下载页当前实例)(R15,2026-11-13,移植代理;主 agent 复核)

- **背景**:Windows 把界面偏好落独立文件 `wpf-ui.json`(`src/TipCL/UiPrefs.cs` + `MainWindow.xaml.cs:1427 LoadUiPrefs` / `:1442 SaveUiPrefs`);Linux 侧当时无对应件,折叠态与版本收藏先进程内静态表(即 D-19 的降级项)。R15 补齐:语义照 Windows,**落点改为同一份 `config.json` 的 `ui_prefs` 对象键**(Linux 只有一个用户配置文件,不另造第二个)。
- **键布局**(snake_case,与既有界面键同风格):
  - `ui_prefs.expanded`:`{"<前缀>:<分组键>": bool}`,前缀 `lib:`(实例库)/ `vm:`(版本管理),对应 Windows `Expanded` 的两组键名;
  - `ui_prefs.vm_favorites`:`{"<实例名>": ["<版本 id>", ...]}`,对应 Windows `VmFavorites`;**实例库与版本管理两页共用同一张表**;
  - `ui_prefs.catalog_instance`:字符串,对应 Windows `CatalogInstance`。
- **硬约束**:① 读一律**现读** config.json 的内存投影,**不许在静态字段留副本**(否则又退化成缺口 B);② 缺键 / 空字典 / 类型不符 / config.json 损坏 → 取默认值,**绝不抛**,启动流程不受影响;③ 写失败只记一行日志,不影响交互。
- **不做镜像的项(避免两个真源)**:`LastUser` → Linux 本就落 `last_user`(`LaunchPage.cs:616/927/1031`);`Notes` → 本就落 `ui_notes`(`:338/341`);`Dark`/`Anim` → 本就有 `ui_dark`/`ui_motion`;`AnimScale` → Linux `Motion` 只有 `Enabled`(全仓无全局动画缩放因子),造一个没人读的键=死配置;`SideWidth`/`SideFrost*` → Linux 无侧栏(同 PARITY §5)。
- **代价(如实记)**:每次用户手势(点星标 / 切分组 / 换下载页实例)都会**同步整份重写** config.json;正常几毫秒,极端占锁(杀软扫描,本仓库测试曾因 Defender 占锁出过假失败)最坏约 2.5s 会阻塞 UI 线程。Windows 版是关窗时统一保存,没有这个窗口。**本轮未做防抖/后台写,已列为遗留**。
- **验收**:Release 0 CS/CA 警告;`dotnet test` 由 335(334+1)→ **343(342+1)**,净增 8 条(prefs 层 6 条 + 页面接线 2 条),连跑 3 次全绿(主 agent 独立复跑 2 次亦全绿);8 页冒烟 8/8 exit=0、日志 0 WARN/0 ERROR;**负控**:把 `Load` 临时改回进程内静态缓存 → 6 条里 3 条失败(含「收藏必须来自磁盘」那条),按字节还原并 SHA256 核对后 6/6 通过 —— 证明回归用例有牙。
- **测试覆盖的边界(如实)**:页面接线用反射调私有方法(改名会编译失败,属有意契约);**没有点击级 UI 测试**,「点星 → 重启 → 收藏还在」这条链由「prefs 层往返(含用全新 Config 实例从磁盘读回)+ 页面接线 + harness 实操」三处拼起来证,**不是** GUI 端到端验过。

### D-46 · 启动分辨率只留一个真源:`config.json` 的 `default_resolution`(R16,2026-11-13,移植代理;主 agent 复核)

- **背景**:Windows 把这对值最终落到 config 的 `width` / `height`,再由 `get_settings` 派生出 `default_resolution`(`Core/BackendApi.cs:4125` 读 / `:4339` 写),启动页读写的是这个**派生键**(`Pages/LaunchPage.cs:881` / `:1002`);Linux 侧设置页读写的本来就是 `default_resolution` 本身(`Pages/Settings/SettingsPage.SaveLoad.cs:99` / `:322`,形如 `[宽, 高]`)。
- **决定**:Linux 侧只保留 `default_resolution` 一个真源,启动页与设置页读写同一个键、同一份 `config.json`;**不**再派生 / 回写 `width` / `height`(两个键并存必然有一处先过期,「双改」时互相覆盖)。`Config.cs:107` 把 `default_resolution = [854,480]` 写进 DEFAULT_CONFIG,Windows 的 `width` / `height` 键保留但无人读。
- **入口位置**:照 Windows 放「启动配置」浮层的「更多设置」折叠区(Java → 内存 → 分辨率 → 直连)。不放 chip 行(那行是只读摘要,Windows 也没有)、不放设置页(那儿没有「启动前顺手改一下」的位置)。
- **读值语义**:设置里的值不合法(缺键 / 非两元序列 / 非数字 / ≤0)一律回落 854×480(Windows 默认值);半坏值**逐槽位**回落(`[1280,"x"]` → 1280×480)。手输非法文本同样回落并**把归一化结果写回输入框**。
- **不做双向监听**:启动页在 `OnActivate` 与首次填充时重读设置。设置页与启动页同屏同时改,后写覆盖前写 —— 与 Windows 同(它也在页面激活 / 保存时取一次)。
- **验收**:`tests/TipCL.Tests/App/LaunchResolutionTests.cs` 5 条 —— 两页共用同一个键(含「换全新 Config 实例从磁盘读回」)、坏值回落、页面框 ↔ 设置键、启动链边界(版本设置的 `window_width/height` 优先)、**配置浮层必须打得开且「分辨率」在「更多设置」组里**(就是抓那个强转崩溃的回归)。

### D-47 · 新闻抓取:Linux 侧一律降级不抛(与 Windows 的有意差异);`LaunchPopups` 强转崩溃去掉强转而不是改返回类型(R16,2026-11-13,移植代理;主 agent 复核)

- **新闻的差异**:Windows `Core/Launcher/News.cs:89-92` 在「两条源都失败且缓存为空」时 `ExceptionDispatchInfo.Capture(ex).Throw()`,由调用方(后端 RPC)兜。Linux 侧调用方是启动页那条 fire-and-forget 的新闻行,**抛出会把整页带崩**;故 `News.Fetch` 改为「两条源 → 缓存 → 空列表」全程不抛,只 `Utils.log.Info` 记一笔(具体原因由下层 `DownloadManager.FetchJson` 记 WARNING),`_rows_from` 遇坏结构也返回空(Windows 在那里抛 KeyError / TypeError)。这是**有意的降级差异**,已写进 `docs/PARITY.md` §9.3。
- **修法选择**:`LaunchPopups._configBody` 的类型从 `Border?` 改成 `Control?` 并去掉 `(Border)` 强转,而不是把 `BuildConfig()` 的返回类型改成 `Border` —— 后者要动那条构造链上的所有 `UiClass` 返回值,收益为零、风险不小;前者是最小改动 + 一条回归用例钉住「浮层能打开、分辨率在里面」。

### D-48 · 权限裁决必须「裁决 + 理由」一起产出;「不询问」开关与拒绝理由都落在 Core 一侧(R19 / R19b,2026-11-13,移植代理;主 agent 复核并补 R19b)

- **背景**:参考版 `Permission.Decide` 返回 `PermissionResult(decision, reason, rule_id)`,界面把 `reason` 显示在确认卡上(`Pages/AiPage.cs:2583-2620`);Linux 侧 `ToolRunner.Decide` 只返回 `allow / ask / deny`,调用点把**标签**当理由传进卡片,卡片那行永远空着(旧注释还写着「第三参留空」,属把缺陷写成设计)。
- **决定一(接口形状)**:理由与裁决**必须由一次调用一起产出** —— `ToolRunner.PermissionVerdict(decision, reason)`。**不留**「无理由的 `Decide(string)` 重载」:分开返回就是这条链断掉的成因,留着旧重载等于给下次再断一遍留门。调用点只有 `RunAsync` / `AiSelfTest` / 测试,同步改干净。
- **决定二(不带 rule_id)**:Linux 的「一直允许」是按**工具名**记的进程内集合(`_alwaysAllowed`),界面没有「按某条规则记住」的入口;参考版的 `rule_id` 在 Linux 无消费方,不搬。
- **决定三(「不询问」开关落点)**:`ai_permission_dont_ask` 在 Linux 的 `Config` 里有默认值却没人读,参考版在 `Agent` 里消费(需要确认的写操作直接拒绝)。修法是把语义叠加在 `ToolRunner.ApplyDontAsk`(Core 侧,裁决的唯一出口),而不是塞进界面 —— 否则「谁在问、谁在拒」又会出现两个真源。只作用于 `ask`:自定义规则说的 `allow`、只读与 `yolo` 的 `allow` 都不受影响。
- **决定四(拒绝理由只进界面)**:被拒时把理由写进 `ToolCall.error`(「已拒绝:&lt;理由&gt;」)并由 `AiPage.Summarize` 显示;**模型可见**的文本保持原样(仍是 `permission_denied` 的结构化错误)。理由给用户看,不给模型当指令 —— 与「工具结果只是数据」这条硬规矩一致。
- **未做(如实)**:参考版的 `PermissionNote`(`Permission.cs:256-276`,把当前档位写进系统提示,消费点 `Agent.cs:348` / `:368`)Linux 侧仍然没有 —— 属独立条目(要随每轮把档位注入系统消息,会改模型可见文本),已记进 `docs/PARITY.md` §9.4。
- **验收**:`dotnet test` **371 = 370 通过 + 1 跳过 + 0 失败**(R16 的 355 → +16),`--ai-selftest` **52 / 0**,8 场冒烟 8/8 exit=0 且 0 WARN/0 ERROR;移植代理的红证据见 `_cmp/r19-*-red.txt`,主 agent 对自己的 `ApplyDontAsk` 做了变异(2 条红)并按 SHA256 字节级还原。

### D-49 · Markdown 链接改用 `InlineUIContainer` 做成可点(D-22 那条平台限制不再成立)(R17,2026-11-13,主 agent)

- **背景**:参考版 `Pages/Ai/MdView.cs:367` 用 WPF `Hyperlink`(可点、`RequestNavigate` 开浏览器);P5 移植时判定「Avalonia 的 `Span` 不是 `Control`,没有 `Cursor`/`ToolTip`/`Click`」,链接只能主题色 + 下划线(D-22 第 2 条)。
- **更正**:该判定只对 `Span` 成立 —— Avalonia 的 **`Inline` 可以是控件宿主**(`InlineUIContainer`)。链接改成 `InlineUIContainer` + 内部 `TextBlock`:下划线/主题色/字号照旧,另加手型光标、URL tooltip(`ToolTip.SetTip`)、`PointerReleased` → 打开外链。**视觉不变,只增加交互**。
- **打开外链的落点**:`MdView.UrlOpener`(`internal static Action<string>`,默认 `OpenExternal`:Windows `ShellExecute` / macOS `open` / Linux `xdg-open`,失败只记不抛)。做成可替换的钩子是**为了测试**:用例里换成收集器,断言「点哪个链接就开哪个 URL」,而不会真的弹浏览器。仓库里各页原本各有一份私有 `OpenUrl`(AccountPage / MultiplayerPage / PluginsPage / PluginHostPage / SettingsPage.Cards),这次**不去统一**(改动面大、收益只是少几份重复),`MdView` 自带一份最小的。
- **仍然不成立的部分(如实)**:D-22 第 2 条的另一半(`Run` 没有 `Background` → 行内码没有底色)依然存在,没动;链接的悬停态(变色/常亮下划线)也没做 —— 参考版的 `Hyperlink` 自带,这里保持静态样式。
- **测试边界(如实)**:`App/MdViewLinkTests`(4 条)断言结构(是 `InlineUIContainer` 而不是 `Span`、tooltip 是 URL、光标/下划线/字号在、粗体与列表里的链接也在)与打开链(`OpenLink` → `UrlOpener`),但**没有**真的构造 `PointerReleasedEventArgs` 抬事件;也**没有像素级截图证据**(冒烟态没有任何页面渲染 Markdown 链接,AI 页冒烟是空态)—— 判据是结构与数值断言,不声称「真机看着没问题」。

### D-50 · 多选导入的统一口径;「数据包装进存档」按界面写明的意图落地(三条参考版缺陷不照抄)(R18,2026-11-13,移植代理;主 agent 复核并裁定源目录优先级)

- **多选口径**:参考版有 `Dlg.PickFiles`(`Multiselect = true`,三处使用:下载页导入本地 / 反馈页附件 / 模组对话框导入模组),Linux 侧原先只有单选。补齐时定了三条:
  1. **取消 = 空数组**(不是 `null`),调用方「什么都不做、也不报错」;
  2. **单选(N=1)必须逐字沿用改动前的提示 / 状态 / 重载** —— 只有 N>1 才追加汇总,`ImportBatch.Total <= 1` 直接返回空串,从实现上堵住「给单文件加提示」;
  3. 汇总口径收敛到一处(`Common/ImportBatch.cs`):「导入 N 个:成功 X,失败 Y」+ 逐条「文件名:原因」,三处入口共用,免得各写一套文案。
  系统对话框本身(`AllowMultiple` 在 GTK/portal 上的表现)**未在真机验证**(无头环境点不了系统对话框),测到的是「多选循环把每个文件都处理了」这一层。
- **`extra["save"]` 按界面意图落地**:下载页问「装进哪个存档」并把它写进 `extra["save"]`(`Pages/CatalogPage.cs:753`),而参考版 Core **从不读这个键**(主 agent 独立核实:全仓库只有这一处写入) —— 用户选了等于没选。Linux 侧按界面写明的意图实现:装完就地复制进该存档的 `datapacks/`;**失败只记一条带原因的日志**,不把已经装好的数据包报成失败(数据包已经进实例目录,复制只是附加动作)。
- **源目录优先级(主 agent 裁定)**:`InstallDatapackIntoSave` 的源改为**版本目录优先、实例根回退** —— 带 `version` 的 `get_installed_datapacks` 列的就是 `<实例>/versions/<版本>/datapacks`,「列表里有的包点下去必须能装上」;实例根(`<实例>/datapacks`)是存档管理页列的那个目录,作为回退保留。参考版写死实例根(无视 `version_id`),所以隔离版本下会出现「列表里有、点下去说数据包不存在」。防路径穿越的判据(`_find_datapack` 里「解析后父目录必须仍是该目录」)原样保留。
- **不凭空造存档**:参考版在存档目录不存在时无条件 `EnsureDir(<游戏目录>/saves/<存档>/datapacks)`,会造出一个只有 `datapacks/` 的空壳存档(游戏里是个打不开的假世界);同文件的 `DeleteSave` / `OpenSave` 是会检查存在性的。Linux 侧改为显式抛 `存档不存在: X`,一个目录都不建 —— 与同文件其它存档操作一个口径。
- **不动的地方(与参考版一致,避免扩大改动面)**:同名文件就地覆盖(`overwrite: true`)不产生副本;目标 `datapacks` 目录不存在就创建;目标路径与版本隔离游戏目录算法不变;**存档管理页「装数据包」列表仍按实例根列**(要让隔离版本也能从版本目录里选,需要给 `get_installed_datapacks` 带 `version`,属独立条目,已记进 `docs/PARITY.md` §9.6)。
- **验收**:`dotnet test` **397 = 396 通过 + 1 跳过 + 0 失败**(新增 22 条:多选 13 + 数据包 9);Release App/Core 构建 0 CS/CA;10 场冒烟 exit=0、0 WARN/0 ERROR;红证据 `_cmp/r18-a-red.txt`(多选未接循环时 `Expected 2 Actual 1`)、`_cmp/r18-b-red.txt`(`SaveError : 数据包不存在: dp-iso.zip`)。三条参考版缺陷已进 `docs/PARITY.md` §6 第 8–10 行。

### D-51 · 对话框点击必须「先落结果、再关窗」:一行 `Finish` 收口 Ask / Choose / Prompt(R21b,2026-11-13,移植代理;主 agent 复核 + 真机复验)

- **事实**:真机首启的「同意门」点「同意」/「暂不同意」窗口不动,`await win.ShowDialog(host)` 永不返回;此前只能 `xdotool windowclose` 硬关,而关窗会走 `win.Closed` 上那条「兜底 = 取消」——于是**用户点了「同意」,配置里却写 `feedback_consent: false`**。根因:Windows 参考版 `Dlg` 是 WinForms 图层,设 `DialogResult` / `layer.Close()` 顺带关掉图层;移植成 Avalonia 独立 `Window` 后,三处点击只 `TrySetResult`、**没有任何人关窗**。
- **修法**:私有 `Finish<T>(tcs, value, win)` —— 先 `TrySetResult`(**返回值 false 即「已经收尾过」直接 return**,键盘 Enter 同时触发输入框 `KeyDown` 与 `IsDefault` 按钮时不会重复关窗),再 `win.Close()`。顺序不可反:TCS 只认第一次设置,先 `Close()` 会让兜底抢答。`Ask` 的公开签名一字未改(实现体下沉到私有 `AskCore`)。
- **同批对齐的两处**:1`Prompt` 补「取消」(→ `null`)+ `IsCancel`,与参考版 footer「取消 + 确定」一致(此前只有确定,没有反悔出口);2`Alert` 改**单按钮「知道了」+ 内部结果恒 `true`**(照参考版:Esc / 直接关窗都算「知道了」),此前是 `Ask(..., cancel: null)` 会多画一个取消按钮、关窗还被当成取消。6 个调用点全是 `await Dlg.Alert(...)`,返回类型本就是 `Task`、值不外露,不存在兼容问题。
- **`Panel` / `OpenPanel` 为什么不用改**:它们本来就是 `close.Click += … win.Close()`,只补 `IsCancel = true`(Esc = 关闭);**不设 `IsDefault`** —— 面板体里常有输入框,Enter 不该等于「关闭」。
- **验收(真机 + 测试双层)**:真机点「同意」→ 对话框消失 + `config.json` 写 `feedback_consent: true` + 进程存活 + 0 unhandled;`SMOKE_PROBE=dialog-close`(点确定 `Task=True` / 点取消 `Task=False` / 只关窗 `Task=False`)exit 0;`App/DlgCloseTests` 6 条(含 Alert 单按钮)。**红证据**:临时删掉 `Finish` 里的 `win.Close()` → 4/5 红;临时把 `Alert` 还原成 `Ask(..., cancel: null)` → Alert 那条红。
- **教训**:凡是「平台自带语义代劳了一步」的地方,移植时要显式问一句「这一步在新平台上谁做」。WinForms 图层的 `DialogResult` 是隐式副作用,换成独立 `Window` 后必须手动补,而**症状会伪装成「用户没作答」**(await 不返回 ⇒ 调用方超时/默认值),极难从表面现象归因。

### D-52 · 浮层里的隐式主题控件画不出来 = 宿主链断了:`Popup` 必须挂进页面树(R21b,2026-11-13,移植代理;主 agent 复核 + 真机复验)

- **事实**:启动页齿轮打开「启动配置」浮层后,**除 TextBlock 与外,实例 / 版本 / 用户 / Java / 内存滑块 / 分辨率输入框全部空白**(真机像素扫描:整行只剩 `×` 与 `4096 MB` 这类文字),而同一份 AppImage 的主窗口与设置页里同批控件完全正常。
- **根因(Avalonia 机制)**:隐式 `ControlTheme`(`FluentTheme` 里的 `{x:Type TextBox}` / `ComboBox` / `Slider`)走 **`TryFindResource`**,要沿「控件 → 逻辑/可视父链 → `TopLevel` → `Application.Styles`」查宿主;`MakePopup` 造的 `Popup` **从没挂进任何视觉/逻辑树**,它的 `Child` 继承不到宿主 ⇒ 模板为空、量出 0×0。反过来说:显式赋 `ControlTheme` 的控件(`Ui.Btn` / `Ui.Switch` / `Ui.Multi`)与走 `Application.GetResourceObservable` 的 `Res.Bind` **不需要**这条链,所以照常显示 —— **「显式主题画得出、隐式主题画不出」是宿主链断掉的指纹**,按这个指纹才定位到 `MakePopup`(全仓唯一的 `new Popup`)。
- **修法**:`MakePopup` 把 `Popup` 加进页面根面板(`Content is Panel host → host.Children.Add(p)`),并**在拿不到面板时记一条 WARN**——不许静默退化成「浮层又能点又空白」。一份改动覆盖启动页三个浮层。
- **不动布局的证明**:`Popup` 挂进树后由主窗口 `OverlayLayer` 承载,自身不占布局格。用**单变量对照**验:还原 `LaunchPopups.cs` / `SmokeRunner.cs` 到 `HEAD` 构建跑 4 次、装回修复版再跑 4 次,8/8 张 launch 页 `smoke.png` **逐位相同**(`070d6ad6682d6a86…`,564,149 B)。
- **真机观感变化(如实)**:浮层仍是独立的 override-redirect X 窗口(374×493),但控件挂在主窗口宿主链上;点浮层外 light-dismiss 正常关闭且那次点击照常落到被点的页签;按 `Esc` 仍不关浮层(沿用 R21 记录,未改)。
- **真机测试纪律(本轮踩出来的两条)**:1盒子是非 UTF-8 locale 时 `xdotool search --name '<中文>'` **静默返回空**(窗口明明在屏幕上)→ 改用 `--onlyvisible --name ''` 枚举 + shell `case` glob 做字节匹配;2点「非可聚焦区域」(浮层标题、设置页标签)**不会**让 TextBox 失焦 ⇒ 验证「离开输入框即落盘」必须点**另一个输入框**;3rsh 分片传输 **6 MB 会 `h2 protocol error`,2 MB 可用**。
- **教训**:把「控件画不出来」先当**样式/宿主链**问题查,不要先怀疑数据或可见性;取证方式用「同形控件 × 在树/不在树」的**单变量对照**(本轮的 A/C 与 B/D 两组),比在真机上反复点更早、更准地定住根因。

### D-53 · 本仓的 `.ps1` 有「必须留着 BOM」的:`tools/package.ps1` 掉 BOM 就会语法错(R21b,2026-11-13,主 agent 实测)

- **事实**:`tools/package.ps1` 是**带 UTF-8 BOM** 的(HEAD 首三字节 `EF BB BF`),而这不是历史遗留 —— Windows PowerShell 5.1 对**无 BOM** 的 `.ps1` 一律按系统 ANSI 码页解码;文件里的中文让字节流错位之后,末行的引号被吞进未闭合字符串,整份脚本从「**0 个语法错误**」变成「**18 个**」。实测三段:`[Parser]::ParseFile` 在 HEAD 上 **0**;同一份文件把 BOM 去掉后 **18**;把 BOM 放回去又回到 **0**。也就是说 **BOM 就是这份脚本能在 `powershell -File` 下跑起来的前提**。
- **怎么踩上的**:收尾时想给它补两行使用提示,用了编辑工具 —— 工具**静默丢掉了 BOM**(单独实测:一个 `EF BB BF` 开头的文件被编辑工具改一次后,首三字节变成 `41 41 41`,LF 与内容都没变)。结果脚本在 PS 5.1 下直接语法错,而 `git diff` 看起来只有「加了两行」。
- **规矩**:1需要 BOM 的文件(**现在只有 `docs/dev/PROGRESS.md` 与 `tools/package.ps1`**)只用**追加式**写入(`[IO.File]::AppendAllText` + `UTF8Encoding($false)`;追加不会碰文件已有的 BOM),或者改完**逐字节验首三字节**;2凡是被编辑工具动过的文件,收尾时都要回头对一遍 BOM 与 EOL —— 本轮把 8 个改动文件(3 个源码 + 1 个测试 + 1 个脚本 + 3 个文档)逐个与 HEAD 比过,确认一个都没掉;3`.ps1` 的编码风格别动:`tools/*.ps1` 保留 BOM,`_cmp/*.ps1`(辅助脚本,盒子/pwsh 两边跑)**一律纯 ASCII** —— 它们本来就没有 BOM,加中文反而会踩同一个坑。
- **验收**:`tools/package.ps1` 追加两行提示后,`ParseFile` 在 PS 5.1 默认解码下 **0 错**(UTF-8 显式解码也 0 错),`powershell -NoProfile -ExecutionPolicy Bypass -File tools/package.ps1 -SkipWin -SkipLinux` **exit 0** 且三行收尾提示都正常打印(中文不乱码 ⇒ 确实是按 UTF-8 解码的)。
- **教训**:「文件编码」这件事在 Windows PowerShell 5.1 上不是风格问题而是**可执行性问题**;而**编辑工具的静默规范化**(掉 BOM、可能还有 EOL)是这类问题的放大器 —— 结论不是「别用编辑工具」,而是「改完必须用字节级断言回查」,和文档追加时验 EOL 是同一套纪律。

### D-54 · `TaskStore` 的队列必须「锁 + 快照」:UI 线程遍历撞上工作线程增删就是 `Collection was modified`(R21b,2026-11-13,主 agent 在验收里抓到并修)

- **事实**:R21b 最终验收把 `dotnet test` 连跑两遍,第二遍炸了 —— 失败的是一条看起来完全无关的用例(`MultiPickImportTests.Catalog_ImportLocal_TwoFiles_ImportsEach`),异常 `System.InvalidOperationException: Collection was modified; enumeration operation may not execute`,栈是 `TaskStore.RunningCount` ← `TasksPage.Sync` ← `TaskStore.Handle` 的 `Emit` 回调。第一遍是绿的 ⇒ **概率命中的真竞态**,不是测试自身的毛病。
- **根因**:`TaskStore._rows` 是普通 `List<TaskRow>`,而它**同时被两条线程碰**:`Emit` 的设计本身说明「任务工作体跑在线程池上」(下载 / 安装 / AI 都在后台线程上 `Handle`),`Add` / `ClearFinished` / `Remove` 就地增删;UI 线程则在 `RunningCount` / `Rows` / `Newest` / `Get` 里遍历(任务角标、任务页、启动页任务卡都读)。`List<T>` 的枚举器只在「结构未变」时有效,撞上就抛。
- **这是参考版同款的缺陷**:Windows `Services/TaskStore.cs:9/13/15/17/27` 是**同一份无锁写法**(`Rows => _rows`、`RunningCount => _rows.Count(...)`),所以不是移植引入的回归;Linux 侧先修,参考仓库保持只读(记进 PARITY §6 第 11 行)。
- **修法**:`TaskStore` 加一把私有锁 `_gate`,`Rows` / `RunningCount` / `Newest` / `Get` / `Add` / `ClearFinished` / `Remove` 全部收进去;`Rows` 改为返回 **`ToArray()` 快照**(调用方遍历期间不再受增删影响;`.Reverse().ToList()` / `.Count` / `Assert.Contains` 这些既有用法语义不变);`Emit` 一律放在**锁外**(不持锁去碰调度器)。顺带把 `TaskRow.Append` 的 `StringBuilder` 用行内锁护住,新增 `LogText` 快照属性 —— 页面原来是 `row.Log.ToString()`(UI 线程)撞工作线程的 `Append`,同一类问题、更隐蔽(`TasksPage` 两处改走 `LogText`)。行内标量(`Status` / `Speed` / `Progress` / `Finished`)不动:字符串引用与 `double` 在 x64 上写入原子,读到的只是「旧值或新值」。
- **红/绿证据(单变量)**:新增 `TaskStoreTests.Concurrent_Mutations_And_Reads_Do_Not_Throw`(4 工作线程 × 120 轮 `task_added → progress → log → finished → Remove`,UI 线程同时循环读角标 / 快照 / `Newest` / `Get` / 每行 `LogText`)。把 `TaskStore.cs` **单独还原**到改动前(只补一个 `LogText` 转发属性让它能编译):**3/3 红**,全是 `Collection was modified`,栈顶落在 `TaskStore.Get` ← `Handle`;装回加锁版:**3/3 绿**(每次约 110 ms);全量 `dotnet test` **连跑 3 遍全绿** 404 = 403 通过 + 1 跳过 + 0 失败(上一轮基线 403 = 402 + 1)。
- **踩到的第二个坑(记下来免得再上当)**:`Copy-Item` 会**继承源文件的 LastWriteTime** —— 把备份拷回来得到的文件可能比上一次构建还旧,MSBuild 判定「最新」直接跳过编译,`dotnet test` 于是仍在跑旧 DLL(症状:加锁版还报同一处 `FirstOrDefault`,而该行源码早已不存在,差点让我把「红」当成「绿跑不过」)。规矩:改完源码把 LastWriteTime 置为当前时间(或 `-t:Rebuild`)再验;**判断在跑哪份代码要看异常栈的行号/符号,不能只看命令成功**。
- **教训**:「UI 线程读、后台线程写」的进程内共享集合,必须是**锁 + 快照**两件套;测试里出现一次这类异常别当「偶发」放过 —— 它离产品里的崩溃只差一次真的下载任务。另外:**一次绿不等于稳**,连续两遍/三遍才看得出概率性缺陷。

### D-55 · 没被执行过的分支就是没验证过的分支:`package.sh` 的 linuxdeploy 分支自 M3-C2 起就是坏的(R21b,2026-11-13,主 agent 在盒子上真跑一次才发现)

- **事实**:`tools/package.sh` 从 M3-C2 写下来起,AppImage 那一段(`linuxdeploy --appdir dist/TipCL.AppDir --desktop-file=tipcl.desktop --icon-file=tipcl.png --output appimage`)**从来没有被真正执行过** —— 本地不是 Linux、盒子上没有 dotnet,所以一直只有「注释里那串手工命令」在真机上被用过。R21b 收尾时给脚本加了 `--appimage-only`(跳过 publish,用现成的单文件组装),第一次在盒子上真跑:
  `linuxdeploy` 一路走到最后一步,然后 `ERROR: No such file or directory: tipcl.png`,**exit 1**。
- **根因**:脚本是 `(cd dist && "$LD_BIN" …)` 之后才调 linuxdeploy 的,而 `tipcl.desktop` / `tipcl.png` 被放在 `dist/TipCL.AppDir/` 里 —— 相对 `dist` 根本不存在。手工那份命令之所以能成,是因为它是从 AppDir 的**父目录**跑、并且写的是 `TipCL.AppDir/tipcl.desktop`(见 `_cmp/box/r22-assemble.sh`)。
- **修法**:两处调用(直接跑 + extract-and-run 后备)与「未检测到 linuxdeploy」时打印的命令,全部改成 `TipCL.AppDir/tipcl.desktop` / `TipCL.AppDir/tipcl.png`(注释里的出包命令同步改成 `dist/TipCL.AppDir/...`)。
- **验收**:盒子上 `bash tools/package.sh --appimage-only` → **exit 0**、`linuxdeploy` 末尾 `Success`、产物 `dist/TipCL-linux-x64.AppImage` = **38,967,800 B**(与归档件同尺寸)、随后裸 FUSE `--smoke` **exit 0** / `smoke.png` 574,566 B / **0 WARN 0 ERROR**;本地用假 linuxdeploy 把四条路径(直接成功 / 失败→extract-and-run / 缺单文件 / 坏参数)也各跑了一遍。
- **教训**:1**文档里、脚本里写下的命令,必须至少照着跑通一次** —— 「代码写了」和「命令可执行」是两件事,而这类缺陷只会以「照抄命令能成、跑脚本不成」的形式藏在缝隙里;2**给一条从没跑过的分支加一个「我能跑它」的入口(这里是 `--appimage-only`),本身就是一种验证手段**;3反过来,凡是「只在某个环境里才走得到」的分支,记得把它变成**在任何环境都能被跑到**的形状(拆参数、分离 publish 与组装),否则它永远是「看起来有」。



### D-56 · 行内码底色与链接悬停态:「Avalonia 的 `Run` 没有 `Background`」这句前提是**错的**,以抓帧为准(R21c,2026-11-13,子代理改、主 agent 复核 + 红绿复跑)

- **被推翻的前提**:P5 的代码注释与 PARITY §9.5、D-22 第 2 条都写着「Avalonia 的行内不支持背景色(`Run` 无 `Background`)」,据此把行内码退成「等宽 + 主题色」。收口这条欠账时实测:**Avalonia 11.3.2 的 `TextElement` 有 `BackgroundProperty`**(`Run` 是 `Inline` → `TextElement`),**而且真会被画出来** —— 无头 Skia 抓帧数像素,改动前整帧里 `B.Hover` 像素 **0** 个、挂上绑定后 **100+** 个。参考版 WPF 本来就是这么做的(`Pages/Ai/MdView.cs:340`:`SetResourceReference(TextElement.BackgroundProperty, "B.Hover")`),所以最终实现与参考版是**同一个属性、同一个键**。
- **为什么不用 `InlineUIContainer` 包 Border**(那条路能做出圆角药丸,子代理先做通了才换掉):`InlineUIContainer` 里的控件被 `TextLayout` 按**无限宽** measure、再按 natural 尺寸 arrange,320 宽段落里 80 字符的长标识符外壳宽到 **536 px 并被裁掉**,而且它不参与折行。`Run` 的底色只画、不参与布局 ⇒ 段落行距与折行行为与改动前**逐位相同**(用例:`InlineCode_BackgroundDoesNotAffectLayout`:摘掉底色后 `DesiredSize` 一字不差、行距仍是 22、长行内码不把段落撑宽)。
- **链接悬停态**:参考版用 WPF `Hyperlink` 自带 MouseOver 变色,这边手挂 `PointerEntered` / `PointerExited`,在 `B.AccentText` ↔ `B.Accent` 之间换前景色(两套主题下都有变化、都还留可读对比)。**关键细节**:用「重新挂 `Res.Bind(...)`」而不是直接赋画刷 —— 实测重挂会顶掉旧绑定,因此离开悬停时能干净回到主题色,而不会把浅色画刷钉在深色主题里。R17 的三条行为(手型光标 / URL tooltip / 点击开浏览器)未动,并有用例锁住。
- **红/绿证据(主 agent 独立复跑)**:把 `run[!TextElement.BackgroundProperty] = Res.Bind("B.Hover");` 这一行摘掉 → `--filter ~MdView` **3 失败 / 7 通过**(两条 `Assert.NotNull() Failure: Value is null` + 像素用例「只数到 0 个 #F2F2F2 像素」);装回 → **10/10 通过**。全量 `dotnet test` **连跑 2 遍:409 = 408 通过 + 1 跳过 + 0 失败**(上一轮基线 404);Release 构建 0 CS/CA(只 2 条 NU1900 镜像噪声);`SMOKE_PAGE=ai` 冒烟 exit 0 / 0 WARN 0 ERROR。
- **教训**:1**「平台不支持」这类结论必须落到可复核的取证上** —— 这里的正确取证是「抓帧数像素」,而它当场把一句流传了两轮的前提推翻;写进文档的平台限制尤其要标清「当时是怎么验的」,否则它会变成一个不再被质疑的借口(D-22 第 1 条「链接不可点」当年也是同一个毛病的反面:那条是**被推翻后落实了**,这条是**从一开始就错了**);2**视觉改动的验收要钉住「不动布局」这一侧**,否则「看起来更好了」可能在别处把折行改坏;3同一族功能(行内码 / 链接)用**同一条取证套路**(抓帧 + 主题键断言 + 布局不变断言)比逐个手工点更早发现问题。

### D-57 · 权限档位要「告知模型」:补上 `PermissionNote`,并且只补告知这一面(R21d,2026-11-13,子代理改、主 agent 复核)

- **事实**:参考版会把当前档位写成一句话注入系统消息(`Core/Launcher/Ai/Permission.cs:256-276` 的 6 句;消费点 `Agent.cs:348` / `:368`),而 Linux 侧从 R19 起只做了「裁决 + 理由 + 拒绝文案」那一面 —— 模型**不知道**自己处在哪个档位。缺这一面会把模型推向两种坏行为:该直接动手时反复问、被拒之后换个工具名重试同一件事。
- **做法**:1把档位归一化从 `ToolRunner.Mode` 里**原样提出**成 `public static string NormalizeMode(object?)`,裁决 / 提示 / 自检共用一份(**不造第二个真源** —— 两个真源一定会漂);2`PermissionNote(mode, dontAsk)` 用 `switch` 与参考版 6 分支逐字对位,核对方式是**从参考仓源码正则抽字面量再比 SHA256**(6/6 相等),**不是**照着渲染出来的文本抄(读工具会把全角标点显示成半角,照抄必错);3插入点 = `AiAgent.SystemMessage` 里「运行时上下文之后、长期记忆之前」(参考版是三条独立 system 消息,Linux 侧向来合并成一条,位置对位);`AiFixView` 的崩溃修复会话抽出 `FixSystemMessage` 同位置注入(抽成方法也是为了让「位置」可测)。
- **只补告知、不动裁决**:`Decide` 的裁决、理由文案、拒绝文案一律未动(D-48 冻结),并专门有一条用例锁住「同档位下裁决与本轮之前一致」。
- **两处如实登记的偏离**:1「不询问」在 Linux 是**独立开关**而非档位名(D-48),所以那句 dontAsk 只在「开关打开 && 档位不是 `yolo` / `plan`」时使用,其余档位保持原句;2**别名档位只影响提示文本、不影响裁决** —— 参考版的归一化结果**也用于裁决**,而 Linux 的裁决只认本地五档,别名走默认分支 = 每次问 ⇒ 只有手改配置或 Windows 迁来的配置才会「提示与裁决不一致」。修它必须让 Linux 裁决也认别名 = **改裁决**,没批之前不做(已记进 PARITY §9.4)。
- **附带保留的口径**:`ai_confirm_writes` 刻意不读(裁决不看它,读了就会与真实裁决对着说);子代理路径(`AiAgent.cs:404` 强制 plan)读到的是用户配置档位而不是它自己的 plan 档 —— 与参考版同源(读 settings),未改。
- **验收(主 agent 独立复跑)**:6 句 6/6 SHA256 与参考版相等;全量 `dotnet test` **416 = 415 通过 + 1 跳过 + 0 失败**(基线 409);`--ai-selftest` **54 = 52 + 2** exit 0;Release 构建 0 CS/CA(仅 2 条 NU1900 镜像噪声);`SMOKE_PAGE=ai` 冒烟 exit 0 / 0 WARN 0 ERROR;五个改动文件均 UTF-8 **无 BOM / LF**。
- **教训**:1**「模型可见文本」的对位必须用脚本抽字面量比哈希** —— 这是唯一能保证「逐字」的办法;2同一份语义只能有一个归一化入口,把它提出来给裁决与提示共用,是「告知」与「执行」不漂的前提;3「只补告知、不动裁决」这种边界要**用一条锁裁决的用例**守着,而不是写在注释里。

### D-58 · 裁决与「告知」必须同源同序:补别名档位、并把「只看不动」挪到规则之前(R21e,2026-11-13,子代理改、主 agent 复核与补刀)

- **背景**:R21d 补上 `PermissionNote` 后暴露出两处「告知」与「裁决」不一致:1参考版 `PermissionMode.Values` 的 10 档里,Linux 裁决只认 `yolo` / `plan` / `acceptEdits` 三档,`auto` / `autoEdit` / `build` / `edit` / `bypassPermissions` / `dontAsk` 全落默认分支(每次问)⇒ 手改 config 或从 Windows 迁来的配置会出现「提示说会直接执行、实际每次弹确认」(用户批准后本轮拉平);2**参考版把 plan 判断放在规则之前**(`Permission.cs:186-190`:`if (mode == "plan" && !readonly) return deny`),Linux 把规则放在前面 ⇒ **一条 allow 规则能把「只看不动」压过去**。
- **做法**:1`Decide` 的档位 switch 按参考版逐条对位(`yolo`/`bypassPermissions`→allow「免确认模式」;`auto`/`acceptEdits`/`autoEdit`→除 `delete` 外 allow;`build`→除 `delete`/`launch` 外 allow;`edit`→只放行 `write_local`;`dontAsk`→deny),理由文案与参考版**逐字**相同(核对方式:脚本从两仓源码抽 `(裁决, 理由)` 字面量做集合比对,Linux 16 条全部能在参考版里找到);2在 `DecideRaw` 开头加「plan 硬停」(非只读直接拒),switch 里的 plan 分支保留为兜底;3`McpVerdict`(Linux 独有的一支)把 `bypassPermissions` 与 `yolo` 同等放行,并注明这是 Linux 自定。
- **没动的**:`RuleFor` 与 `readonly` 两步的相对位置(参考版规则在 readonly 之后、Linux 在之前,实测两者对最终裁决无差别)、`ApplyDontAsk` 独立开关、`PermissionNote` 6 句、面板可选档位集合(仍 5 档)。
- **验收**:别名用例 **红 8/10 → 绿 10/10**;plan 硬停用例(我加的)在主 agent 手上**红 1/1 → 绿**,全量 `dotnet test` 连跑 2 次 **431 = 430 通过 + 1 跳过 + 0 失败**;Release 构建 0 警告 0 错误;`--ai-selftest` 54 项 exit 0。
- **教训(这一轮真踩了)**:改「模型可见/用户可见的文案」时,**必须从源文件的字节里取那句话**,不能凭 `read` 看到的字符照打 —— `read` 会把全角标点渲染成半角,肉眼一模一样、`Assert.Equal` 却报「Expected 与 Actual 看起来相同」。我插的那句 `plan` 理由就是手打成了半角逗号,被既有用例当场抓住(同理,子代理的测试期望也先红过一次)。已记规矩:**文案常量只有一处真源,别处一律引过去**。

### D-59 · 静默 `catch` 是缺陷放大器:一个字段类型错掉,整块功能无声消失(R21e,2026-11-13,真机验证发现,子代理修、主 agent 复核)

- **事实**:真机上「下载页 → 数据包 → 装进存档」的下拉**永远打不开**,而数据包本身能装(只是不进存档)。链路四步:`list_saves` 的 `mtime` 是 **JSON 数字**(Core `LocalFs.MTimeInt` → `long`)→ `CatalogModels.SaveRow.Mtime` 声明成 **string** → `Api.Coerce`(序列化再反序列化)抛 `JsonException` → **被一条裸 `catch { return null; }` 吞掉** → `TryCallAsync` 回落空列表 → `CatalogPage` 的 `if (saves.Count == 0) return extra;` 提前返回。
- **为什么要记一条决策**:1它**在任何平台都可能存在**,却因为静默而只在真机上「点一下」才露出来(页面表现得像「这台实例没有存档」);2日志里**一行都没有**:`TryCallAsync` 自己那条 WARN 从来没机会跑,因为 `Coerce` 先把异常吃掉了 —— 这是**可观测性缺口**,不是单个字段的手误;3这是 PARITY §6 第 1/2 行同一类(「POCO 形状与后端返回不一致 → 界面静默空掉」)的第三例,说明这类缺陷值得一条**通用**处置。
- **处置**:1`SaveRow.Mtime` 改成与真实返回一致的**数字**类型(数字字符串也能接住 —— `JsonOpts` 开了 `AllowReadingFromString`,但那只解决「字符串→数字」,**不解决「数字→字符串」**,这正是原缺陷的成因);2`Coerce` 的裸 `catch` 改成记录 `AppLog.Warn($"API 结果转换失败({target.FullName}): {类型}: {消息}")` —— 以后同类失败一眼能定位到字段(`JsonException` 会直接点名 `$[0].mtime`);3新增 5 条用例:钉 Core 契约(`mtime` 是数字)、`TryCallAsync<List<SaveRow>>("list_saves")` 必须非空、`CallAsync` 抛异常那条路、下拉判定那步的非空分支、以及「转换失败必须留日志」。
- **红/绿**:加日志但**不改**字段类型时 `--filter ~CatalogSavesCoerceTests` **红 3/5**(失败信息里带 `JsonException ... Path: $[0].mtime`);改类型后 **5/5 绿**。
- **教训**:1**「转换失败一律静默」是一条比任何单个字段都值钱的缺陷源** —— 页面拿到默认值,用户看到空白,开发者看不到日志,三者都不知道彼此存在;2POCO 与后端返回的**形状**要有契约用例钉着(`mtime` 是数字这件事以前没有测试守),这类「形状漂移」在移植项目里尤其容易发生(照参考版的 POCO 抄,而参考版的后端与本地后端未必同形);3**真机点一下**的价值在这一轮被反复证明:两条 P0(R21b)、这条下拉、以及 GTK/managed chooser 的误判,全都是「无头全绿但真机不对」。

### D-60 · 产物归档必须跟着代码走:文档里提「最终产物」一律带 sha256(R21f,2026-11-13,主 agent 自查发现)

- **事实**:R21b 归档的 `dist/TipCL-linux-x64.AppImage`(sha256 `1176a917…`)是**那一刻**的代码;此后 R21c(Markdown 行内码底色 / 悬停)、R21d(`PermissionNote`)、R21e(别名档位 / `plan` 硬停 / 存档下拉缺陷)**都改了 `src/`**,而归档件一直没重打 —— 于是文档里反复出现的「最终产物」其实不含这三轮修复。收尾时发现并按正确流程重打了一遍:`tools/package.ps1 -SkipWin`(本机发布)→ 盒子 `tools/package.sh --appimage-only`(组装)→ 裸 FUSE 冒烟 → rsh 分片拉回本地归档。
- **新产物**:38,967,800 B,sha256 `42bce41e1068a0f645207019c4634b78ab8f5536f10f873b17a4b73862471691`(与旧件**同尺寸** —— AppImage 的大小由内容与 squashfs 压缩决定,不同代码完全可能同尺寸,所以**「大小一样」不能当验货**,只有 sha256 算数)。
- **规矩**:1**改完 `src/` 就重打产物**(至少在自己宣称「最终」之前);2文档与提交信息里提到产物,**一律带上 sha256** —— 只写「最终产物」四个字,那句话会随着下一轮代码变更而过期;3重打之后要**再跑一次裸跑冒烟**(组装环节本身也会变);4归档件的 sha256 与 `git rev-parse HEAD` 应当能对上(同轮记录在案)。
- **教训**:「测试绿了」与「产物是这一版」是两件事。这一轮的收获正是这条流程纪律:**验收对象必须是被交付的那份二进制**,而不是「上一次构建出来的那份」。

### D-61 · 共享缓存文件是跨用例耦合的温床:`NewsTests` 偶发失败的真根因(有一条「留缝隙」的修法)(R21f,2026-11-13,主 agent)

- **现象(断断续续抓了三轮才定住)**:`Core.NewsTests` 里两条「坏缓存 / 缺缓存必须是空」的用例在**全量**跑里偶发失败(今天 6 次全量里红过 2 次,先后是 `Fetch_WhenSourceUnavailable_FallsBackToCacheThenToEmpty` 与 `LoadCached_MissingOrBrokenFile_ReturnsEmpty_WithoutThrowing`,失败信息都是「Collection was not empty」并列出 **5+ 条**,明显是**真实的新闻行**);而**单独跑本类 5/5 全绿**。
- **根因(这次有证据)**:启动页那条「线上新闻」是**后台 fire-and-forget**:`LaunchPage.cs:885` → `fetch_news` → `Api.cs:502` → `News.Fetch()`,成功就 `WriteCache` 写 `<ROOT>/cache/news.json` —— 而 `NewsTests` 用的**正是同一个文件**(同一个进程、同一个 `TestIsolation` 临时 ROOT)。于是建过启动页的那批 A 类用例,可能在任何时刻把真实新闻写进这个文件,把「缓存必须是空」的断言踩成非空。所以它不是「网络抖动」也不是断言写错,而是**共享可变文件 + 后台写者的跨用例耦合**。
- **修法(留一条缝隙,而不是把断言放松)**:`News` 增加 `public static string CachePathOverride`(留空 = 默认 `<ROOT>/cache/news.json`),`CACHE` 优先返回覆盖值 —— 与仓库现成的 `MdView.UrlOpener` 是同一个套路(生产留默认、测试替换)。`NewsTests` 在构造时把缓存指到**自己的私有临时文件**,`Dispose` 还原并删除;另加一条**隔离性守卫**用例:断言本类用的**不是**默认那份缓存(默认值用「临时摘掉覆盖」的方式取,避免短路径/长路径表示差异误判)。**没有**动那两条断言、也没有动产品语义。
- **验收**:`--filter ~NewsTests` **8/8 绿**;全量 `dotnet test` 连跑 **4 次全绿**(修前 6 次里红 2 次)。
- **教训**:1「用例单独跑绿、全量跑偶发红」几乎总是指向**共享状态**,而**后台 fire-and-forget 的写者**是最难找的一类(它不在被测代码路径上,而是被别人间接触发);2这类问题的正确修法是**把共享资源变成可注入的私有资源**(留缝隙),而不是给断言加重试或放宽 —— 后者只是把缺陷藏起来;3抓到「5+ 条真实新闻」这种**内容特征**比单纯看「非空」更快指向写者。

### D-62 · 未观察任务异常要分流,但只放行「已知的无害」:判定收窄、留痕、其余照旧(R21g,2026-11-13,主 agent)

- **背景**:R21b 真机会话里,盒子的 XFCE 没有 `com.canonical.AppMenu.Registrar` 这个 DBus 服务,而 Avalonia 的 X11 / FreeDesktop 集成**每开一个新窗口**都会去注册它 ⇒ 一次会话落了 **24 条**同一条消息的 `unhandled(Task)`(`AggregateException` 里包 `Tmds.DBus.Protocol.DBusException: ServiceUnknown`)。它不动进程、不影响功能,却把「0 unhandled」这个信号**彻底淹掉** —— 那条信号本来是发现真问题的第一道雷达。
- **处置**:`AppLog` 的 `TaskScheduler.UnobservedTaskException` 处理器里加一条**收得很窄**的分流:`IsBenignDesktopNoise(ex)` 要求 1是 `AggregateException`;**2每一个内层异常的类型名都等于** `Tmds.DBus.Protocol.DBusException`;**3消息里同时含 `ServiceUnknown` 与 `com.canonical.AppMenu.Registrar`。三者全满足才降级:**只记一条 WARN**(带完整原因,「后续同类不再记」),其余任何未观察异常照旧 ERROR。类型用**字符串比类型名**,不引用 `Tmds.DBus` —— 那是 Avalonia 的传递依赖,不该为了让日志降噪而硬绑一个我们并不直接使用的包。
- **为什么不干脆吞掉**:1留一条带原因的 WARN,排查时还能看到「这台机器缺 AppMenu 服务」;2只记一次是防刷屏,不是防记录;3口径收窄到「类型 + 两条消息片段」,任何别的 DBus 失败(比如真正的连接问题)仍会被当 ERROR 报出来 —— 「宁可多报,不可漏报」。
- **验收**:负例用例 5 条(普通异常 / 形状像但类型不对 / 混合 `AggregateException` / 缺消息片段 / null)全绿;**正向分支本轮没能复现**(两次真机会话,含连开 16 个窗口 + 等 90 秒,日志里 `unhandled` / `WARN` / `ERROR` 全 0)⇒ 这一侧**只有代码与负例支撑,如实记为未验证**;上一轮那 24 条的现场无法按需复现。改动保守:匹配不上时行为与改动前一致。 (补记,同日 R21h):这条**正向分支后来抓到了真机证据** —— 子代理在同一台盒子上跑「存档管理 chip」会话时,应用日志里出现且**只出现一条** `[WARN] unhandled(Task) 已知无害(桌面缺少 AppMenu 服务,后续同类不再记):System.AggregateException: … org.freedesktop.DBus.Error.ServiceUnknown: The name com.canonical.AppMenu.Registrar was not provided by any .service files ---> Tmds.DBus.Protocol.DBusException: …`,而该会话**没有**再出现任何 ERROR 级的 unhandled ⇒ 「按类型+消息精确匹配后降级成一条 WARN」这条分流**真的生效**了(此前两次会话没复现,是因为那两次里这条 DBus 失败压根没发生,不是过滤没命中)。
- **教训**:1**「无害的已知噪声」要按「已知」的粒度放行** —— 一旦放宽成「DBus 异常都放过」,真正的 DBus 故障就会被静默;2降噪要**留痕且只留一次**,否则等于把一种刷屏换成另一种;3没有真机证据的分支**必须写成「未验证」**,不能因为「代码看起来对」就当它成立(这一轮的诚实清单里,它是唯一还挂着「未验证」的正向分支)。

### D-63 · 出包与分发:留 `dotnet publish`、补 CI 与 `.deb`,**不**引入 Velopack 这类打包框架(R21h,2026-11-13,主 agent,回应「跨平台打包工具是不是更好」)

- **问题**:有人问「跨平台打包工具(Tauri bundler / Velopack / dotnet-packaging / Squirrel / Flatpak 之类)是不是比我们现在的方案好」。
- **先摆事实**:我们现在的「打包」是三段 —— 1`dotnet publish -r <RID> --self-contained -p:PublishSingleFile=true`(这**本身就是 .NET 的跨平台打包正主**,任何机器上交叉编译出各平台单文件);2装壳(linuxdeploy → AppImage;Windows 就是 zip 绿包 + `.desktop` 快捷方式链);3分发/更新(自研读 `update_url` 检查,**无**安装器/签名/CI)。真正难受的不是格式,而是**编排**:两台机器手工搬、AppImage 只能在 Linux 上组装、产物哈希靠人盯。
- **决策**:1**保留 `dotnet publish` 作为编译与发布的唯一入口**(没有哪个工具能替代它,其他工具都是在它的产物外套一层);2**补 CI**(`.github/workflows/ci.yml`:三任务、出包逻辑复用仓库脚本、出包后必跑冒烟)—— 这是本案性价比最高的一步,且**不引入任何运行时依赖**、不偏离参考版;3**补 `.deb`**(`tools/deb.sh`,纯 `dpkg-deb`,零新依赖)—— 让 Debian/Ubuntu 用户「装进系统、菜单里有、能卸载」;4**明确不引入 Velopack / Squirrel / MSIX / Flatpak / Snap / Native AOT**。
- **为什么不上 Velopack 这类**:它真正多给的是「安装器 + 增量自动更新(delta)+ 渠道/回滚」。代价:1应用要引一个 NuGet 包并把更新链从自研 `update_url` 换成它 —— 而 `update_url`/`auto_check_update` 是**参考版就有的键**,换掉要么二选一要么并存,属架构变更;2它的 Linux 产物形态与「我们已经在真机上验过 AppImage 裸 FUSE 能跑」这条既有事实需要重新验一遍;3本项目对「自带 Skia + 要下 JVM + 到处写文件」的启动器,Flatpak/Snap 的沙箱摩擦大于收益;4AOT 会重走反射/绑定风险(项目刻意不 trim)。**换句话说:先要的是「出包不费劲、用户装得像软件」,不是「自动更新」;等真的需要增量更新再上,那时它是一个独立决定,不是顺手引入。**
- **验收**:`.deb` 在盒子 Ubuntu 24.04 上**装(exit 0)→ 装出来的 `tipcl --ai-selftest` 54/54 → 卸(exit 0)、文件与 dpkg 记录都干净**;`tools/package.sh --deb` 与 CI 的 `.deb` 步骤都指向同一个脚本;脚本自身的 SIGPIPE 假失败已修(见 PROGRESS R21h)。
- **教训**:1**「打包工具」这个词把两件事混在一起了 —— 编译/交叉编译(.NET 已经解决)与安装器/更新器/发行格式(我们缺的是这个)**;分清楚之后,「换不换工具」就变成了「要不要安装器与自动更新」,而这个问题有明确答案(现在不需要);2**编排的收益往往大于格式的收益**:同样一笔工夫,CI 流水线带来的可复现性远大于再支持一种包格式;3凡是我们自己写的脚本(哪怕是几行 `dpkg-deb` 包装),**必须在真机器上真跑一次** —— 这一轮它立刻暴露出一个会让 CI 直接红的假失败。

### D-64 · 动画的延后回调必须自己兜住「收尾期异常」:未被观察的任务异常会把整个进程带走(R21i,2026-11-13,主 agent,在 Linux 上跑测试发现)

- **事实**:在 Linux 盒子上第一次真跑 `dotnet test`,跑到一半宿主直接崩(`The active test run was aborted. Reason: Test host process crashed`),应用日志里是
  `[ERROR] unhandled(Task)` → `AggregateException: Unable to locate 'Avalonia.Animation.IGlobalClock'`,栈顶落在
  `TipCL.App.Common.Motion.<>c__DisplayClass4_1.<FadeIn>b__1()` → `Avalonia.Media.TranslateTransform.set_Y`。
- **机制**:`Motion.FadeIn` 用 `DispatcherTimer.RunOnce` 在 220 ms 后写 `el.Opacity = 1; translate.Y = 0`。如果这一刻
  Avalonia 的平台/服务定位器**已经拆掉**(窗口关了、会话收尾、测试结束),这次写值就抛异常;抛在定时器回调里 ⇒ 没人接 ⇒
  **未被观察的任务异常** ⇒ 终结器线程重抛 ⇒ **进程终止**。真机运行期不会走到这里(那时平台还活着),但"关窗瞬间正好有一个待跑的淡入"
  在真机上同样可能发生,后果是崩溃而不是一条日志 —— 这不是测试专用问题,是收尾期的健壮性问题。
- **处置**:`Motion` 里三处延后回调(`FadeIn` 带位移 / 不带位移 / `FadeOut` 的 `done`)统一走新的私有
  `Later(TimeSpan delay, Action body)`,内部 `try/catch` + 一条
  `AppLog.Warn("动画收尾回调在平台拆掉之后触发,已忽略: " + 类型 + ": " + 消息)`。口径与 D-62 一致:**能识别、可解释、
  留一条痕**,不升级成崩溃;也不静默吞掉(日志里有那条 WARN)。
- **为什么不"在测试里关掉动画"**:那只会把这条收尾竞态藏起来,真机上的同一个窗口依然存在;而且 `Motion` 的行为是被
  PARITY 记录在案的特性(冒烟帧不受入场动画影响那一条就是靠它)。修在源头上,测试才是"顺便被修好"。
- **验收**:修前整批跑到 148 条宿主崩;修后同一批跑满 440 条(宿主不再因这条崩,日志里对应两条变成
  `[WARN] 动画收尾回调在平台拆掉之后触发,已忽略`)。**如实说明**:修掉这一条之后仍然会崩,那是另一回事(见 D-66 的 OOM),
  两条互相独立。
- **教训**:1**"未被观察"不等于"无害"** —— 在 .NET Core 上它可以直接终止进程,而线上表现只是"启动器偶尔自己消失";
  2**收尾期是最容易被忽略的执行窗口**:定时器、回调、后台任务都可能在平台已经拆掉之后才轮到;
  3一条 `try/catch` + 一条 WARN 的成本,远低于一次"进程无故退出"的排查成本。

### D-65 · 启动页「用户」用真实账号下拉 + 启动前闸门:补齐参考版 `AccountGate`,**不**保留「自由文本框 + 报错」的做法(R21i,2026-11-13,主 agent)

- **缺口来源**:在 Linux 上真跑测试时发现参考版有一件 Linux 侧没有的东西 —— `Services/AccountGate.cs`
  (`Pages/LaunchPage.cs:873/1287-1295` 用它填账号下拉、启动前 `EnsureAsync`)。Linux 侧此前是
  `private readonly TextBox _user = UiClass.Input("Player")`:一个**自由文本框**、**没有闸门**。
- **两个后果**:1手输的名字必须与「账号」页里已有账号**逐字相同**才能启动,否则启动链报
  `账号不存在: X`;2一个账号都没有时点「启动」只会拿到 `启动游戏前请先创建一个离线用户(「账号」页 → 添加离线账号)` ——
  而这句话指向另一个页面,用户在这个界面上**没有一条能直接往下走的路**。参考版的闸门正是为这一刻准备的。
- **决策**:按参考版补齐,而不是"保留文本框 + 把报错说清楚"。
  - **"用户"换成真实账号下拉**(`UiClass.Combo()` + `AccountGate.ListAsync()`),位置与参考版同一处
    (`UiClass.Field("用户", _user, labelWidth: 58)`);排除哨兵名「离线模式」、当前账号排最前 —— 与参考版
    `orderby Active descending` 同口径。
  - **启动前过闸门**:`LaunchAsync` 里 `await AccountGate.EnsureAsync(_user.SelectedItem as string)`;
    返回 `null` = 用户取消了创建 ⇒ **这一次不启动**(与参考版 `if (account == null) return;` 一致);
    建好了就把下拉补齐再继续。
  - **闸门本体** `src/TipCL.App/Common/AccountGate.cs`:`IsSentinel` / `ValidName`(1–16 字符、不含空白)/
    `ListAsync` / `EnsureAsync`(选中还在 → 否则列表第一个 → 都没有就建)/ `CreateOfflineAsync`
    (提「创建离线用户」:名字 + 默认皮肤 默认/Steve/Alex + 「创建并继续」;名字不合法就提示后重问)。
- **为什么不"只是把自由文本框留着、出错时提示去账号页"**:那不是移植,是把参考版的一条**主动补救**换成一条**被动报错**;
  用户在最常见的首次启动场景(装完就想开游戏)会直接撞墙。改控件类型的成本很小(就在浮层里一格),收益是
  "从零开始也能一次走到启动"。
- **可测性**:对话框做成**可注入的一步**(`AccountGate.Prompt`,默认走真对话框;测试注入假实现,不弹窗),
  与仓库既有的 `MdView.UrlOpener` / `PageLayoutIO.SaveFileDialog` 同一套做法 —— 否则"没账号 → 建号"这条最关键的
  分支在测试里根本走不到。
- **验收**:`dotnet build -c Release` 0 警告 0 错误;6 条用例(名字口径 / 名单排除哨兵且当前账号最前 / 已有账号不弹窗 /
  注入对话框建号且真落库(type=offline)/ 取消返回 null 且不建号 / 选中账号已失效时回退到真账号)全绿;
  `SMOKE_PROBE=popup-theme` 的 B 组**10/10** 拿到隐式主题与尺寸(「用户 ComboBox」从 0×0 变 276×32),
  探针整体 `POPUP-THEME OK`。
- **教训**:1**"参考版有、我们没有"的东西,只有在动手对照时才看得见** —— 这条不是编译错误、不是测试红,是**行为差异**,
  靠"跑一遍测试"和"逐文件对照"才浮出来;2移植的判据是"用户能不能走完这条路",不是"代码看起来差不多";
  3凡是"要弹窗才能继续"的分支,从一开始就该留注入点,否则它永远测不到。

### D-66 · 测试分两批跑:单宿主跑到 5 GB 被内核 OOM 杀是实测边界;根因未定位就如实记成「已规避 + 已量化」(R21i,2026-11-13,主 agent)

- **事实**:在 8 GB 的盒子上把 440 条测试塞进**同一个测试宿主**时,宿主 RSS 以约 200 MB/s 线性增长 ——
  2s 250 MB → 12s 936 MB → 27s 3600 MB → 43s **5.07 GB 被杀**;`dmesg` 给出定性:
  `oom-kill: ... global_oom ... task=dotnet,pid=164126` / `Out of memory: Killed process 164126 (dotnet) ... anon-rss:4936736kB`。
  VSTest 的报错文案只是 `Test host process crashed`,**看起来像代码崩溃,其实是内核杀进程** —— 这一条差点被误判。
- **分批实测**:`FullyQualifiedName~TipCL.Tests.App` = 239 通过、峰值 **0.43 GB**、10 s;
  `FullyQualifiedName!~TipCL.Tests.App` = 200 通过 + 1 跳过、峰值 **0.43 GB**、9 s。两批合计 440,全绿。
- **决策**:CI 的 `test` 步骤(ubuntu + windows 矩阵)与盒子验收都改成**两批**,理由写在 `ci.yml` 的注释里
  (GitHub 的 `ubuntu-latest` 也是 7 GB 级,不给这 5 GB 的边界留偶发红的隐患)。
- **不写成"已解决"**:增长**根因没有定位到具体代码**。可见的形状是"按时间线性、与用例数不完全成正比",性质上像
  Avalonia 无头会话每派发(`HeadlessUnitTestSession.Dispatch` 每次都 `AppCompat`/`SetupUnsafe` + `Dispatcher.ResetForUnitTests`)
  的累积开销,但**没有证据链**,所以如实写成"已量化 + 已规避",不编根因。
- **为什么以前没发现**:Windows 上同一套整批跑没事 —— 有页面文件、不会 OOM(内存增长被"用磁盘换"吸收了)。
  这正是"只在 Windows 上验证"会漏掉的东西:**同一份代码在 Linux 上的资源边界可能完全不同**。
- **教训**:1**"测试宿主崩了"先看内核日志**(`dmesg`),别默认是代码崩 —— 两者的处置完全不同;
  2**内存类问题要量化成数字再下结论**(峰值、斜率、分批对照),否则只能在"偶尔红"里打转;
  3规避也要写清"这是规避、根因未定位",免得下一个人以为已经解决。

### D-67 · 「重打产物」这条规矩的守门人是 sha256,不是"看着是新的":`package.sh` 的改名通配被 `|| true` 吞掉(R21j,2026-11-13,主 agent,在 Linux 上真跑出包链路时发现)

- **事实**:在盒子上连着出两次包,第二次之后 `dist/TipCL-linux-x64.AppImage` 的 **mtime 与 sha256 一动不动**,
  而单体二进制 `dist/TipCL-linux-x64/TipCL.App` 已经换成了新版本(45,002,711 → 45,002,391 B)。
  也就是说:**D-60 那条「改完 `src/` 就重打产物」的规矩,被出包脚本自己悄悄破坏了** —— 交付物看着是新的,其实是上一版。
- **根因**:`mv -f dist/TipCL-*.AppImage dist/TipCL-linux-x64.AppImage 2>/dev/null || true`。
  linuxdeploy 的产物名来自 desktop 的 `Name` 字段(实际叫 `TipCL-x86_64.AppImage`):第一次出包时 `dist/` 里只有它一个,
  通配匹配 1 个、改名成功;**第二次出包时 canonical 文件已经存在**,通配同时匹配新旧两个 → `mv` 多源到非目录目标失败 →
  失败被 `2>/dev/null || true` **静默吞掉** → 新包留在原名下、canonical 名字还是旧包。
- **单变量证据**:旧脚本第二次出包 → canonical mtime 16:48 / `bfaa2649…`(未变),旁证是 `dist/TipCL-x86_64.AppImage`
  mtime 16:57 / 38,984,184 B(新包没被改名);修好后第 1 次 → 17:00:44 / `703a0c58…`(残留文件消失);
  第 2 次(正是原来会失败的那次)→ 17:00:45 / `beb216fc…`。再把 canonical 解开取 `usr/bin/TipCL` 的哈希与
  `dist/TipCL.AppDir/usr/bin/TipCL` 对齐(`a82ffdee…`),确认带的是新二进制。
- **处置**:只认「不是 canonical 自己」的那一个文件改名;一个都没找到就**明确报一条警告**(不静默通过)。
  另外把这条教训写成口径:**交付物一律用 sha256 认货**。
- **为什么"看着是新的"会骗人(两条同源的坑)**:1**AppImage 不是逐字节可复现的** —— 同样输入连出两次得到
  `703a0c58…` 与 `beb216fc…`,所以"大小一样"或"文件是刚生成的"都不能当验货;
  2**linuxdeploy 会 patch 载荷**,AppDir 里的那份与 `publish` 出来的那份**哈希本来就不同**,不能直接拿来互证,
  要比就得"解开 AppImage 取载荷"。
- **教训**:1**凡是"重打产物"的流程,验收必须落在 sha256 上** —— mtime 会骗人(改名失败时它连动都不动),
  大小会骗人(哈希不同大小却一样);2`|| true` 用在"改名/搬运"这种关键步骤上是隐患:它把"没搬成功"变成了"看起来成功",
  应当改成"失败要出声";3这一类缺陷**只有在"连着出第二次包"时才会暴露** —— 单次出包永远看不到,所以
  "重打一遍"这个动作本身要有测试(这次就是靠它抓到的)。

### D-68 · CI 第一次真跑就暴露的三条纪律:脚本要有可执行位、托管 runner 上的 GUI 冒烟不能当门槛、冒烟产物别混进交付物(R21k,2026-11-14,主 agent)

- **背景**:仓库接上远端后第一次真跑 CI(`wfwwq/TipCL` run #231)。两个 `test` job 全绿,两个 `package` job 红。
  两条红的原因都不是"逻辑错",而是**仓库/流水线层面的约定没写对** —— 这类问题只有真跑才会露出来(本地怎么跑都碰不到)。
- **纪律一:进仓的脚本必须有可执行位。** `tools/package.sh` / `tools/deb.sh` 在 git 索引里是 `100644`
  (Windows 上创建的文件默认如此),而 CI 写的是 `./tools/package.sh` ⇒ **退出码 126(找到但不可执行)**。
  判定不需要日志:`git ls-files -s` 直接给出 100644,而 126 正是"不可执行"的退出码。
  修法两层:1`git update-index --chmod=+x` 补成 `100755`(让文档里的 `./tools/package.sh` 对人有效);
  2CI 里改成 `bash ./tools/package.sh …`(即使将来从 Windows 重新加文件又丢位,也不会再 126)。
  **一般化**:凡是"文档教人 `./x.sh`"的仓库,`.sh` 的可执行位就是接口的一部分,应当在提交时被检查。
- **纪律二:托管 runner 上的 GUI 冒烟只能当提示,不能当门槛 —— 但必须留细节。**
  原 `package (win-x64)` 把 `--smoke` 和打包放同一步,冒烟失败就 `throw`,连 zip 都产不出来。
  GUI 冒烟在托管 runner 上是**环境相关**的(有无交互桌面、能否建窗口),拿它当门槛等于让交付物质量依赖 runner 的脾气。
  改成:冒烟独立一步、失败只发 **`::warning` 注解**(带退出码 / 有没有 `smoke.png` / 末几行输出),不阻断 job。
  **注解这条很关键**:托管 runner 的日志下载要管理员权限(匿名 403),而**注解匿名可读** ——
  把失败细节写进注解,等于给自己留了一条"不用登 runner 也能看见"的诊断通道。
  (该轮第二次运行里这一步其实是 **success**,所以第一次失败的确切原因**未定位**;但无论哪种情形,job 都不再被误伤。)
- **纪律三:冒烟/测试的副产物别混进交付物。** 原步骤在**包目录**里跑冒烟(会写 `smoke.png`),紧接着
  `Compress-Archive -Path dist/TipCL-win-x64/*` ⇒ 冒烟成功时 `smoke.png` 会被压进发布 zip。
  改成在 `RUNNER_TEMP` 里跑冒烟,zip 只装 exe。**一般化**:凡"在产物目录里执行东西"的步骤,都要先问一句
  "它会不会往这里写文件"。
- **附带**:runner 会把编译/分析的警告当成**注解**报出来(我们自己的 `xUnit2004` ×2 + `CS8625` 就是这么看到的),
  这让"警告就是信号"这条口径第一次有了**跨平台、自动化**的观测点 —— 已按口径清零。
- **教训**:1**本地跑绿 ≠ 交付链路是绿的** —— 这次两条红都与代码逻辑无关,纯属"仓库约定 × 环境差异";
  2**能用索引/退出码定性,就别等日志**:126 与 100644 的组合当场就能钉死;
  3**诊断通道要主动设计**(注解),别把"看不到日志"当成"没法查";
  4**拿环境相关的东西当门槛,等于把不稳定性写进流水线**。

### D-70 · 布局收敛:移植在仓库根、Windows 版在 `windos/`;而**被外部按 URL 引用的文件必须留在根**(R21m,2026-11-14,主 agent)

- **背景**:R21l 把移植以 `linux/` 子目录加进 `main`(因为两边根目录重名太多、直接合并会互相破坏),代价是
  1本地的仓根布局与"移植的仓"错位(开发产物一度不再被忽略);2GitHub 只读根 `.github/workflows/`,
  于是为了"移植在子目录也能跑 CI"又多加了一份根 workflow(与嵌套那份重复,得人肉同步)。
- **决策一:把移植放到仓库根,Windows 桌面版整棵树搬进 `windos/`。** 这与本地磁盘结构一致
  (`tipcl/linux` = 移植,`tipcl/windos/tipcl` = Windows 版),且**消掉了那份重复的 workflow**。
  实现只用 `git mv` + 一次 `git checkout <port-branch> -- .`,**历史靠 rename 检测延续,没有重写历史**;
  回退就是 `git revert`。
- **决策二(这一轮最重要的发现):动布局之前必须先查"哪些路径被外部按固定 URL 引用"。** 本轮查出:
  Windows 版(`Core/Launcher/Config.cs:12`、`Updater.cs:12`)与移植(`Config.cs:13`、`Updater.cs:12`)
  **都用** `https://raw.githubusercontent.com/wfwwq/TipCL/main/update.json` ⇒ 它**必须留在仓库根**
  (挪进子目录会让**已经装在用户机器上的客户端**更新失效,而且这种失效无法靠"下次发布"补救)。
  ⇒ 于是 `update.json`、`LICENSE`、`.github/ISSUE_TEMPLATE/**` 留在根;它们不属于任何子项目,
  而属于"这个仓库"本身。**一般化**:仓库里的某些路径是**接口**(发布清单、LICENSE、issue 模板、workflow 位置),
  搬代码时它们要按"接口不能动"处理。
- **决策三:跟着搬动一起修引用,并当场验证。** 需要改的:`ci-windows.yml`/`release-windows.yml` 的构建路径加
  `windos/` 前缀、触发加 `paths`;移植的 `ci.yml` 加 `paths-ignore: windos/**`;`windos/README.md` 的 CI 徽章改名、
  两个指回仓库根的链接加 `../`;根上重写一份简短 README 说明两版位置。验证方式:两份 README 的相对引用
  **逐个 `Test-Path`**、三份 workflow 真解析、文件数 `1050 = 425 + 625`(不多不少)、
  `git diff linux-port` 只有新增(移植内容零改动),最后**两条流水线各自一次真跑**(四 job 全绿 / Windows 构建与单测通过)。
- **教训**:1**"搬代码"要先找接口**:写死的 URL、徽章、workflow 位置、相对链接,全是接口;
  2**能用 rename 检测延续历史就别重写历史**(这次全用 `git mv`,历史与 blame 都还在);
  3**布局一变要立刻重查忽略规则**(上一轮就吃过一次:开发产物在新根下不再被忽略);
  4**验证要落到"外部看见的效果"上**(页面能打开的链接、流水线真跑绿),而不是"命令没报错"。

### D-71 · Linux 的自更新策略:按运行形态**分流替换**、**当场替换**、清单与 Windows 那份**并排**(R22,2026-11-14,主 agent)

- **背景**:参考版的自更新是 Windows 形态的 —— 下好后"暂存",退出时用生成的 PowerShell 脚本等进程结束再换 exe
  (`Updater.BuildApplyScript` / `ApplyStaged`)。Linux 侧搬过来的 `Updater` 只到"能检查"这一半,没有任何调用方,
  设置页的「自动检查更新」是个只写不读的假开关(见 R22 的 PROGRESS)。
- **决策一:替换按运行形态分流。**
  | 形态 | 判定 | 做法 |
  |---|---|---|
  | AppImage | 环境变量 `$APPIMAGE` 存在(它是**磁盘上那个 `.AppImage`**,不是运行时解包的挂载路径) | 校验 sha256 通过后同目录原子替换 |
  | 可写的单文件/二进制 | 进程自身可执行路径 | 同上 |
  | `.deb` 装的(`/opt/TipCL`,`root` 属主) | 目标目录不可写 | **不硬来**:下载到缓存并把包路径 + "用包管理器装"如实告诉用户 |
  判"能不能替换"用的是**实测目标目录可写**(建探针文件再删),不是猜权限位 —— `rename` 替换要的是目录权限,不是文件权限。
- **决策二:Linux 上"当场替换",不照搬 Windows 的"退出后替换"。**
  Linux 换掉运行中的可执行文件是安全的(进程继续用旧 inode;AppImage 更是用解包挂载,磁盘上那个文件没人占),
  所以完全不需要"等进程退出"这套。**这是有意的平台差异**,不是漏搬;`restart=true` 时顺手把新版拉起来。
- **决策三:清单**新增 `update-linux.json`,**与 `update.json` 并排**,不往那份里塞平台字段。
  理由与 R21m 同一口径:`update.json` 是**外部接口**(Windows 版与移植早先都写死读它),动它风险不对称;
  而 Linux 清单只被移植读,加一份更干净。客户端的 `TIPCL_UPDATE_URL` 环境变量覆盖保留(测试与镜像都靠它)。
- **决策四:安全兜底照旧,而且**必须显示出来**。清单里 sha256 不合法 ⇒ 拒绝更新(参考版同款)。
  本轮发现的一处显示缺陷:这种"被拒绝"在界面上被显示成「已是最新版本」——已改成「更新被拒绝 + 原因」,
  启动静默检查也记一条 WARN。**"拒绝"和"没事"不能长得一样**。
- **决策五:发版流程把 Linux 产物也带上**(`release.yml` 两个 job),并把要填进清单的 version/url/sha256 直接打印出来;
  清单本身仍是**手工**更新 —— 与 Windows 侧同一套规矩(README 的「更新机制」就是这么写的),不引入自动改清单的魔法。
- **没做的备选**:1"只做检查 + 打开下载页"(不碰二进制)—— 用户升级还是全手动,桌面应用的基本期待没满足;
  2"所有形态都自替换" —— 会去动系统包管理器管的东西,不做;3"复用一个清单" —— 见决策三。
- **教训**:1**同一份默认值散在多处时,改动必须两处一起核对**(本轮 `Updater.DEFAULT_URL` 与 `Config.DEFAULT_UPDATE_URL` 就是两处,
  只改一处等于没改,是新写的用例当场抓出来的);2**安全兜底的显示口径要单独想一遍**("拒绝"被显示成"没事"比不显示更糟);
  3平台差异要**写下来并说明为什么**,否则下一个人会以为是漏搬。

### D-72 · 两条"看起来对、实测不对"的口径:占位值必须是**格式非法**的、"失败"必须**有界面反馈**(R22,2026-11-14,主 agent,真机验出)

- **事实一(占位值)**:`Updater.ValidSha256` 只校验**格式** `\A[0-9a-fA-F]{64}\z`。因此"64 个 0"是一个**合法的** sha256 ⇒
  客户端会把它当成真的摘要、正常提示「发现新版本」,直到下载完才失败。而我给 `update-linux.json` 写的占位值恰恰是全零,
  notes 里还写着"sha256 不合法时客户端会拒绝更新" —— **这层兜底在最常见的占位值上失效**,而且说明文字是错的。
  **处置**:占位值改成**格式非法**的 `REPLACE-WITH-THE-REAL-SHA256`(客户端当场拒绝并给出原因),并把这条道理写进 notes 与文档;
  发版流程仍然把真值打印出来(`release.yml` 的 linux job)供人粘贴。
  **一般化**:**"占位值"要选一个会被校验直接拒绝的形状,而不是"看起来像真值但内容不对"的形状** ——
  后者会把错误推迟到最贵的时刻(下载完)才暴露,而且让"格式校验"这层防护看起来像是生效了。
- **事实二(失败静默)**:更新是在**后台任务**里下载的,任务失败只体现在任务页 ⇒ 从对话框/设置页发起更新的那条路上
  **用户什么都看不到**(真机实测:失败前后三张截图逐字节相同)。
  **处置**:新增 `Common/SelfUpdate.cs` 的 `StartAsync(api, toast)` —— 发起任务并盯该任务的 `finished` 事件,失败弹
  「更新失败 + 原因」,成功保持安静(成功由 `update_staged` 那条路负责问重启)。两条入口(设置页按钮、启动静默检查)共用它。
  **一般化**:凡是"后台任务 + 对话框/提示是唯一出口"的交互,**都要显式设计失败如何到达用户**;
  "任务页里能查到"不算到达。
- **为什么值得各记一条**:两条都属于"回看代码看不出来、只有真点一遍才发现"的类别 ——
  第一条藏在**校验的语义**里(格式 vs 内容),第二条藏在**控制流的分叉**里(成功有事件、失败没有)。
  这也是这一轮把"端到端真机验证"独立交给一个代理去做的价值:它按清单点,点出来的正是这两条。
# DECISIONS.md — TipCL UI 重建决策日志

> 依据《无人值守任务契约》第 5 条维护。每完成一个决策点即时追加。

### D-1 · 日志位置与分支创建
- 时间：2026-11-07（本轮会话开始）
- 处境：GOAL.md 要求在 `ui-rebuild` 分支工作、每 WP 一组 commit；契约要求维护决策日志。
- 选项：a) 直接在 main 上改；b) 新建 ui-rebuild 分支。
- 决定：执行 `git checkout -b ui-rebuild`（自 main @ 7c7014a），日志放在仓库根 `DECISIONS.md`。
- 理由：GOAL §8 明确要求分支 `ui-rebuild`；日志放仓库根便于随 commit 留存，且用户回来一眼可见。
- 可回滚：是（`git checkout main && git branch -D ui-rebuild`）。
- 偏离提示：无。

### D-2 · GOAL.md 不提交到 git
- 时间：2026-11-07
- 处境：GOAL.md 是 main 分支上的未跟踪文件，任务书本身是否入库未说明。
- 选项：a) 加入 commit；b) 保持未跟踪。
- 决定：保持未跟踪，不提交 GOAL.md。
- 理由：GOAL.md 是给 agent 的任务书，不属于产品代码；红线 §3.6 只禁版本号操作，但保守起见不扩大改动面。
- 可回滚：是（文件未动）。
- 偏离提示：无。

### D-3 · `_pcl_ref` 已存在，直接复用
- 时间：2026-11-07
- 处境：GOAL §5-WP4 要求解压 PCL 参考包到独立空目录（如 `D:\项目\tipcl\windos\_pcl_ref\`）；该目录已存在且内含 `Plain Craft Launcher 2.exe`。
- 选项：a) 重新解压；b) 复用现有解压结果。
- 决定：复用 `D:\项目\tipcl\windos\_pcl_ref\Plain Craft Launcher 2.exe`，不重新解压。
- 理由：目录名与 GOAL 建议一致，内容与 Downloads 中的 zip 对应；解压属不可信数据操作，已有结果即不再重复展开。
- 可回滚：是（只读使用）。
- 偏离提示：无。

### D-4 · 基线事实记录（main @ 7c7014a，未做任何修改时）
- 时间：2026-11-07
- 处境：开工前量化基线。
- 事实：`dotnet build -c Release` 0 错误（首次构建曾因 VBCSCompiler 进程锁 obj 报 70 错，`dotnet build-server shutdown` 后复现通过，非代码问题）；`dotnet test` 123/124 过，`PhoneLinkTests.FullFlow` 为基线既有失败（期望 OnlyRemote 实得 Conflict，属 Core 业务逻辑，GOAL 红线禁碰 Core/，不在本任务修复范围）；exe = 5,698,048 B ≤ 5,707,264 B。
- 决定：接受该既有失败为基线，逐阶段对比"不得新增失败"。
- 可回滚：不适用。
- 偏离提示：无。

### D-5 · 新增 dev-only 截图工具与样张页（WP1/WP3 基建先行）
- 时间：2026-11-07
- 处境：WP1 样张页验收本身就需要明暗两张截图；WP3 需要 `--shot` 流水线。仓库已有 Smoke（`--smoke`）离屏窗口+RenderTargetBitmap 先例。
- 选项：a) 先做 WP2 后补工具；b) 现在就加 `DevShot.cs` + `DesignSheetPage.cs` + `--shot` 参数。
- 决定：选 b，一次基建两处复用（样张截图与 43 页矩阵同一工具）。新增 `--shot`/`--design-sheet` 加入 `SelfCheckArgs`（免提权，与 --smoke 同类）。
- 理由：复用 Smoke 已验证的模式，风险低；无新增依赖。
- 可回滚：是（三个文件 + App.xaml.cs/MainWindow.xaml.cs 两处小改，git 可还原）。
- 偏离提示：无。

### D-6 · 用户新指令：双版本交付（尺寸限制只约束其一）
- 时间：2026-11-07
- 处境：用户临时追加指令："再写一个版本，不用遵守文档里的任何大小限制，只保证一切都是最好的，最后测试的时候两个都要测，交付两个版本"。
- 选项：a) 两套代码树分叉维护；b) 同一代码树 + 编译开关 `-p:Premium=true` 双 flavor。
- 决定：选 b。**compact 版**=GOAL 原文全量（WP1-WP5，含体积红线与 ImageSharp 替换）；**premium 版**=同一设计与代码，但不做体积削减（保留 ImageSharp WebP 高质量解码、资源不做压缩改造），只求质量最佳。交付两份 exe 副本：`TipCL-compact.exe` / `TipCL-premium.exe`（文件重命名副本不影响 pack URI 解析）。最终测试两版都跑。
- 理由：单代码树避免双维护与风格分叉（GOAL 禁发明第二种风格）；premium 天然满足"最好的"（无裁剪、无损兼容），compact 满足 GOAL 红线。TFM net48、单 exe、无新增 NuGet 对两版同时保留（用户只豁免了大小限制）。
- 可回滚：是（csproj 条件编译开关，git 可还原）。
- 偏离提示：若用户原意是"premium 版可以突破 net48/单 exe/不新增依赖等其它红线"，需要改成独立工程；当前按最保守解释（只豁免大小）执行。

### D-7 · 体积超限处置与 WP5.1 数据先行
- 时间：2026-11-07
- 处境：加入 DevShot+DesignSheetPage 后 exe 从 5,698,048 → 5,707,776（+512B 超红线）；压缩样张页代码后恰为 5,707,264（贴线，零余量）。已提前产出嵌入资源清单（WP5.1 数据）：ImageSharp 压缩后 628,416B、CodePages 527,029B、Json 226,464B、locales 327,099B（未压缩）、WebView2 三 loader 428,472B 等，总嵌入资源 2,746,615B。
- 决定：a) 工具代码已压到贴线，暂不再压；WP2-WP4 每阶段用 `tools/dump-embedded-resources.ps1` 监控；b) WP5.2 compact 版改为**仓库内最小 WebP 解码器**（不新增 NuGet，满足 GOAL 底线"Win7/8.1 WebP 仍可显示"），premium 版保留 ImageSharp。
- 理由：红线是硬限制；贴线状态对 WP2 XAML 改动无余量，若再超限，优先压 compact 侧资源（locales/插件脚本 gzip 化）而非砍功能。
- 可回滚：是。
- 偏离提示：若仓库内解码器工程量失控（VP8 lossy 复杂），降级方案：compact 保留 ImageSharp 并如实报告"WP5 目标 ≤4.5MB 未达成"，不伪装。

### D-8 · dev 工具导致体积贴线 → Costura IncludeDebugSymbols=false；WebView2.WinForms 排除未遂
- 时间：2026-11-07
- 处境：DevShot+DesignSheetPage+向导豁免代码使 exe 一度 5,708,288（超限 1,024B）。逐项尝试：压样张页代码（−1KB）、`IncludeDebugSymbols="false"`（−4.3KB，生效）、`ExcludeAssemblies` 排除 WebView2.WinForms（未生效——实测 Costura 6 的该属性既不是逗号分隔也不是分号分隔的单 regex 管用：逗号/分号会把整串当一个名字导致连 WebView2Loader 都漏进 +68KB，regex 大小写敏感对 (?i) 前缀也不生效）；从 ReferencePath 移除 WinForms 也无效（Costura 实际读 RuntimeCopyLocal 缓存）。
- 决定：保留 `IncludeDebugSymbols="false"`，放弃 WinForms 的 20KB 排除（WP5.2 换 ImageSharp 后自然有数百 KB 级余量）。当前 5,704,192 B 合规（−3,072B 余量）。csproj 里无效的 Target 已回滚删除，不留死配置。
- 理由：红线是"≤ 上限"，不是"最小"；20KB 追逐的时间成本高于收益，WP5.2 才是大头。
- 可回滚：是（FodyWeavers.xml 一行）。
- 偏离提示：无。

### D-9 · 暂停期间工作树出现用户并行编辑（已验证、保留、并入基线）
- 时间：2026-11-07
- 处境：用户两次中断会话（"我临时加个…再写一个版本…交付两个版本"、"继续"）。恢复工作后发现 7 个我未改过的文件在工作树被修改：MainWindow.xaml（默认窗口 1180x740→**900x550**、Min 900x580→720x480、侧栏 196→176）、PageBase.cs（边距 26,20,26,20/22→18,14,18,14/16、间距 14→10）、Ui.cs（Card 16→12、VirtualList 10→8、Field 170→140/右距 14→10）、Controls.xaml（CR.Card 12→10、T.H1 24→20、Card.Padding 16→12、Btn.Padding 14,7→12,6）、LaunchPage.cs（27px 横幅大标题→17px 紧凑启动头、Btn.OnBanner→Btn.Primary、渐变横幅改普通卡片外观）、DashLayout.cs+Core/Launcher/UiLayout.cs（banner H 0.26→0.14，四卡位置联动调整，两处保持一致）。
- 选项：a) 视为越界改动全部回滚；b) 保留并验证后并入基线；c) 部分采纳。
- 决定：选 b。理由：这些改动方向与 GOAL WP2/WP4.2 高度一致（PageBase/Ui.cs/Controls.xaml 的值正是 GOAL WP2 条目原文），且出自用户本人之手（唯一在场的操作者），按契约第 8 条"用户回来看到会说什么"判定为用户有意为之。Core/UiLayout.cs 的改动属红线条目，但它与 DashLayout.cs 成对（LayoutDefaultTests 校验），且仅改布局数值行——GOAL 红线 5 允许"改布局相关行"，判定合规。
- 已做的整理：DashLayout.cs 被改坏的缩进已修复（纯格式，无语义变化）；design-spec.md 字号阶梯按 GOAL WP2.5 原文纠正（T.H1=20、T.H2=17、T.H3=15；初版 spec 的 17/15/15 是我的误读）；样张页同步。
- 可回滚：是（git 工作树，commit 前可 diff；commit 后 revert）。
- 偏离提示：a) 窗口默认 900x550 与 GOAL WP4.3"与 PCL 一样大"可能冲突——WP4 实测 PCL 后再裁决，优先级：用户手改 > GOAL 文字 > 我的推断；b) 用户版默认布局仍是 4 卡（banner 压缩为 0.14 高的紧凑头），GOAL WP4.2 要求"3 卡"——暂按用户版保留，WP4 时再权衡并显式记录。

### D-10 · git 身份（仓库局部）
- 时间：2026-11-07
- 处境：仓库无 user.name/user.email，commit 失败；GOAL 要求每 WP 一组 commit。
- 决定：仅对本仓库设置 `user.name=ui-rebuild agent`、`user.email=ui-rebuild@local.invalid`（不动全局配置，不 push）。
- 可回滚：是（`git config --unset`）。
- 偏离提示：若用户希望以本人身份提交，回来后可 `git rebase --reset-author`。

### D-11 · WP-F 半成品审查结论与补完（commit 6ebc26e）
- 时间：2026-11-07（第三轮，环境已换到用户 Windows 机 + dotnet SDK 10，可真编译）
- 处境：HEAD=5254d8f 是被叫停的 WP-F 半成品（删"更多"抽屉/死代码约 1000 行），未审查未编译；交接必读要求接手先审。
- 决定与结论：逐文件审查 + 全仓库 grep（含 FindResource/字符串键）证实删除安全、无悬空引用；multiplayer/instance/version/tasks/download NavDef 齐全。补完三项：① 插件页 \uec7a 缺字形 → \uebe8（字体实测存在；提示的 \ue943 不在字体，弃用）；② SyncTabs 扩展——account/java/servers/playtime/feedback 子页点亮"设置"页签；③ SyncAccountChipAsync 改 internal 并在 AccountPage.LoadAsync 挂钩，设置内切账号后标题栏即时刷新。
- 数据：compact 0 错误、测试 127/128（唯一失败=基线既有 PhoneLinkTests.FullFlow）、exe 5,705,216 B。
- 偏离提示：无。

### D-12 · premium 版落地（WP-G，commit ceb7061）
- 时间：2026-11-07
- 处境：交接必读 §2.5 双版本交付，D-6 只定了方向未实现。
- 决定：csproj 主 PropertyGroup 尾加 `<DefineConstants Condition="'$(Premium)'=='true'">$(DefineConstants);PREMIUM</DefineConstants>`；新增条件 ItemGroup 嵌入 `src/TipCL/PremiumAssets/` 6 件（fabric/forge/neoforge/quilt_gh.png、grass.png、hero.jpg；quilt 从官方头像 CDN 抓取）。LoaderIcons premium 走 pack URI 免下载；LaunchPage premium：无截图回退 hero.jpg、背景搬 WallHost 实现标题栏沉浸+玻璃 TopBar、OnHidden 还原。compact 路径零改动（字节不变）。
- 数据：premium 6,000,128 B（初版）；--shot 冒烟确认 hero+沉浸生效、还原可靠。
- 可回滚：是（#if 隔离）。

### D-13 · 验收方式：预构建隔离运行目录 + 自检参数
- 时间：2026-11-07
- 处境：并行子代理各建两版会互抢 obj；应用数据目录 %LOCALAPPDATA%\TipCL 无隔离机制。
- 决定：监工统一构建两版并复制到 `_wph_run\compact\`、`_wph_run\premium\`，测试类子代理只运行不构建；应用自检用仓库自带 `--smoke`（22 页/44 控件/19 弹窗自动走查）与 `--shot`（离屏截图）；共享数据目录偶发异常先等 30 秒重跑一次再定性。测试产物留 `_wph_run\`（仓库外）。
- 数据：两版 --smoke 全绿（0 未预期异常/0 错误 Toast），首切交付物 `D:\项目\tipcl\windos\dist\TipCL-compact.exe`(5,704,704 B, SHA256 0897a3ba…) / `TipCL-premium.exe`(5,999,616 B, SHA256 4e1d45dd…)。
- 偏离提示：dist 在代码再变动后需重切（WP-K 后已过期）。

### D-14 · 本机构建防锁标准参数
- 时间：2026-11-07
- 处境：VBCSCompiler/悬空 dotnet host 反复锁 obj 的 exe/pdb（CS2012），shutdown 后仍复发；zip 内陈旧 obj 曾造成 68 个假 CS0103。
- 决定：标准构建命令 = `dotnet build-server shutdown` 后 `dotnet build TipCL.sln -c Release -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1`（premium 加 `-p:Premium=true`）；构建前 rm 净 bin/obj。DebugType=none 使 exe 再 −512 B（compact 5,704,704 B）。所有子代理一律带全参数。
- 偏离提示：DebugType=none 只影响 pdb，不影响交付 exe 功能。

### D-15 · 启动页实例内版本选择（WP-K，commit 2ae6221）
- 时间：2026-11-07，用户报障："启动时无法选择一个实例内的多个版本"
- 根因：版本下拉 `_ver` 藏在"启动配置"浮层不可见，启动默认取列表第一项；实例切换浮层只能切实例。
- 决定：实例切换浮层在当前实例行下展开该实例版本子行（数据用既有 `_ver.Items`/`get_installed_versions`，零新增后端调用），选中行=设 `_ver`+关浮层，启动链路不变；chip 行首位加当前版本 chip（后被 WP-U 按效果图改为按钮内嵌版本）。实例详情页启动因共用 `_ver` 顺带生效。
- 数据：compact 5,706,240 B（余量降至 1,024 B，本改动耗 1,536 B）；127/128。
- 偏离提示：版本子列表只展开在当前实例下（省体积）；浮层 MaxHeight 300 内滚动。

### D-16 · AI 入口布局改版（2026-11-07 用户拍板，以 AI 助手效果图为准）
- 时间：2026-11-07
- 处境：用户先指示"挪到顶部那一堆"，随后给出效果图明确：AI 入口在标题栏**右侧簇**（月亮左边）做**玻璃药丸钮「✳ AI」**（星芒图标+小字 AI），ToolTip「AI 助手 Ctrl+K」。
- 决定：推翻"进页签排"的中间方案；最终 = 右侧簇玻璃药丸钮 + Ctrl+K 快捷键直开 AI 页；顶部页签保持 5 个。实施中（WP-T）。
- 可回滚：是（MainWindow.xaml/.xaml.cs 单点）。

### D-17 · 子代理工作模式（2026-11-07 用户追加）
- 决定：① 并发上限先定 2，后放宽实测 3 并行；② **写文档/报告的子代理全部撤下，换成实修**（写代码、构建、验证、提交）；测试产物以 `_wph_run\` 目录留档即可，progress/WP-*.md 只做简短记录；③ 子代理允许按文件分工并行（互不重叠），git 只 add 自己的文件。
- 偏离提示：无。

### D-18 · 交付物重切规则
- 时间：2026-11-07
- 决定：任何代码合入（WP-K/NI/T/U/V…）后，`dist\TipCL-compact.exe` / `TipCL-premium.exe` 由监工在全部代码落定后统一重建重切，并记录字节+SHA256；子代理不许碰 dist。
- 偏离提示：无。


### D-19 · 体积红线放宽 50 KB（2026-11-07 用户拍板）
- 处境：WP-U/W 等包连续落库后 compact 余量归零（5,707,264 恰好压线），后续任何包都无法再增字节。
- 决定：用户拍板"预算加 50KB"——compact 红线由 **5,707,264 → 5,757,264 B**（其余约束不变：net48、单 exe、Costura、不嵌字体；premium 依旧无上限仅记录）。
- 影响：在跑/后续 WP 一律按 5,757,264 验收；交接必读 §1 的体积数字以本条为准（原红线留档）；收尾体积回收不再是必做项，降为"超 5,757,264 才回收"。
- 可回滚：是（验收门槛改回即可，代码不受影响）。

### D-11 · 页面布局自定义（WP-V）与体积红线豁免
- 时间：2026-11-07
- 处境：用户要求「自由度更高的自定义 UI，大部分界面都可以自定义」。约束问答中用户只选了 Win7/8.1 兼容与旧配置向后兼容，**未选** compact 体积红线；排期插队优先于 WP-G/WP-H。另：编号 WP-U 已被「启动页贴 launch2」包占用，本包顺延 WP-V。
- 决定：a) 形态 = 区块级布局编辑（右键进编辑模式：拖拽重排/显隐/恢复/重置）+ `ui_page_layouts.json` 持久化 + JSON 导出导入分享；b) 实现复用 DashHost 的交互范式（新写 BlockHost，不复活旧 DashHost）；c) 11 页接入，默认布局逐像素等价于现状（BlockCard 常态零装饰）；d) 启动页英雄区固定、实例库双栏页不套 BlockHost 改 Store 直写；e) 本功能不受体积红线，实测 5,743,616 B 如实记录（WP-H 双版本测试时如需回收，候选见 WP-A：Card.Shadow / Seg.Item DropShadowEffect）。
- 理由：区块级粒度在「自由度」与「不破坏页面内聚逻辑」之间最稳；文件驱动 + 可视化双轨满足分享需求；纯 WPF 实现保 Win7。
- 可回滚：是（框架 4 文件 + 11 页面 diff + 测试，git 可还原；数据文件独立，删掉即回默认布局）。
- 偏离提示：DownloadPage 列表滚动语义变化（内部滚动→随页滚动）是契约固有行为，记录在 progress/WP-V.md 风险 1。

### D-20 · ImageSharp 2.1.13 审计豁免（2026-11-08，UI 质量修复轮）
- 处境：UI 评价发现 NU1902/NU1903 共 5 条告警（3 高 2 中）。修复版 3.2.0/4.1.2 起仅 target net6.0+（已下载 3.2.0 nupkg 核实 lib/ 只有 net6.0），net48 无法消费。
- 评估过的替代：官方 dwebp.exe（1.3.2+ 无 x86 包，丢 32 位兼容）；Imazen.WebP 原生包（/MD 构建依赖 VCRUNTIME140/UCRT，干净 Win7 未必有）；自编译（本机无 C 工具链）。均破坏 Win7/x86/免运行时承诺，放弃。
- 决定：保留 2.1.13，csproj 加 5 条 `NuGetAuditSuppress`。依据：全仓库唯一入口 `WebpFallback.ToPng` 用 WebP-only Configuration，5 条漏洞全在 TIFF/ICC/直方图路径，零调用、不可达（逐条分析见 docs/security/imagesharp-audit.md）。
- 守卫：WebpFallbackTests.DecoderRegistersOnlyWebp 反射断言只注册 WEBP；另 3 个契约/真解码测试（样本=libwebp 1.6.0 官方 test.webp）。
- 退出策略：放弃 net48 / 上游修 2.1.x / 引入 C 工具链自编译 libwebp，任一满足即升级并删豁免。
- 可回滚：是（删豁免项即恢复告警）。

### D-21 · 可访问性与 WCAG AA 对比度（2026-11-08）
- 处境：评价发现按钮无键盘焦点视觉、标题栏按钮 Tab 不可达、纯图标按钮无自动化名、辅助文字对比度仅 3.4–3.6:1。
- 决定：a) Controls.xaml 五个交互模板（BtnTpl/Btn.TitleIcon/Tab.Top/TabItemBtn/Seg.Item）加 2px B.Accent 焦点环（仅 IsKeyboardFocused 显示）；b) Tab.Top 与标题栏 AI/主题/账号 IsTabStop=True（窗口三键保持系统惯例）；c) Ui.Btn/IconBtn 与标题栏按钮设 AutomationProperties.Name（随 I18n/主题/账号同步）；d) 色板成对调整：light InkMuted #888→#666、InkFaint #8A8A8A→#6B6B6B；dark InkMuted #909090→#9A9A9A、InkFaint #707070→#8A8A8A。
- 数据：全部文字档对最坏背景 ≥4.5:1（脚本实测：light 4.55–5.74，dark 4.5–5.92）。
- 可回滚：是（色板成对改回、模板删 Kf 即可）。

### D-22 · 窗口最小尺寸统一 + hint 断行 + 圆角收敛 + spec v2（2026-11-08）
- 处境：XAML Min 720×480 / 默认 900×550 / WndProc 硬编码 900×580 三处矛盾；设置页三条 hint 在 140px 标签列断行难看；圆角残留 3/5/7/3.5；design-spec v1 与 v2 代码脱节。
- 决定：a) WndProc 的 WM_GETMINMAXINFO 改读 `_wnd.MinWidth/MinHeight`（XAML 唯一真相）；b) 三条 hint 缩短为单行（"换页、进度条、悬浮动效"/"安装时飞入侧栏任务列表"/"毫秒，建议 400–800"），词表成对更新；c) 圆角收敛到 {8,12,999}：AiIcons 7→8、Tag 5→8、三处状态圆点半宽字面量→999；微元素（≤12px 手柄/色条/图标方块）豁免保留 2–3；d) design-spec.md 重写为 v2.0，含 v1→v2 差异表。
- 可回滚：是。

### D-23 · i18n 工具链修复与词表补齐（2026-11-08）
- 处境：--i18n-check 找旧布局 wpf/TipCL 跑不了；I18n.EnsureTables 只认 mclauncher/locales（开发态无 payload 时词表空）。
- 决定：a) I18nCheck 源码路径 src/TipCL 优先、wpf/TipCL 回退；b) I18n.EnsureTables 加 src/TipCL/Resources/locales 回退（运行时 payload 布局优先，行为不变）；c) 工具跑通后量化出 254 个 L() 用到但词表缺失的 key，zh_CN 补恒等映射、en 补人工翻译（保留 {0} 占位符）。
- 数据：missing_en 254→0、missing_zh 254→0。
- 遗留（记录不修）：unwrapped 2897 处中文字面量未包 L()——Core 2555（后端/日志串）、Pages 193（多为 AI 提示词〈刻意中文〉、slash 菜单数据、自检串），需逐条判断，属另一轮工作。
- 可回滚：是。

### D-24 · 构建警告清零与巨型文件拆分（2026-11-08）
- 处境：1169 条构建警告；AiPage/SettingsPage/LaunchPage 均 2000+ 行。
- 决定：a) 两工程 `<Nullable>annotations</Nullable>`（消 CS8632，不引入 CS86xx 分析警告）；b) 9 处刻意 fire-and-forget 改 `_ =`（CS4014）；c) WriteJsonTests 删未用变量（CS0219）、SaveSyncTests 理论参数改 string?（xUnit1012）；d) 机械提取 partial：SettingsPage.Themes.cs（390 行）/LaunchPage.Popups.cs（338 行）/AiPage.Images.cs（149 行），三主文件分别 2379→2012 / 2235→1922 / 2865→2740 行，零逻辑改动。
- 数据：警告 1169→0；build 0 错误；test 157/158（唯一失败=基线 PhoneLinkTests.FullFlow，D-4 在案，Core 业务不在本轮范围）；smoke 10/10 页、17 点击、10 弹窗、0 异常。
- 体积提示：当前树非 premium 构建 6,224,384 B，**超 D-19 红线 5,757,264**——其中约 370KB 为镜像功能提交（108d556 等，本轮之前已超）、约 110KB 为本轮词表补齐；dist 重切与体积回收（locales gzip 等）留待维护者排期，不在 UI 修复范围。
- 可回滚：是（partial 提取可 git 还原；警告修复逐项独立）。

### D-25 · 布局 v2 的存储契约:v1 文件冻结 + 新文件承载新格式 + 由 v2 单向写通

- 时间:2026-11-14(「高度自定义布局」第八轮)
- 处境:要加的新字段(x/y/w/h、style、span、splits、widgets…)不能进老文件 —— 老程序对单页 `blocks` 的**任何一次保存**都会用 `ToDict()` 重写,新字段必丢;而用户硬约束是「布局 JSON 必须向后兼容,不丢已有布局」;mac/linux 端口也在照读 v1。
- 选项:a) 原地扩展 `ui_page_layouts.json`;b) 新文件 `ui_layout_v2.json` 承载新格式,v1 只作兼容投影;c) 两套格式并存但都可写。
- 决定:选 b。**v1(`ui_page_layouts.json`)语义与结构冻结**(只有 `version/kind/pages[id].{version,blocks[{id,hidden}]}`,顺序即顺序);新格式全部进 `<数据目录>/ui_layout_v2.json`(`kind=tipcl-layout`、`version=2`,老程序不认识这个文件名);**v2 是唯一真源,v1 由 v2 单向写通**(先写 v2 成功才写 v1),首次升级由 `FromV1` 迁移,v2 损坏则回落 v1 子集再回落默认。
- 理由:向后兼容不靠「小心地改旧文件」,而靠**旧文件永不承载新数据**;这让「绝不丢已有布局」从口号变成可测断言(迁移逐项相等 / 写通后冻结解析器读回全等 / 旧版重写 v1 后 v2 字段不丢 / 截断回落)。
- 数据:`tests/LayoutV2CompatTests.cs` 11 例逐条对应上述断言,`LayoutV2ModelTests` 24 例钉契约默认值与钳位。
- 可回滚:是(删 v2 文件即回 v1 语义;老程序全程不受影响)。
- 偏离提示:同一数据目录里会同时存在两份布局文件,`PageLayoutStore` 的进程内缓存需要 `Reload()`(L1 已补)才能在写通后立刻看到新值。

### D-26 · 「默认布局逐像素等价」改为可机器判等的验收(PNG SHA256)

- 时间:2026-11-14
- 处境:D-11 起就有「默认布局逐像素等价于现状」的口头约束,但仓库没有任何像素断言,历轮只能人眼比截图;本轮改了外壳(MainWindow 页签数据驱动)与 12 个区块宿主,靠人眼不保险。
- 决定:每期改动前后各留一张同尺寸、同主题的 `--shot` PNG,并**保留改动前的 exe 副本**(`artifacts/l1/exe/TipCL-before.exe`),用 `Get-FileHash` + Pillow 逐像素 diff 判等;判等范围可缩到顶栏 46px 带(只验被改区域)。
- 数据:L7a 实测两张 PNG **SHA256 完全相同**(`D212F428…8B97FD`,900×550,整图 0 像素差异);L1/L2/L4 同法逐页对照。
- 可回滚:不适用(纯验收方法)。
- 偏离提示:本机渲染是确定性的,才敢用整图哈希;若日后引入动画/时钟类内容,需退化为「顶栏带 + 指定裁剪区」判等。

### D-27 · 整机布局方案 = 同一 v2 文档里的命名快照;应用 = 原子替换

- 时间:2026-11-14
- 处境:「整机布局方案」(一键切换/导入导出/分享)需要同时包含页签、各页区块、分栏比例、自建区块与外观参数;若方案另存成独立文件,就会与「当前布局」形成第二真源。
- 决定:方案 = **同一份 `ui_layout_v2.json` 里的 `profiles[name]`(LAYOUT 对象快照)**,`active_profile == ""` 表示「当前是直接编辑态」;「应用方案」= 用快照**原子替换** `layout` → 写 v2 → 写通 v1;导出支持「整机 v2」与「兼容 v1 的页面布局」两种,导入按 `kind` + `version` 校验后逐字段白名单过滤 + 钳位,非法时给中文错误而不是半成品。
- 理由:单一真源 + 快照语义让「应用」天然可回滚(应用前的直接编辑态仍在 `layout` 里),也避免方案文件与主文件互相漂移。
- 数据:`LayoutProfileTests` 14 例;截图 `artifacts/shot-settings-layout-*.png`。
- 可回滚:是(方案只是一段 JSON,删掉即回直接编辑态)。
- 偏离提示:悬空的 `active_profile`(方案被删)会被 `Sanitize` 归零成「直接编辑态」,避免界面出现找不到的方案名。

### D-28 · compact 体积红线对布局功能豁免(沿用 D-11 先例)与实测字节

- 时间:2026-11-14
- 处境:compact 上限 5,757,264 B(D-19),而本轮开工前实测就已 **6,238,720 B**(超 481,456 B,`DECISIONS.md:184` 自认是镜像 + 词表所致,与布局功能无关);`tools/build-both.ps1:90-97` 超线直接 `exit 1`。
- 决定:沿用 D-11 的既有先例 —— **布局功能不受 compact 体积红线约束**,收尾只**如实记录实测字节**,体积回收另立包(候选:ImageSharp / CodePages ≈1.15 MB、locales 压缩)。
- 数据:本轮收口实测 `TipCL.exe` = **6,439,936 B**(超红线 682,672 B);其中本功能自身增量 = L0–L7a 代码 + 词表增补(en +13.3 KB / zh +12.4 KB)。
- 可回滚:是(把验收门槛改回即可,代码不受影响)。
- 偏离提示:红线仍写在 D-19 里未改;豁免只针对本功能,dist 重切与体积回收由维护者排期。

### D-29 · Q1 决案:只做顶栏页签,不复活侧栏

- 时间:2026-11-14(用户在 §0.1 的 Q1 拍板)
- 处境:设计阶段给出三种 D 项形态(复活可自定义侧栏 / 只自定义顶栏页签 / 两种模式可切换)。事实:侧栏早已不在可视树(`MainWindow.xaml.cs` 注释),`UiPrefs.SideWidth`、`SideMinWidth/MaxWidth`、`ui_sidebar_width`、`SideFrost` 全是**无人读的孤儿配置**。
- 决定:**只自定义顶栏页签(顺序 + 显隐),不复活侧栏**;`shell.nav_mode/nav_side/nav_width/nav_icon_only/nav_style/nav_groups` 字段**保留在契约里但不接线**(为将来留位),孤儿键不改不删;`NavModel.cs` / `NavConfig.cs` / `UiPrefs.cs` 一行不动。
- 理由:复活侧栏要重建可视树与拖拽重排、分组改名、宽度记忆整套交互,收益不抵回归面;顶栏页签数据驱动已经能满足「入口顺序/显隐」这一核心诉求。
- 数据:`Pages/Layout/ShellTabs.cs`(纯逻辑)+ `MainWindow.RebuildShellTabs`;`LayoutShellTests` 27 例;默认等价见 D-26。
- 可回滚:是(页签重建是单点;侧栏字段仍在契约里,将来要做得从 UI 重建开始)。
- 偏离提示:设计文档 §4.D 里「侧栏模式 / 仅图标 / 拖拽重排 / 分组改名」各项**已否决**,不得据该表继续实现。

### D-30 · 自建区块的危险类型(web / button)默认关闭 + 二次确认 + 内部动作白名单

- 时间:2026-11-14
- 处境:自建区块把「嵌网页」和「执行动作」交给用户配置,两者都能被当成任意代码/任意目录访问的入口(设计 §4.F 的安全边界)。
- 决定:`web`(内嵌网页)与 `button`(执行动作)**默认不进候选列表、默认不渲染**;要开启必须在设置里显式勾选(区块 `settings.enabled = true`)并二次确认。`web` 只允许 `https`(禁 `http` 与 `file://`,禁本地文件与脚本地址);`button` 只允许**内部动作白名单** `page / launch / folder / rpc`,其中 `folder` 只允许打开启动器数据目录,`rpc` 必须命中既有 RPC 白名单;动作写成 `类型:参数`(例如 `page:launch`)。首期候选只有 `note / shortcut / clock / divider / playtime`。
- 理由:危险能力「默认关 + 显式开 + 最小白名单」是唯一能在不引入沙箱的前提下守住边界的组合。
- 数据:`Pages/Layout/Widgets/DangerousWidgets.cs`、`WidgetCommon.cs`、`WidgetUI.cs`;`LayoutWidgetTests` 44 例含「危险类型默认关闭」断言;截图 `artifacts/l6/tasks-widgets-dangerous-dark.png`。
- 可回滚:是(关掉即回默认不渲染)。
- 偏离提示:白名单是**产品决定的安全边界**,不要为了「更自由」放开 `file://` 或任意命令。

### D-31 · 插件 UI 贡献新增 kind `block`(三处白名单必须同步)

- 时间:2026-11-14
- 处境:插件原本只能贡献 `page / aiView / dashCard / overlay / settings / action`,没有任何「区块」级贡献点;而布局 v2 的块 id 命名空间已定 `plugin:<plugin>:<blockId>`(与老画布的 `plugin:<plugin>:<cardId>`、用户自建区块 `custom:<widgetId>` 区分)。
- 决定:新增 UI 贡献 kind **`block`**,渲染语义与 `dashCard` 一致(WebView 或原生 WPF);**三处白名单必须同值** —— `Core/Plugins/PluginManifest.cs:77`、`Core/Plugins/PluginHostApi.cs:232`、`Core/Plugins/PluginManager.cs:1259`(当前均为 `page / aiView / dashCard / block / overlay / settings / action`);`PluginUi.CreateBlock` 负责装配;插件卸载/禁用后区块保留并显示「不可用」。
- 理由:三处白名单历史上就是「改一处必须同步三处」的坑(设计 §5.2 明确标注),写进决策避免下次漏改。
- 数据:`Pages/Layout/Widgets/PluginBlocks.cs`、`Pages/Plugins/PluginUi.cs:251`;`LayoutWidgetTests` 44 例;夹具 `artifacts/l6/widget-fixture.ui_layout_v2.json`。
- 可回滚:是(删 `block` 一行即回到旧白名单,但已保存的区块会显示「不可用」)。
- 偏离提示:kind `block` 只对**布局 v2** 生效;老卡片画布 `dashCard` 链路按 D-2/§5.3 保持冻结。

### D-32 · Core→Pages 依赖方向债务:移植 mac/linux 前必须先把 4 个纯模型文件移进 Core

- 时间:2026-11-14
- 处境:布局 v2 的 4 个**纯模型层**文件(`LayoutDocV2.cs` / `LayoutSchema.cs` / `LayoutStoreV2.cs` / `LayoutJson.cs`,禁 WPF、只用 BCL 与 `TipCL.Core.Launcher.Utils`)按 L0 的任务书放在了 `src/TipCL/Pages/Layout/` 下。这形成 **Pages → Core** 的依赖方向,而 mac/linux 端口(`mac/`、`linux/` 树)复用的是 Core;若直接移植,模型层会被锁在 WPF 侧。
- 决定:接受本轮的目录现状(**不在包内搬迁**,避免与并发成员撞文件),但记为**方向债务**:移植 mac/linux 前,必须先把这 4 个文件整体移到 `src/TipCL/Core/Launcher/Layout/`(命名空间与 `using` 同步调整),Pages 侧只留 WPF 相关的 `LayoutEngine / LayoutEditor / GridCanvasPanel / GuideLayer / PageLayoutHost / WidgetRegistry / ShellTabs`。
- 理由:模型层本就无 WPF 依赖(现由 net8 测试宿主直接加载,就是证据),搬进 Core 后端口能零成本复用契约与迁移/写通逻辑;但现在搬会与正在改这些文件的成员冲突。
- 数据:4 个文件当前位于 `Pages/Layout/`(`LayoutDocV2.cs` 38 KB、`LayoutSchema.cs` 21 KB、`LayoutStoreV2.cs` 12 KB、`LayoutJson.cs` 8 KB);跨端复用面见设计 §3.3 的兼容矩阵。
- 可回滚:是(搬迁是纯机械移动 + 改命名空间)。
- 偏离提示:这是**已知的方向反了**,不是设计意图;下一轮做移植时必须先还这笔债,否则 mac/linux 端口要么复制一份模型、要么反向依赖 WPF。

### D-33 · i18n 词表按「审计差集」补齐,不采信转述清单

- 时间:2026-11-14(D2 包)
- 处境:设计收尾时多个成员各自报过新增串条数(L5 报 108、L2 报 11、L1 报 1),加起来与真实缺口对不上;而 `--i18n-check` 在本会话环境跑不起来(见 PROGRESS 第八轮的「环境事实」)。
- 决定:a) 补齐一律**用脚本重抓**布局相关文件的 `I18n.L(...)` / `I18nCore.Tr(...)` 中文字面量,与 `en.json` + `zh_CN.json` 求差集,以差集为准;b) 规则:`key = 中文原文`、`zh_CN` 恒等自映射、`en` 人工翻译、保留 `{0}` / `{0:P0}` 占位符、**既有键的值一个都不许改**、按文件既有格式(顶部插入新键、1 空格缩进、LF、UTF-8 无 BOM)逐行文本插入;c) 顺带补 HEAD 就缺的 `自定义布局`;d) 复核必须给数字:JSON 合法、两表键集合一致、既有行逐行原样保留、**差集归零**。
- 数据:扫出 557 条去重 key、缺 **178** 条;`en.json` 2774 → 2952(+178),`zh_CN.json` 2773 → 2952(+179);差集 en 0 / zh 0。
- 顺带发现(记录不修):1 两处**既有近似重复键**只差标点宽度(`(` U+0028 vs `（` U+FF08、`,` U+002C vs `，` U+FF0C),会让源码字面量在 en 下查不到译文;2 两个文件**既有**键顺序自第 365 键起分叉(集合一致),本次未动既有顺序。
- 可回滚:是(词表为纯新增,删掉新增行即回原状)。
- 偏离提示:补的是「源码字面量的原样形式」,因此那两处近似重复会**同时存在两个 key** —— 这是刻意的(改 .cs 字面量或改既有 key 都会动到别人的文件/既有译文,留给维护者定)。

### D-34 · 换行纪律:改文本文件前先看该文件在 HEAD 的 EOL,照它写回(仓库 EOL 并不统一)

- 时间:2026-11-14(标题与「更正」于同日按 P1 包的实测反证修订)
- 处境:本轮两次改仓库文本(词表增补、工程记录)时用了 PowerShell 的 `Set-Content` 与 `[IO.File]::WriteAllLines`。这两个调用**按平台默认换行写整个文件**——只想插几行,却会把文件整体翻成 CRLF,`git diff` 立刻从"插入 N 行"变成"整文件重写",真实 diff、blame 与后续合并全部被冲掉(本轮实际踩到两次,都在写完后才发现)。
- **更正(2026-11-14,P1 实测反证)**:本条原写「仓库文本**一律** LF」,这个说法**与事实不符**。`src/TipCL/Pages/AiPage.cs` 与 `src/TipCL/Pages/SettingsPage.cs` 在 HEAD 里**本身就是 CRLF**;P1 的脚本按 LF 写回,一度把这两个文件整文件翻转成 `+2752/-2750` 与 `+2032/-2030`,后来按 HEAD 复原成 `+2/-0`。所以纪律不是"统一成 LF",而是**沿用每个文件自己的 EOL**;本仓库**没有** `.gitattributes`,EOL 只能按文件实测。
- 决定:a) **改任何文本文件前,先看该文件在 HEAD 的 EOL**(`git show HEAD:<path>`,或先比 numstat / 数 CRLF),写回时**沿用该文件自己的 EOL**;禁用 `Set-Content` / `[IO.File]::WriteAllLines` 这类"整文件重写"入口,只用两条路:1) 读全文 → 拼新内容 → `WriteAllText(path, text, UTF8Encoding(false))`,换行沿用探测到的 `\r\n` / `\n`;2) 编辑器工具。b) **判据不是"CRLF=0"**,而是两条:`git diff --numstat -- <file>` 的增删行数**只等于你真正改的那几行**(出现"整文件级数字"就是被翻过),以及该文件的 CRLF 计数**与改动前一致**(基线可 0 可非 0:先测,再比)。
- 理由:被翻过的 diff 无法人工复核,等价于把改动藏起来;而"一律 LF"会把 HEAD 本是 CRLF 的文件整篇改写,制造出比 CRLF 本身更大的噪声,还顺带冲掉那两个文件的 blame。
- 数据:2026-11-14 实测(HEAD `9bfb179`)——`DECISIONS.md` 309 行 / CRLF=0、`PROGRESS.md` 249 行 / CRLF=0、`docs/layout-v2-design.md` 514 行 / CRLF=0(三者都是 LF、UTF-8 无 BOM);反例就是 `Pages/AiPage.cs` 与 `Pages/SettingsPage.cs`(HEAD 即 CRLF)。
- 可回滚:是(重新以 LF 写回即可),但已提交的"整文件重写"只能靠 revert 修。
- 偏离提示:如果将来引入 `core.autocrlf` / `.gitattributes`,先在这里补一条决策;当前仓库**没有**换行属性文件,全靠人工纪律。

### D-35 · 联机页的截图回归必须先归一化局域网地址枚举顺序,否则假报警

- 时间:2026-11-14
- 处境:默认渲染等价的截图回归(逐字节判等)里,联机页(`multiplayer`)两张 PNG 总是有差异,乍看像布局回归。实际差异只在**局域网设备列表**:该页会枚举本机所在网段的局域网地址,枚举顺序/内容随机器状态(网卡、在线设备)变化,与布局改动无关。
- 决定:对含动态内容的页做截图判等时,先**归一化再比**:把动态区(局域网地址文本块)按行排序或整体抹平后再比较,或者在比对脚本里只比"动态区之外"的区域;并把这条写进回归脚本的说明,避免下一轮又把它当回归排查。
- 理由:逐字节判等是最强的默认等价证据,但它的前提是"同一输入";动态内容必须先固定或排除,否则会为了假报警去改真代码。
- 数据:联机页差异集中在局域网地址区;其余站点(launch/library/download/settings/account 等)在改动前后 SHA256 相同。实现见 `artifacts/` 下的比对脚本与 D-26 的口径。
- 可回滚:是(纯判等方式,不动产品代码)。
- 偏离提示:不要为了"让截图一致"去固定或伪造局域网枚举结果 —— 那是改功能来迁就测试。

### D-36 · 体积回收(D-28)本轮结论:写范围内没有一个"可证明安全"的候选,维持不改

- 时间:2026-11-14(P2 包)
- 处境:compact 6,443,520 B 超出 D-19 红线 5,757,264 B 共 **686,256 B**(非布局功能造成,D-28 已按 D-11 先例豁免);P2 要求"在不动功能的前提下能收则收"。硬约束:不破坏 Win7/8.1、不加新 NuGet、不删 WebP 能力(D-20)、不削弱代码页解码。
- 决定:**本轮不改任何资源/工程配置**。实测当前 exe 内嵌资源 **35 条 / 3,157,337 B**,逐个候选判断后,两个大头(ImageSharp 628,416 + CodePages 527,029 = **1,155,445 B**)被硬约束直接禁止;其余能在写范围内动的(locales / model_rules / plugin-host 压缩)都要改**资源释放路径与 Python 侧读取**,超出 P2 写范围;图片类(hero.jpg 275,898 B、4 张预设壁纸 77,129 B)与架构 loader(arm64 147,520 / x86 120,944)属"降质或砍架构",不是可证明安全的回收。
- 理由:回收的收益(≤ 0.4 MB)远小于"静默改掉 I18n / 插件宿主读取路径"或"砍掉 32 位与 ARM64 支持"的风险;而红线已有 D-28 豁免,不影响本轮交付。**"不改 + 给数字与前置条件"是合格交付。**
- 数据(2026-11-14 实测,compact exe 6,443,520 B):内嵌资源 top:ImageSharp 628,416、CodePages 527,029、`TipCL.g.resources` 403,990(其中 `premiumassets/hero.jpg` **275,898**、BAML+图标字体 ≈ 60,206、4 张壁纸 77,129)、System.Text.Json 226,464、locales en 196,506 + zh 189,174(合计 385,680)、WebView2 loader x64 159,344 / arm64 147,520 / x86 120,944、WebView2 core 141,114 + wpf 39,429 + winforms 20,199、System.Memory 60,947、model_rules 39,748、plugin-host 脚本 94,048、Encodings.Web 35,106、Numerics.Vectors 33,140、其余 ~60 KB。合计 3,157,337 B。
- 可回滚:无需回滚(未改一个字节)。
- 偏离提示(要在正常机器上真正回收,必须先解决这些):
  1. **把资源释放路径纳入范围**:`Core/Services/Payload.cs`(把内嵌资源解到数据目录给 Python 读)不在本包写范围;locales / ai/model_rules / plugin-host 三类 JSON+mjs 压缩(实测可省 ≈ 390 KB)必须"构建期 gzip + Payload 解压 + Python 侧照读"三处一起改,还要保证 mac/linux 端口同步。
  2. **图片降质需要用户拍板**:`PremiumAssets/hero.jpg` 单文件 275,898 B(占 `g.resources` 68%),4 张预设壁纸 77,129 B;压它们 = 用户可见的画质变化,必须先拿到"允许降质到什么程度"的结论,并给逐图对照。
  3. **ImageSharp + CodePages(1.16 MB)与硬约束冲突**:D-20 要求保留 WebP 能力、E1-E5 要求不削弱代码页解码;若要动,必须先由用户重新裁决 D-19/D-20(例如允许 compact 侧只留 WebP 解码器)。
  4. **架构 loader 裁剪 = 功能裁剪**:arm64(147,520)+ x86(120,944)是 32 位与 ARM64 Windows 上 WebView2 的运行时依赖,砍掉等于放弃这两类机器(Win7/8.1 有大量 32 位),按本仓既有纪律属"须报备的裁剪",默认不做。
  5. **WebView2 WinForms(20,199)**:D-8 已试过 `ExcludeAssemblies` 与从 ReferencePath 移除,均未生效;要收益只能换 `ResolvePackageAssets` 思路,20 KB 收益 < 破坏 Costura 单包的风险。

### D-37 · 跨包截图基线不能当等价性判据:等价性只能靠同包内隔离 A/B

- 时间:2026-11-14
- 处境:验收期间我(Lead)拿 `artifacts/l1/before/`(10:20 拍的基线)去比后面各包的 `--shot`,把比出来的差异当成回归/等价性结论。但 L4 / L5 / L6 / L7a / D1 都落在那条基线**之后**,两边根本不是同一棵树,截图"不同"是**正常**的 —— 差异里混着"确实改过"和"基线年代不同"两个原因,无法归因。这个方法论错误由 P1 包当场纠正。
- 决定:要证明"某包不改变渲染",必须做**同包内隔离 A/B** —— 用该包改动前的**同一棵树**构建 exe,改动后在**同一条件**(同一页、同一尺寸、同一主题、同一 `TIPCL_HOME`、同一机器状态)重拍,两次**逐字节**比(P1 就是这么做的,结论"渲染影响 = 0 像素")。**跨包基线不能当等价性判据**,它只能当"页面大体没塌"的粗筛。
- 截图回归的两条前置:1) **同包隔离 A/B**(本条);2) **先归一化动态内容** —— 联机页的局域网地址枚举顺序必须先排序/抹平再比,否则必然假报警(D-35)。两条一起看才构成完整的判等前提。
- 理由:逐字节判等是最强的默认等价证据,但它的前提是"同一输入 **+ 同一基线来源**";基线与被测对象不同源时,判等结果不可解释 —— 既可能漏掉真回归(把变化归给噪声),也可能凭空造出回归(把基线年代差报成 bug)。证据目录按包分(`artifacts/<包>/{before,after}`),每包各自留一份"改动前"的 A 组。
- 数据:反例 = `artifacts/l1/before/`(10:20 拍摄)对比后续各包的 `--shot`;正例 = P1 的同包隔离 A/B,`artifacts/p1/{before,after}` 三对截图 **SHA256 逐字节相等** —— launch `84835403...`、tasks `E0C0972E...`、account `37AE547AFC48509B...`。
- 可回滚:是(纯取证与判等方式,不动产品代码)。
- 偏离提示:不要为了省事跨包复用同一组 baseline,也不要为了"让截图一致"去固定或伪造动态内容(后者见 D-35 的偏离提示)。

### D-38 · 体积回收(D-28)落地:A = Core 资源构建期 gzip(-386,560 B)、B1 = 移除 ImageSharp 传递依赖 CodePages(-527,872 B);compact 回到 D-19 红线内

- 时间:2026-11-14(task-11;基线 HEAD `9a3cc52`)
- 处境:上一条 **D-36** 的结论是"写范围内没有可证明安全的回收项,维持不改"。用户随后拍板:**把其中两条口子实施掉** —— (A)"把资源释放路径纳入范围"(D-36 偏离提示 1)、(B)"重新裁决 D-19/D-20"(D-36 偏离提示 3)。另两条(图片降质 353 KB、架构 loader 268 KB)维持不做(D-36 偏离提示 2、4)。
- 决定:
  a) **A = 构建期 gzip**:`Resources/{locales,ai,plugin-host}` 的 **15 个**源文件由 `tools/pack-core-resources.ps1` **确定性** gzip(幂等:同一输入逐字节相同)成同目录 `.gz`;`TipCL.csproj` 改为内嵌 `.gz` 且 **LogicalName 逐字不变**;`CoreResources.ReadByResourceName` 按 gzip 魔数(`1F 8B 08`)透明解压 —— 因此 `ReadBytes` / `ReadText` / `ListDir` 语义不变,**`Payload.cs` / Python 侧 / Node 侧零改动**,运行时释放到数据目录的字节与改造前**逐字节相同**。
  b) **B1 = 移除 `System.Text.Encoding.CodePages`**:它只是 ImageSharp 2.1.13 的**传递依赖**(`src/TipCL/obj/project.assets.json` 把它列在 ImageSharp 的 `dependencies` 里,全仓无直接 `PackageReference`),`src/TipCL/FodyWeavers.xml` 用 `<Costura ExcludeAssemblies="WebView2Loader|System.Text.Encoding.CodePages" ...>` 把它排除出单 exe。
  c) **漂移守卫** = `tests/TipCL.Tests/CoreResourcesPackTests.cs`:逐文件断言"内嵌资源解压后 == 源码树里的源文件字节",并顺带验证 csproj 的 LogicalName 映射(读不到就是 null → 红)。
- 数据(2026-11-14 实测,均为本仓标准全量构建 + 全量测试,构建目录固定为 `D:\项目\tipcl\windos\tipcl`):
  | 阶段 | compact `TipCL.exe` | premium `TipCL.exe` | 用例 | 内嵌资源 |
  |---|---|---|---|---|
  | 基线 `9a3cc52` | 6,447,616 B | 6,467,584 B | 422/422 | 35 条 / 3,156,837 B |
  | + A(`0c0f975`) | 6,061,056 B(−386,560) | 6,081,024 B(−386,560) | **437/437**(+15 漂移守卫) | 35 条 / 2,770,040 B |
  | **+ B1(`b19012c`)** | **5,533,184 B(−527,872)** | **5,553,152 B(−527,872)** | **437/437** | **34 条 / 2,242,767 B** |
  - **累计释放 914,432 B**;**compact 合规,余量 224,080 B**(D-19 红线 5,757,264;改造前超线 690,352 B,`tools/build-both.ps1` 的体积门禁由 `exit 1` 变为通过)。
  - 每档都是 **0 错 0 警**;`TipCL.WebView2Loader.{x64,arm64,x86}.dll` 三条在 B1 后**仍在**(证明 `|` 分隔符没把原有排除搞坏);ImageSharp 本体 628,416 B **保留**。
  - **B1 的硬验证(不能用"418/437 全绿"代替)**:把 compact exe **单独**放进一个目录(同目录**零个 .dll**),用纯反射夹具加载它并调 `WebpFallback.ToPng` 解真实**有损 VP8** WebP:`sibling .dll count = 0` / `input=4880 B output=25428 B pngSignature=True` / **`codePagesLoaded = False`** / `RESULT=PASS` —— 即单 exe 在没有 CodePages 的情况下仍能解 WebP,且该程序集**从未被加载**。
- 为什么**不换 ImageSharp 本体**(628,416 B)——用户已拍板"到此为止",三条证据留档(即 D-36 偏离提示 3 所要求的"重新裁决"结论):
  1. **全仓库没有任何 WebP 解码器**:`VP8|libwebp|WebpDecode|WebpDecoder|RiffWebp` 在 `src/**` **0 命中**;`docs/size-report.md` §3 写的"仓库内解码器替代 ≈ +40~70 KB"是**当时从未落地的计划**,不是既有资产。
  2. **仓库唯一的 WebP 样本是有损的**:`tests/TipCL.Tests/fixtures/webp-sample.webp`(4,880 B)的 RIFF 块是 **`VP8 `(有损)**,不是 `VP8L`(无损)—— 只写无损解码器既过不了 `WebpFallbackTests.RealWebpDecodesToPng`,也修不好真实场景(Modrinth / CurseForge 封面多为有损 WebP)。
  3. **等价替换要自己写一整套编解码**:VP8 有损(bool 算术解码 + 帧内预测 + IDCT/WHT + 环内去块滤波)+ VP8L 无损(LZ77 / 颜色缓存 / Huffman / 四种变换)+ VP8X/ALPH 容器 + PNG 编码器(net48 **没有** `ZLibStream`,得手写 zlib 头 + adler32)。这是几千行新代码;交半成品会在 `WebpFallback` 存在的意义上(Win7/8.1)造成功能性回归,**直接违反 D-20「不删 WebP 能力」**。→ **做不了,不做。**
- 另两条为何不做(维持 D-36 原判):
  4 **353 KB 图片降质**(`PremiumAssets/hero.jpg` 275,898 + 4 张预设壁纸 77,129)= 用户可见的**画质变化**,须先拿到"允许降质到什么程度"的结论并给逐图对照。
  5 **268 KB 架构 loader**(arm64 147,520 + x86 120,944)= 砍掉即**放弃 32 位与 ARM64**(含 Win7/8.1 大量 32 位机器),按本仓既有纪律属"须报备的裁剪",默认不做。
- 可回滚:A 与 B1 是**各自独立一笔**提交(`0c0f975`、`b19012c`),`git revert` 任一即可;`.gz` 为幂等生成物,回滚后可重建。
- 偏离提示(**后来者最容易踩的坑**):
  1. ⚠️ **生成 `.gz` 与改 csproj 必须在同一段持锁时间内背靠背完成**。改造前 plugin-host 是**通配** `<EmbeddedResource Include="Resources\plugin-host\**\*" />`,它**会匹配任何新增文件**:只生成 `.gz` 而没改 csproj 的话,plugin-host 会**同时嵌入"原文 + .gz"两份,exe 反而涨约 158 KB**,而且会**静默污染别人的体积基线**(只看字节数看不出来)。
  2. ⚠️ **`.gz` 文件名不能用"最后一段恰好是区域代码"的名字,否则会被塞进附属程序集**。本轮实测:`tipcl-plugin.d.**ts**.gz` 被 .NET SDK 的 culture 推断认成区域 **`ts`(Tsonga)**,于是它**没进主 exe**,而是进了附属程序集 `obj\Release\net48\ts\TipCL.resources.dll`(diag 构建日志原话:`为文件"Resources\plugin-host\tipcl-plugin.d.ts.gz"指定了区域性"ts"`、`获得了清单资源名称"TipCL.Resources.plugin_host.tipcl-plugin.d.gz"`),内嵌资源因此从 35 条掉到 34 条。**修法**:这 6 条 `EmbeddedResource` 全部加 `WithCulture="false"`(它们本来就不是本地化资源)。同类的还有 `foo.de.gz` / `foo.fr.gz` / `foo.it.gz` / `foo.es.gz` / `foo.ja.gz` 等。
  3. **改了 locales / ai / plugin-host 的源就必须重跑 `tools/pack-core-resources.ps1`**,否则内嵌的是旧内容 —— `CoreResourcesPackTests` 会当场红(它就是为此设的);`pack-core-resources.ps1 -Check` 可在构建前提前发现(干净树 exit 0)。
  4. **LogicalName 一个字符都不能改**(尤其别把 `.gz` 后缀写进 LogicalName):`CoreResources.ListDir` 靠 `TipCL.Core.locales.` 前缀 + "前缀后**恰好一个点**"枚举;资源名一旦变成 `...en.json.gz`,`ListDir` 会**直接把它过滤掉**。
  5. **`tipcl-plugin.d.ts.gz` 这类多点文件名不能套 `%(Filename)%(Extension)`**:`%(Extension)` 只取最后一段(`.gz`),会丢掉 `.ts`;csproj 里对它**单独显式**写全名。
  6. **`.ps1` 若含中文必须存成 UTF-8 带 BOM**:本机没有 PowerShell 7,Windows PowerShell 5.1 按 ANSI(cp936)读**无 BOM** 的 UTF-8 脚本,中文字符串字面量会解析失败(`The string is missing the terminator`)—— 本轮实测踩到。仓库现状:`tools/build-both.ps1` = UTF-8 带 BOM,`tools/dump-embedded-resources.ps1` = 纯 ASCII。
  7. **B1 的安全性不能用"全量用例全绿"证明**:`TipCL.Tests` 是 **net8.0** 且以 `SetTargetFramework=TargetFramework=net48` 引用 TipCL,测试宿主加载的是**它自己那份** CodePages。本轮以"**单 exe 隔离目录(同目录零 .dll)+ 真实 WebP 解码**"实测证明(见数据)。静态支撑证据:`TipCL.exe` 里 `System.Text.Encoding.CodePages` 的 **2 次出现都在 Costura 自己的 `costura.metadata` 资源内,不是 TipCL.exe 的 AssemblyRef** —— 即 TipCL 自身代码不引用它,真正引用它的是 `SixLabors.ImageSharp.dll`(其 #Strings 堆含 `CodePagesEncodingProvider`)。
  8. **Costura `ExcludeAssemblies` 的分隔符是 `|` 不是逗号**(XML **属性**形式,依据 Costura.Fody 6.0.0 自带 `Costura.Fody.xcf` schema:"delimited with **|**";XML **元素**形式才是"delimited with line breaks"):写成逗号会把整串当成**一个**程序集名 —— **既拿不到这 527 KB,还会把原有的 WebView2Loader 排除一并搞失效**。

### D-73 · R30 轮次的工作模式与验收口径:子代理施工 + 独立子代理验收;测试口径以实测为准(R30,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:本轮任务书(`D:\项目\TipCL` 工作根下的《TipCL 新版正式发布准备》)把工作模式写成硬规定「1 + 5」:主 agent 只拆活/派活/裁决/写本节/写待拍板清单,**不亲手写业务代码、不亲手验收**;同一时间最多 5 个子代理在线;验收子代理不能是做这个包的同一个。这**覆盖**了仓库历史里「M3 起禁用子代理、主 agent 亲自执行」的做法(`docs/dev/PROGRESS.md:33` 那条)。
- 决定:
  a) **工作模式按「1 + 5」执行**:WP-0 基线(1 个)、阶段 B 施工 4 个(WP-1 版本号与发版工程 / WP-2 Windows 验证 / WP-3 Linux 验证与口径 / WP-4 安卓端对齐)、阶段 C 总验收 1 个独立子代理(WP-5)。**验收交给没参与过施工的子代理**,只读、只跑、只报告,不修;发现问题开返工单由主 agent 派发。
  b) **各包报告落工作根,不落本仓库**:`D:\项目\TipCL\progress\R30-<包号>.md` + 证据 `progress\evidence\<包号>\`。本仓库内的 `progress\` 保留给历史包(M1–M4)。各包**不得**改 `docs/dev/PROGRESS.md` / `DECISIONS.md`,只在自己的报告里给材料,由主 agent 统一落「主 agent」小节。
  c) **测试口径以实测为准**:任务书写的「桌面全量 ≥476 条(476 = 248 + 227 + 1)」与实测对不上 —— 那个数字是 `docs/HANDOFF-d95a9472.md` 里 **Linux 侧的历史值**。本轮实测:Linux 侧 `tests\TipCL.Tests` **480**(479 通过 + 1 固定跳过)、Windows 侧 `windos\tests\TipCL.Tests` **450**,合计 **930**。⇒ **验收口径 = 两个测试工程各自全量跑通、稳定红为 0、已知 flaky 单列并附说明**;报告一律给实测条数,`476` 不作为判据。
  d) **并发构建用锁**:阶段 B 有 4 个包同时在同一仓库动手,所有 `dotnet build` / `dotnet test` / 出包脚本一律持 `D:\项目\TipCL\progress\.build.lock`(目录即锁);看到**不是自己地盘**的文件造成的红,标「跨包在途」并重试,不许替别人改。
- 理由:验收和施工分开才能避免「自己证明自己」;报告落在工作根是因为仓库根已是 Linux/Avalonia 移植树、而 `progress/` 在本仓库里已被历史包占用(命名冲突);口径以实测为准是因为历史数字会随手交接漂移,照抄会造出永远无法达成的验收条件。
- 数据:WP-0 报告 `progress\R30-WP0.md`(工作根);本轮主 agent 自己在 `docs/dev/PROGRESS.md` 落的「R30」小节。
- 可回滚:是(纯流程约定;报告是新增文件)。
- 偏离提示:**主 agent 的提交只应涉及 `docs/dev/PROGRESS.md` / `DECISIONS.md` 的主 agent 小节**;若某轮主 agent 不得不亲手改业务代码,必须在本条旁边补一条显式例外并写清原因。

### D-74 · R30 返工单处置:测试隔离缺陷本轮修、产品行为变更本轮不改(R30,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:WP-0 基线交回 4 张返工单(报告 §5.5):**R1** Windows 测试会读写**真实**用户目录 `%LOCALAPPDATA%\TipCL`(根因:`Utils.ROOT` 惰性缓存 + `windos\tests\TipCL.Tests\TestHome.cs:19-22` 只设环境变量、**不调 `Utils.SetRoot()`**;Linux 侧有 `TestIsolation.cs` 的 `[ModuleInitializer]` 兜住,Windows 侧没有);**R2** `Utils.WriteJson` 自称的 6 轮重试**覆盖不到** `MkStemp` 抛的 `UnauthorizedAccessException`(`windos\src\TipCL\Core\Launcher\Utils.cs:790` 的调用在 `try` 之外,`MkStemp` 只 `catch (IOException)`);**R3** Linux 侧 flaky `PhoneSyncPanelTests.SyncPanelEntry_RefusesWhenNotConnected`(`tests\TipCL.Tests\App\PhoneSyncTests.cs:66-67`,断言依赖静态 `Dlg` 全局状态);**R4** 口径核对(已由 D-73 销账)。
- 决定:
  a) **R1 本轮修**,但**限定在测试工程内**(照 Linux 侧 `TestIsolation.cs` 的做法给 Windows 测试工程补等价机制),要求「修前红 / 修后绿」或「修前写真实目录 / 修后只写隔离目录」的**对照证据**,并连跑 ≥3 轮全量。派给 WP-2(地盘 `windos\tests\`)。
  b) **R2 本轮不改**,只登记。它是**产品代码的行为变更**(杀软拦截新 tmp 文件时的重试与直写兜底),发版前改动它需要单独的验证轮次与用户可见影响评估;按本轮「无人值守、更保守、可回滚、不对外」的口径,本轮**不碰**。要求写进报告 + 建议登记进 `docs/RELEASE-DRAFT.md` 的已知问题。
  c) **R3 本轮修**,只改那一条用例(在断言前重置静态状态),**不放宽断言、不加 skip**;修完连跑 ≥3 轮证明不再红。派给 WP-3。
  d) **不跑安卓自举脚本 `TipCL-Android\scripts\build_rewrite_release.bat`**:它会从国内镜像下载数百 MB 的便携 JDK + Gradle + Android cmdline-tools 到仓库内 `.tools\`,还需要 NDK r26+ —— 无人值守期间属「制造大额外部副作用、不易回滚」。改为要求 WP-4 把「需跑什么、预计下载多少、写到哪里、怎么清理」写清楚,交用户拍板。
- 理由:R1 的风险是**真实用户数据可能被测试改写**(本轮只是"碰巧被拒"),属测试基建缺陷,修它边界清晰、可回滚、不改变产品行为;R2 是产品行为变更,风险与 R1 不同量级,不能顺手改;R3 是让「全量 0 失败」变得**可重复达成**的必要条件。
- 数据:WP-0 §5.5(含 `windows.trx` 里的堆栈证据 `Utils.MkStemp(...) Utils.cs:line 763` 由 `WriteJson :790` 调用);WP-0 §5.3 缺件清单。
- 可回滚:是(R1/R3 都是各自独立一笔提交)。
- 偏离提示:**「全量绿」不是 R1 修好的证据** —— 必须给「隔离根里写了、真实目录 mtime 没变」这类**定向**证据;同理 R2 未被修这件事要**主动写进发版草案的已知问题**,不能因为它没修就悄悄不写。

### D-75 · R30「修 / 不修」的分界线:修测试基建与断链功能,不修异常路径硬化(R30,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:阶段 B 四个包在施工中交回 11 张返工单,性质差别很大 —— 有的是**测试基建缺陷**(Windows 测试会读写真实用户目录)、有的是**已实现已翻译已暴露却因断链失效的功能**(Linux `language` 设置完全不生效)、有的是**异常路径下的健壮性硬化**(`Utils.WriteJson` 的重试缺口、`Dlg.AnyOpen` 无 try/finally)、有的是**文案诚信问题**(`.deb` 下「立即重启」其实不可达)。若无统一分界线,「顺手改」会把发版前的产品行为搅乱。
- 决定(本轮裁定原则):
  a) **修**:①**测试基建缺陷**(改它边界清晰、可回滚、不改变产品行为)—— R1 测试隔离、R3 flaky 用例侧防御;②**已实现、已翻译、已在界面上暴露、却因为少一根线而完全失效的功能** —— Linux `language` 断链(`I18nCore.InitLanguage()` 全树无调用点)。
  b) **只登记不修**:①**异常路径下的健壮性硬化**(`Utils.WriteJson` 的重试覆盖不到 `MkStemp`、`Dlg.AnyOpen` 无 try/finally)—— 属产品行为变更,发版前动它需要单独的验证轮次与用户可见影响评估;②**按钮文案诚信问题**(`.deb`/download-only 下「立即重启」不可达)—— 程序行为本身是对的(不替换、不重启、提示手动安装),缺陷只在文案;③**大额外部副作用**(安卓自举脚本 `build_rewrite_release.bat`,≥600 MB~1.5 GB 下载 + 需 NDK)。
  c) 所有「只登记不修」项**必须主动写进 `docs/RELEASE-DRAFT.md` 的已知问题**,不许因为有缺陷就悄悄不提。
  d) 「修」的包必须做**定向对照证据**,不接受「全量绿」当代证:R1 要「修复前红/修复后绿」或「隔离根里写了、真实目录 mtime 未变」;语言接线要「默认语言帧逐字节不变」+「注释掉那行守卫立刻变红」的变异验证。
- 理由:「产品行为变更」与「测试基建/断链修复」的风险量级不同 —— 前者会改变用户看到的东西,后者不会。用一条明确的分界线代替逐案拍脑袋,才能让「保守」可复核,而不是变成「什么都不做」或「什么都顺手改」。
- 数据:返工单与处置逐条见 `progress/R30-DECISIONS-PENDING.md` §二/§三;R1 的证据见 `progress/R30-WP2.md`;语言接线的证据见 `progress/R30-WP3b.md`。
- 可回滚:是(每个「修」各是一笔独立可 revert 的提交:`59f1c91`、`97458e6`、`e273e5c`、`a2f29d7`)。
- 偏离提示:**「全量测试全绿」既不能证明测试隔离修好了,也不能证明产品没变**。R1 必须给「真实用户目录 9328 个文件的 路径|长度|mtime 逐条不变」这类定向证据;语言接线必须给「默认语言 8 帧 SHA256 不变」。拿全量绿交差是本条最容易被打回的地方。

### D-76 · 文本资产的换行必须是仓库级约定,不能靠每台机器的 `core.autocrlf`(R30 WP-2b,2026-11-15,子代理施工 + 主 agent 授权)

- 时间:2026-11-15
- 处境:`.github/workflows/ci-windows.yml` 在 `windows-latest` 上**一 push 就红**(run #8,10 条 `CoreResourcesPackTests` 断言)。根因已算术证明:GitHub 的 Windows runner 系统级 `core.autocrlf=true`,而仓库**没有 `.gitattributes`** ⇒ 文本被结帐成 CRLF;而 `windos/src/TipCL/Resources/{locales,ai,plugin-host}` 那 15 个源文件是**构建期 gzip 成 `.gz` 再内嵌**,`.gz` 是在 LF 工作区重打的 ⇒ 「结帐后的源文件字节 == 内嵌 `.gz` 解压字节」这条守卫必然不成立。
- 决定:新建**仓库根** `.gitattributes`,**刻意只覆盖出问题的窄范围** —— `windos/src/TipCL/Resources/{locales,ai,plugin-host}/**` 的 `json|mjs|js|d.ts` 标 `text eol=lf`,外加 `Resources/**/*.gz` 标 `binary`(给将来可能引入的 `* text=auto` 兜底)。**明确不写 `* text=auto`**:那是全库结帐策略,属用户级决策,不是本包能替用户定的。
- 理由:①这是**发布门槛**(一 push 到 `windos/**` 就红),不是测试洁癖;②CRLF 结帐还会让 **exe 哈希随机器变化**,直接威胁「清单里的 sha256 对得上」;③窄范围保证**零重新规范化**(39 个资源文件的 `i/` 与 `w/` 两列与加入前逐条一致),不会把仓库变成一次大规模换行重写(对照 D-34)。
- 数据:`git status` 相对基线**只多出 `?? .gitattributes` 自身**,无任何 `M`;`git check-attr` 15/15 命中、范围外全部 unspecified;**模拟 CRLF clone**(`git clone -c core.autocrlf=true`)—— 加属性前 15 条守卫全红且 `Expected 192167 / Actual 189212` 与 CI 注解**逐字节相同**,加属性后 15 个文件 CR 全 0、守卫 15/15 绿、整个 Windows 工程 **454/454 绿**;范围外仍 CRLF(README 242、PROGRESS 1439、PARITY 673、update.json 6、SmokeTests.cs 21、verify-linux.sh 51)⇒ 规则是窄的。
- 可回滚:是(删掉 `.gitattributes` 即回到原状;它不改变任何已提交内容的字节)。
- 偏离提示:
  1. **不要用 `git checkout-index` 验 `eol=` 是否生效** —— plumbing 不做结帐转换,会给**假阴性**;必须用 porcelain `git checkout`。
  2. **未闭环的一环**:红线禁止 push,所以「GitHub runner 上真的绿了」要等下一次真实 CI。下一个人看到 CI 红了,先按 `CoreResourcesPackTests.cs:57-64` 的 Expected/Actual 口径复核,别先怀疑代码。
  3. Linux/Avalonia 侧 `src/TipCL.Core/Resources/**` **刻意没加**:该目录 `.gz` 数为 0、csproj 直接内嵌源文件(`TipCL.Core.csproj:39-40`)、守卫 `I18nCoreLocalesTests.cs:76-82` 只断言非空/体积/可解析而**不做逐字节比对**,与 EOL 无关(旁证:CI 的 `test (windows-latest)` job 一直在 CRLF 结帐的 runner 上跑且一直绿)。将来若给 Linux 侧也上 gzip 内嵌,**必须把这批文件一并纳入 `.gitattributes`**。

### D-77 · R30 两条环境纪律:`.ps1` 纯 ASCII + 禁用易撞名变量(R30,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:本轮**同一天里被同两个坑咬了两轮**,各有一个包中招:
  1. **PS 5.1 按 ANSI(cp936)读 UTF-8 无 BOM 的 `.ps1`** ⇒ 脚本里的中文**路径字面量**被读成乱码。WP-1 与 WP-4 都中招:第一次的脚本把 `D:\项目` 写成了 **`D:\椤圭洰`**,于是 6 个日志文件被静默写进一棵**乱码目录树** `D:\椤圭洰\tipcl\progress\evidence\{wp1,wp4}\` —— 不报错、不崩,只是"东西不见了"。
  2. **`$home` 变量名撞 PowerShell 只读变量 `$HOME`**(变量名大小写不敏感)⇒ 赋值静默失败,`TIPCL_HOME` 实际变成 `C:\Users\Administrator`,于是一次冒烟在**用户主目录根**写下了 `config.json` / `logs\` / `cache\`。**这正是 D-43 记过的老坑**(当年就是这么在用户目录根写下 `config.json` / `ai_chats.json` 的)。
- 决定:
  a) **`.ps1` 一律纯 ASCII(含注释)**,路径用 `$PSScriptRoot` 往上推或由参数传入,**不在脚本里写死中文路径**;确需中文则**必须存成 UTF-8 带 BOM**。
  b) **禁用易撞名变量**:不要用 `$home` / `$home` 的任何大小写变体当隔离目录变量;一律用 `$isolatedHome` 这类明确名字。
  c) **凡是启动 App 的脚本,必须回读应用日志里的 `home=` 并断言**它等于预期的隔离目录 —— 这是唯一能在"静默写错地方"时当场抓住的判据(WP-3b 就是靠它当场发现的)。
  d) `.ps1` 里的**绝对路径一律给全**(PS 5.1 的 `Set-Location` **不会**同步 .NET 的当前目录,`[IO.File]::ReadAllBytes('docs\x.md')` 这类相对路径会解析到会话起始目录)。
- 理由:这两个坑的共同特征是**失败是静默的**(不抛异常、退出码 0),只能靠"落地位置对不对"这类**外部断言**发现;而它们各自的后果都不轻 —— 一个让产物凭空消失,一个直接污染真实用户数据。
- 数据:WP-1 报告 §4.6 / §7.2;WP-4 报告 §9.6;WP-3b 报告 §8.1。主 agent 处置:核实内容后删除乱码树的 `progress\` 子树;同树下 `_tmp\tasks\win-accept-aipage` 是上一轮(2026-11-14)遗留的**空目录树**,R30 收尾时已复核「无任何文件」后一并删除,`D:\椤圭洰` 这棵乱码树**现已不存在**(`Test-Path` = False);并**独立复核**用户主目录 —— `config.json` / `ai_chats.json` / `ui-theme.json` / `phone_link.json` / `accounts.json` / `ai_memory.md` 全部 absent,`logs\` 与 `cache\` 目录都不存在。
- 可回滚:是(纯纪律,无代码影响)。
- 偏离提示:**「加 UTF-8 BOM」和「纯 ASCII」二选一,别一半一半** —— 只加 BOM 不加 ASCII 也安全,只写 ASCII 不加 BOM 也安全,但"中文 + 无 BOM"就是上面第 1 条。另外:**下一个在本机写 `.ps1` 的人,请把这条当成硬约束**,而不是"这次小心点"。

### D-78 · 对外文案只写「代码与证据能撑住」的话:查不到依据就删,未落地的功能不许写成可用(R30 阶段 D,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:发版说明(`docs/RELEASE-DRAFT.md` §4 Release Notes)是这一版**唯一对外**的文档。独立核对成员 `veri-notes` 拿它逐条对代码核了一遍,查出 **9 条断言与实现不符或无依据**,其中三条高危:
  1. 草案承诺「网页(`web`)与按钮(`button`)区块默认不出现,**要在设置里显式开启并二次确认**」—— 而 HEAD 上**没有那个设置开关、也没有那次二次确认**:设置页那行只是说明文字(`SettingsLayoutPage.cs:432`),同页「添加自建区块」按钮 `IsEnabled=false`、事件处理器传 `null`(`:427-428`),按钮自己的文案还写着"由下一包(L6)落地后在这里增删改"。用户照着发版说明去找,只会找到一个灰按钮。
  2. 「13 处写死的分栏全部可以拖」—— 实际**只有 6 处是左右两栏**(`PageLayoutHost.cs:108-238`;`LayoutSplitTests.cs:92` 自己钉的就是 6,第 7 条内嵌 `Writable=false`)。
  3. 「编辑时可以选正在编辑哪一套(窄窗/宽窗)」—— 全树**没有任何写 `variants` 的路径**,编辑器落盘恒写主 body。
  另外还有体积数字**自相矛盾**(§4 的 6,061,056→5,533,184/−8.7% 与文档基线的 6,447,616/−14.2% 打架,而 6,061,056 只是 A 步后的中间态)、「插件实测 10/0」已过期(HEAD 实测 **13/0**)、「分享」被写大(仓库没有分享通道,"分享"只等于导出 JSON 自己传)。
- 决定:
  a) **对外文案只写代码或证据能撑住的内容**。查不到依据的断言**一律删掉**或降级成不含具体数字的定性表述;
  b) **未落地的功能不许写成可用**(包括"在设置里开启""一键""自动"这类引导性措辞);缺口写进发版说明的**已知限制 / 已知问题**,而不是靠文案含糊过去;
  c) **不为凑文案补功能**:产品行为变更(补 UI、加开关、改默认值)一律不在本轮做 —— 文档包只管文案,发现功能缺口就上报,由用户在醒来后决定是否补;
  d) **数字类断言必须带口径与出处**(相对哪个基线、哪一步、哪个提交);口径算不通**就删数字**,只留定性表述,不许留自相矛盾的数字;
  e) 文案的**诚信**优先于**好看**:这一版宁可少写一条卖点,不可写一条用户一试就发现是假的。
- 理由:发版说明是用户第一次接触新版本的入口,一条假承诺的代价远大于少写一条功能;而且这些断言全都**可被代码复核**,一旦被用户或竞品指出,损失的是整个版本的可信度。测试口径(D-73)已经确立"以实测为准",这条是把同一原则推到**对外文档**上。
- 数据:`progress\evidence\wp5c\veri-notes.md`(逐条判定表 + 代码行号 + 11 条返工单候选);处置结果见 `progress\R30-REWORK.md` §五 与 `progress\R30-FINAL.md` §3.3。**布局 v2「仅 Windows」这条是证实的**(Linux 树 0 命中),保留。 **（2026-11-16 更正：R32 已把布局 v2 的核心移植进 Linux 树,代码尖 `1823c3c`——v2 文档 / 引擎 / 编辑器 / 右键「自定义布局...」/ 自建区块渲染;设置页布局视图、分栏 UI、整机方案、布局 JSON 卡片、AI 排版仍未落地。本条对 **1.2.0 发版**有效,不再代表当前树状态;清单见 `docs/README.md`「布局 v2:Linux 移植版的真实进度」。）**
- 可回滚:是(纯文案与口径;每个返工包各是一笔独立提交)。
- 偏离提示:**这条不是"少写就安全"的借口** —— 反过来也成立:能证实的卖点(布局 v2 三模式、12 列网格、AI 排版 `layout_get`/`layout_apply` + 每次 apply 前自动存「AI 备份 <时间>」、插件 Node/.NET 双宿主)该写就写全,只是每条都要能追到代码。**"查不到依据"必须是我自己去查过之后的结论,不是没查就删**。

### D-79 · R30 收尾判据:什么可以宣布、什么必须等用户签证、发版那天按什么顺序做(R30 收尾,2026-11-15,主 agent)

- 时间:2026-11-15
- 处境:本轮把 TipCL 推到"可以发版"的门口,但**授权切 tag / 发 release / push / 改公网清单**都要用户书面拍板(任务书 §3 红线 + §7 第 5 项)。需要把"我们签了什么字、没签什么字、还差什么"写成下一个人能直接接手的样子。
- 决定(收尾口径):
  a) **可以宣布的**:「**版本号定好就能进发版流程**」—— 独立总验收 + 返工复验两轮独立复跑后**签署**;任务书 §6 八条验收标准逐条 PASS(第 7 条只给到"可从磁盘证明的程度":并发上限不可硬证,只能给 mtime 旁证 + 当前快照)。
  b) **不签字的**:「**定好号就能一次成功发布**」。仍差 3 件:1 发版构建与 sha256 的绑定方式(已落成流程约定:最终件必须在**冻结且干净**的 commit 上出,同一份产物当场算哈希);2 **Linux 真机首次安装**(环境性,本机无 Linux,措辞已降级为代码级 ⇒ **不阻塞切 tag**);3 **`.gitattributes` 的真实 CI 复核**(红线禁止 push ⇒ 要等一次真实 push)。
  c) **必须用户签证的 5 项**(任务书 §7):新版本号(推荐 `1.2.0`)、Linux 是否随这一版首次正式发版、布局 v2 是否移植 Linux(本轮口径 = 不移植,发版说明按"仅 Windows"写)、安卓 `versionName` 是否与桌面同号、以及切 tag/发 release/push/改公网清单的时间点。
  d) **发版当天固定顺序**(漏一步就会静默失败或指向旧包):冻结 commit 且工作区干净 → 出包(Windows 走 `windos\tools\build-both.ps1`,**不要用 bin 里带 pdb 的 exe**)→ 发布 → 对**已上传资产**实算 sha256 → 回填 `update.json` 的三行(version/url/sha256)→ `curl` 复核资产与清单都能拉到。⚠️ 现在 `update.json` 唯一真实的 `url`+`sha256` 指向 **`v1.1.0` 的 exe**(已用下载+复算证实是真资产哈希、不是伪造),忘了改就会静默不更新或指向旧包。
  e) **对外文案的诚信口径见 D-78**;三条措辞红线继续生效:**不写「中英双语界面」**(Linux 界面文案未接线)、**不写「手机同步可用」**(手机端服务不存在)、**布局 v2 标 Windows-only**(Linux 树 0 命中)。
- 理由:把"能宣布"与"要等授权"分开写清,下一个人(或下一次会话)才不会把"材料齐了"当成"已经发了";而发版当天的顺序是把**不可逆动作**(发布、改公网清单)夹在**可复核动作**(算哈希、curl)之间,任何一步失败都还能停。
- 数据:`progress\R30-FINAL.md`(三部分汇总,含 §7 拍板清单)、`progress\R30-ACCEPT.md`(总验收 + 「修订 2:WP-6 返工复验」)、`progress\R30-REWORK.md`(返工台账)、`docs\RELEASE-DRAFT.md`(发版草案,全部未生效)。**注意:这些报告在工作根 `D:\项目\TipCL\progress\`,不在本仓库内,且工作根不是 git 仓库**(见 `D-WP4-10`)。
- 可回滚:是(本轮所有改动都是可单独 revert 的提交;三个清单文件与版本号生效值一个字节都没动)。
- 偏离提示:**别把"全量绿"当"能发版"** —— 本轮全量绿的条数(Linux **487** / Windows **465**)是在**本机 Windows 宿主**上跑出来的;Linux 产物与真机安装**从没验过**,`.deb`/AppImage 的真机行为只有代码级结论。宣布发版时要连带这句一起说。

### D-80 · 界面帧率角标:计帧走 `RequestAnimationFrame`、开关落 `config.json` 的 `ui_show_fps`、入口埋在设置左栏底部(R33,2026-11-20,用户需求)

- 需求:用户要「显示当前帧率,默认关闭,埋到设置的角落里面」。三条都当硬约束执行,不做成默认可见的 HUD。
- 决定一(**计帧口径**):用 `TopLevel.RequestAnimationFrame` 每帧回调计数,`DispatcherTimer`(500ms)只做采样。
  **不用**「定时器数自己跳了几次」:界面卡死时定时器照样准点跳,那种读数永远是名义值(60),对排障毫无用处。
  代价与风险:界面完全静止时 Avalonia 不出帧 ⇒ 读数会偏低甚至停住;要恒定刷新得自己每帧 `InvalidateVisual`,
  那等于常态烧 CPU,为用户明确说了「默认关闭」的排障开关付这个代价不值 —— **已知并接受**。
- 决定二(**落点**):开关进 `config.json` 的 `ui_show_fps`(不是 `ui-theme.json` 的 Extras),理由与 D-45 同:
  全仓只有一个用户配置文件,`LauncherConfig.Load` 会对 `DEFAULT_CONFIG` 里的新键做「老配置缺键 → 补默认 + 回写」,
  不用另写迁移。默认值 `false` 写进 `Config.BuildDefaults()`。
- 决定三(**入口位置**):设置页**左导航栏最底部**一行小开关,不放任何 `BlockHost` 设置区块里 ——
  区块会进布局方案 / 主题包,一个排障开关不该污染那两套用户数据,也不该在页签正文里占位。
- 决定四(**不吃的命中**):角标 `IsHitTestVisible = false`。它盖在窗口右下角,一旦吃掉命中,
  那片区域的内容按钮就点不到 —— 这类「看不见的拦截层」是本仓历史上最贵的缺陷类型之一。
- 数据:`progress/R33-FPS.md`(文件清单 / 自证 / 遗留);用例 `tests/TipCL.Tests/App/FpsOverlayTests.cs`(3 条:
  出厂默认关 / 默认不可见且钉右下角且跟着开关走 / 开关真落盘)。自证:App 批次 **358 通过 0 失败**;
  `--smoke` 三张真渲染图(关 / 开 / 深色照片壁纸)逐张核过。
- 可回滚:是(新增一个文件 + 五处小改 + 一条默认键,无数据迁移、无版本号改动)。

### D-81 · AI 助手功能补齐与旧口径更正:五包并行开发 + 集成分支合并(2026-11-21,主 agent 编排、AI-integration 合并)

- **背景**:用户要求「推荐的功能全部落地」。五个子代理在各自 worktree 并行(`ai/logs-fs` / `ai/perf-saves` / `ai/acct-layout-mp` / `ai/engine-mcp` / `ai/new-features`),
  主 agent 逐个复跑验收后合入 `ai/integration`(`--no-ff`,保留各分支历史)。逐项清单见 `docs/PARITY.md` §10 与 `progress/AI-*.md`。
- **更正 D-24**:「`tune_jvm / backup_save / dispatch_subagent / read_artifact / MCP 工具` 不写进 schema」中,tune_jvm / backup_save 及 ExtraTools 其余工具已在 AI-perf-saves / AI-logs-fs / AI-acct-layout-mp 落地(dispatch_subagent / read_artifact 早在 R1 已落地);
  「规则匹配只按工具名」已由 AI-engine-mcp 补上 content(限定参数)判定(`PermissionRules`,见 PARITY §9.4 第 5 行)。D-24 的原则「只注册真能执行的工具」不变,新增的 29 个工具都有真实现与测试。
- **更正 D-28**:「McpServer 不移植」已不成立 —— Linux 侧零依赖实现,只听 127.0.0.1,默认关;与参考版的**有意差异**是外部发起的写操作每次都要在启动器里确认(参考版直接执行)。
  理由:Linux 版没有「外部 agent 已经问过用户」的可验证信号,宁可多问一次。
- **工具表**:36 → 65 项。新增 Linux 独有工具(升级 / 预检 / 服务器 / 光影 / 诊断报告)在 Windows 版暂无对应,工具名不与参考版冲突。
- **「本对话都允许」的统一口径**:确认卡 `ConfirmCard.AllowAlways` 不给 delete_instance / delete_mod / restore_save_backup / fs_write / remove_server / apply_instance_upgrade;
  执行器侧再守一道:`ToolRunner.RunAsync` 只在 `!ForceConfirmWrites(MCP 外部调用) && !NeverAlwaysAllow && AllowsAlways` 时记入。
- **合并时修的两处**(只在合并后才暴露,单分支都是绿的):① 测试注入点 `LaunchPage.PreflightOverride` → `LaunchPreflightHook.Override`(避免在 UI 线程外触发 LaunchPage 静态初始化,同 D-44 一类问题);
  ② i18n 基线超限(3651 > 3605),只给「给模型看的」文字打 `i18n:ignore`,不掩盖界面文案,基线文件未改。
- **合并后三处调整**:硬件探测统一走 `SystemInfo`(删 `NfHardwareProbe`);高危工具确认卡名单收口;ClickSweep 按控件 Name 跳过 MCP 开关(免得测试进程占用 25585)。
- **遗留**:见 PARITY §10.4(界面文案未接 Tr、联机未真机跑通、MCP 确认框可能被遮挡、真模型端到端)。另记:`zh_CN.json` / `en.json` 里基线就有重复键 `"关"`(两处同值),本轮未动。
- 可回滚:是(`ai/integration` 尚未并入 main;各包分支保留)。

### D-82 · AI 助手第二轮:整合包分发许可、无代码内容的写入边界、模组测试环境走 MCP、测试进程不出网不弹窗(2026-11-21,主 agent 编排、AI2-integration 合并)

- **背景**:五个子代理并行(`ai2/stability` / `ai2/modpack` / `ai2/content` / `ai2/moddev-mcp` / `ai2/i18n-ux`),主 agent 合入 `ai2/integration` 后快进进 main。清单见 `docs/PARITY.md` §11 与 `progress/AI2-*.md`。工具表 65 → 78。
- **整合包分发许可**:mrpack 只链接规范允许的域名;CurseForge `allowModDistribution=false` 且 Modrinth 找不到 → 判「禁止分发」,export_modpack 拒绝导出、一个文件都不写;来源不明的本地 jar 默认不打包,只有用户显式同意(`allow_bundled_jars=true`)才打进 overrides。界面导出入口保持原行为(不做许可检查),但与 AI 共用 `ModpackExport.Export`,不另写一份导出逻辑。
- **无代码内容不放宽 fs_write**:数据包 / 资源包 / KubeJS 改为专用工具,各自限定写入目录并按类型校验;`pack_format` 只认对照表(来源 Minecraft Wiki,写在代码注释里),查不到的版本拒绝,不猜。KubeJS 只在实例真装了时可用,静态检查拦文件 / 网络 / 进程 / 反射类写法,风险 high。
- **内置助手不写、不编译 Java 模组**(用户 2026-11-21 明确决定):写代码与编译交给外部编程工具,TipCL 经 MCP 提供测试环境(create_test_instance / install_local_mod / revert_local_mod / run_test_launch / get_task_status)。测试实例 = `.instance.json` 的 `dev=true`;非 dev 实例装 jar 要 `allow_non_dev` 且执行器强制确认;长任务进度用查询工具而不是 progress notification(本机 MCP 没有 SSE);外部确认 120 秒没人点按拒绝,确认时主窗口置前。D-81 的 MCP 遗留三条(确认框被遮挡、无状态条、长任务无进度)由此关闭。
- **「本对话都允许」名单扩充**:在 D-81 的基础上再加 export_modpack / install_mods_batch / write_kubejs_script / revert_local_mod;确认卡与执行器两处都拦,缺一处都算缺陷。
- **测试进程不出网、不弹窗**:`HttpHandlerHook` + `TestNetworkIsolation` —— AI 通道只放行环回地址,其余当场回 400、不重试;界面回调一律走 `AiUiPost`,页面已卸载时丢弃。App 侧打开链接 / 文件夹统一走 `App/Common/ShellOpen`,与 Core 的 `Crash.ShellOpenHook` / `Auth.OpenBrowserHook` 共用测试钩子;源码守卫测试禁止页面直接 `Process.Start` 外部程序。理由:ClickSweep 曾因此真向外网发请求(连带偶发失败)、真弹浏览器。
- **工具结果里与界面共用的文字跟界面语言走**(预检条目、确认卡预览):界面是英文时,模型收到的也是英文;给模型看的提示词本身不翻译。
- **实际生效的内存 / GC 只算一处**(`EffectiveJvm.Resolve`:版本 → 实例 → 调用方 → 全局 → 4096);检查点新增「只记名单不存内容」的新建子目录操作,撤回时删除本次新建的版本目录、已存在的不删。
- **合并时修的既有缺陷**:install_* 参数(顶层 / extra 两种都认)与 task_id(字符串 / 字典两种都认),见 PARITY §11.3。
- **遗留**:见 PARITY §11.4。
- 可回滚:是(各包分支 `ai2/*` 保留;main 由 f1c070b 快进而来)。

### D-83 · AI 助手第三轮:补遗留、真 Linux 验证、无窗口视觉巡检(2026-11-21,主 agent 编排;AI3-integrator 合并到最后一步时因服务错误中断,主 agent 接手完成文档、复验与合并)

- **测试隔离再收紧**:改全局状态(Auth 钩子、Checkpoint 根目录、Config、Utils.ROOT 等)的测试类一律挂 `GlobalStateCollection`(不并行),并有守卫测试拦截新增的漏网类;合并时守卫当场拦下了 moddev / content / linux-real 新增的 6 个类,已补挂。
- **测试启动的进程归属**:run_test_launch 只关自己拉起的 PID;模组测试任务记录落盘(原子写、限条数),重启后进行中的任务标 interrupted。
- **撤回清空目录的口径**:只删本次新建、且撤回后为空的目录;原地升级的新建版本目录按「升级前后目录集合的差集」判定,不再靠目录名猜。
- **真 Linux 验证走 WSL2 + 用户目录 .NET**:不装系统包、不改系统设置;验证脚本在 `tools/linux-real/`。
- **视觉巡检是开发工具,不是产品功能**:`--visual-tour` 只在开发 / 测试时用;截图与报告放仓库外 `_visual/`,不进 git;剧本与报告生成脚本进 git(`tools/visual/`)。
- 可回滚:是(各包分支 `ai3/*` 保留;main 由 b6df4bb 快进而来)。

### D-84 · 界面对齐效果图的裁定(2026-11-21,用户原话「全部按照最好的来」,取舍由主 agent 裁定)


用户把取舍交给主 agent,原则:**按最新、最完整的设计做,功能一个不丢,已有用户数据不坏。**

#### 1. 准绳优先级(冲突时上面的赢)
1. v3 效果图(用户 2026-11-21 提供):`_visual\mockups\launch_v3.html`(启动页 常态 / 编辑态 / 组件库 / 宽 1000 窄 780)、`_visual\mockups\layout_v3.html`(「下载」页编辑态 + 设置 → 布局)。图里写明的规则是硬约束(launch v3 的 7 条、layout v3 里的交互)。
2. v2 效果图:`TipCL\windos\docs\mockups-hark\v2\`(launch2 / library2 / download2 / install2 / plugins2 / settings2,PNG + HTML)。
3. v1 效果图:`TipCL\windos\docs\mockups-hark\`(instance.html 实例详情等,v2 没覆盖的页面才用)。
4. Windows 实拍:`TipCL\windos\docs\ui-audit\hero\`(只在没有效果图时参考)。
5. 没有任何效果图的页面(AI、账号、任务、Java、服务器、游戏时长、反馈、联机等):不做结构重设计,只统一到 v3 的设计规则(见第 3 节),并修明显缺陷(截断、拉伸、错位、开发命名外露)。

#### 2. 具体裁定
- **实例库**:按 v2 做成实例卡片网格(每张卡:图标、名字、版本 / 加载器、模组数、游戏时长,按钮「启动 / 管理」)。Windows 现状里的「文件夹 + 版本选择」功能**不删**:点「管理」进实例详情(以 v1 instance.html 为准),版本列表、版本设置、存档、模组等都在详情里。
- **启动页**:完全按 v3。主区域(实例名 / 启动 / 联机)是固定层,不进布局系统;右侧组件区 4 列网格(列宽 74 / 行高 96 / 间距 12,尺寸 2×1 / 2×2 / 4×2),组件:游戏时长、服务器状态、快捷入口、便签(可多张)、时钟、最近截图;编辑条只有 添加组件 / 重置 / 完成,导入导出收进「⋯」,撤销重做走 Ctrl+Z / Ctrl+Y;窗口变窄时减列不缩字(取代 FitBox 缩放)。「启动游戏」旁是「切换实例 ⇄」;标题栏按 v3 盖在背景图上(深色半透明 + 白字)。AI 入口按 v3:右下浮钮 + Ctrl+K;标题栏的 AI 按钮由「设置 → 布局 → 标题栏」的开关控制(默认值以 layout v3 效果图初始状态为准)。
- **自由画布(canvas)模式**:按 v3 从界面上去掉(只留 列表 / 网格)。已有用户布局里的 canvas 页**加载时自动迁移成网格**(保留顺序与大致宽度),迁移前自动存一份「迁移前备份」方案;旧数据文件仍然读得懂。
- **设置 → 布局**:完全按 layout v3:副标题不露文件名;区块间距 = 紧凑 / 标准 / 宽松 三段;页签 = 一行可拖动胶囊(眼睛图标,「设置」锁定);标题栏 = AI 按钮 / 主题切换 / 账号名称 三个勾选;页面 = 缩略图卡片(默认 / 已自定义 + 编辑 / 恢复默认,默认显示 6 个,可展开全部);方案 = 卡片(正在使用 / 方案 / AI 备份,应用 + ⋯ 菜单);高级 = 可折叠(分栏宽度复位、危险组件开关、JSON 编辑、打开布局文件夹)。
- **页面编辑态**(以「下载」页为样板,所有可自定义的页通用):列表 / 网格 两种模式;网格 6 列,区块按列数缩放(拖右下角,显示「n / 6 列」);内置区块可隐藏(可从「添加」抽屉找回)、自建组件可删除;「添加」抽屉分「隐藏的内容」和「组件」;编辑条 添加 / 重置 / 完成 + ⋯;Esc 退出并保存,Ctrl+Z / Ctrl+Y,Delete 隐藏 / 删除选中;常态下右键页面空白处「自定义布局...」。
- **下载 / 安装**:按 v2 download2 / install2,并对齐 layout v3 里下载页的视觉(版本标签是小胶囊、行高紧凑、日期等宽右对齐)。
- **插件 / 设置其余子页**:按 v2 plugins2 / settings2。
- **主题色**:保留用户可选(效果图里绿 / 红都出现过),不当差异。深色主题每页都要过一遍。

#### 3. 全局设计规则(来自 launch v3 第 6、7 条)
- 圆角只用两档:8(按钮、输入、标签)/ 12(卡片、组件、浮层)。
- 字号只用五档:12 / 13 / 15 / 21 / 34。
- 常态不显示区块标题(组件里的标题是内容);开发命名(文件名、内部 id)一律不露给用户。

#### 4. 不变的红线
- 只改 Linux / Avalonia 主线;`windos/` 只读(Windows 版的界面对齐不在本轮)。
- 不弹任何窗口、不启动 Minecraft、不碰 `%LOCALAPPDATA%\TipCL`、不 push。
- 功能不减:任何被挪走的入口都要有新位置,并在 progress 里列出「旧入口 → 新入口」。



### D-85 · 布局 v3:编辑界面重做的七条边界 + 五路并行施工方式(R34,2026-11-20,用户拍板)

- 需求:用户评价布局自定义界面「一坨屎」,要求重做;三张 v3 效果图(`windos/docs/mockups-hark/v3/`)与任务书 `windos/GOAL-layout-v3.md` 已过目,七个开放问题用户回复「按建议拍板」。
- 决定:
  - Q1 canvas:界面只留「列表 / 网格」。已存的 canvas 页**读时**按网格推导(顺序先 y 后 x,`span = clamp(round(w×cols), MinCols, cols)`),**文档原样不改**,编辑器里提交一次后才写成 grid;AI `layout_apply` 收到 canvas 按 grid 处理并给提示。
  - Q2 实例库:保留区块编辑(文件夹 / 版本 / 实例状态,12 列),只换编辑态外观;pages3 效果图的实例库页作废。
  - Q3 网格手柄:右边缘 + 下边缘,去掉右下角;只在悬停 / 选中时出现。
  - Q4 默认布局:联机 / 游戏时长 / Java / 启动下方内容区改用 v3 默认(默认网格;游戏时长「概览」、Java「说明」默认隐藏)。文档里已有该页条目的用户不受影响。
  - Q5 单块页:≥2 块才挂「自定义布局…」;设置 → 布局的页面卡片不列 `SingleBlock` 页。
  - Q6 网页 / 按钮组件:新增全局开关 `UiPrefs.LayoutDangerWidgets`(默认关),只管它们是否出现在「添加」抽屉和组件表单;每个组件自己的 `settings.enabled` 与导入时强制关闭的规则不变。
  - Q7 Linux:本轮不同步,登记 WP-L7。
- 施工方式(用户原话「直接使用 5 个子代理并行开始跑,确保可回滚,实机没有我的运行不要跑」):
  - 回滚点:标签 `r34-baseline` = `4277a02`;`main` 与主工作区本轮不动。集成分支 `r34/base`;五个包各自在 `r34/l0`、`r34/l12`、`r34/l3`、`r34/l4`、`r34/l5` 分支和 `D:\项目\TipCL\_r34\<包>\` 工作区里施工。
  - 不跑实机:用户不在场时不启动 `TipCL.exe`(含 `--shot / --smoke / --i18n-check / --design-sheet`),只允许 `dotnet build` / `dotnet test`;截图与自检列入「待真机」。
  - 并行对接只靠运行时资源键与三处约定(任务书 §6.4),合并后由主 agent 接线;各包的新决定写在自己的报告里,合并时统一编号 D-82 起。
- 可回滚:是。删除 `_r34\` 下的工作区与 `r34/*` 分支即完全撤销,`main` 不受影响。
### D-86 · AI5:内置 agent 缺陷修复与测试安全网的六项裁决(2026-11-28,用户拍板)

- 处境:a1(Linux 为主的缺陷审核)与 a2(Windows 为主的优化任务书)合并为
  `windos/docs/改造工程:2611/AI-agent-合并任务书.md`,其中六处冲突或待定项需要拍板。
- 决定:
  1. 双实现收敛:本轮只做差异调研(docs/ai-agent-parity.md),合并与主循环拆分另立任务书;
  2. plan 模式计划审批改为**先审批再执行**,驳回后不执行任何写操作(Windows `Agent.cs` 原先是先执行、后审批);
  3. 未声明 `sideEffect` 的旧插件工具:方案 A,行为不变、仍然放行,结果统一标「内容不可信」;
  4. 验证在本机做:补 .NET Framework 4.8 Developer Pack、修 testhost 启动;「禁止 git push」不变;
  5. 分支沿用 `ai5/agent-fixes`,提交信息写成 `<type>(agent): AI5-<包号> <摘要>`;
  6. 「不询问」(dontAsk)由 ask→deny 改为 ask→allow;删除类仍拒绝,显式 deny 规则仍优先。
- 影响:第 2、6 条是有意的行为变化,单独成一组提交;完工后在本条补上实测结论。


### D-87 · AI5 执行期:体积红线的既有偏差与工具选择优化方向(2026-11-28,用户拍板)

- 处境:
  1. 开工前基线 compact `TipCL.exe` 实测 5,759,488 B,已超 D-19 红线 5,757,264 B 共 **2,224 B**。三方独立复现(裸 `dotnet build`、`tools/build-both.ps1 -Compact`、两个干净 worktree)结果**逐字节相同**;`pack-core-resources.ps1 -Check` 15 条全 ok,排除了资源重复嵌入。**与 AI5 任何改动无关**。任务书 §1 引用的「余量 224,080 B」是 D-38(2026-11-14)的旧记录,被误当成最近一次记录;最新记录实为 **5,534,208 B**(v1.2.0 / `25c4e64` / 余量 223,056)。
  2. 本轮各工作包必然新增体积(实测:win-perm +2,048、win-rollback +10,752、t-win +512、observ-o +8,704)。
- 决定:
  - a) **体积**:沿用 **D-11 / D-28 先例** —— 本轮**不回收**,各包如实记录改动前后字节数,体积回收**另立包**统一处理。不做「零增长」要求。
  - b) **工具选择**:采用**方案 1(补关键词 / 并入 CORE)的 1b 档(只补关键词)**。实测对比:1b 的 tools token **+0.4%**、1a' +4.1%、1a +9.2%(离验收线 +10% 仅剩 0.8 个点);方案 2(一行目录 + `find_tools`/`load_tools`)常驻表 **−19.9%**,但 92.5% 请求需额外一次往返,折算**净多花约 17.3 万 token/百回合**,仅当 prompt caching 生效时才转为净省。漏选成本基准:合并漏选率 23.5/百回合,一次漏选的全量重发 ≈1.2 万 token → 21.2 万/百回合。
  - c) `ACTION_RE` 命中即下发 33 个写工具这一支(收掉可让 tools token **−44.9%**,5150.8 → 2838.8),**另立包**处理,本轮不做。
  - d) C3 用的**离线回放探针入库到 `tools/`**,作为 C3 验收判据(漏选率下降 + 平均请求 token ≤ 现状 +10%)的**复核工具**。
  - e) **CI 补体积门禁:本轮不做**。CI 构建参数与 `build-both.ps1` 差 **+512 B**,且基线已超线、premium 未在 CI 构建,现在加会成为**不可信 / 常红**门禁。待体积回收包一并处理。
- 影响:DoD §10「compact 体积检查通过」在本轮按「**如实记录 + 既有超线豁免**」执行。
- 可回滚:是(验收门槛改回即可,代码不受影响)。
### D-88 · AI5:记忆容量上限统一为 200 与「不询问」豁免范围(2026-11-28,用户拍板)

- 处境：
  1. AI5-B1 把长期记忆统一到 FileMemory 后，容量上限由 Linux 原有的 `AiMemory.MaxItems = 200`
     变成 `FileMemory.MaxEntries = 80`(Windows 一直是 80)。旧记忆超过 80 条的用户,
     迁移后超出部分（最旧的那些）不再出现在记忆面板里；原 ai-memory.json 已改名为
     `.migrated` 完整留档，数据未销毁但需人工找回。
  2. 「不询问」(dontAsk)档在 D-87 改为放行、仅删除类除外,`launch_game` 等启动类工具
     在该档下也会被自动放行。
- 决定：
  - a) **两棵树 `FileMemory.MaxEntries` 统一提到 200**(Linux 与 Windows 同步改),
    以保住 B1 迁移前的用户数据，不出现「统一记忆抽象导致容量缩水」的回归。
    上下文开销不变:`MaxLoadChars = 4000` 才是加载上限，多存的条目不会进提示词。
  - b) **「不询问」只豁免删除类，维持不变**:`launch_game` 等启动类在该档下继续自动放行;
    不放宽到「启动类也拒绝」。
- 影响:`AiMemory.MaxItems` 自动跟随 `FileMemory.MaxEntries`;迁移的 evicted 计数与
  `ai_memory_migrate` 轨迹保留，超过 200 条时仍然会裁最旧的。
- 可回滚：是（改常量即可，文件格式不变）。

### D-89 · AI5:内置网关(builtin)档也认设置里的模型名与备用模型(2026-11-28,用户拍板)

- 处境:AI5-A8 做完粘性 fallback 后,我在实现里加了一道「诚实性闸门」——只在自定义端点(custom)档做降级。
  理由是查证发现 `Client.ResolveEndpoint` 的内置分支把请求体里的 model **写死**成
  `Defaults.DEFAULT_MODEL`(`deepseek-v4-flash`),`ai_model` / `ai_fallback_model` 在内置档
  根本不参与请求;在这一档降级只会出现「界面说已切到备用模型、实际发的还是内置默认模型」的假承诺。
  上报后用户裁决:**把内置档也扩展成支持**。
- 决定:
  - a) `Client` 新增 `EffectiveModel(settings)`:custom 档取 `ai_model`;builtin 档在 `ai_model` 非空时
    取它、为空时取 `Defaults.DEFAULT_MODEL`。`ResolveEndpoint` 的内置分支、`CurrentModel`、`ModelCaps`
    三处统一改用它,保证「实际发出去的模型 / 界面显示的模型 / 能力判断用的模型」是同一个名字。
  - b) `ai_fallback_model` 因此在两档都生效(粘性切换,见 `AiAgent.ShouldTryFallback`)。
  - c) 删掉 `AiAgent.FallbackApplies`(它唯一的存在理由就是「builtin 档改不了模型」,前提已不存在)。
  - d) 模型名被接口拒绝时,终态报错追加一句可读提示(报出该名字 + 指路「设置 → AI 助手」清空即可恢复默认),
    不再只甩「接口出错」。
- 风险(用户已知并接受):
  1. **破坏「内置网关什么都不让用户改」的既有设计**:模型名现在由用户设置决定,可以指向网关不认识的模型。
  2. **内置网关是否接受非默认模型名,我们没有验证手段** —— 它指向后端服务,本轮不许联网实测。
     若网关只认自己的模型名,用户设了别的名字会导致请求失败(D-89 d 的提示会指路改回去)。
  3. 视觉能力判断(`VisionCaps` → `CurrentModel`/`ModelCaps`)会跟着用户填的名字走:
     填了不存在的名字时,判断结果也以那个名字为准。
- 向后兼容:`ai_model` 与 `ai_fallback_model` 都为空时,请求体与旧行为**逐字节一致**
  (仍是 `Defaults.DEFAULT_MODEL`),有 `AiAgentLoopTests.BuiltinGateway_ResolvesTheConfiguredModelName` 钉住。
- 可回滚:是(把内置分支的 model 改回 `Defaults.DEFAULT_MODEL`、恢复 custom-only 闸门即可)。


### D-90 · 内置 AI 网关改双线(国内直连 / Cloudflare)+ 出口 IP 多来源择优(2026-11-29,用户指定:换 baseurl、按出口 IP 择优、别让机器人扫到)

- **需求**:用户要求把内置助手的 baseurl 改成 `https://api.luminaai.dpdns.org/`(CF 线路,国际出口用)或
  `http://new.3q.hair/`(国内直连),"内置多个 IP 来源检测、根据出口 IP 择优选择",并换一份新令牌,
  同时"防被机器人直接扫"。
- **决定一(两条线,一套凭据)**:内置网关有两条入口,同一套令牌、同一批模型;`Route` 按**出口 IP 的归属国**
  选线(CN → 直连线;其它含港澳台 → CF 线;判不出来 → 回落直连线)。**不按"哪条连得通"判**:两条一般都能通,
  选错线不报错、只是慢(跨境回源),所以判据取归属地。
- **决定二(多来源并发)**:5 个 IP 归属来源(ip-api / myip.com / ipwho.is / ip.sb / ipinfo)并发问,
  第一个给出国别者即为结论,总预算 3.5s;结论缓存 30 分钟,探测失败 2 分钟后再试且沿用上一次结论。
  单源被封 / 超时 / 返回垃圾都不影响结论 —— 这是"内置多个 IP 来源"的实际意义。
- **决定三(端点解析不许联网)**:`Route.Base()` / `LineId()` 是纯读缓存,因为它们在 UI 线程上被调用
  (AI 页刷新标签、设置页状态行);真去探测的只有 `Route.Warmup()`,只在应用启动 / AI 页 / 设置页这三个
  明确时机被叫,`--smoke` / 截图 / 自检等无头路径一概不叫(测试进程因此依旧不出网)。
- **决定四(判错自纠,但不越权)**:内置线**连接层**失败时换另一条线重试一次并记住该线路;
  HTTP 4xx/5xx 不换(服务端的真答复);自定义端点永不换线;用户强制指定 `ai_route` 时也不换。
- **决定五(令牌与模型必须同批换)**:线上实测新令牌只能访问 `deepseek-v4.1-flash:free`
  (`deepseek-v4-flash` 会回 "This token has no access to model ...",旧令牌已 `Invalid token`),
  所以 `Defaults.DEFAULT_MODEL` 一并改成 `deepseek-v4.1-flash:free`。Windows 侧 `model_rules.json`
  已有 `.*deepseek-v4[.-]1-flash(?:[.\-:/\[].*)?` 规则(1M 上下文 / 支持看图),不用改规则表。
- **补 D-89「风险 2」的实测证据**:内置网关确实只认**令牌有权限**的模型名 —— 设成没有权限的名字
  会回 `This token has no access to model <name>`(本次真机实测);所以 D-89 (d) 的可读提示是必要的,
  而内置默认模型名也必须跟令牌权限同批换(见决定五)。
- **决定六(防扫口径 = 延续既有做法,不加花样)**:地址与令牌继续以**单字节 XOR 字节数组**存放
  (两条线各一段 + 令牌一段),源码、文档、测试里不出现明文;实测 `TipCL.Core.dll` / `TipCL.exe`
  里搜 `luminaai` / `3q.hair` / `sk-10B6` 全无命中。轮换手续固化成 `tools/ai-endpoint-mask.py`
  (只吃命令行参数、不存密钥;`unmask` 可反向核对)。
- **决定七(不做的)**:不做"两条线测速择优"(会额外产生带令牌的请求,且收益被连接层换线覆盖);
  不动 `FirstRunWizard` 里给自定义端点用的模型名示例文案(要动四份词表,与本轮需求无关)。
- **数据**:`progress/AI6-线路择优.md`;用例 `tests/TipCL.Tests/Core/AiRouteTests.cs`(28 条)、
  `windos/tests/TipCL.Tests/AiRouteTests.cs`(10 条)。自证:Linux 侧 App **492 通过 / 0 失败**、
  其余 **1132 通过 / 0 失败**;Windows 侧 build **0 警告 0 错误**、test **813 通过 / 0 失败**;
  两条线的 `/v1/models` 与流式 + tools 的 `/v1/chat/completions` 真机 200。
- **可回滚**:还原 `Defaults.cs`(两版)里的三段字节数组与 `DEFAULT_MODEL` 即回到旧的单线行为;
  删 `Route.cs` 与 `Client.cs` / `LauncherConfig.cs` / 两个 `App` / 设置页 / AI 页的调用点
  即完全回到改动前。各改动点都在本仓 main 工作区,无数据迁移、无配置版本号变化。
