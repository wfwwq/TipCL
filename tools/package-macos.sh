#!/usr/bin/env bash
# tools/package-macos.sh — 把 TipCL 打成 macOS 的 .app / .zip / .dmg
#
# 用法(在 macOS 上跑;Linux 上没有 hdiutil/iconutil,只能出 .app 目录):
#   tools/package-macos.sh                 # 两个 RID 都打(osx-arm64 + osx-x64)
#   tools/package-macos.sh osx-arm64       # 只打 Apple Silicon
#   tools/package-macos.sh osx-x64         # 只打 Intel
#
# 产物在 dist/:
#   TipCL-<rid>.app        应用包(ad-hoc 签名,未公证)
#   TipCL-<rid>.zip        给「下载即用」的压缩包
#   TipCL-<rid>.dmg        磁盘镜像(macOS runner 上)
#
# 签名/公证:没有 Apple Developer 证书时只做 ad-hoc 签名(codesign -s -),Gatekeeper 仍会
# 标记「无法验证开发者」;用户首次打开用右键 →「打开」,或 xattr -dr com.apple.quarantine。
# 要出可直接双击安装的包,需要环境变量:
#   MACOS_SIGN_IDENTITY="Developer ID Application: ..."  + 可选 MACOS_NOTARY_PROFILE(notarytool 的 keychain profile)
# 本脚本只做签名;公证(notarytool submit --wait + stapler)留给有证书的机器,命令写在文末。
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

RIDS=("$@")
if (( $# == 0 )); then
    RIDS=(osx-arm64 osx-x64)
fi
for RID in "${RIDS[@]}"; do
    case "$RID" in
        osx-arm64|osx-x64) ;;
        *) echo "不支持的 macOS 运行时：$RID（可用 osx-arm64、osx-x64）" >&2; exit 2 ;;
    esac
done

CONFIG=Release
DIST="$ROOT/dist"
ICON_SRC="$ROOT/tools/AppImage/tipcl.png"
BUNDLE_ID="app.tipcl.launcher"
APP_VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' src/TipCL.App/TipCL.App.csproj | head -1)"
APP_VERSION="${APP_VERSION:-1.4.0}"

echo "===== 打包 macOS（${CONFIG}，${RIDS[*]}）====="
mkdir -p "$DIST"
if [[ "${TIPCL_USE_RELEASE_PINS:-}" == "v1.4.0" ]]; then
    python3 -I tools/release-v14.py bind
else
    python3 tools/package-extensions.py avalonia
fi

# 1024 的图标源不存在时退到现有 PNG;有 sips/iconutil 才做 .icns
make_icns() {
    local out="$1"
    if ! command -v sips >/dev/null 2>&1 || ! command -v iconutil >/dev/null 2>&1; then
        return 1
    fi
    if [ ! -f "$ICON_SRC" ]; then
        return 1
    fi
    local iconset
    iconset="$2/TipCL.iconset"
    mkdir -p "$iconset"
    for size in 16 32 64 128 256 512; do
        sips -z "$size" "$size" "$ICON_SRC" --out "$iconset/icon_${size}x${size}.png" >/dev/null 2>&1 || true
        local dbl=$((size * 2))
        sips -z "$dbl" "$dbl" "$ICON_SRC" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null 2>&1 || true
    done
    iconutil -c icns "$iconset" -o "$out" >/dev/null 2>&1 || return 1
    return 0
}

write_plist() {
    local path="$1"
    cat > "$path" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>TipCL</string>
    <key>CFBundleDisplayName</key><string>TipCL</string>
    <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
    <key>CFBundleVersion</key><string>$APP_VERSION</string>
    <key>CFBundleShortVersionString</key><string>$APP_VERSION</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleExecutable</key><string>TipCL.App</string>
    <key>CFBundleIconFile</key><string>tipcl</string>
    <key>LSMinimumSystemVersion</key><string>11.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSSupportsAutomaticGraphicsSwitching</key><true/>
    <!-- 扩展网页走 127.0.0.1 回环,ATS 默认会拦 http;只放开本地网络,不放开任意明文 -->
    <key>NSAppTransportSecurity</key>
    <dict>
        <key>NSAllowsLocalNetworking</key><true/>
    </dict>
</dict>
</plist>
PLIST
}

# rename(2) deliberately does not nest the new .app inside an existing directory.
# The backup and replacement are siblings on the output volume.
publish_app() {
    python3 - "$APP" "$final" "$stage/previous.app" <<'PYAPP'
from pathlib import Path
import sys

candidate, final, previous = map(Path, sys.argv[1:])
if final.exists():
    final.rename(previous)
try:
    candidate.rename(final)
except OSError:
    if previous.exists():
        previous.rename(final)
    raise
PYAPP
    rm -rf "$stage/previous.app"
}

for RID in "${RIDS[@]}"; do (
    echo ""
    echo "----- $RID -----"
    stage="$(mktemp -d "$DIST/.package-$RID.XXXXXX")"
    final="$DIST/TipCL-$RID.app"
    # Leave a prior bundle recoverable even if a filesystem error prevented rollback.
    trap 'if [[ -e "$stage/previous.app" ]]; then echo "保留原应用: $stage/previous.app" >&2; else rm -rf "$stage"; fi' EXIT
    APP="$stage/TipCL-$RID.app"
    mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
    dotnet publish src/TipCL.App/TipCL.App.csproj -c "$CONFIG" -r "$RID" \
        --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
        -o "$APP/Contents/MacOS"
    write_plist "$APP/Contents/Info.plist"
    if make_icns "$APP/Contents/Resources/tipcl.icns" "$stage"; then
        echo "图标: tipcl.icns"
    else
        echo "图标: 跳过（缺 sips/iconutil 或源 PNG）"
    fi
    chmod +x "$APP/Contents/MacOS/TipCL.App"

    if [[ "$(uname -s)" != Darwin ]]; then
        publish_app
        echo "非 macOS 主机：仅生成未签名的 $final"
        exit 0
    fi

    # 归档前完成并验证签名；签名工具报错时不得发布看似成功的 ZIP / DMG。
    SIGN_ID="${MACOS_SIGN_IDENTITY:--}"
    find "$APP/Contents/MacOS" -type f \( -name "*.dylib" -o -name "*.so" \) \
        -exec codesign --force --timestamp=none --sign "$SIGN_ID" {} +
    codesign --force --deep --sign "$SIGN_ID" "$APP"
    codesign --verify --deep "$APP"
    echo "签名: $SIGN_ID"

    # 完成签名及所有归档后再对外公布 .app；失败不会动用上次可运行的包。
    (cd "$stage" && ditto -c -k --sequesterRsrc --keepParent "TipCL-$RID.app" "TipCL-$RID.zip")
    if command -v hdiutil >/dev/null 2>&1; then
        hdiutil create -quiet -volname TipCL -srcfolder "$APP" -ov -format UDZO "$stage/TipCL-$RID.dmg"
    fi

    # mv treats a directory destination as a parent and would report a successful
    # release with no archive at the advertised path. Check both before publishing the app.
    for name in "TipCL-$RID.zip" "TipCL-$RID.dmg"; do
        if [[ -f "$stage/$name" && -d "$DIST/$name" ]]; then
            echo "归档目标是目录：$DIST/$name" >&2
            exit 1
        fi
    done
    publish_app
    mv -f "$stage/TipCL-$RID.zip" "$DIST/TipCL-$RID.zip"
    echo "zip: $DIST/TipCL-$RID.zip ($(du -h "$DIST/TipCL-$RID.zip" | cut -f1))"
    if [[ -f "$stage/TipCL-$RID.dmg" ]]; then
        mv -f "$stage/TipCL-$RID.dmg" "$DIST/TipCL-$RID.dmg"
        echo "dmg: $DIST/TipCL-$RID.dmg ($(du -h "$DIST/TipCL-$RID.dmg" | cut -f1))"
    fi
)
done

echo ""
echo "完成: $DIST"
ls -1 "$DIST" | grep -v '^_' || true
cat <<'NOTE'

如果要出「双击即装、无 Gatekeeper 提示」的包（需要 Apple Developer 证书）：
  codesign --force --deep --options runtime --timestamp --sign "Developer ID Application: <你的名字> (TEAMID)" dist/TipCL-osx-arm64.app
  hdiutil create -volname TipCL -srcfolder dist/TipCL-osx-arm64.app -ov -format UDZO dist/TipCL-osx-arm64.dmg
  xcrun notarytool submit dist/TipCL-osx-arm64.dmg --keychain-profile <profile> --wait
  xcrun stapler staple dist/TipCL-osx-arm64.dmg
未签名的包，用户首次打开：右键 → 打开 → 仍要打开；或 xattr -dr com.apple.quarantine TipCL-osx-arm64.app
NOTE
