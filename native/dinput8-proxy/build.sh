#!/usr/bin/env bash
# Builds the dinput8.dll adapter for 64- and 32-bit games (needs mingw-w64:
# `brew install mingw-w64` on macOS, `apt install mingw-w64` on Linux).
# Runs the platform-independent checks first if a native C++ compiler is around.
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-bin}"
# Own version number: as long as the DLLs do not change, an update of the tool can be installed while
# a game is running. Raise it together with changes in native/.
version="$(cat ../VERSION)"

if command -v c++ >/dev/null; then
  tmp="$(mktemp -d)"
  c++ -std=c++17 -Wall -Wextra -Werror -o "$tmp/test_core" test_core.cpp
  "$tmp/test_core"
  rm -rf "$tmp"
fi

for arch in x64:x86_64 x86:i686; do
  name="${arch%%:*}"
  triple="${arch##*:}-w64-mingw32"
  mkdir -p "$out/$name"
  "$triple-g++" -std=c++17 -O2 -DFFBW_VERSION="\"$version\"" -Wall -Wextra -Werror -shared \
    -static -static-libgcc -static-libstdc++ -fno-exceptions -fno-rtti \
    -Wl,--enable-stdcall-fixup -Wl,--no-insert-timestamp -s \
    -o "$out/$name/dinput8.dll" dinput8_proxy.cpp dinput8.def -ldxguid -luuid -lwinmm -ladvapi32
  echo "$out/$name/dinput8.dll"
done
