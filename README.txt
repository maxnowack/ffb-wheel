FFB Wheel @VERSION@
===================

Makes the FR-TEC FR-Force wheel work on the PC for Need for Speed Payback and
Heat, with force feedback. An Xbox mode covers games that only support gamepads.
The app is in German if Windows is set to German, and in English otherwise.

WHAT YOU NEED
- Windows 10 (version 2004 or later) or Windows 11, 64-bit
- the FR-TEC FR-Force wheel. Other wheels are not supported yet.
- internet access during the installation (for the ViGEmBus driver)

INSTALLING
1. Set the switch on the back of the wheel to 900° and plug in the wheel.
2. Close all games.
3. Start FfbWheel-Setup.exe, click "Install" and confirm the prompt for
   administrator rights.
4. Start the game. The tool runs next to the clock and starts with Windows.

Windows shows a warning on the first start ("Windows protected your PC")
because the setup is not signed. To continue, click "More info" and then "Run
anyway". Only do this if you got the file from a source you trust. The checksum
in SHA256.txt shows whether the file is unchanged. In PowerShell:
   Get-FileHash FfbWheel-Setup.exe

CAUTION
The wheel can turn by itself, suddenly and with force. Mount it firmly, do not
reach between the spokes and keep children away. Ctrl+Alt+F10 turns the forces
off. Only the stop at the end of the steering angle remains.

WHILE DRIVING
Ctrl+Alt+F1    start the search for your steering feel, then: "this version is
               better"
Ctrl+Alt+F2    "this version is worse"
Ctrl+Alt+F3    compare with the best so far
Ctrl+Alt+F10   force feedback on/off
You can set the strength and everything else in the tool's window.

IF SOMETHING DOES NOT WORK
- The game does not react to the wheel: "Output for games" in the tool has to be
  on the normal setting, not on Xbox. Restart the game afterwards.
- Game not found: choose "Set up a game ..." in the tool.
- Nothing helps: set "Output for games" to the Xbox controller. You then get
  vibration, but no real force feedback.
- For troubleshooting: turn on "Record drives" under "Force feedback" in the
  tool, restart the game, drive, and then choose "Save all logs ...". The zip file
  may contain folder names from your PC, including your Windows user name.

WHAT THE SETUP CHANGES
- program in C:\Program Files\FfbWheel, start with Windows
- ViGEmBus driver (downloaded from its maker and verified)
- registration of the wheel and of a replacement DLL for the Logitech interface
  in the Windows registry
- DLL files in the folders of Payback and Heat, such as "dinput8.dll". They make
  the game see the wheel as a Logitech G29.
Games with detected anti-cheat protection stay unchanged. Even so, it is not
known whether a publisher tolerates such files in online mode. Use this at your
own risk.

The tool does not send any data to the internet.

REMOVING
Windows Settings, Apps, "FFB Wheel". The games get their files back. ViGEmBus has
its own entry there.

NOTES
Provided without warranty. This tool is a private project and is not affiliated
with Logitech, FR-TEC, Electronic Arts or Microsoft. The names belong to their
owners.
Source code (MIT license): https://github.com/maxnowack/ffb-wheel
Licenses of the included software: LICENSES.txt
