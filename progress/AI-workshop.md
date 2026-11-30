# AI-workshop · 内置 AI 自己写、编译、安装 MC 模组

分支 `feat/mod-workshop`(基于 `main@9b9005f`)。提交前缀 `AI-workshop:`。

本文件是本包唯一的进度记录。

## 0. 定位（和 AI2-moddev-mcp 的关系）

`progress/AI2-moddev-mcp.md` 当时的定位是「内置助手不写、不编译 Java 模组」，让外部编程工具写、TipCL 当测试环境。
用户这一轮明确要反过来：**内置 AI 自己写、自己编译、自己装**。两套并存：

- 工坊（本包）：内置助手从零建工程 → 写代码 → 编译 → 报错自己改 → 产出 jar → 装进实例；
- 测试环境（AI2-moddev-mcp，未改）：外部工具编好的 jar 拿来当测试实例跑一次、看能不能进主菜单。

工坊的产物同样可以走 `install_local_mod`/`run_test_launch` 这条路（工坊的 `mod_workshop_install` 直接复用它）。

## 1. 安全边界（这是本包最重要的设计）

**模型拿不到任意命令执行。** 五个工具里唯一会起进程的是 `mod_workshop_build`，而它落到进程的只有一条命令：

```
<工坊缓存>/toolchain/gradle-<版本>/bin/gradle build --no-daemon --console=plain --stacktrace
```

约束在 `WorkshopProcessRunner` 里逐条硬编码：

1. 工作目录必须**在工坊目录里**（`Path.GetFullPath` 前缀比较，`..` 也绕不过去）；
2. 可执行文件必须**在工具链目录里**（防止把 `bash` / 用户自己的程序当 gradle 传进来）；
3. 参数是拼好的固定数组，`UseShellExecute=false`、`ArgumentList` 逐项传，**不经 shell**；
4. 超时（默认 20 分钟）到点杀**整个进程树**；用户取消同样杀树；
5. 输出只保留最后 512 KB（构建报错总在末尾），日志边收边转发给任务卡；
6. 退出判定用 `Exited` 事件 + 主动 `CancelOutputRead`：Gradle 会 fork 单次 daemon，孙子进程继承管道时
   不能等 EOF（实测：6 秒就失败的构建，旧写法会陪等到 20 分钟超时）。

下载只有两个官方源，且都校验 sha256：

- JDK：Adoptium `assets/latest` 接口（拿 package.link + checksum，而不是不带校验的 `binary/latest` 直链）；
- Gradle：`services.gradle.org/distributions/gradle-<版本>-bin.zip` + `.sha256`。
- 解压后统一走 `TarFile.ExtractToDirectory` / `ZipFile.ExtractToDirectory`（自带越界检查），再逐条核对路径前缀。
- Unix 上 zip 不保留权限位，解压后给 `bin/` 补可执行位（不补就是 EACCES，踩过）。

`GRADLE_USER_HOME` 指到工坊缓存里，**依赖缓存也在工坊内**，`mod_workshop_clean` 能真的清干净（不散落在 `~/.gradle`）。

## 2. 受支持的组合（`WorkshopMatrix`）

| 加载器 | MC 版本 | Java | Gradle | 构建插件 |
|---|---|---|---|---|
| fabric | 1.21.1 / 1.20.4 / 1.20.1 / 1.19.2 / 1.18.2 | 21 / 17 / 17 / 17 / 17 | 8.10 / 8.8 ×4 | Loom 1.7-SNAPSHOT |
| forge | 1.20.1 / 1.19.2 / 1.18.2 | 17 | 8.8 / 8.8 / 7.6.4 | ForgeGradle [6.0,6.2) |
| neoforge | 1.21.1 / 1.20.6 / 1.20.4 | 21 / 21 / 17 | 8.10 / 8.8 / 8.8 | ModDevGradle 2.0.78 |

不在表里的组合**直接拒绝并列出可用项**，不猜版本、不「试了再说」。

## 3. 工具（schema + ToolMeta.ALL + ToolRunner 分发三处注册）

| 工具 | 只读 | side_effect / 风险 | long_running | 说明 |
|---|---|---|---|---|
| `mod_workshop_info` | 是 | read / low | 否 | 支持组合、JDK/Gradle 装没装、工程列表、占用字节 |
| `mod_workshop_create` | 否 | write_local / medium | 否 | 建工程骨架（不联网、不编译）；`mod_id` 正则 `^[a-z][a-z0-9_]{1,63}$` |
| `mod_workshop_build` | 否 | write_local / medium | 是 | 起 Gradle 构建，返回 `task_id`，用 `get_task_status` 轮询；同一时间只允许一个 |
| `mod_workshop_install` | 否 | write_local / high | 否 | 校验 jar → 复用 `ModDevOps.InstallLocalMod`（检查点、旧 jar 备份、`allow_non_dev` 二次确认） |
| `mod_workshop_clean` | 否 | delete / high | 否 | 清 projects / toolchain / all，返回释放的字节数 |

关键词（`AiData.KEYWORD_TOOLS`）：写模组 / 做个模组 / 模组工坊 / 编译模组 / 写个mod … 命中才带上这 5 个工具 + `get_task_status`。
系统提示词新增「模组工坊」一节：先说清编译-修错循环、同一错误最多两轮、首次下载体积、复杂模组要如实说可能编不过。

## 4. 数据布局

```
<TIPCL_HOME>/cache/mod_workshop/
  toolchain/jdk-<major>/           Adoptium JDK（.tipcl_ready 标记，半截目录不算可用）
  toolchain/gradle-<版本>/          Gradle 分发包
  toolchain/gradle-user-home/       Gradle 依赖缓存（清理时一起删）
  projects/<mod_id>/               build.gradle / settings.gradle / gradle.properties / src / dist
```

工程里 `.workshop.json` 记 loader / mc / 名字 / 上次构建状态与产物路径。

## 5. 模板

按官方 MDK 裁剪到「能编出一个空模组」：

- Fabric：`fabric-loom` + `loom.officialMojangMappings()`（不钉 yarn 版本，少一张映射表）+ `fabric.mod.json`（entrypoint 指向 `com.example.<mod_id>.ExampleMod`）；
- Forge：ForgeGradle 6 + `mappings channel: 'official'` + `META-INF/mods.toml`；
- NeoForge：ModDevGradle 2 + `META-INF/neoforge.mods.toml`；
- `settings.gradle` 必须写 `pluginManagement { repositories { … } }`：Gradle 默认只查 Plugin Portal，
  loom / FG / ModDevGradle 都不在那里（少了这段第一次真机构建就 UnknownPluginException，已修）。

## 6. 验证

- `tests/TipCL.Tests/Core/WorkshopTests.cs`：27 条，**不联网**——
  组合表（别名、未知拒绝）、三种模板落盘内容、mod_id 校验、jar 元数据校验、
  工具链准备调用、构建成功/失败/超时、工程重复创建、清理、沙箱（工作目录越界 / 可执行文件越界 / 非零退出 / 超时杀进程）、
  以及**安装成功路径**（真实例的 `mods` 里出现工坊产物，非 dev 实例走 `allow_non_dev`）。
- 真机端到端（`fabric` / `forge` / `neoforge`，Linux）：见 §6.1。

### 6.1 真机结果

真机（本机 Linux，`fabric` + `1.20.1`，工具链真下载）：

- 首次工具链：Adoptium JDK 17 + Gradle 8.8，工坊缓存 **787 MB**（JDK 318 MB / Gradle 147 MB / 依赖缓存 323 MB）；
- 构建：`BUILD SUCCESSFUL in 13s`（7 个任务：compileJava / processResources / jar / remapJar / sourcesJar / remapSourcesJar / assemble），
  整轮 `mod_workshop_build` 14.1 秒（缓存已就绪时）；
- 产物：`dist/glowblock-1.0.0.jar`，内含 `com/example/glowblock/ExampleMod.class` 与 `fabric.mod.json`，`VerifyJar` 通过；
- 安装腿：真机建了一个实例再调 `mod_workshop_install`，产物被正确识别成 fabric 模组（读到 id / 版本 / `~1.20.1` / 依赖），
  并在「实例没装加载器（原版）」时按预期拒绝（`loader_mismatch`）；「装进真·Fabric 实例」现在由
  `InstallPutsTheBuiltJarIntoTheInstanceModsDir` 在用例里盖住（真实例目录、非 dev、产物落进 `mods/`）。
- 真机暴露、单测逼不出来的两个问题（已修）：`settings.gradle` 缺 `pluginManagement` 仓库（UnknownPluginException）、
  Gradle 单次 daemon 继承 stdout 管道导致 runner 等不到 EOF（6 秒的失败也要陪等 20 分钟）。

Forge / NeoForge 的真机构建（2026-11-30，Linux，独立机器）：

| 组合 | 工具链 | 结果 | 产物核对 |
| --- | --- | --- | --- |
| `fabric` 1.20.1 | JDK 17 + Gradle 8.8 | `BUILD SUCCESSFUL in 13s` | `dist/glowblock-1.0.0.jar`：`fabric.mod.json` + `ExampleMod.class` |
| `forge` 1.20.1 | JDK 17 + Gradle 8.8 + ForgeGradle | `BUILD SUCCESSFUL in 2m` | `dist/forgeblock-1.0.0.jar`：`META-INF/mods.toml`（`modLoader="javafml"`、`loaderVersion="[47,)"`、`modId="forgeblock"`） |
| `neoforge` 1.21.1 | JDK 21 + Gradle 8.10 + ModDevGradle 2.0.78 | `BUILD SUCCESSFUL in 1m 56s`（`BuildAsync` 全程 120.6s） | `dist/neoforgeblock-1.0.0.jar`：`META-INF/neoforge.mods.toml`（`modLoader="javafml"`、`neoforge [21.1.80,)`、`minecraft [1.21.1,1.22)`） |

NeoForge 在 2.3 GiB 的机器上失败过一次（exit 137）—— 是 ModDevGradle 建工具链时被 OOM 杀掉；
换 15 GiB 机器后 decompile 阶段峰值 RSS 4.26 GiB、日志零 error / 零 warning，属环境内存不足，不是模板问题。
三家模板实际用到的 JDK / Gradle / 依赖版本区间与 `WorkshopMatrix` 完全对齐。

## 7. 未覆盖 / 待办

- Windows 分支没跑（代码是跨平台的，`bin/gradle.bat`、zip 解压、`CreateNoWindow` 都留着；但没有 Windows 实机验证）；
- 真机 e2e 只验证「空模组能编过、jar 能产出、元数据校验通过」，**没有**验证「写一个真实功能」的编译成功率——
  这取决于模型写的代码，不是工坊能保证的；
- 首次构建下载量：实测工坊缓存 **787 MB**（JDK 318 MB + Gradle 147 MB + 依赖 323 MB），比可行性报告里估的 0.8–2 GB 小。
