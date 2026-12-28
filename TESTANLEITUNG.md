# FFB Wheel – Installation und Test unter Windows

## 1. Installieren

1. Schalter auf der Rückseite des Lenkrads auf **900°**, Lenkrad anstecken, Spiele beenden.
2. `FfbWheel-Setup.exe` starten. Warnt Windows („Der Computer wurde durch Windows geschützt“):
   *Weitere Informationen → Trotzdem ausführen*. Das Programm ist nicht signiert.
3. **Installieren** klicken, die Administrator-Abfrage bestätigen und warten, bis „Fertig“ erscheint.

Der PC braucht dabei Internet für den Treiber ViGEmBus. Ohne Internet: vorher
[ViGEmBus_1.22.0_x64_x86_arm64.exe](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0) laden
und neben `FfbWheel-Setup.exe` legen.

Mehr ist nicht einzustellen. Der Rest dieser Seite ist der Test.

## 2. Kurz prüfen

1. Symbol im Infobereich doppelklicken → „Lenkrad verbunden“.
2. *Live*: Lenkung, Gas, Bremse und Tasten bewegen sich mit.
3. *Force Feedback → Test*: „Drücken links“ zieht nach links. **Das Lenkrad dreht sich von selbst.**

## 3. Spiele

**NFS Payback und NFS Heat** einfach starten. Sie sollten ein Logitech G29 mit fertiger Belegung
sehen. Nach 270° je Seite muss das Lenkrad spürbar dagegendrücken. Wird ein Spiel erst später installiert, richtet das Tool es von selbst ein oder zeigt eine
Meldung zum Anklicken.

**Einmal vor dem ersten Fahren:** Bei beendetem Spiel *Force Feedback → Lenkrad vermessen …*. Das Lenkrad
dreht sich 45 Sekunden von selbst, nicht anfassen.

**Fahrgefühl abstimmen (Payback):** Losfahren und Strg+Alt+F1 drücken. Mit jeder Version ein Stück fahren,
dann Strg+Alt+F1 für „besser“ oder Strg+Alt+F2 für „schlechter“. Strg+Alt+F3 wechselt zum Vergleich auf die
bisher beste. Das Spiel muss dafür nicht beendet werden.

Klappt es nicht:

- Das Setup meldet „wurde nicht gefunden“: In `setup.log` stehen die durchsuchten Steam-Bibliotheken.
  Fehlt der richtige Ordner, im Tool *Einstellungen → Spiel einrichten …* wählen. Den Ordner zeigt Steam
  unter *Rechtsklick aufs Spiel → Verwalten → Lokale Dateien durchsuchen*.
- Lenkrad wird erkannt, reagiert aber falsch: *Einstellungen → Aus Spiel entfernen …* und erneut testen.
- Lenkrad wird gar nicht angenommen: *Einstellungen → Ausgabe* „Zusätzlich Xbox-360-Controller“.
  Das geht in jedem Spiel mit Gamepad, aber nur mit Vibration statt echtem Force Feedback.

Bitte notieren, was geht, und diese Dateien aufheben:

- die Zip-Datei aus *Force Feedback → Alle Protokolle speichern …*

## 4. Entfernen

*Windows-Einstellungen → Apps → Installierte Apps → FFB Wheel → Deinstallieren*. Die Spiele bekommen
ihre Originaldateien zurück. ViGEmBus bleibt als eigener Eintrag stehen.
