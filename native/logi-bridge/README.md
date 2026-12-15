# Logitech SDK replacement DLL

`LogitechSteeringWheelEnginesWrapper.dll` for 64-bit Windows games that only support
Logitech wheels through the Logitech Steering Wheel SDK. It implements all 49 SDK functions
and presents the wheel as a Logitech G29, using shared memory to talk to `FfbWheel.exe`
(layout: `logi_bridge_layout.h` = `src/FfbWheel.Core/Logi/LogiBridgeLayout.cs`, shared with
the `dinput8.dll` adapter in `../dinput8-proxy`).

Build: `./build.sh` (needs `x86_64-w64-mingw32-gcc`, e.g. `brew install mingw-w64`).

Each SDK function the game calls is logged once to `%LOCALAPPDATA%\FfbWheel\logi-bridge.log`.
No Logitech code is included; only the public function signatures are reimplemented.
