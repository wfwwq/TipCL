# 桌面端业务服务

Avalonia（Windows、Linux、macOS）和 WPF（Windows）共用 `shared/Extensions/Service*.cs`。在支持组合的构建上，桌面宿主和命令行分别为其生命周期创建一份 `DefaultServiceBundle`，退出时释放。下列默认实现随启动器交付，**不是**需要另行安装的 DLL，也不依赖社区扩展或网络才能注册。所有标识的初始版本均为 `1.0.0`。

没有组合配置时，继续使用原有设置、缓存、账号、实例目录和存档；注册默认服务本身不迁移数据。选中的提供程序暂时不可用时，宿主保留用户的选择并回落到可信默认实现。安全模式只使用默认服务。旧版入口（如 `fetch_news`、`search_mods`、`format_playtime`）仍可用。

| 能力 | 默认提供者 | 可改用 / 边界 |
| --- | --- | --- |
| `service.download.search` | `tipcl.search` | `tipcl.search.modrinth`：项目搜索选“全部”时只用 Modrinth。显式指定来源优先，地图仍走其支持的来源。 |
| `service.news` | `tipcl.news` | `tipcl.news.cached`：只读已有新闻缓存；不发新闻请求、不刷新文件。不会让其他业务离线。 |
| `service.download.transfer` | `tipcl.download` | `tipcl.download.serial`：同一下载批次只启动一个文件工作线程，不改每个文件的分片设置，不阻止用户发起其他批次。[轻量下载示例](../../plugins/examples/rule-transfer/tipcl-plugin.json)使用同一项权限独立限制文件数、每个文件的分段数和分段起始大小。 |
| `service.instances` | `tipcl.instances` | `tipcl.instances.sorted`：保留根实例在最前，按名称忽略大小写排列其余实例。既不更名也不修改默认实例。 |
| `service.saves` | `tipcl.saves` | `tipcl.saves.latest`：存档按最近修改时间排序。备份仍按新到旧排列，原有手动备份和还原功能不依赖时光机。 |
| `service.playtime` | `tipcl.playtime` | `tipcl.playtime.clock`：以 `HH:mm:ss` 显示时长，不改统计数据。 |
| `service.catalog` | `tipcl.catalog` | 版本清单索引、原有 4 小时缓存有效期和项目文件来源判断。 |
| `service.auth.status` | `tipcl.auth` | 只负责旧版账号状态行的字段投影；不处理密码、令牌或登录授权。 |
| `service.launch` | `tipcl.launch` | 预检提示和窗口尺寸计算。启动校验、权限、参数构造和进程执行不对外开放。 |
| `service.ai` | `tipcl.ai` | 模型名选择及对话列表摘要。保留两端原有的自定义模型规则，不接管连接、历史存储或工具许可。 |

## 替换、撤销和活动任务

例如，在组合配置的一层中将 `select` 的两项设置如下（不是原设置文件中的键）：

```json
{
  "service.news": "tipcl.news.cached",
  "service.download.search": "tipcl.search.modrinth"
}
```

后续刷新新闻只读缓存；下次“全部”搜索只查询 Modrinth。WPF 自带的空查询整合包列表也按所选来源筛选。WPF 在限定单一来源的自动搜索中不调用原本可能访问另一来源的中文别名查询。若需旧版混合检索，改回 `tipcl.search`。显式选择 CurseForge 仍尊重原设置。更改搜索来源不自动安装结果，也不会更换已在执行的下载地址。

正在进行的搜索、新闻刷新、文件下载、批量下载、备份、还原和游戏任务会持有相应的使用权。切换影响该服务的方案时，宿主拒绝本次切换；等任务结束后重试，**不自动排队**。无关项可照常切换。撤销扩展授权时，后续查询立即不再使用被撤销的提供者；在途操作只保留已取到的策略值。对下载例外：撤销所选规则会停止未完成的传输，不用旧规则发布文件。已经完成的文件保留。默认文件丢失或校验不通过、所选规则待恢复时，新传输退为单文件、单连接；既有的断点续传和校验不变。

## 扩展权限

社区扩展可在授权后声明受限规则，例如下载计划或以下两类值：新闻限定为缓存，或自动搜索限定为 Modrinth / CurseForge。它们不能提供自定义地址、网络回调、脚本、账号数据源、下载器或启动命令，不能读取查询词。具体 HTTP、镜像、缓存读写、校验、账号凭据、存档目录锁及恢复策略仍由可信主程序执行。下载规则只能收紧用户的限制，不能提高并发数或关闭文件校验。服务选择不修改扩展本身的安装或授权状态。
