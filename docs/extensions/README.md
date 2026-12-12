# 官方扩展包

## 给玩家

启动器默认不装官方扩展。账号、版本安装与启动、实例、模组和整合包管理、基础 AI 助手、崩溃诊断、普通存档备份与恢复都在主程序里。

1. 从**同一次构建**下载启动器和想用的 `.tipclx`。Windows 桌面版（`TipCL.exe`）选 `wpf`；Linux、macOS 和 Windows 的 Avalonia 版选 `avalonia`。不要解压。
2. 在顶栏 **扩展 → 官方扩展** 找到对应卡片，点 **安装** 选择文件。也可以用 **从文件安装** 或拖到扩展页。将文件放在启动器旁的 `extensions/` 里可以省掉文件选择，但不会自动安装。
3. 核对卡片的 **详情**，点 **启用**，重启。**禁用** 或 **卸载** 后也请重启。已经运行的界面、后台任务和会话不会被热拔除。
4. **需要修复** 表示包不匹配、损坏或入口加载失败。重新安装与当前启动器匹配的包。如果是新构建，重新确认启用。不要覆盖原来的数据目录。

| 包 | 内容 | 安装后入口 |
|---|---|---|
| `tipcl.timemachine` | 细粒度回档、变化预览、伴生记录 | 存档管理；普通 zip 备份与恢复不依赖此包 |
| `tipcl.layout` | 深度布局编辑、方案和自建组件 | 页面右键、设置中的布局选项 |
| `tipcl.wallpaper` | 动态壁纸、场景资源和时段配置 | 设置中的壁纸选项 |
| `tipcl.devtools` | 扩展开发面板、日志、开发目录；Avalonia 版还提供模组开发和工坊 | 扩展 → ⋯ → 开发者 |
| `tipcl.mcp` | 逐次确认的本机只读 MCP 服务和一次性 HTTPS 列表读取，连接与授权说明见[指南](../MCP接入指南.md) | 设置中的 MCP 开关 |
| `tipcl.phone-sync` | 与已配对的手机端同步存档，需要兼容的手机服务。AI 仅能在逐次确认后读取默认目录的存档总数和总大小 | 设置中的手机同步 |

扩展包不会自动下载、安装或注入外部 JAR。伴生模组是单独的 Java 项目，不随启动器分发。如需精确记录，请在对应游戏目录的 mods 中自行安装兼容的 Fabric 1.21.1 伴生模组。没有可用日志时使用快照。

**升级不重置原来的设置。** 首次进入本分支也不会因旧配置而自动启用任何官方包。缺包时，相关入口不显示，普通启动与存档功能仍然可用。卸载只删除本机该包的文件、授权标记和生成的缓存；旧配置、玩家文件、存档、配对信息、自定义场景和布局等都保留。**已安装** 与 **市场** 继续管理原来的第三方扩展，不改动 `plugins/`、`plugins.json`、`plugin-data/` 和 `tipcl-plugin.json`。

## 离线诊断和部署

可用 `TIPCL_HOME` 隔离测试数据。示例为 Avalonia 编译产物；已打包程序直接将命令前缀换成对应可执行文件。Windows 图形应用可通过进程重定向捕获标准输出和退出码。

```sh
app=src/TipCL.App/bin/Release/net8.0/TipCL.App.dll
dotnet "$app" --extensions list
dotnet "$app" --extensions install dist/extensions/avalonia/tipcl.layout-1.0.0-avalonia.tipclx
dotnet "$app" --extensions enable tipcl.layout
dotnet "$app" --extensions doctor
dotnet "$app" --extensions disable tipcl.layout
dotnet "$app" --extensions uninstall tipcl.layout
```

`list` 和 `doctor` 均输出 JSON Lines，每个扩展一行。前者不加载扩展；后者对已启用包检查程序集与声明的入口类型，不调用入口。退出码：成功 `0`，校验或操作失败 `1`，参数错误 `2`。诊断信息仅供本机查看，分享前请检查路径中是否有个人信息。

## 从源码构建

需要 .NET 8 SDK 和 Python 3.9+。启动器项目不引用扩展项目。单独用 `dotnet build` 可以开发、测试主程序；全新检出没有校验目录，不会接受未知扩展。要生成可安装的官方包与配对的主程序：

```sh
python3 tools/package-extensions.py avalonia
python3 tools/package-extensions.py wpf
```

每条命令先编译相应平台的独立项目，生成 `dist/extensions/<target>/*.tipclx`，再将这些文件的 SHA-256 清单嵌入最终的 Release 主程序。程序位于 `src/TipCL.App/bin/Release/net8.0/` 或 `windos/src/TipCL/bin/Release/net48/`。如需另做 `dotnet publish`，在同一检出里执行，不要在两步之间清空 `obj/Release`。修改扩展代码后要重新打包。测试项目直接引用各包以便独立测试，发行的主程序不包含这些程序集。

- `extensions/<id>/manifest.json` 声明版本、宿主 API、目标平台、能力和各宿主上允许的入口类型。归档只含清单、对应 DLL 及显式 `assets/`，不含整个构建目录或运行时。
- `shared/Extensions/` 同时编入 Avalonia Core 与 WPF；`shared/ExtensionUi/` 同时编入两个界面。
- 扩展包安装在 `<TIPCL_HOME>/extensions/<target>/`。先按宿主内置哈希校验，再解析归档；加载时基于相同的已验证内存字节，不从第三方扩展目录探测 DLL。启用标记绑定包哈希。安装使用同目录临时文件原子替换，校验失败不覆盖上一份包。**哈希绑定不是代码沙箱，也不能代替对主程序来源的信任。**
- 原扩展 API 中有 `launcher` 权限的扩展可调用 `await ctx.launcher.call("extension_capabilities")`，读取本次会话已启用的官方包 ID、版本、宿主 API 版本和能力标识。不暴露停用包、个人路径、配置、诊断或凭据，也不提供远程安装和启停接口。
