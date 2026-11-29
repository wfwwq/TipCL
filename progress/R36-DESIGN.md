# R36 实例回归修复 — 统一设计决策（三端）

> 本文档是“定方案”产物。证据见 R36-NOTES.md。编码按本文执行；不确定处标【待确认】。
> 红线：绝不碰真实用户目录（%LOCALAPPDATA%\TipCL、E:\.minecraft 等）；不弹窗；只本地提交，不 push / 不 tag / 不 release。

## 一、测试者反馈 → 根因 → 对策（映射表）

| # | 反馈 | 根因（已在代码坐实） | 对策 |
|---|------|--------------------|------|
| 1a | 下 26.3 又自己新建实例 | InstallPage `_autoName`：名字框默认=版本号（L80/386），名字不在列表→`create_instance`（L470） | 下载默认装入“当前实例”，不再以版本号命名新建 |
| 1b | 删掉 26.3 文件夹，重开又被建出来 | `_instance()`（BackendApi L3436-3449）目录不存在就 `Create()`；`Modpack.EnsureInstance`（L383）同理；`EnsureDefaultInstance`（L1770） | 读路径只读不建：新增 `_instance_ro()`，只读场景（列表/版本/存档/服务器等）一律不自动建目录 |
| 2 | 默认启动实例变成 26.3；导入的 .minecraft 不是默认 | 安装/启动把 `default_instance` 写成子实例（L3049 启动设默认；L1165 整合包；L3920 导入设默认） | 默认实例失效（目录不存在/不在列表）时回落到游戏根目录；不因单次下载而改默认 |
| 3 | 往 .minecraft 下了几个版本只识别到 1.21.11 | `ListInstances`（Instances.cs L75）：根未标记且有子实例→只返回子实例，根本体从列表消失；`get_version_rows` 走 `_instance()`→默认实例 | 根 `.minecraft` 始终在实例列表里（即使存在子实例）；版本列表要能看到根的版本 |
| 4 | 卸载后应用数据残留 | 无“清理应用数据”入口 | 设置页新增「清理应用数据」：默认只清缓存/日志/临时，绝不删游戏目录与存档；删游戏目录需显式二次确认 |
| 5 | AI 陪玩只能它自己玩 | 【插件侧，另见 R36-PLUGIN.md】 | 插件任务，单独落地 |
| 6 | 大肥鱼按钮响应慢 | 【插件侧】测试者已确认没丢，只是慢 | 插件任务 |
| 7 | 桌宠要能调大小 | 【插件侧】 | 插件任务 |

## 二、核心修复（三端统一语义）

### F1. 读/写路径分离 —— 读路径绝不建目录（修 1b、3）
- 现 `_instance(name)`：解析名→若目录不存在则 `Create()`。这是“手动删掉被重建”的根因。
- 改：
  - 保留 `_instance(name)` 作为**写路径**解析（安装/创建时仍可建目录）。
  - 新增 `_instance_ro(name)`：只解析、只在已存在时 `EnsureStandardDirs()`，**目录不存在绝不 Create**。
  - 所有**只读**后端把 `_instance(` 换成 `_instance_ro(`：get_version_rows / get_installed_versions / get_installed_mods(+entries) / list_saves / list_servers / list_media / get_playtime / build/get_launch_command / 导出类 / save 备份列举 等（NOTES 里 70 处调用中的只读子集）。
  - `Modpack.EnsureInstance`：仅写路径（安装整合包）保留建目录；不改。

### F2. 根实例永远可见（修 3）
- `Instances.ListInstances()`：当前逻辑“根未标记 .instance.json 且有子实例 → 只返回子实例”。
- 改为：**始终把根名放在列表首位**，其后接子实例（去重）。即恒等于“单根模式”分支的行为，无论根是否已写 `.instance.json`、无论是否存在子实例。
- 影响面：`get_instances`/`get_installed_versions` 的“全部实例”分支、`EnsureDefaultInstance`（根恒在→它恒空操作，保持）、AI Tools 的实例列举。

### F3. 默认实例失效时回落到游戏根（修 2）
- 新增 `Instances.EffectiveDefault()`：读 `default_instance`；若为空、或其目录不在 `ListInstances()` 里 → 返回根名（`RootName()`）。
- `_instance()` / `_instance_ro()` 的无参/空参分支、以及所有 `Py.Or(x, CONFIG.Get("default_instance","default"))` 的兜底，统一改成走 `EffectiveDefault()`，**去掉字符串字面量 "default"**（那个 "default" 名字本身就是 bug 源：它会去建一个名叫 default 的子实例）。
- 不因“单次下载/安装”自动改写 `default_instance`；仅在用户于设置页/实例页显式设定时写。
  - 【待确认】启动时 L3049 `Set("default_instance", inst.name)`：倾向**删除**此行（启动不应改默认）。若测试者本意是“最近启动即默认”，再加开关。先按“启动不改默认”做，文档标注。

### F4. 下载默认装入当前实例（修 1a）
- InstallPage：名字框不再默认=版本号。改为：
  - 默认选中/填入**当前实例**（`EffectiveDefault()`，经 get_instances+get_setting 得到），即“装入已有实例”。
  - 版本号仅作为“新建实例”时的占位建议，且需用户主动切到“新建实例”。
  - UI：实例改为可选“已有实例下拉 + 新建”二选一；默认落在“已有实例=当前实例”。
  - 三端 InstallPage 各自改（Win `Pages/InstallPage.cs`、Lin `Pages/Install/InstallPage.cs`、Mac `Pages/InstallPage.cs`）。

### F5. 清理应用数据（修 4）
- 后端新增 `clean_app_data(scope)`：scope ∈ {cache, logs, temp, all_but_games}。**默认绝不**递归删 `instances_dir` 及其 saves。
- 删游戏目录单独入口 + 二次确认 + 明确文案；默认不选中。
- 设置页「关于/维护」区新增按钮。三端同。

## 三、平台落点
- Windows：`windos/src/TipCL/{Core/BackendApi.cs, Core/Launcher/Instances.cs, Core/Launcher/Instance.cs, Pages/InstallPage.cs, Pages/SettingsPage.cs, Core/Launcher/Ai/Tools.cs}`。
- Linux：`src/TipCL.App/Common/Api.cs`、`src/TipCL.Core/Launcher/Instances.cs`、`Pages/Install/InstallPage.cs`、`Pages/Settings/SettingsPage.SaveLoad.cs`；`Common/Launch/LaunchCore.cs` L99/364。
- Mac：改在 `r35/mac-int`（实例链路与 r32-mac-more 一致）。文件同 Linux 布局，InstallPage 在 `Pages/InstallPage.cs`。

## 四、测试（每端都补）
- `_instance_ro` 不建目录：删除子实例目录后调只读 API，断言目录未被重建、调用不抛。
- `ListInstances` 恒含根：建一个子实例后断言列表含根名且在首位。
- `EffectiveDefault` 回落：`default_instance` 指向不存在目录 → 返回根名；不新建 default 子实例。
- InstallPage 默认装入当前实例：默认不走 `create_instance`（源码级/逻辑级断言，复用现有 SourceTests 风格）。
- `clean_app_data` 红线：断言默认 scope 不触碰 instances_dir / saves。
- 不破坏既有：SilentMutationGuard、TestIsolation、CoreResourcesPack（.gz 逐字节）等保持绿。

## 五、纪律
- C# 源：LF、无 BOM、Tab 缩进；用 Edit 精确替换，改完 `git diff --stat` 自检行尾。
- 全程后台、不弹窗（已确认 no-popup）。
- 构建/测试：`dotnet build` + `dotnet test`，后台跑；Win 测试宿主 net8 引用产品 net48。
- 提交：三端各自 worktree 本地 commit，**不 push、不 tag、不 release**。
