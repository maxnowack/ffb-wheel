# dinput8.dll adapter

Fallback for games that only accept Logitech wheels but have the Logitech Steering Wheel SDK
built into their executable, so the replacement SDK DLL in `native/logi-bridge` is never
loaded. Placed next to the game's `.exe` as `dinput8.dll`, it:

- loads the real `dinput8.dll` from the system folder (or `dinput8.dll.ffbwheel-original`
  next to it, if the game folder already had one, e.g. from a mod) and forwards everything;
- shows the first vJoy device (VID 1234, PID BEAD) as a Logitech G29: product GUID,
  `DIPROP_VIDPID`, names, device path and the "driving" device type, also when the game
  enumerates wheels only;
- while `FfbWheel.exe` runs, fills that device's axes, POVs and buttons from the tool's shared
  memory (`../logi-bridge/logi_bridge_layout.h`), which already holds them in G29 layout,
  fitted to the game's data format (`SetDataFormat`) and axis ranges (`DIPROP_RANGE`);
  buffered input (`GetDeviceData`) is generated from the same values;
- passes force feedback effects to vJoy unchanged; `FfbWheel.exe` turns them into forces.

Files:

- `proxy_core.h`: platform-independent format mapping and scaling, checked by `test_core.cpp`.
- `dinput8_proxy.cpp`: the COM wrappers for `IDirectInput8A/W` and `IDirectInputDevice8A/W`.
- `dinput8.def`: the exports of the system `dinput8.dll`.

Build: `./build.sh` → `bin/x64/dinput8.dll` and `bin/x86/dinput8.dll` (needs mingw-w64,
e.g. `brew install mingw-w64`; runs the core checks first if a native `c++` is available).

Settings (optional) in `ffbwheel-dinput8.ini` next to the DLL:

```ini
[dinput8]
Enabled=1     ; 0 = pass everything through unchanged
Model=G29     ; G29, G27, DFGT or G920
ToolInput=1   ; 0 = keep vJoy's own axes and buttons
```

What happens is logged to `%LOCALAPPDATA%\FfbWheel\dinput8-proxy.log`.

Not yet verified with a game: whether a built-in SDK also insists on Logitech's software
(G HUB/LGS) being present, and how games that create DirectInput through COM
(`CoCreateInstance`) instead of `DirectInput8Create` behave (they bypass the adapter).
