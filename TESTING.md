# FFB Wheel – installing and testing on Windows

## 1. Install

1. Set the switch on the back of the wheel to **900°**, plug in the wheel, close all games.
2. Start `FfbWheel-Setup.exe`. If Windows warns ("Windows protected your PC"):
   *More info → Run anyway*. The program is not signed.
3. Click **Install**, confirm the administrator prompt and wait for "Done".

The PC needs internet access for the ViGEmBus driver. Without internet, download
[ViGEmBus_1.22.0_x64_x86_arm64.exe](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0) beforehand
and put it next to `FfbWheel-Setup.exe`.

There is nothing else to set up. The rest of this page is the test.

## 2. Quick check

1. Double-click the icon in the notification area → "Wheel connected".
2. *Live*: steering, gas, brake and buttons follow your movements.
3. *Force feedback → Test*: "Push left" pulls to the left. **The wheel turns by itself.**

## 3. Games

Just start **NFS Payback and NFS Heat**. They should see a Logitech G29 with a ready-made button layout.
After 270° per side the wheel has to push back noticeably. If a game is installed later, the tool sets it up
by itself or shows a message to click.

**Once before the first drive:** with the game closed, *Force feedback → Measure the wheel …*. The wheel
turns by itself for 45 seconds; do not touch it.

**Tuning the steering feel (Payback):** drive off and press Ctrl+Alt+F1. Drive a little with each version,
then press Ctrl+Alt+F1 for "better" or Ctrl+Alt+F2 for "worse". Ctrl+Alt+F3 switches to the best so far for
comparison. The game can stay open.

If it does not work:

- The setup says "was not found": `setup.log` lists the Steam libraries it searched. If the right folder is
  missing, choose *Settings → Set up a game …* in the tool. Steam shows the folder under *right-click the
  game → Manage → Browse local files*.
- The wheel is recognized but reacts wrongly: *Settings → Remove from a game …* and test again.
- The wheel is not accepted at all: *Settings → Output for games* "Additional Xbox 360 controller". This
  works in every game with gamepad support, but only with vibration instead of real force feedback.

Note what works, and keep the zip file from *Force feedback → Save all logs …*. To include the drives, turn
on *Record drives* first.

## 4. Remove

*Windows Settings → Apps → Installed apps → FFB Wheel → Uninstall*. The games get their original files back.
ViGEmBus stays as its own entry.
