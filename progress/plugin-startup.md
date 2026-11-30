# 插件运行时 · 阶段四：启动加载 + 启用即运行 + 启用前权限确认

- 分支 `feat/plugin-startup`（基于 `main@0e50280`，#18 合并之后）；`windos/` 未动。
- 背景：#15（Node 运行时）、#16（WebKitGTK 内嵌）、#17（宿主 API）、#18（AI 宿主 API）合并后，
  插件已经能跑，但**没人把它拉起来**：`PluginsPage.Installed.cs` 的开关只调 `PluginRuntime.SetEnabled`
  （只写 `plugins.json`），启动时也没有 `LoadEnabled`；结果是用户看到「已启用」，实际什么都没发生。

## 做了什么

1. **`PluginHost.LoadEnabled()`（Core）**
   - 启动时把「已启用、清单可读、`engines` 满足、运行时能跑（Node）」的插件全部 `Start`。
   - 按 `manifest.dependencies` 做**拓扑序**：被依赖的先起；依赖没装 / 被禁用 / 自己起不来，
     被依赖方记一条「依赖的插件没有起来：…」并跳过，不硬启。成环按 id 顺序兜底，不互相拖死。
   - 已禁用的、清单坏的、`.NET/WPF` 插件（`NoRuntimeReason` 非空）直接跳过 —— 后者本来就没有运行时，
     不能在这里制造「启动失败」。
2. **`PluginHost.SetEnabled(id, enabled, granted = null)`（Core）**
   - 启用**真的启动**（返回 `state: running / error`，`runnable` 仍如实反映运行时支持）；
     禁用**真的卸载**（停止宿主 + 清运行状态），与参考版 `plugins_set_enabled` 语义一致。
   - `granted` 是启用前逐项确认过的权限，合并进 `PluginRecord.GrantedPermissions` 落盘；
     再启用时不再重复询问。
3. **启用前逐项权限确认（App）**
   - 开关回调改成 async：先算「manifest 有效权限 − 已授权」的差集，非空就弹
     `ConfirmEnableAsync`（列表复用 `PluginPermsView`，含 `system` 时显示红色警示），
     用户取消则开关回弹、不启用。安装时已经确认过的（`granted` 落盘）不再问。
   - 启用动作放在 `Task.Run` 上：Node 冷启动几百毫秒，不卡 UI 线程。
   - 启动失败（`state == error`）报「启用失败 + 原因」，不再一律报「已启用」。
4. **启动时自动加载（App）**
   - `App.OnFrameworkInitializationCompleted`：主窗口建好后 `Task.Run(PluginRuntime.LoadEnabled())`，
     日志记一条「启动时加载插件:…」。`--smoke` / `--visual-tour` 这类确定性截图路径不加载
     （装过的插件会往截图里弹界面）。
   - `desktop.Exit` 增加 `PluginRuntime.Shutdown()`（`PluginHost.Dispose` → 收起 node 子进程），
     不再留孤儿进程。
5. **文档同步**
   - `docs/PARITY.md`：§3「插件宿主运行时不移植」整条作废并改写；§7.2 表格按真实状态逐行改写
     （`PluginHostApi / PluginSessions / PluginTools / PluginLlm / PluginHooks / SecretStore / AgentPresets`
     由「不移植」改为「已移植」，`PluginAgentBridge` 维持不移植）；§6 的 `PluginHostPage` 行改成
     WebKitGTK 真嵌入；7.3 结尾的「没有内置插件运行时」诚实口径改写。
   - `docs/ai-agent-parity.md` §4.4 与 §5 第 1 条加「已过时」更正；
   - `docs/DELIVERY.md` 第 1 条「插件 WebView 降级」标为已消除。

## 测试

`plugin/PluginHostTests.cs` 新增/改写 4 条：

- `NodePluginReportsRunnable_DotNetReportsNoRuntime`：Node 段改成真起 `/bin/sh` 假宿主，断言启用后
  `state=running`、`IsRunning` 为真，禁用后为假（`.NET` 段口径不变）。
- `LoadEnabledStartsEnabledAndSkipsDisabled`：启用两个、禁用其中一个，`LoadEnabled()` 只返回启用那个。
- `LoadEnabledStartsDependenciesFirst`：`sh-app` 依赖 `sh-core`，假宿主按加载顺序落文件，断言
  `sh-core` 先于 `sh-app`。
- `SetEnabledRemembersConfirmedPermissions`：启用时传 `granted`，重新读 `plugins.json` 仍有 `ui/system`。
- `StopPersistsDisabled…` 改为直接改落盘状态（这条用例只关心停止后能读回 disabled，不需要真启宿主）。

结果：`--filter FullyQualifiedName~Plugin` **142/142** 连跑 3 次全绿；`src/TipCL.App` Release 构建通过。

## 真机验证（Xvfb + 真 Node 24）

1. **启动自动加载**：隔离 `TIPCL_HOME` 里放一个 `apply()` 写文件的插件，真跑主程序。
   日志 `启动时加载插件:hello`，插件的 `applied.txt` 落盘，`node --enable-source-maps …/host.mjs` 子进程在跑；
   退出后子进程消失，没有孤儿。
2. **启用前权限确认**：`--visual-tour` 剧本「点开关 → 截对话框 → 点允许并启用」，截图与控件树证实
   对话框列出 `ui / launcher / system` 三条（带中文说明）、`system` 红色警示、按钮「取消 / 允许并启用」。
   点允许后插件真的起来（`plugin-logs/hello.log` 只有「已启用 / 已启动」，无错误），
   插件的 `apply()` 跑完（`enabled.txt` 落盘，说明 `ui.toast` 也成功）。
3. **取消路径**：同一剧本改成点「取消」，开关回弹到「点击启用」、徽标「已禁用」，
   `plugins.json` 仍是 `enabled:false`、`granted` 仍为空，`plugin-logs/` 里一条记录都没有
   （没启动、也没有多出一次禁用）。这轮顺带修掉一个回弹副作用：代码把开关拨回去会再触发一次
   `IsCheckedChanged`，于是「取消启用」会接着执行一次禁用并弹「已禁用」——加了 `reverting` 闸门。
4. 这轮真机跑出两个**真 bug**，都已修：
   - `--visual-tour` 的接线漏了 `PluginHostBridge.Init()`，巡检里插件调 `ui.*` 回 `unsupported`
     （已补进 `VisualTour` 的生产同序接线）；
   - `PluginsPage.Installed.InfoFromDir` 把状态**写死**成 `"stopped"`，插件真在跑也显示「已停止」
     （改成读 `PluginRuntime.Info(id)` 的真实状态与错误）。

## 仍未做（如实）

- `.NET(WPF)` 插件的原生界面：契约基于 net48 + WPF，本进程加载不了；启用时如实告知不会被执行。
- 插件网页在原生 Wayland 会话下仍走降级（XWayland 按 X11 工作），理由见 `progress/plugin-runtime-node.md`。
- 插件自带的 npm 依赖不自动安装，需要插件打包时自带。
- 退出时给宿主 `host.shutdown` 的等待是同步的；插件宿主异常卡死时靠进程树回收，不额外弹窗。
