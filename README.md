# FFB Wheel – force feedback wheels on Windows PCs

Makes the **FR-TEC FR-Force Racing Wheel** (USB `11FF:FF47`, PS4 / Xbox / PC) work on the PC, mainly for
Need for Speed. Other wheels are not supported yet; they need their own button layout.

The wheel uses the USB standard for force feedback (HID PID). Windows and games with DirectInput can
therefore use it **directly**, without a driver and without this tool. The tool helps where that is not
enough:

- **Games for Logitech wheels only** (NFS Payback, NFS Heat): presents the wheel as a Logitech G29.
- **Games that only give "real" steering wheels force feedback:** registers it with Windows as a
  steering wheel instead of a joystick.
- **Games for gamepads only:** additional Xbox 360 controller, vibration goes to the wheel.
- Live view, calibration, force tests, log.

As long as none of these needs forces, the tool sends nothing to the wheel, so it does not get in the
way of games with their own force feedback.

The app is in German if Windows is set to German, and in English otherwise.

**Download:** [latest version](https://github.com/maxnowack/ffb-wheel/releases/latest)

| Force feedback | Settings |
|---|---|
| <img src="docs/images/force-feedback.png" width="420" alt="Force feedback tab: overall strength, search for the steering feel, versions to choose from, and force tests"> | <img src="docs/images/settings.png" width="420" alt="Settings tab: output for games, Logitech G29 mode, steering angle and pedals"> |

## Setup on Windows 10/11

1. Set the switch on the back of the wheel to **900°** and plug in the wheel.
2. Start `FfbWheel-Setup.exe` → **Install** → confirm the administrator prompt.
3. Start the game.

<img src="docs/images/setup.png" width="420" alt="Setup window with a single Install button">

The setup does everything in one go:

- installs the tool to `C:\Program Files\FfbWheel` and starts it with Windows from then on,
- registers the wheel with Windows as a steering wheel (system-wide, too),
- installs [ViGEmBus](https://github.com/nefarius/ViGEmBus) 1.22.0 for the virtual Xbox controller
  (downloaded from the official page, only run if the checksum matches),
- finds NFS Payback and NFS Heat (EA app, Origin, Steam) and sets them up. It recognizes Steam games by
  their app ID, no matter which library they are in. The running tool takes care of games installed
  later. Games with anti-cheat protection stay unchanged.

All buttons, the pedals and the steering angle are preset; you can change them later in the tool's window.
To remove it: *Windows Settings → Apps*. vJoy, Zadig and WinUSB are **not** needed. If the wheel was
switched to another driver with Zadig, games no longer see it; uninstall that driver in Device Manager.

### Switching force feedback on and off

In the menu of the icon in the notification area (*Force feedback*) or in the window under *Force
feedback*. Off means that the wheel gets no forces in any game. Only the stop at the end of the steering
angle remains, so that you can feel where it ends. For games using the Logitech interface, the tool plays
zero force and leaves the motor on, because this wheel does not reliably obey the "motor off" command.
For other games that command is the only option; the tool repeats it every quarter of a second.

### Finding your steering feel without closing the game

A comparison starts under *Force feedback* (or in the game with Ctrl+Alt+F1): the tool plays different
versions one after another, and the driver only says "better" or "worse". Very different versions come
first, then small changes to the best one. You can stop at any time; the best one stays saved.

| Shortcut | Effect |
|---|---|
| Ctrl+Alt+F1 | better (also starts the search) |
| Ctrl+Alt+F2 | worse |
| Ctrl+Alt+F3 | switch between the new version and the best so far |
| Ctrl+Alt+F9 | mark this moment in the recording |
| Ctrl+Alt+F10 | force feedback on/off |

All values can also be copied and pasted as one line of text (`FFB3 strength=60 …`).

How it works: games calculate the force from a steering position that is already a few frames old, which
makes an easy-running wheel swing back and forth. While you drive, the tool learns from the game's forces
how strongly the tires are pulling back and how old the values are. From that it computes the force for
the current steering position several hundred times per second (`ForceReconstructor`), and adds damping
and some centering of its own. This applies to games using the Logitech interface.

At a standstill the wheel stays where you turn it. When you pull away it returns to the center, more
strongly the further it is turned and the more gas you give (`RollingEstimate`). No game sends its speed,
but Payback gives it away through spring and damper: spring 1 / damper 30 at a standstill, blending to
41 / 0 while pulling away. If the wheels are at rest, it jumps back to 41 / 0; the tool does not play this
default. With a lot of steering and full throttle, Payback sends no tire force at all for seconds; the car
still counts as rolling as long as you are on the gas.

The end stop, vibration and collisions are part of the one steering force (`GameShakes`). They do not need
the wheel's effect memory, which was sometimes full.

The tool makes up for four quirks found in recordings with Payback:

- The wheel sometimes miscounts by 17° and corrects that abruptly (`PositionGuard`).
- Payback often sets the steering force to zero for a moment; the last force is held meanwhile.
- The wheel plays weak forces far too strongly (`WheelResponse`, response curve from the measurement).
- The tool computes the game's spring and damper itself instead of leaving them to the wheel.

Drives are only recorded with *Record drives* under *Force feedback*; this is off in a new installation.
Recordings are in `%LOCALAPPDATA%\FfbWheel` (the last five are kept, all use the same clock):

- `forces-*.log`: steering, pedals, buttons, the game's force, played force, model values, ratings
- `game-*.log`: every call the game makes to the Logitech interface
- `measurement-*.log`: result of *Measure the wheel*

*Save all logs …* packs them into a zip file together with the settings.

### Updating while the game is running

The DLLs in the game have their own version number (`native/VERSION`). If only the tool changes, they are
left alone and the setup works while the game is open. Increase the number after changes in `native/`; the
game has to be closed for that update.

### Steering angle

The switch on the wheel stays at 900°, the tool limits the angle:

- **Heat and Payback** (as a G29): 540°, i.e. 270° per side.
- **Xbox mode:** 270°, because games design gamepad steering for short travel.
- **Other games with DirectInput:** the full 900°.

At the end of the limited range the wheel pushes back at full force (artificial end stop, rising over 12°,
regardless of the strength you set). It can be overcome by force. Both values are under *Settings →
Steering*. They are wrong if the switch is set to 270°.

## Games

| Game | Recommendation |
|---|---|
| Older NFS and other games with DirectInput | Directly, force feedback from the game |
| NFS Heat | Set up automatically (as a Logitech G29) |
| NFS Payback | Set up automatically (as a Logitech G29), otherwise Xbox mode |
| Games for gamepads only | Xbox mode |

The automatic setup decides by itself: if the game loads the Logitech SDK as a DLL, it gets the bridge. If
the SDK is built in, it gets the adapter. If neither can be detected (copy protection), it gets both. You
only need the following sections to change this by hand.

### Registering as a steering wheel

The tool writes a registry value for the current user (`OEMData` with the "auto controller" flag). Older
games only read it system-wide: *Settings → Also register system-wide* (asks for administrator rights).

### Logitech bridge (NFS Payback)

A custom `LogitechSteeringWheelEnginesWrapper.dll` reimplements the interface of Logitech's wheel SDK.

Payback does not ship the SDK; it loads the DLL entered in the registry (normally by G HUB):
`HKLM\SOFTWARE\Classes\CLSID\{63BD165D-1584-4E75-AB56-08330350545F}\ServerBinary`.
Without this entry the game ignores every wheel. The setup enters its own DLL there and restores the
previous value when it is uninstalled. G HUB is not needed.

Steering, pedals and buttons come from the tool; the game's forces go to the wheel.

1. *Settings → Set up a game …* → choose the installation folder. Existing files are backed up;
   *Remove from a game …* restores the original state.
2. Start the game. The log shows "Game uses the wheel through the Logitech interface".
   Details are in `%LOCALAPPDATA%\FfbWheel\logi-bridge.log`.

This only works if the game loads the SDK as a **DLL** (64-bit only). `ffbwheel-cli scan-game <folder>`
checks that beforehand. If the SDK is built in, use the adapter.

### DirectInput adapter (built-in Logitech SDK)

A custom `dinput8.dll` in the game folder passes everything on to Windows and only changes the FR-TEC
wheel: the game sees a **Logitech G29** with its axes and buttons. Force feedback goes directly to the
wheel.

1. Leave "Present the wheel as a Logitech G29" checked; the tool has to be running.
2. *Settings → Set up the DirectInput adapter …* → choose the installation folder.
3. Start the game. The log shows "Game reads the wheel through the DirectInput adapter".
   Details are in `%LOCALAPPDATA%\FfbWheel\dinput8-proxy.log`.

An existing `dinput8.dll` (e.g. from a mod) is backed up and still used. Options go into
`ffbwheel-dinput8.ini` next to the DLL: `[dinput8]` with `Model=G29|G27|DFGT|G920`, `ToolInput=0`,
`Enabled=0`.

## Diagnostics tool (Mac and Windows)

```bash
dotnet run --project src/FfbWheel.Cli -- monitor
```

`list`, `info`, `monitor`, `learn` (asks for each pedal and button), `ffb push|sine|spring|damper <strength>`,
`ffb endstop <degrees> [push]`, `scan-game <folder>`.
`ffb push 20` turns the wheel **all the way to the stop**: keep your hands off or hold on to it.

## Button layout

| Control | Signal | As a Logitech G29 |
|---|---|---|
| Steering | X (right = positive) | Steering |
| Gas / brake | Z / Rz, 0–65535 | Gas / brake |
| X/A, Circle/B, Square/X, Triangle/Y | Button 1, 2, 3, 4 | the same |
| L1, R1 | Button 5, 6 | Left, right paddle shifter |
| L2, R2 | Button 7, 8 | L2, R2 |
| Share, Options | Button 9, 10 | the same |
| L3, R3 | Button 11, 12 | the same |
| Home | Button 13 | PS |

The wheel has no clutch, no separate paddle shifters and no gear stick. The Eject button sent no signal on
the Mac; it is not assigned.

## Status

**Tried on Windows with the real wheel:** setup, NFS Payback as a Logitech G29 with force feedback, and the
Xbox mode (versions up to 0.7.0). Version 0.8.0 was installed on a clean Windows without a wheel.

**Not tried yet:** NFS Heat, and the changes since version 0.7.1.

## Development

- Build: `./build-windows.sh` (also on a Mac; needs `brew install mingw-w64`)
- Tests: `dotnet test tests/FfbWheel.Core.Tests`

The build creates `FfbWheel-Setup.exe`, `FFB-Wheel-<version>.zip` to hand out (setup, `README.txt` for users,
licenses, checksum) and `FfbWheel-win-x64.zip` with the portable tool and the diagnostics tool.

Texts in the code are English and go through `Loc.T` / `Loc.F`; the German ones are in `German.cs`.

| Path | Content |
|---|---|
| `src/FfbWheel.Core` | HID access, PID reports, effects, input processing, `WheelService` |
| `src/FfbWheel.Windows` | Xbox 360 through ViGEm, Logitech bridge, registration as a steering wheel |
| `src/FfbWheel.App` | Tray app and setup (the same file, named `FfbWheel-Setup.exe`) |
| `src/FfbWheel.Cli` | Diagnostics tool |
| `native/logi-bridge` | Replacement DLL for the Logitech SDK (C) |
| `native/dinput8-proxy` | DirectInput adapter for x64 and x86 (C++) |

Settings are in `%APPDATA%\FfbWheel\config.json` (Mac: `~/.config/FfbWheel/`).

The first commits supported a Thrustmaster wheel (I-Force, vJoy).

## Licenses

FFB Wheel is available under the [MIT license](LICENSE). Licenses of the included software:
[LICENSES.txt](LICENSES.txt).

- [HidSharp](https://www.zer7.com/software/hidsharp): Apache-2.0. ViGEmBus is downloaded during setup, not included.
- The replacement DLL and the adapter contain no Logitech code. They present the wheel to the game as a
  Logitech model. This project is not affiliated with Logitech, FR-TEC, Electronic Arts or Microsoft; the
  names belong to their owners.
