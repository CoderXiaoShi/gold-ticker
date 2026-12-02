#!/bin/bash
# GoldTicker macOS 一键构建脚本
# 依赖：macOS 11+ 与 Apple Command Line Tools（xcode-select --install），无需完整 Xcode
set -euo pipefail
cd "$(dirname "$0")"

echo "==> swift build -c release ..."
swift build -c release --disable-sandbox

BIN=".build/release/GoldTicker"
if [ ! -f "$BIN" ]; then
    echo "[ERROR] Build output not found: $BIN"
    exit 1
fi

APP="GoldTicker.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/GoldTicker"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>GoldTicker</string>
    <key>CFBundleDisplayName</key>
    <string>GoldTicker 实时金价</string>
    <key>CFBundleIdentifier</key>
    <string>com.goldticker.widget</string>
    <key>CFBundleExecutable</key>
    <string>GoldTicker</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>1.0</string>
    <key>CFBundleVersion</key>
    <string>1</string>
    <key>LSUIElement</key>
    <true/>
    <key>LSMinimumSystemVersion</key>
    <string>11.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
</dict>
</plist>
PLIST

# 本地 ad-hoc 签名（本地自构建无需开发者账号；若 codesign 不可用则跳过）
if command -v codesign >/dev/null 2>&1; then
    codesign --force --sign - "$APP" >/dev/null 2>&1 || true
fi

echo "[OK] 已生成 $PWD/$APP"
echo "运行: open GoldTicker.app"
echo "自检: ./GoldTicker.app/Contents/MacOS/GoldTicker --test-fetch"
