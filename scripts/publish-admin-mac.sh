#!/usr/bin/env bash
# Build app Mac untuk IT admin: dist/DeviceMonitor-Admin.zip (berisi "Device Monitor Admin.app", Apple Silicon + Intel).
# Harus dijalankan di macOS. Tidak menghapus apa pun selain dist/admin.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=0.1.0
W=dist/admin
APP="$W/Device Monitor Admin.app"
rm -rf "$W"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

cat > "$APP/Contents/Info.plist" <<PL
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleExecutable</key><string>DeviceMonitorAdmin</string>
  <key>CFBundleIdentifier</key><string>id.devicemonitor.admin</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundleName</key><string>Device Monitor Admin</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict>
</dict></plist>
PL

for a in arm64 x86_64; do
  swiftc -O -parse-as-library -target $a-apple-macos14.0 src/DeviceMonitor.MacAdmin/AdminApp.swift -o "$W/admin-$a"
done
lipo -create "$W/admin-arm64" "$W/admin-x86_64" -output "$APP/Contents/MacOS/DeviceMonitorAdmin"
chmod 755 "$APP/Contents/MacOS/DeviceMonitorAdmin"
cp assets/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
codesign --force --sign - "$APP"   # ad-hoc; belum notarized (klik kanan > Open saat pertama kali)

rm -f dist/DeviceMonitor-Admin.zip
ditto -c -k --keepParent "$APP" dist/DeviceMonitor-Admin.zip
rm -rf "$W"
ls -lh dist/DeviceMonitor-Admin.zip
