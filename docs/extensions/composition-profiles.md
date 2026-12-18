# 桌面组合方案

在支持组合运行时的新构建中，打开 **设置 → 通用 → 启动器 → 组合方案**。选择一个方案，点 **应用方案**，核对说明后确认。取消不改变当前方案。**恢复默认方案** 也需要确认。方案只替换页面和服务的选择，不安装或授权扩展，不清空旧布局、实例或账号。它和「简洁布局」不是同一个开关。

| 方案 | 变化 |
| --- | --- |
| 默认方案 `default` | 10 个原生页面、2 个内嵌区域和 10 项服务使用内置默认实现。 |
| 轻量方案 `minimal` | 启动页显示「实例库、下载、下载任务」快捷入口；新闻仅从缓存读取。其他组件仍可用，并非删减安装包。 |
| 替换示例 `replacement` | 在轻量方案上增加下载来源引导、自动搜索用 Modrinth、串行下载、实例排序。明确指定的搜索来源仍被尊重。 |

社区组件的权限仍在 **扩展** 中单独审核。应用整套方案会替换手动选择，不会撤销已授予的权限。切换时若相关任务正在执行，或确认期间配置发生改变，请等待结束后重新操作。首次打开旧版用户目录不会自动写入组合文件；仍由原有设置管理首页、导航、镜像、壁纸等偏好。

## 命令行

以下示例用 `TipCL.App` 表示当前构建的可执行文件。Windows WPF 使用 `TipCL.exe`，开发环境可用 `dotnet TipCL.App.dll`。命令在启动图形界面、游戏和第三方进程之前执行；常规输出为 JSON。独立进程写入的选择在下次打开启动器时生效，同一窗口内应使用设置页切换。请勿同时从多个进程修改配置。

```text
TipCL.App --composition list
TipCL.App --composition doctor
TipCL.App --composition show minimal
TipCL.App --composition use replacement
TipCL.App --composition revoke page.launch
TipCL.App --composition revoke service.news
TipCL.App --composition select page.launch tipcl.launch.quick@1.0.0
TipCL.App --composition export
TipCL.App --composition inventory
TipCL.App --composition import ./my-profile.json
TipCL.App --composition use default
```

- `list` 显示可用方案、实际生效项、版本和暂时不可用的选择。`doctor` 同时检查方案是否完整；`runtime` 中的并发数及排序只来自固定测试数据，不读取个人实例。退出码：0 成功，1 校验失败或操作被拒绝，2 命令格式不正确。
- `use` 切换整套方案；`select` 仅覆盖一项；`revoke` 把该项恢复到内置默认实现，并非卸载或撤销扩展权限。`show` 是某个内置方案，`export` 是当前保存的图层，均以 UTF-8 JSON 输出。先导出再替换个人组合。
- `inventory` 逐行输出本宿主实际注册的全部提供方（能力、提供方、版本、是否默认、是否社区适配、是否为当前选择、依赖），只读，不创建或改写 `composition.json`。用于核对每项能力是否已有默认实现与可替换项。
- `migrate` 在缺少 `composition.json` 时显式产生默认绑定；再次运行不覆盖现有方案。不会把旧版镜像、首页、简洁布局、第三方扩展状态解释为授权或服务选择。
- `import` 只接受明确指定的本地 UTF-8 JSON，最多 128 KiB。CLI 仅注册内置提供方，不扫描社区目录；尚未安装、未授权或不存在的提供方不会因导入自动激活。无效配置不能覆盖已生效方案。
- `safe` 仅预览本次进程的内置安全状态，不改磁盘。要临时以安全模式打开界面，请将当前进程环境变量 `TIPCL_SAFE_MODE` 设为 `1` 再正常启动。解除变量后重新打开即可。此模式只针对组合，不等同于禁用所有旧插件进程。
- 旧配置暂缺提供方时选择保留为 `Pending`，并按该能力的保守策略运行：展示与排序类回落到内置默认，内容管理、存档、下载、加载器等写入类 fail-closed（`off`/`rescue` 或拒绝写入），其他有效选择保留；可在设置中恢复默认或用 `revoke` 解除单项选择。若配置本身不可读或损坏，自动只读启动，原文件不会被覆盖。请关闭启动器，备份数据目录中的 `composition.json` 后移出或修复，重新打开，再导入校验通过的配置。

## 构建与离线验收

`bundles/desktop/` 中的三个方案均为只含绑定的 JSON，固定到具体提供方版本；Avalonia 与 WPF 各自嵌入一份平台锁及对应的 SHA-256。与市场上的 `.tipclx` 包、扩展授权、签名或发布版本号相互独立。不要向历史 1.4.0 或旧九包预览主程序直接投放新方案。

```sh
python tools/verify-composition.py --check-locks
python tools/verify-composition.py --target avalonia --host src/TipCL.App/bin/Release/net8.0/TipCL.App.dll
python tools/verify-composition.py --target wpf --host windos/src/TipCL/bin/Release/net48/TipCL.exe
```

第一条只核对源文件。后两条使用已构建的实际入口、临时用户目录和模拟数据，跨进程检查切换、单项恢复、拒绝未知项、坏配置只读、迁移幂等和旧用户数据保留，无需联网。Avalonia 命令可在 Windows、Linux、macOS 执行；WPF 进程验证要求 Windows。结果逐项列出切换前、轻量方案、替换示例、撤销后、恢复后的绑定。可加 `--bundle-out ./profiles.zip`，只在验收通过后导出该目标的三份已核验 JSON、目标锁及宿主摘要供离线核对，不含 DLL 或用户配置。使用时解压后选择单个 JSON；不要把 ZIP 当作扩展安装。
