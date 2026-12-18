# 插件化验收审计记录（两轮，2026-12-18）

对象分支：`architecture/plugin-first-rebuild-1217`。两轮各 6 个只读交叉审计子代理，审一个不是自己写的域，亲跑测试并做对抗探针；审计发现的修复由主线完成。

## 第一轮（审计基线 `5164920`/`6623716`，6 路）

覆盖：实例/存档、下载/安装、市场/内容、页面/设置、打包/三端、启动/账号。

实际跑过的基线：Avalonia/Core 全量 3139→3142 通过 / 12 跳过 / 0 失败（差异来自审计期间新增的下载页测试）；WPF 套件 1839 通过 / 8 跳过 / 2 个清理期文件锁失败（`ModpackExportPolicyTests`、`GlobalModPlanTests`，断言本身通过）。

发现与处理：

| 严重度 | 发现 | 处理 |
| --- | --- | --- |
| 高 | WPF 发布/CI 产物只发 `TipCL.exe`，缺 38 份 `official-runtime`，`--composition doctor` 为 healthy=false、missing=38 | `release.yml`/`ci-windows.yml` 改用 `package-runtime.py --wpf-zip`；README 说明 zip + 同目录策略；`release.yml` 增加解压后 `--composition doctor` 门槛（c166e64） |
| 中 | 文档写“提供者缺失回落到可信默认”，实现按能力 fail-closed（内容类 Off/rescue，传输退单连接、版本退来源顺序、资源退 hash、加载器拒绝安装、目录拒绝写入） | 三份文档改为按能力描述（f6ffd53） |
| 中 | 两份 `tipcl-plugin.d.ts` 缺 6 个已开放能力（game.location/appearance/launch.account/java.runtime/crash.diagnosis/playtime.summary） | 补齐声明与约束，并加 `ProviderDeclarationDriftTests`（7a803d7、b0016b2） |
| 中 | 内容类只读入口在 pending 时抛错，与“只读投影可降级”的口径不符 | 文档明确 fail-closed；实现保持 |
| 低 | `CatalogManagementPlan.Present` 原地反转调用方列表 | 改为返回副本并加回归测试（f5c975c） |
| 低 | 矩阵证据行错配（assets、crash、account）、计数口径陈旧 | 已更正（b0016b2） |

## 第二轮（审计基线 `7a803d7`，6 路）

覆盖：WPF 发布包、备份保留修复、Java 租约修复、版本浏览快照、声明/文档一致性、稳定性与三端 CI。

结论：

- 备份保留修复（`PruneRollbackBackups` 先取 `service.saves.backup.remove` 租约并检查 `AllowsAutomaticRemoval`）成立；12 个探针全绿。
- Java 租约修复成立：4 个入口 `using` 覆盖完整，失败/取消/嵌套/跨线程无泄漏；手动下载入口不读计划，属口径边界。
- 版本浏览快照修复成立：Avalonia 与 WPF 两条路径都在 HTTP 前捕获计划；撤销后 pending、旧快照返回、profile 不变。
- 声明补齐成立，但约束级校验仍有限：d.ts 已写关键限制（playtime 末条无条件、account 固定顺序、appearance 必含 palette 与四色标、java 非空≤12 步、crash 白名单说明）；漂移测试只保证 service 能力名存在，不解析结构。
- 稳定性：本机连续两次全量 3145/12/0，集合一致；WPF 仍是两次一致的 2 个清理期文件锁失败。
- 打包：`990dfa2` 的 CI win-x64 产物实测 39 条目 = `TipCL.App.exe` + 38 份策略；`7a803d7` 起 Actions 长时间排队，head 尚无 CI 证据。

第二轮提出的未关闭项：

1. **自动更新只替换 exe**：`update.json`/`Updater` 不下发 `official-runtime`，存量用户升级后仍缺策略；需要重下配对 zip。
2. **Release 上传可达性**：`release.yml` 对 `v1.4.0` 特判跳过，其余 tag 需与宿主版本号对齐；发布前按新加的门槛验证。
3. **WPF 清理期文件锁**：两例确定性失败，根因是产品写出的 JAR 在清理时仍被占用；需要句柄工具定位。
4. **d.ts 约束校验**：漂移测试不校验字段与取值域，后续可加结构化解析。
