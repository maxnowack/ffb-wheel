# Thrustmaster Force Feedback Racing Wheel – Testanleitung

Gerät: Guillemot/Thrustmaster Force Feedback Racing Wheel, USB `VID_06F8&PID_0004`
(Immersion „I-Force“/TouchSense, ca. 1999/2000).

Reihenfolge: Erst klären, ob die **Hardware** heil ist (Schritt 1, geht am Mac), dann das
**eigene Tool** unter Windows einrichten (Schritt 2). Der alte Originaltreiber bleibt als
Plan B (Schritt 4).

---

## Schritt 1 – Hardware am Mac prüfen

Das Diagnose-Tool spricht das Lenkrad direkt über USB an, ohne Treiber. Damit ist auch
gleich geklärt, ob unsere Protokoll-Umsetzung zum echten Gerät passt.

Lenkrad anstecken (und, falls vorhanden, das Netzteil für Force Feedback), dann im
Projektordner:

```bash
brew install libusb
```

```bash
dotnet run --project src/FfbWheel.Cli -- list
```

Erwartet: eine Zeile `06F8:0004 ... <- Lenkrad`.

```bash
dotnet run --project src/FfbWheel.Cli -- info
```

Erwartet: Interface mit zwei Interrupt-Endpunkten, Antworten auf die Abfragen `O`, `M`, `P`,
`B`, `N`. **Die komplette Ausgabe aufheben.**

```bash
dotnet run --project src/FfbWheel.Cli -- monitor
```

Nacheinander: Lenkrad ganz links / Mitte / ganz rechts, Gas ganz durch, Bremse ganz durch,
jede Taste einzeln, Steuerkreuz in alle Richtungen. Dabei die Spalte mit den Rohdaten
beobachten und **notieren, welches Byte sich jeweils ändert** – damit wird die Belegung
endgültig festgelegt.

Force Feedback (Lenkrad dabei locker festhalten):

```bash
dotnet run --project src/FfbWheel.Cli -- ffb center 50
```

```bash
dotnet run --project src/FfbWheel.Cli -- ffb push -50
```

```bash
dotnet run --project src/FfbWheel.Cli -- ffb push 50
```

```bash
dotnet run --project src/FfbWheel.Cli -- ffb sine 60 80
```

```bash
dotnet run --project src/FfbWheel.Cli -- ffb spring 60
```

**Auswertung:**
- Bleibt eine Taste in `monitor` stumm, obwohl andere Tasten Bits ändern → sehr
  wahrscheinlich ein Defekt am Lenkrad (Kontakt, Kabel).
- `push -50` muss nach links ziehen, `push 50` nach rechts. Falls umgekehrt: kein Problem,
  das ist eine Einstellung.
- Findet `info` kein passendes Interface oder verweigert macOS den Zugriff: Ausgabe
  aufheben; das Lenkrad meldet sich dann evtl. als HID-Gerät, und die Umsetzung muss
  angepasst werden.

*Alternative ohne Mac:* Linux-Live-Stick booten; Linux erkennt das Lenkrad von selbst
(`sudo dmesg | grep -i iforce`, Test mit `jstest /dev/input/js0` und `fftest`).

---

## Schritt 2 – Eigenes Tool unter Windows 11 einrichten

Die Einrichtung steht in der [README](README.md#einrichtung-unter-windows-1011-einmalig):
Zadig (WinUSB), vJoy 2.2.2.0, optional ViGEmBus, dann `FfbWheel.exe` starten.

Prüfen:
1. Das Tray-Symbol wird grün, im Fenster steht „Lenkrad verbunden“.
2. Reiter *Live*: Lenkung, Pedale, alle Tasten und Steuerkreuz reagieren.
3. *Einstellungen → Kalibrieren*, dann Lenkrad und Pedale einmal ganz durchbewegen.
4. Reiter *Force Feedback*: alle Test-Knöpfe ausprobieren.
5. Windows-Gamecontroller (Win+R → `joy.cpl`): „vJoy Device“ muss sich mitbewegen.
   Unter *Eigenschaften* zeigt vJoy auch, dass Force Feedback aktiv ist.

Wenn etwas nicht klappt: Reiter *Protokoll*, „USB-Pakete mitschreiben“ anhaken, Problem
nachstellen und den Text kopieren.

---

## Schritt 3 – Im Spiel (Need for Speed)

**Vorab, sobald das Spiel installiert ist (geht auch ohne Lenkrad):**

```bat
ffbwheel-cli.exe scan-game "C:\Program Files\EA Games\Need for Speed Payback"
```

Den Pfad an die eigene Installation anpassen, für Heat genauso. **Ausgabe aufheben** – sie
zeigt, ob die Logitech-Brücke zu Payback passt oder ob der DirectInput-Adapter nötig ist.

**NFS Heat:**
1. Modus *vJoy*, „vJoy als Lenkrad anmelden“ ist angehakt (Standard). Einmal Windows neu
   starten, damit die Anmeldung greift.
2. `joy.cpl`: Das Gerät heißt jetzt „FFB Racing Wheel“.
3. Im Spiel unter Steuerung das Lenkrad wählen, Achsen/Tasten belegen, auf Force Feedback
   achten. Kommt keins: *Einstellungen → Auch systemweit eintragen*, neu starten, erneut testen.

**NFS Payback:**
1. *Einstellungen → Spiel einrichten …* → Payback-Ordner wählen, bestätigen.
2. Spiel starten. Im Tool-Protokoll sollte stehen: „Spiel nutzt das Lenkrad über die
   Logitech-Schnittstelle“. Im Spiel sollte ein Logitech G29 erkannt werden.
3. Lenken, Gas, Bremse, Tasten testen; auf Kräfte achten (Zentrierung, Rütteln auf Schotter,
   Stöße bei Kollisionen).
4. Passiert nichts: Datei `%LOCALAPPDATA%\FfbWheel\logi-bridge.log` prüfen. Fehlt sie, hat
   das Spiel die DLL nicht geladen. Dann *Aus Spiel entfernen …* und weiter mit dem Adapter.

**NFS Payback mit DirectInput-Adapter** (wenn `scan-game` „fest eingebaut“ meldet oder die
Ersatz-DLL nicht geladen wird):
1. Modus *vJoy*, „Lenkrad als Logitech G29 anbieten“ angehakt.
2. *Einstellungen → DirectInput-Adapter einrichten …* → Payback-Ordner wählen, bestätigen.
3. Spiel starten. Im Tool-Protokoll sollte stehen: „Spiel liest das Lenkrad über den
   DirectInput-Adapter“. Im Spiel sollte ein Logitech G29 erkannt werden.
4. Wie oben Lenkung, Pedale, Tasten und Kräfte testen. Achsen vertauscht oder Pedale
   verkehrt herum: notieren, das lässt sich im Adapter nachziehen.
5. Passiert nichts: `%LOCALAPPDATA%\FfbWheel\dinput8-proxy.log` prüfen. Fehlt sie, hat das
   Spiel den Adapter nicht geladen. Steht dort zwar „vJoy device is shown …“, das Spiel
   meldet aber kein Lenkrad, verlangt das eingebaute SDK vermutlich die Logitech-Software.
   Dann *Aus Spiel entfernen …* und **Xbox-Modus** verwenden (Lenkung über den „Stick“,
   Vibration aufs Lenkrad).

Notieren, was geht und was nicht, plus `logi-bridge.log`, `dinput8-proxy.log` und die `scan-game`-Ausgabe
aufheben – damit lässt sich gezielt nachbessern.

---

## Schritt 4 – Plan B: Originaltreiber von 2007

Nur falls das eigene Tool nicht funktioniert. Der Ordner [`treiber-x64/`](treiber-x64/)
enthält den unveränderten 64-Bit-Treibersatz aus `FFBRW_Vista_2.7.30.exe`, 2007 von
Guillemot signiert. **Nicht gleichzeitig mit dem Tool** nutzbar (Zadig/WinUSB ersetzt
ihn und umgekehrt).

Nicht die alte `Setup.exe` nehmen: Sie nutzt ein 32-Bit-`DPInst.exe`, das unter 64-Bit-Windows
häufig scheitert. Stattdessen:

1. **Speicher-Integrität** ausschalten (Windows-Sicherheit → Gerätesicherheit →
   Kernisolierung), neu starten – der alte Treiber wird sonst blockiert.
2. Eingabeaufforderung **als Administrator**:
   ```bat
   pnputil /add-driver C:\ffbrw\treiber-x64\gimw2enu.inf /install
   ```
3. Lenkrad ab- und wieder anstecken, im Geräte-Manager auf Fehlercodes achten
   (Code 52 = Signatur abgelehnt, Code 39 = Treiber nicht ladbar).
4. `joy.cpl` → Lenkrad → Eigenschaften: Tasten, Achsen, Force Feedback testen.
