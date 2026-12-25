# FR-TEC FR-Force – Testanleitung für Windows

Am Mac ist das Lenkrad geprüft. Offen ist Windows, in dieser Reihenfolge:

## 1. Lenkrad ohne Tool

1. Anstecken, `joy.cpl` öffnen → „FR-Force Racing Wheel FR-TEC“ → *Eigenschaften*.
2. Lenkung, Pedale und Tasten müssen reagieren. Gibt es einen Reiter für Kräfte, dort testen.

## 2. Tool

1. `FfbWheel-win-x64.zip` entpacken, `FfbWheel.exe` starten → „Lenkrad verbunden“.
2. *Live*: Lenkung, Gas, Bremse und Tasten prüfen.
3. *Force Feedback → Test*: links, rechts, Feder, Vibration. **Das Lenkrad dreht sich von selbst.**
4. Lenkrad ab- und wieder anstecken.

## 3. Spiele

Vorab die Ausgabe hiervon aufheben (für Heat genauso):

```bat
ffbwheel-cli.exe scan-game "C:\Program Files\EA Games\Need for Speed Payback"
```

**NFS Heat:** Lenkrad im Spiel wählen, Achsen belegen, auf Kräfte achten. Kommen keine:
*Einstellungen → Auch systemweit eintragen*, Windows neu starten, erneut testen.

**NFS Payback:**
1. *Einstellungen → Spiel einrichten …* → Payback-Ordner. Spiel starten: Es sollte ein G29 erkennen.
2. Klappt das nicht: *Aus Spiel entfernen …*, dann *DirectInput-Adapter einrichten …*.
3. Klappt auch das nicht: *Aus Spiel entfernen …* und Ausgabe „Zusätzlich Xbox-360-Controller“.

Bitte notieren, was geht, und aus `%LOCALAPPDATA%\FfbWheel\` die Dateien `logi-bridge.log` und
`dinput8-proxy.log` aufheben.
