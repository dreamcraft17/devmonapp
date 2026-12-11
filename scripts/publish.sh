#!/usr/bin/env bash
# Build SATU file installer Windows x64: dist/DeviceMonitor-Setup.exe
# Self-contained: laptop staff tidak perlu .NET. Jalan di Mac/Linux/Windows dengan .NET 8 SDK.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1

rm -rf dist/payload dist/setup dist/DeviceMonitor-Setup.exe && mkdir -p dist/payload

# Agent + Tray ke satu folder -> runtime .NET dipakai bersama (tidak duplikat)
dotnet publish src/DeviceMonitor.Agent -c Release -r win-x64 --self-contained true -o dist/payload
dotnet publish src/DeviceMonitor.Tray  -c Release -r win-x64 --self-contained true -o dist/payload

scripts/inject-config.sh dist/payload/appsettings.json
rm -f src/DeviceMonitor.Setup/payload.zip
(cd dist/payload && zip -qr ../../src/DeviceMonitor.Setup/payload.zip .)

# Installer: satu exe, payload ikut tertanam & terkompres
dotnet publish src/DeviceMonitor.Setup -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -o dist/setup

mv dist/setup/DeviceMonitor-Setup.exe dist/DeviceMonitor-Setup.exe
rm -f src/DeviceMonitor.Setup/payload.zip
ls -lh dist/DeviceMonitor-Setup.exe
