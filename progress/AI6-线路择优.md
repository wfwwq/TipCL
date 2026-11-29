# AI6 · 内置 AI 网关改双线 + 出口 IP 多来源择优

用户原话(2026-11-29):

> 帮我改一下这个项目的内置 ai 助手部分,他的 baseurl 改为 `https://api.luminaai.dpdns.org/` 或是
> `http://new.3q.hair/`,内置多个 ip 来源检测,根据出口 ip 择优选择,`https://api.luminaai.dpdns.org/`
> 是 cf 线路,使用者是国际出口就用他,反之另一个,key 给了一份新的,需要防被机器人直接扫就可以了。

## 1. 线上事实(实测,不是推测)

| 项 | 结果 |
|---|---|
| `http://new.3q.hair/v1/models` | 200,只列 `deepseek-v4.1-flash:free` |
| `https://api.luminaai.dpdns.org/v1/models` | 200,同一份列表(Cloudflare 前置:`Server: cloudflare` / `CF-RAY: ...-LAX` / `x-oneapi-request-id`) |
| 新令牌能用的模型 | **只有 `deepseek-v4.1-flash:free`**;`deepseek-v4-flash` 直接回 `This token has no access to model deepseek-v4-flash` |
| 流式 + 工具调用 | 两条线都正常(SSE 分片带 `tool_calls`,最后一片 `finish_reason: tool_calls` + `usage`) |
| 旧令牌(`sk-wC70…Hbu`,原 `_TOK_BYTES` 解开的那份) | 已失效:`Invalid token` |

⇒ 所以这次不只是换地址:**内置令牌和内置模型名必须一起换**(否则内置助手第一句话就会 401 / 无权限)。

## 2. 代码改动

### 2.1 `Defaults.cs`(两版:Linux `src/TipCL.Core/…` 与 `windos/src/TipCL/Core/…`)

- 原来只有一段网关字节数组 + 一段令牌数组;现在:
  - `_GW_DIRECT_BYTES` = 国内直连线(`http://new.3q.hair`,沿用原数组,值没变)
  - `_GW_CF_BYTES` = Cloudflare 线(`https://api.luminaai.dpdns.org`)
  - `_TOK_BYTES` = 新令牌(掩码 55;**没有任何明文出现在源码 / 文档 / 测试里**)
- 仍然全部是单字节 XOR 字节数组(仓库既有做法):机器人扫仓库、扫二进制都抓不到可用的明文
  URL 与 `sk-` 令牌。实测产物:`TipCL.Core.dll` / `TipCL.exe` 里搜 `luminaai` / `3q.hair` /
  `sk-10B6` 全为 False。
- 新增 API:`BUILTIN_GATEWAYS`(两条,第 0 条是历史默认线)、`GatewayCfUrl()`、`GatewayDirectUrl()`、
  `IsBuiltinBase(url)`、`BuiltinBaseVariants()`。
- `DEFAULT_GATEWAY_URL` / `DEFAULT_API_BASE` **保持不变**(= 直连线):配置迁移与「用户填的是不是内置
  地址」的判定靠它,不能随出口 IP 探测结果漂移。
- `DEFAULT_MODEL`:`deepseek-v4-flash` → **`deepseek-v4.1-flash:free`**(令牌权限见上表)。
  Windows 侧的 `Resources/ai/model_rules.json` 已经有 `.*deepseek-v4[.-]1-flash(?:[.\-:/\[].*)?`
  这条规则(1M 上下文、支持看图),新模型名正好命中,没有改规则表;Linux 侧本来就不嵌这份规则
  (走 `VisionCaps` 运行时探)。

### 2.2 新文件 `Route.cs`(两版逐字一致)

职责:**出口 IP 多来源探测 → 按归属地选线**,以及「连接层失败换另一条线」。

- **来源(5 个,混着国内外能通的)**:`ip-api.com`(明文 HTTP,大陆一般能通)、`api.myip.com`、
  `ipwho.is`、`api.ip.sb/geoip`、`ipinfo.io/json`。并发问,谁先给出国别用谁,总预算 3.5s
  (单源读超时 3s);单独一家被封 / 超时 / 返回 HTML 都不影响结论。
- **判定**:国别码 `CN` → 直连线;其它(含港澳台)→ CF 线;一个来源都答不上来 → 回落直连线
  (历史默认),2 分钟后再试,期间沿用上一次结论。
- **三条纪律**(写在文件头,免得后人踩):
  1. `Base()` / `LineId()` **从不发网络请求** —— 它们在 UI 线程上被调用(AI 页刷新标签、
     设置页填状态行),顺手发请求就是卡界面;真去探测的只有 `Warmup()`,且跑在后台线程。
  2. `Warmup()` 只在明确时机被叫:应用启动、AI 页出现、设置页出现(`--smoke` / 截图 / 自检这些
     无头路径一概不叫,测试进程因此不出网)。
  3. 判错还能自纠:`Client.ChatStream` / `ChatOnce` 在**连接层**失败(域名不可达 / 被劫持 / 超时)
     时换另一条线再试一次,换线请求**真拿到响应之后**才由 `Route.KeepLine()` 记住这条线路
     (重试也失败就不记 —— 否则等于把另一条同样不通的线钉住 10 分钟);
     HTTP 4xx/5xx 不换(那是服务端的真答复)。
     自定义端点**永不换线**(地址是用户填的),用户强制指定 `ai_route` 时也不换(不听话比慢更糟)。
- **覆盖手段**:`config.json` 的 `ai_route = auto(默认)/ cf / direct`;环境变量 `TIPCL_AI_ROUTE`
  优先级更高(排障时不用动用户配置)。
- 结论缓存 30 分钟;`Route.Reset()` 清结论(测试与排障用);`Route.ProbeFetchHook` 是测试打桩口
  (生产为 null,走 `AiSession`,与 AI 请求同一条代理链路 —— 这样探到的就是 AI 真实的出口)。

### 2.3 `Client.cs`(两版)

- `ResolveEndpoint()` 的 builtin 分支:地址由 `Route.Base(settings)` 决定,返回值多一个
  `"route"` 字段(`cf` / `direct`),页面与排障可读。
- `ModelCaps()`:builtin 分支的 `baseUrl` 同步换成当前线路(规则表里 `baseUrlMatch` 才有意义)。
- `ChatStream()` / `ChatOnce()`:连接层失败 → `Route.Alternate(ep, settings)` 换线重试一次。

### 2.4 `LauncherConfig.cs`(两版)

`ScrubBuiltinSecrets` 与 `MigrateAiGatewayMode` 里「这是不是内置地址」的判断从
`== DEFAULT_API_BASE / DEFAULT_GATEWAY_URL` 改成 `Defaults.IsBuiltinBase()`(两条线、带不带 `/v1`、
带尾斜杠都认)。否则老用户配置里存着 CF 线地址时会被当成「自定义端点」。

### 2.5 界面(两版)

- Linux AI 页头部:`内置网关 · <模型>` → `内置网关 · CF|直连 · <模型>`(`Route.LineText`)。
- 设置 → AI 助手:新增**只读**一行「内置网关:<当前线路> · <出口 IP> (<国别>)」(内置模式才显示,
  自定义模式隐藏),探完自动刷新。复用了词表里已有的 `内置网关` / `直连` / `自动` / `未知`,
  **没有新增 i18n 键**(i18n 基线守卫照旧绿)。
- 应用启动(两版 `App`)后台 `Route.Warmup()`;Linux 侧 AI 页 `OnActivate`、设置页 `OnActivate`
  再各叫一次(结论过期才会真去探)。

### 2.6 工具

新增 `tools/ai-endpoint-mask.py`:现算混淆字节数组(只吃命令行参数、不存任何密钥),
`unmask` 子命令可把数组还原回明文核对。换线路 / 换令牌的手续:

```bash
python3 tools/ai-endpoint-mask.py array --text https://新网关 --mask 90 --name CF   # 贴进 _GW_CF_BYTES
python3 tools/ai-endpoint-mask.py array --text sk-新令牌   --mask 55 --name TOKEN  # 贴进 _TOK_BYTES
```

## 3. 自证

| 项 | 结果 |
|---|---|
| `dotnet build TipCL.Linux.sln` | 0 错误 |
| Linux `dotnet test`(CI 同款两批) | App **492 通过 / 5 跳过 / 0 失败**;其余 **1132 通过 / 6 跳过 / 0 失败** |
| Windows `dotnet build windos/src/TipCL`(net48,Release) | **0 警告 0 错误** |
| Windows `dotnet test windos/tests/TipCL.Tests` | **813 通过 / 6 跳过 / 0 失败** |
| 新增用例 | `tests/TipCL.Tests/Core/AiRouteTests.cs`(28 条)+ `windos/tests/TipCL.Tests/AiRouteTests.cs`(10 条) |
| 明文泄漏扫描 | 仓库源码(排除 .git/obj/bin/dist)与两个产物里搜 `luminaai` / `3q.hair` / `sk-10B6`:**全部无命中** |
| 真机联通 | 两条线的 `/v1/models`、`/v1/chat/completions`(含流式 + tools)均 200,见 §1 |
| 真机端到端(本机实跑,不是单测桩) | ①自动择优:本机出口是日本(出口 IP `54.168.204.125` / JP)⇒ `Route` 判成国际出口、选 `cf`,`ResolveEndpoint` 给出的确是 `https://api.luminaai.dpdns.org/v1/chat/completions`;`ListModels` 与「测试连接」都通(`内置网关正常,模型 deepseek-v4.1-flash:free`)。②强制 `ai_route=direct` ⇒ 走 `http://new.3q.hair/v1`,`ListModels` / `TestConnection` / `ChatOnce`(拿到正文 + `<think>` 推理段)全部正常。 |

> 本机跑测试的坑(记一笔,免得下次再查):仓库在 `D:\项目\TipCL`(路径含中文)时,
> .NET 的 `testhost.exe` 起不来 —— `Failed to resolve full path of the current executable`。
> 做法是把源码树同步到纯 ASCII 路径(如 `C:\tipcl-work\TipCL`)再 `dotnet test`,
> `dotnet build` 不受影响。

## 4. 遗留 / 明确没做

- `FirstRunWizard` 里给**自定义端点**用的模型名提示仍写着 `deepseek-v4-flash`(那是"常用例子",
  不是内置模型名);改它要同时动四份词表(两版 × en/zh),本轮没碰。
- Linux 侧仍不嵌 `ai/model_rules.json`,新模型的能力(上下文窗口 / 是否看图)靠 `VisionCaps`
  运行时探;要拿到 1M 上下文这条规则,得单独把规则表接进 `TipCL.Core`(与本次无关的历史遗留)。
- 没做「两条线测速择优」:用户要的是按出口 IP 归属选线,测速会额外产生带令牌的请求,
  且选错线的代价是慢、不是错,连接层换线已经兜住了。