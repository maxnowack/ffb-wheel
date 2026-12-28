#!/usr/bin/env bash
# Builds the Windows release into artifacts/: FfbWheel-Setup.exe (all that is needed on the gaming
# PC), FFB-Wheel-<version>.zip to hand out, and a zip with the portable tray app and the diagnostics CLI.
# Works on macOS, Linux and Windows (Git Bash) with the .NET SDK installed.
set -euo pipefail
cd "$(dirname "$0")"

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
out="artifacts/FfbWheel-win-x64"
rm -rf artifacts
mkdir -p "$out"

native/logi-bridge/build.sh bin & bridge=$!
native/dinput8-proxy/build.sh bin & proxy=$!
dotnet test tests/FfbWheel.Core.Tests --nologo -v quiet
wait $bridge
wait $proxy

dotnet publish src/FfbWheel.App -c Release -p:DebugType=none -o artifacts/app
dotnet publish src/FfbWheel.Cli -c Release -r win-x64 --self-contained \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/cli

cp artifacts/app/FfbWheel.exe artifacts/cli/ffbwheel-cli.exe "$out/"
cp -R artifacts/app/logi-bridge artifacts/app/dinput8-adapter "$out/"
cp README.md LICENSES.txt "$out/"
# The setup program is the tray app under another name (see src/FfbWheel.App/Program.cs).
cp artifacts/app/FfbWheel.exe artifacts/FfbWheel-Setup.exe
rm -rf artifacts/app artifacts/cli

(cd artifacts && zip -qr FfbWheel-win-x64.zip FfbWheel-win-x64)

# The package to hand out: setup, instructions, licenses and a checksum.
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
package="FFB-Wheel-$version"
mkdir "artifacts/$package"
cp artifacts/FfbWheel-Setup.exe "artifacts/$package/"
# Notepad on Windows: UTF-8 with a byte order mark and CRLF.
for text in README.txt LICENSES.txt; do
  { printf '\357\273\277'; sed "s/@VERSION@/$version/" "$text" | awk '{ printf "%s\r\n", $0 }'; } > "artifacts/$package/$text"
done
(cd "artifacts/$package" && shasum -a 256 FfbWheel-Setup.exe > SHA256.txt)
(cd artifacts && zip -qr "$package.zip" "$package")
rm -rf "artifacts/$package"
ls -la "$out" artifacts/*.zip artifacts/FfbWheel-Setup.exe
