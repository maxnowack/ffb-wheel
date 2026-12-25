# FFB Wheel – FR-TEC FR-Force Racing Wheel am Windows-PC

Tool für das **FR-TEC FR-Force Racing Wheel** (USB `11FF:FF47`, PS4 / Xbox / PC), hauptsächlich
für Need for Speed. Das Lenkrad beherrscht den USB-Standard für Force Feedback (HID PID).
Windows und Spiele mit DirectInput können es daher **direkt** benutzen, ohne Treiber und ohne
dieses Tool.

Das Tool hilft dort, wo das nicht reicht:

- **Spiele nur für Logitech-Lenkräder** (NFS Payback): gibt das Lenkrad als Logitech G29 aus.
- **Spiele, die nur „echten“ Lenkrädern Force Feedback geben** (NFS Heat): meldet es bei Windows
  als Lenkrad statt als Joystick an.
- **Spiele nur für Gamepads:** zusätzlicher Xbox-360-Controller, Vibration geht ans Lenkrad.
- Live-Anzeige, Kalibrierung, Kraft-Tests, Protokoll.

Solange keine dieser Funktionen Kräfte braucht, schickt das Tool nichts ans Lenkrad. So kommt es
Spielen mit eigenem Force Feedback nicht in die Quere.

## Einrichtung unter Windows 10/11

1. Lenkrad anstecken (PC-Modus). In `joy.cpl` erscheint „FR-Force Racing Wheel FR-TEC“.
2. `FfbWheel-win-x64.zip` entpacken, `FfbWheel.exe` starten. Es läuft im Infobereich.
3. *Force Feedback → Test*: „Drücken links“ muss nach links ziehen.
4. Lenkrad einmal ab- und wieder anstecken, damit die Anmeldung als Lenkrad greift.
5. Nur für den Xbox-Modus: [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) installieren.

Zadig, WinUSB und vJoy werden **nicht** gebraucht. Wurde das Lenkrad mit Zadig umgestellt, sehen
Spiele es nicht mehr; dann den Treiber im Geräte-Manager wieder deinstallieren.

## Spiele

| Spiel | Empfehlung |
|---|---|
| Ältere NFS und andere Spiele mit DirectInput | Direkt, Force Feedback vom Spiel |
| NFS Heat | Direkt, „Bei Windows als Lenkrad anmelden“ angehakt lassen (Standard) |
| NFS Payback | Offiziell nur Logitech G29/G920 → **Logitech-Brücke**, sonst **DirectInput-Adapter**, sonst Xbox-Modus |
| Spiele nur für Gamepads | Xbox-Modus |

### Als Lenkrad anmelden (NFS Heat)

Das Tool trägt für den aktuellen Benutzer einen Registry-Wert ein (`OEMData` mit dem Kennzeichen
„Auto-Controller“). Ältere Spiele lesen ihn nur systemweit: *Einstellungen → Auch systemweit
eintragen* (fragt nach Administratorrechten).

### Logitech-Brücke (NFS Payback)

Eine eigene `LogitechSteeringWheelEnginesWrapper.dll` bildet das Lenkrad-SDK von Logitech nach.
Lenkung, Pedale und Tasten kommen vom Tool, die Kräfte des Spiels gehen ans Lenkrad.

1. *Einstellungen → Spiel einrichten …* → Installationsordner wählen. Vorhandene Dateien werden
   gesichert, *Aus Spiel entfernen …* stellt den Originalzustand wieder her.
2. Spiel starten. Im Protokoll erscheint „Spiel nutzt das Lenkrad über die Logitech-Schnittstelle“.
   Details stehen in `%LOCALAPPDATA%\FfbWheel\logi-bridge.log`.

Das klappt nur, wenn das Spiel das SDK als **DLL** lädt (nur 64-bit). `ffbwheel-cli scan-game
<ordner>` prüft das vorab. Ist es fest eingebaut, ist der Adapter der Weg.

### DirectInput-Adapter (fest eingebautes Logitech-SDK)

Eine eigene `dinput8.dll` im Spielordner reicht alles an Windows weiter und verändert nur das
FR-TEC-Lenkrad: Das Spiel sieht ein **Logitech G29** mit dessen Achsen und Tasten. Force Feedback
geht direkt ans Lenkrad.

1. „Lenkrad als Logitech G29 anbieten“ angehakt lassen, das Tool muss laufen.
2. *Einstellungen → DirectInput-Adapter einrichten …* → Installationsordner wählen.
3. Spiel starten. Im Protokoll erscheint „Spiel liest das Lenkrad über den DirectInput-Adapter“.
   Details stehen in `%LOCALAPPDATA%\FfbWheel\dinput8-proxy.log`.

Eine vorhandene `dinput8.dll` (z. B. von einem Mod) wird gesichert und weiter benutzt. Optionen in
`ffbwheel-dinput8.ini` neben der DLL: `[dinput8]` mit `Model=G29|G27|DFGT|G920`, `ToolInput=0`,
`Enabled=0`.

## Diagnose-Tool (Mac und Windows)

```bash
dotnet run --project src/FfbWheel.Cli -- monitor
```

`list`, `info`, `monitor`, `learn` (fragt Pedale und Tasten einzeln ab), `ffb push|sine|spring|damper <Stärke>`, `scan-game <ordner>`.
`ffb push 20` dreht das Lenkrad **bis zum Anschlag**: Hände weg oder festhalten.

## Belegung

| Bedienelement | Signal | Als Logitech G29 |
|---|---|---|
| Lenkung | X (rechts = plus) | Lenkung |
| Gas / Bremse | Z / Rz, 0–65535 | Gas / Bremse |
| X/A, Kreis/B, Viereck/X, Dreieck/Y | Taste 1, 2, 3, 4 | dieselben |
| L1, R1 | Taste 5, 6 | Schaltwippe links, rechts |
| L2, R2 | Taste 7, 8 | L2, R2 |
| Share, Options | Taste 9, 10 | dieselben |
| L3, R3 | Taste 11, 12 | dieselben |
| Home | Taste 13 | PS |

Kupplung, eigene Schaltwippen und Schalthebel hat das Lenkrad nicht. Von der Eject-Taste kam am
Mac kein Signal an; sie ist nicht belegt.

## Stand

**Am echten Lenkrad geprüft (Mac, 25.12.2026):** Verbindung, Lenkung, beide Pedale, Tasten,
Steuerkreuz, konstante Kraft in beide Richtungen, Vibration und Feder.

**Noch nicht geprüft:** alles unter Windows, insbesondere Force Feedback in Spielen, ob Heat die
Anmeldung als Lenkrad annimmt und ob Payback die Brücke oder den Adapter als G29 akzeptiert.

## Entwicklung

- Bauen: `./build-windows.sh` (auch auf dem Mac; braucht `brew install mingw-w64`)
- Tests: `dotnet test tests/FfbWheel.Core.Tests`

| Pfad | Inhalt |
|---|---|
| `src/FfbWheel.Core` | HID-Zugriff, PID-Reports, Effekte, Eingabeverarbeitung, `WheelService` |
| `src/FfbWheel.Windows` | Xbox 360 über ViGEm, Logitech-Brücke, Anmeldung als Lenkrad |
| `src/FfbWheel.App` | Tray-App |
| `src/FfbWheel.Cli` | Diagnose-Tool |
| `native/logi-bridge` | Ersatz-DLL für das Logitech-SDK (C) |
| `native/dinput8-proxy` | DirectInput-Adapter für x64 und x86 (C++) |

Einstellungen liegen in `%APPDATA%\FfbWheel\config.json` (Mac: `~/.config/FfbWheel/`).

`FFBRW_*.exe` und `treiber-x64/` gehören zum ursprünglich geplanten Thrustmaster-Lenkrad und werden
hierfür nicht gebraucht. Dessen Unterstützung (I-Force, vJoy) steckt noch in der Git-Historie (`bd7f62d`).

## Lizenzen

- [HidSharp](https://www.zer7.com/software/hidsharp): Apache-2.0. ViGEmBus wird separat installiert.
- Ersatz-DLL und Adapter enthalten keinen Code von Logitech. Sie geben das Lenkrad gegenüber dem
  Spiel als Logitech-Modell aus; gedacht für den privaten Gebrauch, vor einer Veröffentlichung
  Namens- und Markenfragen klären.
