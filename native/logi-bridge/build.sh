#!/usr/bin/env bash
# Builds the replacement Logitech SDK DLL for 64-bit Windows games (needs mingw-w64:
# `brew install mingw-w64` on macOS, `apt install gcc-mingw-w64-x86-64` on Linux).
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-bin}"
mkdir -p "$out"
x86_64-w64-mingw32-gcc -std=c11 -O2 -Wall -Wextra -Werror -shared -static-libgcc \
  -Wl,--kill-at -Wl,--no-insert-timestamp -s \
  -o "$out/LogitechSteeringWheelEnginesWrapper.dll" logi_bridge.c
echo "$out/LogitechSteeringWheelEnginesWrapper.dll"
