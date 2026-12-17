# 测试运行说明（tests/）

## 常用命令

在仓库根执行：

```bash
dotnet test tests/TipCL.Tests/TipCL.Tests.csproj
```

Windows / Linux 同一条命令；`tools/build.sh Release --test` 与 `tools/build.ps1 -Test` 是封装。
测试工程目标框架 `net8.0`，用 `Microsoft.NET.Test.Sdk 17.11.1` + xunit。

## 中文路径 / 沙箱检出下 testhost 启动失败（2026-12 排查结论）

### 现象

在 `D:\项目\TipCL\TipCL` 这类含中文的检出里跑 `dotnet test`，testhost 起不来：

```
源"…\TipCL.Tests.dll"的 Testhost 进程已退出，但出现错误: Cannot use file stream for [D:\
Invalid runtimeconfig.json [D:\
```

第一眼像 vstest 把 `--runtimeconfig` 的路径按 GBK/ANSI 截断了。**这个判断是错的，别按编码去改。**

### 证据与真正原因

1. `dotnet test --diag` 里 vstest 传给 testhost 的命令行是完整的，中文没有丢：
   `--runtimeconfig "D:\项目\TipCL\TipCL\tests\TipCL.Tests\bin\Debug\net8.0\TipCL.Tests.runtimeconfig.json"`。
2. 用 `COREHOST_TRACE=1 COREHOST_TRACE_VERBOSITY=4 testhost.exe --runtimeconfig …` 直接跑，真实错误是：
   `Cannot use file stream for [D:\项目\…\TipCL.Tests.runtimeconfig.json]: Permission denied`
   —— 失败点是**读权限**，不是编码。控制台那半截 `[D:\` 是 host 的错误输出在宽字符转窄字符时，
   遇到第一个非 ASCII 字符就截断了；换成 ASCII 路径就能看到完整路径。是 host 的显示 bug，误导性极强。
3. 对照实验（结论可重复）：
   - 把同一份 `bin` 用 `robocopy /COPYALL` 连 ACL 一起复制到**纯 ASCII 路径**，照样
     `Permission denied` —— 与中文无关；
   - 复制成普通权限（不带原 ACL）→ testhost 正常启动；
   - 硬链接保留原文件权限 → 仍然 `Permission denied`。
4. `icacls` 显示 `D:\项目\TipCL\TipCL` 整棵树（不只 `bin`，连 `.git`、源码都算）带
   `Low Mandatory Level` 标签，DACL 里是沙箱进程留下的 `S-1-4-…` / `S-1-15-2-…` 权限。
   `bin` 里由 `Microsoft.TestPlatform.TestHost` 包复制进来的 `testhost.exe` 也是 Low 标签，
   启动后实测进程完整性级别是 4096（Low），读不了同目录下继承自沙箱 DACL 的
   `runtimeconfig` / `deps` / `testhost.dll`。
5. 干净的中文路径克隆（普通权限）全量测试能过：2080 通过 / 11 跳过 / 0 失败。

**结论：中文路径本身不会让 testhost 挂掉；是检出目录/构建产物的完整性标签与 DACL 拒绝了读取。
ASCII 路径的检出如果也被沙箱标记过，会以同样方式失败（已用保留 ACL 的副本在 ASCII 路径复现）。**

### 处理

- 仓库内置兜底：`tests/Directory.Build.targets` 在 `tests/` 路径含非 ASCII 字符时，构建后删掉输出目录里的
  `testhost.exe` / `testhost.x86.exe`，让 vstest 回落到 `dotnet exec testhost.dll`（`dotnet.exe` 在
  `Program Files` 下、没有 Low 标签，读这些产物不受影响）。只对 `tests/` 下的工程生效。
- **注意**：直接 `dotnet test` 仍然会失败。VSTest 目标内部会再跑一遍「把 Content 复制到输出目录」，
  把 NuGet 包里的 apphost 又拷回来（日志里能看到 `microsoft.testplatform.testhost\…d	esthost.exe → bin\…`），
  所以删除必须发生在**构建之后、单独一次 `--no-build` 运行之前**。可靠的两步：
  ```powershell
  dotnet build tests/TipCL.Tests/TipCL.Tests.csproj
  dotnet test  tests/TipCL.Tests/TipCL.Tests.csproj --no-build
  ```
  或者直接用封装脚本（内部就是这两步）：`powershell -File tools/test.ps1 [-Filter <名字过滤>]`。
  已在本机 `D:\项目\TipCL\TipCL`（带 Low DACL 的检出）上验证：脚本跑 8/8 通过，子代理的全量验证是 2156 通过 / 0 失败。
- 不要用 `--artifacts-path` / 把 `bin`、`obj` 重定向到 `%TEMP%` 来绕：产物一搬走，`VersionLandingPointsTests`、
  `LayoutV3TokensTests` 这些「从 test 程序所在 bin 往上找仓库根」的用例就找不到 `TipCL.Linux.sln` /
  `docs/dev/GOAL.md`（实测 `--artifacts-path` 下 32 条里 10 条失败）。这条路只在临时跑少数用例时可用。
- 手动兜底：删掉 `tests/TipCL.Tests/bin` 里的 `testhost.exe`（或整个 `bin`/`obj`）后 `--no-build` 重跑，
  或把检出重新克隆到普通目录（干净中文路径克隆全量 2080/0 通过，说明中文路径本身不是问题）。
  排查时用 `COREHOST_TRACE=1` 看 host 的真实错误；`--diag` 只能看到 vstest 侧的日志。

## 验证记录（2026-12-04）

| 场景 | 命令 | 结果 |
|---|---|---|
| 干净中文路径克隆 `D:\中文仓库\TipCL`（51d5c47，未加修复） | `dotnet test tests/TipCL.Tests/TipCL.Tests.csproj` | 2080 通过 / 11 跳过 / 0 失败（26m1s，长耗时来自套件里原有的慢用例） |
| 保留 Low ACL 的复现副本 `C:\中文低权限\TipCL`（对照组） | `dotnet test … --no-build` | 复现 `Cannot use file stream for [C:\` / `Invalid runtimeconfig.json [C:\` |
| 同一副本删掉 `testhost.exe` 后 | `dotnet test … --no-build` | 2156 通过 / 11 跳过 / 0 失败（2m55s） |
| 同一副本 + `tests/Directory.Build.targets`（`--no-build`，测试前 testhost.exe 仍是 Low 标签） | `dotnet test … --no-build` | 2156 通过 / 11 跳过 / 0 失败（1m53s） |
| 本机主检出 `D:\项目\TipCL\TipCL`（带 Low DACL）+ `tools/test.ps1` | `powershell -File tools/test.ps1 -Filter TimeMachineAiTests` | 8 通过 / 0 失败（脚本内部 build + `--no-build`） |
| 同一检出用 `--artifacts-path %TEMP%` | `dotnet test … --artifacts-path …` | 32 条里 10 条失败（产物搬走，找不到仓库根）——不推荐 |
| 干净中文路径副本 `C:\中文终验\TipCL`（51d5c47 + 修复） | `dotnet test tests/TipCL.Tests/TipCL.Tests.csproj` | 2080 通过 / 11 跳过 / 0 失败（1m53s） |
| ASCII 路径 worktree | `dotnet test tests/TipCL.Tests/TipCL.Tests.csproj` | 2080 通过 / 11 跳过 / 0 失败（2m32s） |
| 解决方案构建 | `dotnet build TipCL.Linux.sln` | 0 错误 |

> 说明：中文路径全量第一次跑到 578 条时遇到过一次偶发 testhost 崩溃（前 578 条全过，
> 与权限问题无关），串行重跑即 2080 全绿；同时跑多份全量测试时更容易触发。CI/本地并发跑多份
> 时建议串行，别把并发崩溃和上面的权限问题混为一谈。

### 还原确认的建议与执行权限

`rule-copy-first-restore` 复用现有 `service.saves.restore` 能力，不安装时保持原来的确认方式。
选用后，存档管理仍显示复选框，初始不勾“覆盖”；经典列表默认提示恢复为副本。
只有启动器已核验的官方恢复规则允许、选中的规则没有禁止时，操作者才可显式选择覆盖。
官方资源缺失、损坏或已选普通规则待恢复时，不允许通过桥接参数直接覆盖。

筛选 `ReviewedRestoreDefaultSuggestsCopyWithoutGrantingOverwrite` 验证双端实际还原和安全 ZIP；
`SaveManagerRestorePickerUsesTheCopySuggestionWithoutDisablingExplicitChoice` 验证 Avalonia 的真实存档
管理控件（无头，不视为 OS 原生）。故障运行只移除或损坏 `official-runtime/save-restore.json`，
设置 `TIPCL_TEST_RESTORE_PAYLOAD=missing` 或 `tamper`，保持其他规则原样。
