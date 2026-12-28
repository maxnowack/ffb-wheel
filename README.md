# FFB Wheel – Force-Feedback-Lenkräder am Windows-PC

Bisher unterstützt: FR-TEC FR-Force. Andere Lenkräder brauchen noch eine eigene Belegung.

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

**Download:** [neueste Version](https://github.com/maxnowack/ffb-wheel/releases/latest)

## Einrichtung unter Windows 10/11

1. Schalter auf der Rückseite des Lenkrads auf **900°** stellen, Lenkrad anstecken.
2. `FfbWheel-Setup.exe` starten → **Installieren** → Administrator-Abfrage bestätigen.
3. Spiel starten.

Das Setup erledigt alles in einem Durchgang:

- installiert das Tool nach `C:\Program Files\FfbWheel` und startet es künftig mit Windows,
- meldet das Lenkrad bei Windows als Lenkrad an (auch systemweit),
- installiert [ViGEmBus](https://github.com/nefarius/ViGEmBus) 1.22.0 für den virtuellen Xbox-Controller
  (Download von der offiziellen Seite, nur mit passender Prüfsumme),
- findet NFS Payback und NFS Heat (EA App, Origin, Steam) und richtet sie ein. Steam-Spiele
  erkennt es an der App-Nummer, egal in welcher Bibliothek sie liegen. Später installierte
  Spiele übernimmt das laufende Tool. Spiele mit Cheat-Schutz bleiben unverändert.

Alle Tasten, Pedale und der Lenkwinkel sind voreingestellt; ändern geht später im Fenster des Tools.
Entfernen: *Windows-Einstellungen → Apps*. vJoy, Zadig und WinUSB werden **nicht** gebraucht. Wurde das
Lenkrad mit Zadig umgestellt, sehen Spiele es nicht mehr; dann den Treiber im Geräte-Manager wieder
deinstallieren.

`FfbWheel-win-x64.zip` enthält das Tool ohne Installation und das Diagnose-Tool.

Zum Weitergeben ist `FFB-Wheel-<Version>.zip` da: Setup, `LIESMICH.txt` für Nutzer, Lizenzen und Prüfsumme.
`build-windows.sh` baut es.

### Force Feedback ein- und ausschalten

Im Menü des Symbols im Infobereich (*Force Feedback*) oder im Fenster unter *Force Feedback*. Aus heißt:
Das Lenkrad bekommt in keinem Spiel Kräfte. Nur der Anschlag am Ende des Lenkwinkels bleibt, damit man spürt, wo Schluss ist. Bei Spielen über die
Logitech-Schnittstelle spielt das Tool dafür die Kraft null, der Motor bleibt an: Auf den Befehl „Motor aus“
ist bei diesem Lenkrad kein Verlass. Bei anderen Spielen bleibt nur dieser Befehl, alle Viertelsekunde.

### Fahrgefühl finden, ohne das Spiel zu beenden

Unter *Force Feedback* (oder im Spiel mit Strg+Alt+F1) startet ein Vergleich: Das Tool spielt nacheinander
verschiedene Versionen, der Fahrer sagt nur „besser“ oder „schlechter“. Zuerst kommen sehr verschiedene
Versionen, danach kleine Änderungen an der besten. Aufhören geht jederzeit, die beste bleibt gespeichert.

| Taste | Wirkung |
|---|---|
| Strg+Alt+F1 | besser (startet auch die Suche) |
| Strg+Alt+F2 | schlechter |
| Strg+Alt+F3 | zwischen der neuen und der bisher besten wechseln |
| Strg+Alt+F9 | Stelle in der Aufzeichnung markieren |
| Strg+Alt+F10 | Force Feedback an/aus |

Alle Werte lassen sich auch als eine Textzeile (`FFB2 staerke=60 …`) kopieren und einfügen.

Was dahinter steckt: Spiele berechnen die Kraft aus einer Lenkposition, die schon einige Bilder alt ist.
Ein leichtlaufendes Lenkrad schwingt dadurch hin und her. Das Tool lernt beim Fahren aus den Kräften des
Spiels, wie stark die Reifen gerade zurückstellen und wie alt die Werte sind, und berechnet daraus mehrere
hundert Mal pro Sekunde die Kraft für die aktuelle Lenkposition (`ForceReconstructor`). Dazu kommen Dämpfung
und ein Anteil eigener Rückstellung. Das gilt für Spiele über die Logitech-Schnittstelle.

Im Stand bleibt das Lenkrad stehen, wo man es hindreht; beim Anfahren stellt es sich zurück, umso stärker,
je weiter es eingeschlagen ist und je mehr Gas man gibt (`RollingEstimate`). Ein Tempo sendet kein Spiel. Payback
verrät es über Feder und Dämpfer: im Stand Feder 1 / Dämpfer 30, beim Losrollen gleitend zu 41 / 0. Ruhen die Räder
im Stand, springt es auf 41 / 0 zurück; diesen Standardwert spielt das Tool nicht. Bei viel Einschlag und Vollgas sendet Payback
sekundenlang gar keine Reifenkraft; solange Gas anliegt, gilt das Auto trotzdem als rollend.

Anschlag, Vibration und Unfälle sind Teil der einen Lenkkraft (`GameShakes`) und brauchen keinen Effektspeicher
des Lenkrads, der manchmal voll war.

Vier Eigenheiten aus den Aufzeichnungen mit Payback gleicht das Tool aus:

- Das Lenkrad verzählt sich manchmal um 17° und korrigiert das schlagartig (`PositionGuard`).
- Payback setzt die Lenkkraft oft kurz auf null; die letzte Kraft bleibt so lange stehen.
- Das Lenkrad spielt schwache Kräfte viel zu stark (`WheelResponse`, Kennlinie aus der Messung).
- Feder und Dämpfer des Spiels rechnet das Tool selbst, statt sie dem Lenkrad zu überlassen.

Aufgezeichnet wird nur mit *Fahrten aufzeichnen* unter *Force Feedback*; bei einer neuen Installation ist das aus.
Aufzeichnungen in `%LOCALAPPDATA%\FfbWheel` (die letzten fünf bleiben erhalten, alle nutzen dieselbe Uhr):

- `kraefte-*.log`: Lenkung, Pedale, Tasten, Kraft des Spiels, gespielte Kraft, Modellwerte, Bewertungen
- `spiel-*.log`: jeder Aufruf der Logitech-Schnittstelle durch das Spiel, auch die Drehzahl
- `messung-*.log`: Ergebnis von *Lenkrad vermessen*

*Alle Protokolle speichern …* packt sie mit den Einstellungen in eine Zip-Datei.

### Update bei laufendem Spiel

Die DLLs im Spiel haben eine eigene Versionsnummer (`native/VERSION`). Ändert sich nur das Tool, bleiben sie
unberührt, und das Setup läuft auch, während das Spiel offen ist. Nach Änderungen in `native/` die Nummer
erhöhen; dann muss das Spiel beendet sein.

### Lenkwinkel

Der Schalter am Lenkrad bleibt auf 900°, das Tool begrenzt den Weg passend zum Spiel:

- **Heat und Payback** (als G29): 540°, also 270° je Seite.
- **Xbox-Modus:** 270°, weil Spiele die Gamepad-Lenkung auf kurze Wege auslegen.
- **Andere Spiele mit DirectInput:** volle 900°.

Am Ende des begrenzten Wegs drückt das Lenkrad mit voller Kraft zurück (künstlicher Anschlag, über 12°
ansteigend, unabhängig von der eingestellten Stärke). Mit Gewalt lässt er sich überdrehen. Beide Werte
stehen unter *Einstellungen → Lenkung*. Steht der Schalter auf 270°, stimmen sie nicht.

## Spiele

| Spiel | Empfehlung |
|---|---|
| Ältere NFS und andere Spiele mit DirectInput | Direkt, Force Feedback vom Spiel |
| NFS Heat | Wird automatisch eingerichtet (als Logitech G29) |
| NFS Payback | Wird automatisch eingerichtet (als Logitech G29), sonst Xbox-Modus |
| Spiele nur für Gamepads | Xbox-Modus |

Die automatische Einrichtung wählt selbst: Lädt das Spiel das Logitech-SDK als DLL, bekommt es die
Brücke. Ist das SDK fest eingebaut, bekommt es den Adapter. Ist beides nicht zu erkennen (Kopierschutz),
bekommt es beide. Die folgenden Abschnitte braucht nur, wer das von Hand ändern will.

### Als Lenkrad anmelden

Das Tool trägt für den aktuellen Benutzer einen Registry-Wert ein (`OEMData` mit dem Kennzeichen
„Auto-Controller“). Ältere Spiele lesen ihn nur systemweit: *Einstellungen → Auch systemweit
eintragen* (fragt nach Administratorrechten).

### Logitech-Brücke (NFS Payback)

Eine eigene `LogitechSteeringWheelEnginesWrapper.dll` bildet das Lenkrad-SDK von Logitech nach.

Payback bringt das SDK nicht selbst mit, sondern lädt die DLL, die in der Registry eingetragen ist
(normalerweise von G HUB): `HKLM\SOFTWARE\Classes\CLSID\{63BD165D-1584-4E75-AB56-08330350545F}\ServerBinary`.
Fehlt der Eintrag, ignoriert das Spiel jedes Lenkrad. Das Setup trägt dort die eigene DLL ein und stellt
beim Deinstallieren den vorherigen Wert wieder her. G HUB wird nicht gebraucht.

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

`list`, `info`, `monitor`, `learn` (fragt Pedale und Tasten einzeln ab), `ffb push|sine|spring|damper <Stärke>`, `ffb endstop <Grad> [Druck]`, `scan-game <ordner>`.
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
Steuerkreuz, konstante Kraft in beide Richtungen, Vibration, Feder und künstlicher Anschlag bei 540°.

**Noch nicht geprüft:** alles unter Windows, insbesondere das
Setup, ob Heat und Payback das Lenkrad als G29 annehmen und das Force Feedback in Spielen.

## Entwicklung

- Bauen: `./build-windows.sh` (auch auf dem Mac; braucht `brew install mingw-w64`)
- Tests: `dotnet test tests/FfbWheel.Core.Tests`

| Pfad | Inhalt |
|---|---|
| `src/FfbWheel.Core` | HID-Zugriff, PID-Reports, Effekte, Eingabeverarbeitung, `WheelService` |
| `src/FfbWheel.Windows` | Xbox 360 über ViGEm, Logitech-Brücke, Anmeldung als Lenkrad |
| `src/FfbWheel.App` | Tray-App und Setup (dieselbe Datei, als `FfbWheel-Setup.exe` benannt) |
| `src/FfbWheel.Cli` | Diagnose-Tool |
| `native/logi-bridge` | Ersatz-DLL für das Logitech-SDK (C) |
| `native/dinput8-proxy` | DirectInput-Adapter für x64 und x86 (C++) |

Einstellungen liegen in `%APPDATA%\FfbWheel\config.json` (Mac: `~/.config/FfbWheel/`).

Die ersten Commits unterstützten noch ein Thrustmaster-Lenkrad (I-Force, vJoy).

## Lizenzen

FFB Wheel steht unter der [MIT-Lizenz](LICENSE). Lizenzen der enthaltenen Software: [LIZENZEN.txt](LIZENZEN.txt).

- [HidSharp](https://www.zer7.com/software/hidsharp): Apache-2.0. ViGEmBus wird beim Installieren geladen, nicht mitgeliefert.
- Ersatz-DLL und Adapter enthalten keinen Code von Logitech. Sie geben das Lenkrad gegenüber dem
  Spiel als Logitech-Modell aus. Das Projekt steht in keiner Verbindung zu Logitech, FR-TEC,
  Electronic Arts oder Microsoft; die Namen gehören ihren Inhabern.
