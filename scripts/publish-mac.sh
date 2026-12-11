#!/usr/bin/env bash
# Build installer macOS: dist/DeviceMonitor-Mac.pkg (satu file, Apple Silicon + Intel). Harus dijalankan di macOS.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1
VERSION=0.1.0
W=dist/mac
rm -rf "$W" dist/DeviceMonitor-Mac.pkg
ROOT="$W/root"; APP="$ROOT/Applications/Device Monitor Status.app"
mkdir -p "$ROOT/usr/local/devicemonitor" "$APP/Contents/MacOS" "$APP/Contents/Resources" "$W/res" "$W/scripts"

for rid in arm64 x64; do
  dotnet publish src/DeviceMonitor.Agent -c Release -r osx-$rid --self-contained true \
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -o "$W/pub-$rid"
  mkdir -p "$ROOT/usr/local/devicemonitor/$rid"
  cp "$W/pub-$rid/DeviceMonitor.Agent" "$ROOT/usr/local/devicemonitor/$rid/"
done
cp "$W/pub-arm64/appsettings.json" "$ROOT/usr/local/devicemonitor/appsettings.json"
scripts/inject-config.sh "$ROOT/usr/local/devicemonitor/appsettings.json"
cp scripts/mac/uninstall.sh "$ROOT/usr/local/devicemonitor/uninstall.sh"

# App kecil untuk staff: menampilkan status & kebijakan
cat > "$APP/Contents/Info.plist" <<PL
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>DeviceMonitorStatus</string>
  <key>CFBundleIdentifier</key><string>id.devicemonitor.status</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleName</key><string>Device Monitor Status</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocationUsageDescription</key><string>Untuk menampilkan nama jaringan Wi-Fi yang sedang dipakai. Tidak dikirim ke mana pun.</string>
  <key>NSLocationWhenInUseUsageDescription</key><string>Untuk menampilkan nama jaringan Wi-Fi yang sedang dipakai. Tidak dikirim ke mana pun.</string>
</dict></plist>
PL
# Binary SwiftUI universal (arm64 + x86_64), dikompilasi dengan swiftc
for a in arm64 x86_64; do
  swiftc -O -parse-as-library -target $a-apple-macos13.0 src/DeviceMonitor.MacStatus/StatusApp.swift -o "$W/status-$a"
done
lipo -create "$W/status-arm64" "$W/status-x86_64" -output "$APP/Contents/MacOS/DeviceMonitorStatus"
chmod 755 "$APP/Contents/MacOS/DeviceMonitorStatus"
# Notifier sebagai .app (TCC Screen Recording tidak andal untuk bare binary)
NAPP="$ROOT/Applications/Device Monitor Notifier.app"
mkdir -p "$NAPP/Contents/MacOS" "$NAPP/Contents/Resources"
cat > "$NAPP/Contents/Info.plist" <<PL
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>DeviceMonitorNotifier</string>
  <key>CFBundleIdentifier</key><string>id.devicemonitor.notifier</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleName</key><string>Device Monitor Notifier</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSScreenCaptureUsageDescription</key><string>Device Monitor membutuhkan Screen Recording agar tim IT dapat membantu masalah perangkat.</string>
</dict></plist>
PL
for a in arm64 x86_64; do
  swiftc -O -target $a-apple-macos13.0 \
    -framework AppKit -framework ScreenCaptureKit -framework CoreGraphics -framework CoreVideo \
    src/DeviceMonitor.MacNotifier/Notifier.swift -o "$W/notifier-$a"
done
lipo -create "$W/notifier-arm64" "$W/notifier-x86_64" -output "$NAPP/Contents/MacOS/DeviceMonitorNotifier"
chmod 755 "$NAPP/Contents/MacOS/DeviceMonitorNotifier"
cp assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
cp assets/AppIcon.icns "$NAPP/Contents/Resources/AppIcon.icns"

cp scripts/mac/postinstall "$W/scripts/postinstall"; chmod 755 "$W/scripts/postinstall"
cp scripts/mac/welcome.txt "$W/res/welcome.txt"

xattr -cr "$ROOT"   # buang metadata macOS (berkas ._*) dari payload
# Komponen: app tidak boleh "relocatable" (jangan pindah ke salinan lain)
pkgbuild --analyze --root "$ROOT" "$W/component.plist" >/dev/null
for i in 0 1 2 3; do /usr/libexec/PlistBuddy -c "Set :$i:BundleIsRelocatable false" "$W/component.plist" 2>/dev/null || true; done
pkgbuild --root "$ROOT" --component-plist "$W/component.plist" --identifier id.devicemonitor.pkg \
  --filter '/\._[^/]*$' --version "$VERSION" --scripts "$W/scripts" --install-location / "$W/component.pkg"

productbuild --distribution scripts/mac/distribution.xml --resources "$W/res" \
  --package-path "$W" dist/DeviceMonitor-Mac.pkg
ls -lh dist/DeviceMonitor-Mac.pkg
