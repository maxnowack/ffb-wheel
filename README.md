# FFB Wheel – Thrustmaster Force Feedback Racing Wheel unter Windows 11

Ein eigenes Tool, das das alte **Thrustmaster/Guillemot Force Feedback Racing Wheel**
(USB `06F8:0004`, Immersion-I-Force-Technik, ca. 2000) direkt anspricht und für Spiele
als modernes Gerät bereitstellt – **ohne** den alten Treiber von 2007.

> Stand: Gerüst und Logik sind fertig und getestet (51 automatische Tests mit simuliertem
> Lenkrad). **Mit dem echten Lenkrad ist noch nichts getestet** – siehe
> [Offene Punkte](#offene-punkte-erst-mit-dem-lenkrad-prüfbar).

## So funktioniert es

```
 Lenkrad ──USB (WinUSB/libusb)──> FfbWheel.exe ──> vJoy-Lenkrad  ──> Spiel (DirectInput + Force Feedback)
         <──── Kräfte ─────────                └─> Xbox-360-Pad ──> Spiel (nur Gamepad, Vibration → Lenkrad)
```

- Das Tool liest Lenkung, Pedale und Tasten und gibt sie an einen **virtuellen Controller** weiter.
- **vJoy-Modus:** Spiele sehen ein DirectInput-Lenkrad und können Force Feedback schicken
  (Federn, Dämpfung, Stöße, Vibration). Das Tool übersetzt das in Befehle für das echte Lenkrad,
  das die Effekte selbst abspielt – wie mit dem Originaltreiber.
- **Xbox-Modus:** Für Spiele, die nur Gamepads kennen. Lenkung = linker Stick,
  Gas/Bremse = Trigger. Das Vibrieren des Spiels wird als Rütteln aufs Lenkrad gegeben;
  die Zentrierfeder hält das Lenkrad in der Mitte.
- Läuft im Infobereich der Taskleiste, verbindet sich automatisch (auch nach Ab- und
  Anstecken), startet auf Wunsch mit Windows.

## Einrichtung unter Windows 10/11 (einmalig)

1. **Lenkrad auf WinUSB umstellen** – mit [Zadig](https://zadig.akeo.ie):
   Lenkrad anstecken, Zadig starten, *Options → List All Devices*, das Gerät mit
   USB-ID `06F8 0004` wählen, Treiber **WinUSB** einstellen, *Replace Driver*.
   (War früher der alte Immersion-Treiber installiert, wird er dabei ersetzt.)
2. **vJoy installieren** – die signierte Version für Windows 10/11:
   [vJoy 2.2.2.0 von BrunnerInnovation](https://github.com/BrunnerInnovation/vJoy/releases)
   (`vJoySetup_v2.2.2.0_Win10_Win11.exe`).
   Danach **Configure vJoy** öffnen, Gerät 1:
   - Achsen **X, Y, Z** an, alle anderen aus
   - **12 Tasten**, **1 POV** (continuous)
   - **Enable Effects** anhaken und alle Effekte aktivieren
   - *Apply*
3. **Optional, für den Xbox-Modus:** [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases)
   installieren.
4. `FfbWheel.exe` starten (Ordner `FfbWheel-win-x64`, keine Installation nötig).
   - Reiter *Einstellungen*: **Kalibrieren** drücken, Lenkrad einmal ganz nach links und rechts
     drehen, beide Pedale durchtreten.
   - Reiter *Force Feedback*: **Drücken links** muss nach links ziehen – sonst
     „Kräfte links/rechts umkehren“ anhaken.
   - **Mit Windows starten** anhaken – ab dann läuft alles von selbst.

## Spiele

| Spiel | Empfehlung |
|---|---|
| Ältere NFS (Porsche, Hot Pursuit 2, Underground, Most Wanted 2005, Carbon …) | vJoy-Modus, Force Feedback sollte gehen |
| NFS Heat | vJoy-Modus mit „vJoy als Lenkrad anmelden“ (Standard). Heat gibt Force Feedback nur an Geräte, die sich als Lenkrad melden |
| NFS Payback | Offiziell nur Logitech G29/G920 → **Logitech-Brücke** (siehe unten). Lädt das Spiel sie nicht: **DirectInput-Adapter**. Notlösung: Xbox-Modus (Lenken + Vibration) |
| NFS Unbound und andere neue Spiele | vJoy probieren, sonst Xbox-Modus |

### vJoy als Lenkrad anmelden (NFS Heat)

vJoy meldet sich bei Windows normalerweise als Joystick. Das Tool trägt für den aktuellen
Benutzer einen Registry-Wert ein (`OEMData` mit dem Kennzeichen „Auto-Controller“), damit
DirectInput vJoy als **Lenkrad** meldet und es unter dem Namen „FFB Racing Wheel“ erscheint.
Wirksam nach einem Neustart von Windows. Ältere Spiele lesen den Wert nur systemweit:
dafür *Einstellungen → Auch systemweit eintragen* (fragt nach Administratorrechten).

### Logitech-Brücke (NFS Payback und andere Spiele nur für G29/G920)

Solche Spiele sprechen Lenkräder über das **Lenkrad-SDK von Logitech** an. Das Tool liefert
eine eigene `LogitechSteeringWheelEnginesWrapper.dll` mit, die alle 49 Funktionen dieses SDK
nachbildet und das Lenkrad als **Logitech G29** ausgibt. Lenkung, Pedale und Tasten kommen
vom Tool. Die Kräfte des Spiels (Federn, Dämpfung, Kollisionen, Schotter, Unebenheiten,
Sprünge …) gehen zurück ans Tool und werden zu echten Kräften am Lenkrad.

1. *Einstellungen → Spiel einrichten …* → Installationsordner des Spiels wählen.
   Das Tool durchsucht die Programmdateien, sagt, ob das Spiel die Logitech-DLL lädt, und
   kopiert die Ersatz-DLL an die richtige Stelle (eine vorhandene Datei wird gesichert).
   *Aus Spiel entfernen …* stellt den Originalzustand wieder her.
2. Spiel starten. Im Protokoll erscheint „Spiel nutzt das Lenkrad über die
   Logitech-Schnittstelle“. Welche Funktionen das Spiel aufruft, steht in
   `%LOCALAPPDATA%\FfbWheel\logi-bridge.log`.

**Einschränkungen – noch nicht mit dem Spiel geprüft:**
- Die Brücke greift nur, wenn das Spiel das SDK als **DLL** lädt. Ist es fest in die `.exe`
  eingebaut, wird unsere DLL nie geladen. Das zeigt vorab `ffbwheel-cli scan-game <ordner>`.
  Dann ist der DirectInput-Adapter (nächster Abschnitt) der Weg.
- Die Ersatz-DLL gibt es nur für 64-bit-Spiele; für 32-bit-Spiele den Adapter nehmen.
- Ein Update über die EA App kann die DLL überschreiben → *Spiel einrichten* erneut ausführen.
- Die Kräfte sind Annäherungen: Logitech legt nicht offen, wie z. B. „Schotterpiste“ genau
  aussieht. Stärke über *Force Feedback → Gesamtstärke* anpassen.

### DirectInput-Adapter (Spiele mit fest eingebautem Logitech-SDK)

Hat ein Spiel das Logitech-SDK in die `.exe` eingebaut, lädt es die Ersatz-DLL nie. Das
eingebaute SDK sucht das Lenkrad dann aber selbst über **DirectInput** – und dort setzt der
Adapter an: eine eigene `dinput8.dll` im Spielordner, die alles an das echte DirectInput
von Windows weiterreicht und nur das vJoy-Gerät verändert:

- Das Spiel sieht es als **Logitech G29** (Name, Hersteller-/Produktkennung, Gerätetyp
  „Lenkrad“, Gerätepfad).
- Lenkung, Pedale und Tasten kommen direkt vom Tool in der Belegung eines G29 (Gas auf Y,
  Bremse auf Rz, Logitech-Tastenreihenfolge), passend zu dem Datenformat und den
  Wertebereichen, die das Spiel anfordert.
- **Force Feedback** geht unverändert an vJoy; das Tool macht daraus wie gewohnt Kräfte.

Voraussetzungen: Ausgabe **vJoy** und „Lenkrad als Logitech G29 anbieten“ angehakt. In
*vJoyConf* sollten die Achsen X, Y und Rz aktiv sein (Standard: alle) und möglichst 32 Tasten.

1. *Einstellungen → DirectInput-Adapter einrichten …* → Installationsordner wählen. Das Tool
   erkennt, ob das Spiel 64- oder 32-bit ist, und kopiert die passende `dinput8.dll` neben die
   `.exe`. Erkennt *Spiel einrichten …* ein eingebautes SDK, bietet es den Adapter selbst an.
2. Spiel starten. Im Protokoll erscheint „Spiel liest das Lenkrad über den
   DirectInput-Adapter“. Was der Adapter tut, steht in `%LOCALAPPDATA%\FfbWheel\dinput8-proxy.log`.
3. *Aus Spiel entfernen …* nimmt ihn wieder heraus.

Hatte das Spiel schon eine `dinput8.dll` (manche Mods nutzen das), wird sie gesichert und
vom Adapter weiter geladen. Optional lässt sich mit `ffbwheel-dinput8.ini` neben der DLL ein
anderes Modell vorgeben (`[dinput8]`, `Model=G27`, `DFGT` oder `G920`), die Eingabe aus vJoy
statt vom Tool nehmen (`ToolInput=0`) oder der Adapter abschalten (`Enabled=0`).

**Noch nicht mit dem Spiel geprüft:** Ob das eingebaute SDK neben DirectInput noch auf die
Logitech-Software (G HUB/LGS) besteht, zeigt erst der Versuch. Spiele, die DirectInput über
COM statt über `DirectInput8Create` öffnen, umgehen den Adapter (selten).

Im Modus „Beides“ sehen Spiele zwei Controller; das kann zu doppelten Eingaben führen.
Deshalb besser pro Spiel einen Modus wählen.

## Diagnose-Tool (auch auf dem Mac nutzbar)

`ffbwheel-cli` spricht das Lenkrad direkt an – ideal für den ersten Test, noch bevor
Windows eingerichtet ist. Auf dem Mac (braucht keinen Treiber):

```bash
brew install libusb
```

```bash
dotnet run --project src/FfbWheel.Cli -- info
```

```bash
dotnet run --project src/FfbWheel.Cli -- monitor
```

```bash
dotnet run --project src/FfbWheel.Cli -- ffb push -50
```

Befehle: `list`, `info`, `monitor`, `ffb center|push|sine|spring|damper <wert>`,
`scan-game <spielordner>` (prüft, ob die Logitech-Brücke zum Spiel passt).
Unter Windows: `ffbwheel-cli.exe monitor` usw. (nach Schritt 1 der Einrichtung).

## Entwicklung

- .NET 11 SDK (`brew install dotnet`), alles baut auch auf dem Mac.
- Tests: `dotnet test`
- Windows-Paket bauen: `./build-windows.sh` → `artifacts/FfbWheel-win-x64.zip`
  (braucht für die Logitech-DLL und den Adapter `brew install mingw-w64`)

| Projekt | Inhalt |
|---|---|
| `src/FfbWheel.Core` | Plattformunabhängig: I-Force-Protokoll, USB über libusb, Effekt-Übersetzung, Eingabeverarbeitung, Konfiguration, `WheelService` |
| `src/FfbWheel.Windows` | vJoy (inkl. Force Feedback) und Xbox 360 über ViGEm |
| `src/FfbWheel.App` | Tray-App mit Live-Anzeige, Einstellungen, Kraft-Tests |
| `src/FfbWheel.Cli` | Diagnose-Tool |
| `native/logi-bridge` | Ersatz-DLL für das Logitech-Lenkrad-SDK (C, mit mingw-w64 gebaut) |
| `native/dinput8-proxy` | DirectInput-Adapter `dinput8.dll` für x64 und x86 (C++, mit mingw-w64 gebaut) |
| `tests/FfbWheel.Core.Tests` | Tests inkl. simuliertem Lenkrad |
| `treiber-x64/` | Originaler x64-Treiber von 2007 (Plan B, siehe `TESTANLEITUNG.md`) |

Einstellungen liegen in `%APPDATA%\FfbWheel\config.json` (Mac: `~/.config/FfbWheel/`).

## Offene Punkte (erst mit dem Lenkrad prüfbar)

Das Protokoll ist nicht offiziell dokumentiert; die Umsetzung folgt dem Linux-Treiber
`iforce` und dessen Protokollbeschreibung. Dort ist dieses Modell als unsicher markiert.
Deshalb ist alles Unklare einstellbar, und `monitor` zeigt die Rohdaten:

- **Welches Byte was ist:** Lenkung in Bytes 0–1, Gas/Bremse in Bytes 2/3 (Wheel-Format)
  ist angenommen. Falls das Lenkrad das Joystick-Format schickt (Report `01`, Pedale
  kombiniert auf Y), lässt sich das in `config.json` umstellen (`Source`, `Half`).
- **Tastenbelegung:** bis zu 12 Tasten aus Bytes 5/6 angenommen; Reihenfolge per `ButtonMap`.
- **Lenkbereich:** ±1920 angenommen, wird automatisch nachkalibriert.
- **Kraftrichtung:** Richtungsbyte `0x40` wie unter Linux; ggf. „Kräfte umkehren“.
- **vJoy-Einheiten** bei Richtung, Totband und Hüllkurve: aus der SDK-Doku übernommen,
  im Spiel zu prüfen.
- **NFS Payback:** ob das Spiel das Logitech-SDK als DLL lädt (`scan-game`) und ob es die
  Brücke bzw. den DirectInput-Adapter als G29 akzeptiert.
- **NFS Heat:** ob die Anmeldung als Lenkrad reicht, damit Heat Force Feedback schickt.

## Lizenzen

- Protokollwissen aus dem Linux-Kernel (`drivers/input/joystick/iforce`, GPL-2.0-or-later)
  und dessen Dokumentation; der Code hier ist eine eigene Umsetzung in C#. Vor einer
  Veröffentlichung die Lizenzfrage klären (GPL-kompatible Lizenz wäre der sichere Weg).
- `libusb-1.0.dll`: LGPL-2.1, unverändert (siehe `native/win-x64/README.md`).
- vJoy (MIT) und ViGEmBus werden nicht mitgeliefert, sondern separat installiert.
- Die Logitech-Ersatz-DLL enthält keinen Code von Logitech, nur die öffentlich dokumentierten
  Funktionsnamen des SDK (zur Kompatibilität). Sie gibt sich gegenüber dem Spiel als G29 aus;
  gedacht für den privaten Gebrauch, vor einer Veröffentlichung Namens- und Markenfragen klären.
  Dasselbe gilt für den DirectInput-Adapter, der das vJoy-Gerät als Logitech-Lenkrad ausgibt.
