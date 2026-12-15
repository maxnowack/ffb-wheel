#!/usr/bin/env bash
# Builds the Windows release (tray app + diagnostics CLI) into artifacts/.
# Works on macOS, Linux and Windows (Git Bash) with the .NET SDK installed.
set -euo pipefail
cd "$(dirname "$0")"

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
out="artifacts/FfbWheel-win-x64"
rm -rf artifacts
mkdir -p "$out"

dotnet test tests/FfbWheel.Core.Tests --nologo -v quiet
native/logi-bridge/build.sh bin
native/dinput8-proxy/build.sh bin

dotnet publish src/FfbWheel.App -c Release -p:DebugType=none -o artifacts/app
dotnet publish src/FfbWheel.Cli -c Release -r win-x64 --self-contained \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/cli

cp artifacts/app/FfbWheel.exe artifacts/cli/ffbwheel-cli.exe native/win-x64/libusb-1.0.dll "$out/"
cp -R artifacts/app/logi-bridge artifacts/app/dinput8-adapter "$out/"
cp native/win-x64/README.md "$out/libusb-LICENSE-INFO.md"
cp README.md "$out/README.md"
rm -rf artifacts/app artifacts/cli

(cd artifacts && zip -qr FfbWheel-win-x64.zip FfbWheel-win-x64)
ls -la "$out" artifacts/FfbWheel-win-x64.zip
