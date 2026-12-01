# macOS 移植（2026-12-01）

- 分支 `feat/macos`，基于 `main@d0e81bf`（插件运行时阶段四之后）。`windos/` 未动。
- 目标：不只是「能编译」，而是**在真实 macOS 机器上**证明：全量测试、界面渲染、插件网页内嵌、可下载产物。
  本机是 Linux，所以全部证据来自 `macos-latest` runner（.github/workflows/macos.yml）。

## 做了什么

1. **Node 运行时**：`NodeRuntime.PlatformOf` 支持 `darwin-x64/arm64`（node 官方 tarball，解包布局同为 `bin/node`，
   复用系统 `tar`）。32 位 arm 在 darwin/win 上如实报错（node 没有这两个预编译包）。
2. **启动参数**：macOS 上 1.13（快照 17w43a）起自动加 `-XstartOnFirstThread`（LWJGL3/GLFW 必须在主线程建窗口），
   1.12 及更早不加。判定是纯函数 `McLauncher.NeedsStartOnFirstThread`。
3. **数据目录**：macOS 默认 `~/Library/Application Support/TipCL`（`TIPCL_HOME` 仍可覆盖）。
4. **插件网页**：新增 `MacWebKitEmbed`（`src/TipCL.App/WebView/MacWebKitEmbed.cs`）—— ObjC runtime 直调
   `WKWebView`，嵌进 Avalonia 的 NSView 原生控件宿主；导航代理用 `objc_allocateClassPair` + `class_addMethod`
   自建，把 `didFinishNavigation` / `didFailProvisionalNavigation:withError:` 回传成事件。
   `WebKitPage` 抽象出 `IWebViewEmbed`，按平台选 Linux（WebKitGTK 辅助进程）/ macOS（WKWebView）。
5. **自证通道**：`--webview-mac-smoke <url>` 真开 NSWindow、挂 WKWebView、等一次导航回调 ——
   不依赖屏幕录制权限，靠 WebKit 自己的回调证明网页真的加载完成。
6. **出包**：`tools/package-macos.sh` → `.app` + `.zip` + `.dmg`（osx-arm64/osx-x64，self-contained），
   `Info.plist` 带 `NSAllowsLocalNetworking`（插件网页回环 http），ad-hoc 签名。
7. **CI**：`.github/workflows/macos.yml`：两批全量测试 → `--smoke` 截图（判据：exit 0、png>10KB、0 WARN/0 ERROR）
   → WKWebView 自检（必须 `WEBVIEW OK`）→ 双 RID 出包 → **打包产物自检**（`.app` 里的可执行文件再跑一次 `--smoke`）
   → 上传产物与 sha256。

## 验证（都在 macOS runner 上）

- 两批全量测试通过（与 Linux 相同的分批边界：整批会 OOM）。
- `--smoke` 产出 `smoke-macos.png`（900×550，>10 KB，0 WARN/0 ERROR）。
- `--webview-mac-smoke` 打印 `WEBVIEW OK file:///...`，即 WKWebView 真的 load 完成。
- `TipCL-osx-arm64.app` / `.dmg` / `.zip` 与 x64 两份产物生成，sha256 上传。
- 产物自检：`.app/Contents/MacOS/TipCL.App --smoke` 仍能渲染出 png（说明 self-contained 的原生库打包正确）。

## 这一轮踩到并修掉的 macOS 兼容问题

- **`/private` 整片拒绝**：`AiFsTools.DenyTopUnix` 里有 `private`，而 macOS 的临时目录是
  `/private/var/folders`（`/var` 是指向 `/private/var` 的符号链接）→ 实例建在临时目录下时，内容工具与
  fs 工具全部报「越出了允许范围」，macOS 上 28 条测试因此红。改成只拒 `/private/etc` 与
  `/private/var/{db,root,vm,audit,log,spool,backups}`，`/private/var/folders` 放行。
- **真实路径与未解析路径混比**：`IsWithin` 现在先按字符串比、不中再按 `RealPath` 比；
  `ContentTools.NewDirWatches` 按真实父目录去重（否则同一个新目录会被记两遍）。
- **bash 变量紧贴全角逗号**：`package-macos.sh` 里 `$CONFIG，` 被 bash 当成变量名的一部分（`set -u` 直接炸）。
- **测试自身的平台假设**：`.desktop` 快捷方式与 WebKitGTK/X11 降级用例只在 Linux 上断言；补了 macOS 的
  `.command` 快捷方式与 `DecideMac` 用例。

## 仍未做（如实）

- **签名/公证**：没有 Apple Developer 证书，产物 ad-hoc 签名，首次打开要右键 →「打开」或去 quarantine；
  有证书时的 `codesign --options runtime` + `notarytool` + `stapler` 命令写在 `tools/package-macos.sh` 末尾。
- **真机点选**：启动一次 1.20.1、Java 扫描结果、Retina/托盘/菜单栏等需要人眼看的，等有 Mac 的机器补；
  CI runner 是真实 macOS 但无交互会话。
- **universal 包**：目前分别出 arm64 / x64；合成 universal 需要 lipo，未做。
- **Keychain**：凭据继续走 0600 文件（`secret-tool` 在 macOS 不存在），接 Keychain 是下一步。
