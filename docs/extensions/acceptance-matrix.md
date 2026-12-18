# 桌面插件化验收矩阵

本表按能力逐项记录"默认实现可被替换、可停用、可回退"的实测证据。数字只统计**本仓库实际跑过的测试**，不把"存在测试"或"代码看起来对"算作通过。两轮交叉审计记录见 [plugin-acceptance-audit.md](../progress/plugin-acceptance-audit.md)。

## 判定口径

| 代号 | 含义 |
| --- | --- |
| A | 默认提供者已注册，且该能力的所有宿主入口都经 `CompositionHost` 解析，没有绕过的直接调用 |
| B | 已安装/已授权的替代提供者能被选中，并产生可观察的行为差异 |
| C | 撤销选择后回到内置默认；禁用/卸载后按能力的保守策略运行（见"已知偏差"第 1 条），用户文件与设置保留 |
| D | 安全模式忽略已保存的选择，只用内置实现，组合文件只读 |
| E | 提供者缺件、版本不匹配、清单损坏时安全降级，不崩溃、不改写配置 |
| F | 在途长任务持有租约时拒绝相关切换，任务结束后可切换；无关能力不受影响 |

`F` 标注 `N/A` 表示该能力没有可持租约的长任务，只验证了宿主租约机制本身；标注"发布保护"表示实现用快照/纪元拒绝发布在途结果，而不是拒绝切换。

## 汇总

- 能力总数：**53**（41 项服务 + 10 个页面 + 2 个内嵌区域）。
- 官方审核后可被安装式提供者替换：**47**；宿主保留、不开放替换：**6**。
- 47 项可替换能力 = 38 项服务 + 7 个页面 + 2 个内嵌区域；在现行 C 口径下 **47 项 A–F 全通过**（4 项带明确说明：安全模式停用更新检查、启动账号无长任务、导出持租约+纪元保护、版本浏览用快照）。
- 证据默认来自 Avalonia/Core 全量套件；WPF 套件另有 2 个清理期文件锁失败（断言通过、After 清理报 IOException），见审计记录。
- 官方 `.tipclx` 包：9 个，Avalonia 与 WPF 两个目标均完成"打包 → 篡改拒绝 → 安装 → 启用 → 停用 → 卸载 → 用户数据保留"的真实进程验证。

## 明细

| 能力 | 默认提供者 | 可替换 | 证据 | 结论 |
| --- | --- | --- | --- | --- |
| page.launch | tipcl.launch | 是 | LaunchServiceAcceptanceTests、LaunchPageProviderAcceptanceTests | 通过 |
| page.library | tipcl.library | 是 | DesktopPageCapabilityTests | 通过 |
| page.instance | tipcl.instance | 是 | DesktopPageCapabilityTests | 通过 |
| page.account | tipcl.account | 否 | — | 设计保留 |
| page.ai | tipcl.ai | 是 | ScopeAiPageAcceptanceTests | 通过 |
| page.multiplayer | tipcl.multiplayer | 是 | PageProviderLifecycleTests | 通过 |
| page.settings | tipcl.settings | 否 | — | 设计保留 |
| page.tasks | tipcl.tasks | 是 | PageProviderLifecycleTests | 通过 |
| page.download | tipcl.download | 是 | DownloadSurfaceProviderTests、DesktopCompositionTests | 通过 |
| page.plugins | tipcl.plugins | 否 | — | 设计保留 |
| slot.launch.news | tipcl.launch.news | 是 | PageProviderLifecycleTests | 通过 |
| slot.download.sources | tipcl.download.sources | 是 | DownloadSurfaceProviderTests、DesktopCompositionTests | 通过 |
| service.ai | tipcl.ai | 否 | ScopeCatalogAndAiServiceAcceptanceTests | 设计保留（只读投影） |
| service.appearance | tipcl.appearance | 是 | ServicePlanProviderTests | 通过 |
| service.auth.status | tipcl.auth | 否 | LaunchServiceAcceptanceTests | 设计保留（只读投影） |
| service.catalog | tipcl.catalog | 否 | ScopeCatalogAndAiServiceAcceptanceTests | 设计保留（版本索引） |
| service.catalog.export | tipcl.catalog.export | 是 | ScopeCatalogExportAcceptanceTests | 通过 |
| service.catalog.favorites | tipcl.catalog.favorites | 是 | ScopeCatalogFavoritesAcceptanceTests | 通过 |
| service.catalog.files | tipcl.catalog.files | 是 | ScopeCatalogFilesAcceptanceTests、CatalogFilesPlanTests | 通过（pending 拒绝列出） |
| service.catalog.manage | tipcl.catalog.manage | 是 | ScopeCatalogManagementAcceptanceTests | 通过 |
| service.crash.diagnosis | tipcl.crash.diagnosis | 是 | CrashAuthServiceAcceptanceTests、CrashDiagnosisTests | 通过（pending 退 off；F N/A） |
| service.download.search | tipcl.search | 是 | SearchPolicySwitchTests、CatalogSearchPlanTests | 通过 |
| service.download.transfer | tipcl.download | 是 | TransferSwitchTests | 通过（pending 退单文件单连接） |
| service.download.versions | tipcl.download.versions | 是 | VersionBrowseSwitchTests、VersionBrowsePlanTests | 通过（在途快照；pending 退 source 顺序） |
| service.first.run | tipcl.first.run | 是 | ServicePlanProviderTests | 通过 |
| service.game.location | tipcl.game.location | 是 | GameLocationSwitchTests | 通过（pending 拒绝写入） |
| service.install.assets | tipcl.install.assets | 是 | AssetOrderSwitchTests、AssetOrderPlanTests | 通过（pending 退 hash 顺序） |
| service.install.loader | tipcl.loader.choice | 是 | LoaderSwitchTests | 通过（pending 拒绝安装） |
| service.instances | tipcl.instances | 是 | InstanceSaveCapabilityTests | 通过 |
| service.instances.copy | tipcl.instances.copy | 是 | PlanCapabilityAcceptanceTests、CapabilityLeaseTests | 通过 |
| service.instances.repair | tipcl.instances.repair | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.java.runtime | tipcl.java.runtime | 是 | JavaRuntimeServiceAcceptanceTests、JavaRuntimePlanTests | 通过（pending 拒绝选 Java；修复租约） |
| service.language | tipcl.language | 是 | ServiceLanguageProviderTests | 通过 |
| service.launch | tipcl.launch | 是 | LaunchServiceAcceptanceTests | 通过 |
| service.launch.account | tipcl.launch.account | 是 | LaunchAccountPlanTests、LaunchAccountWorkflowAcceptanceTests | 通过（pending 拒绝启动；F：启动开头解析，无长任务） |
| service.launch.workflow | tipcl.launch.workflow | 是 | LaunchServiceAcceptanceTests | 通过 |
| service.market.browse | tipcl.market.browse | 是 | ScopeMarketBrowseAcceptanceTests | 通过（F N/A） |
| service.modpack.export | tipcl.modpack.export | 是 | ScopeModpackExportAcceptanceTests | 通过（导出持租约拒绝切换；撤销时按纪元拒绝发布） |
| service.mods.global | tipcl.mods.global | 是 | ScopeGlobalModsAcceptanceTests | 通过 |
| service.news | tipcl.news | 是 | CompositionHostTests、NewsTests、HomeCardTests、NewsPolicyTests | 通过 |
| service.playtime | tipcl.playtime | 是 | PlaytimeServiceAcceptanceTests | 通过（F N/A） |
| service.playtime.summary | tipcl.playtime.summary | 是 | PlaytimeServiceAcceptanceTests | 通过（pending 退空报表；F N/A） |
| service.saves | tipcl.saves | 是 | InstanceSaveCapabilityTests | 通过 |
| service.saves.backup | tipcl.saves.backup | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.backup.remove | tipcl.saves.backup.remove | 是 | PlanCapabilityAcceptanceTests、LocalWorkflowProviderTests | 通过（修复自动保留） |
| service.saves.copy | tipcl.saves.copy | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.datapack | tipcl.saves.datapack | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.export | tipcl.saves.export | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.import | tipcl.saves.import | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.remove | tipcl.saves.remove | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.saves.restore | tipcl.saves.restore | 是 | PlanCapabilityAcceptanceTests | 通过 |
| service.settings.search | tipcl.settings.search | 是 | ServicePlanProviderTests、SettingsProviderTests | 通过 |
| service.update.notice | tipcl.update.notice | 是 | ServicePlanProviderTests、StartupUpdatePlanTests | 通过（D：安全模式按设计停用自动检查，返回 off） |

## 设计保留的 6 项

`page.account`、`page.settings`、`page.plugins` 是账号、设置与扩展管理入口；`service.catalog`、`service.auth.status`、`service.ai` 分别是版本索引、账号投影与模型名投影。六项都不接受社区适配器（`RegisterAdapter` 会抛 `UnauthorizedAccessException`），只通过 `Select` 在可信默认之间切换。要把这 6 项也变成可替换，需要先扩展声明式契约；在此之前不应计入插件化覆盖率。

## 已知偏差

1. **禁用/卸载后的回退语义**：文档原写"回退到可信默认"，实际按能力 fail-closed，只有显式撤销选择才回默认。内容类：`catalog.manage`、`catalog.favorites`、`catalog.files`、`catalog.export`、`modpack.export`、`mods.global` 返回 `Off`，`market.browse` 返回 `rescue`；策略类：`download.transfer` 退单文件单连接、`download.versions` 退来源顺序、`install.assets` 退 hash 顺序、`install.loader` 拒绝安装、`game.location` 拒绝写入。三份文档已改为按能力说明；实现与既有测试保持 fail-closed。
2. **`service.update.notice` 安全模式**：安全模式返回 `off`，启动检查整体不执行，这是既有的安全语义，与矩阵 D 的"只用默认"字面不同。
3. **`service.download.versions`**：在途结果用快照隔离，切换允许；`service.modpack.export` 现在持租约拒绝切换，撤销时仍按纪元拒绝发布。矩阵按各自口径标注。
4. **固定来源的搜索调用点**：实例升级检查固定查 Modrinth、整合包规划固定查 CurseForge，不经 `service.download.search`。这是有意的固定源，不算绕过，但契约边界在文档里写明。
5. **自动更新只替换 exe**：`update.json` 与 `Updater` 只下发/覆盖 `TipCL.exe`，不下发 `official-runtime/`。存量 exe-only 用户升级后仍会缺 38 份策略，需要重新下载配对 zip；发行流程已加"解压后跑 `--composition doctor`"的门槛，但更新器本身未改造。
   新版 WPF 设置页支持同版修复：经发布方验证的清单可另加 `wpf_runtime: {url, sha256}` 指向与原 `sha256` 对应的 WPF 便携 ZIP；原 `url/sha256` 仍必须指向单 exe，不能换成 ZIP。支持修复的发行清单仅从固定官方 HTTPS 地址读取，不使用镜像或调试覆盖；用户确认后才下载。下载仅允许默认端口 HTTPS 同源重定向，另允许官方 GitHub 发行页转至 GitHub 发行资产域，不经下载镜像；限制实际网络与解包读取量，全包、程序与逐份策略的 SHA-256 均匹配后才原子恢复整个缺失的目录。 仅官方直连失败时，普通版本检查沿用旧源回退；回退数据不能授权修复。已有目录（含主动精简的目录）不会被覆盖。未升级的客户端或未提供该字段的清单仍须手动处理；跨版本 exe 和策略的一次事务更新尚未实现。
6. **声明式 d.ts 补全**：两份 `tipcl-plugin.d.ts` 已补 `service.game.location`、`service.appearance`、`service.launch.account`、`service.java.runtime`、`service.crash.diagnosis`、`service.playtime.summary`；`ProviderDeclarationDriftTests` 断言 `ProviderManifest.Capabilities` 里每个 `service.*` 都出现在两份声明中。

## 复现

```sh
dotnet test tests/TipCL.Tests/TipCL.Tests.csproj -c Release
dotnet build windos/src/TipCL/TipCL.csproj -c Release
python tools/package-extensions.py avalonia
python tools/verify-extension-packs.py avalonia
python tools/verify-composition.py --check-locks
```
