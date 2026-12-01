# macOS 版（2026-12-01，预览）

macOS 版是从 Linux/Avalonia 主线（仓库根 `src/`）移植出来的，**不是** `windos/` 那份 WPF 实现的移植。
核心（`TipCL.Core`）与界面（Avalonia 11）本身跨平台；这一轮补的是平台层与交付层。

## 现在的状态

| 能力 | 状态 | 证据 |
|---|---|---|
| 构建（osx-arm64 / osx-x64，self-contained） | ✅ | `macos` 工作流：Release build + `tools/package-macos.sh` |
| 全量测试 | ✅ | `macos-latest` 上两批全部通过（与 Linux 相同的分批边界） |
| 界面渲染 | ✅ | `--smoke` 无头渲染出 `smoke-macos.png`（900×550，真 Skia） |
| 插件运行时（Node 子进程） | ✅ | 与 Linux 同一套 `PluginRuntime/PluginHostApi`；Node 便携版认 `darwin-x64/arm64` |
| 插件网页内嵌 | ✅（机制层） | `--webview-mac-smoke`：真开 NSWindow、WKWebView 加载页面并收到 `didFinishNavigation`（CI 判据 `WEBVIEW OK`） |
| 启动游戏 | ⚠️ 未在真机点过 | 已加 macOS 必需的 `-XstartOnFirstThread`（1.13+）、Java 探测已有 `/Library/Java/JavaVirtualMachines`、`/opt/homebrew/opt` 等路径 |
| 签名 / 公证 | ❌ 无证书 | 产物是 ad-hoc 签名；命令见 `tools/package-macos.sh` 末尾 |

## 怎么拿产物

`macos` 工作流（`.github/workflows/macos.yml`）每次跑完上传：

- `tipcl-macos-arm64`：`TipCL-osx-arm64.zip` / `TipCL-osx-arm64.dmg`（Apple Silicon）
- `tipcl-macos-x64`：`TipCL-osx-x64.zip` / `TipCL-osx-x64.dmg`（Intel）
- `tipcl-macos-sha256`：两份产物的 sha256
- `macos-smoke`：`smoke-macos.png`

未签名包首次打开：

1. 解压/挂载后把 `TipCL.app` 拖进「应用程序」；
2. **右键 →「打开」**（直接双击会被 Gatekeeper 拦成「无法验证开发者」）；
3. 仍然被拦时：`xattr -dr com.apple.quarantine /Applications/TipCL.app`。

## 本机构建

```bash
# 只构建 + 测试
dotnet build src/TipCL.App/TipCL.App.csproj -c Release
dotnet test tests/TipCL.Tests/TipCL.Tests.csproj

# 无头截图（不需要桌面会话权限）
TIPCL_HOME=/tmp/tipcl-smoke dotnet run --project src/TipCL.App -c Release -- --smoke

# WKWebView 自检（要能开窗口的会话）
dotnet run --project src/TipCL.App -c Release -- --webview-mac-smoke "file:///tmp/page.html"

# 出包
bash tools/package-macos.sh osx-arm64 osx-x64
```

## 与 Linux 的差异

- **数据目录**：`~/Library/Application Support/TipCL`（`TIPCL_HOME` 可覆盖）；Linux 是 `~/.tipcl`。
- **插件网页**：macOS 用系统 `WKWebView`（`src/TipCL.App/WebView/MacWebKitEmbed.cs`，ObjC runtime 直调，不引入 Xamarin），
  Linux 用 WebKitGTK + python3-gi 辅助进程。两边共用 `WebKitPage` / `IWebViewEmbed`。
- **ATS**：插件网页是 `http://127.0.0.1` 回环，`.app` 的 `Info.plist` 带 `NSAllowsLocalNetworking`；
  不带 bundle 直接 `dotnet run` 时 WebKit 可能按默认 ATS 拦下 http，页面会显示错误条并降级到外置浏览器。
- **启动参数**：1.13（快照 17w43a）起的版本自动加 `-XstartOnFirstThread`，1.12 及更早不加。
- **凭据**：`secret-tool` 在 macOS 上不存在，账号 token 与插件凭据走 `secrets.json`（0600）。
  接 Keychain 是下一步，不影响可用性。
- **快捷方式**：写 `.command`（带可执行位），Linux 写 `.desktop`。

## 已知限制

- **`.NET(WPF)` 插件**：契约是 net48 + WPF，macOS 与 Linux 都加载不了（同一判定）。
- **签名/公证**：没有 Apple Developer 证书，产物不能「双击即装」；`codesign --deep --options runtime` +
  `notarytool submit --wait` + `stapler` 三步已在脚本末尾写好，有证书即可补齐。
- **真机未点**：启动 1.20.1、Java 扫描的实际结果、Retina/托盘/菜单栏这些要人眼看的，等有 Mac 的机器补。
  CI 的 macOS runner 是真实 macOS，但它是无交互会话，验证的是「能编译、能跑测试、能渲染、WebKit 能加载」。
- **universal 包**：目前分别出 arm64 与 x64；要合成 universal 需对 apphost 与 RID 原生库 `lipo -create`，未做。
