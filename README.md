# FanMonitor

Kleines Fenster (in der Größe von ClockNotes) nur für die **Lüfter** eines MSI-Laptops: Es zeigt Drehzahlen und
Temperaturen und stellt auf Wunsch eine feste Lüfterdrehzahl oder Cooler Boost ein. Es ist die schlanke Variante des
Lüfter-Reiters aus dem SystemMonitor (`CS_003.01_SystemMonitor`), ohne Diagramme.

## Was es kann

| Bereich | Inhalt |
|---|---|
| Anzeige | Zwei Karten für Prozessor- und Grafiklüfter mit großer Drehzahl, schmalem Prozentbalken und Temperatur (grün unter 70 °C, orange ab 70 °C, rot ab 85 °C, aus dem Embedded Controller); oben rechts eine Marke mit dem Betriebszustand (AUTO, BOOST, FEST 70 %) und darunter der Countdown des Zeitlimits |
| Feste Drehzahl | 60 bis 100 % in Fünferschritten; 100 % schaltet Cooler Boost ein (echte Höchstdrehzahl) |
| Zeitlimit | 1 bis 59 Minuten oder unbegrenzt; danach schaltet das Programm von selbst zurück auf Automatik, mit Countdown |
| Rückstellung | Beim Beenden, nach einem Absturz und beim nächsten Start wird die automatische Regelung wiederhergestellt |
| Fenster | rahmenlos, halbtransparent, mit der Maus verschiebbar, „Immer sichtbar“ und Position werden gemerkt (Rechtsklick für das Menü) |

## Voraussetzungen

* Windows 10/11, .NET 9 (Desktop-Runtime; `install.ps1` installiert sie bei Bedarf).
* Ein MSI-Laptop mit der WMI-Schnittstelle `MSI_ACPI`. Getestet ist nur der **MSI Titan 18 HX AI A2XWIG** mit
  Controller-Firmware `1824EMS1.108`. Auf anderen Geräten bleibt die Anzeige leer oder gesperrt.
* **Administratorrechte** für die Lüfter (die Schnittstelle antwortet nur dann). Ohne sie zeigt das Fenster den Grund und den Knopf
  „Als Administrator neu starten“; Windows fragt dann per UAC nach.

## Schutz der Hardware

* Unter **60 %** wird nicht angeboten und nicht geschrieben: Eine zu niedrige Drehzahl könnte das Gerät überhitzen lassen.
* Ein Eingriff in die Lüfterkennlinie wird erst nach einer **Sicherung** des alten Zustands in den Datenordner geschrieben
  (`luefter-sicherung.txt`). Danach wird zurückgelesen; bei Abweichung stellt das Programm den alten Zustand wieder her.
* Eine nicht getestete Controller-Firmware sperrt die feste Drehzahl (nur 100 % bleibt möglich). Wer eine andere Firmware
  geprüft hat, trägt sie in `luefter-freigabe.txt` im Datenordner ein (eine Version je Zeile, `#` leitet Kommentare ein).
* Cooler Boost setzt eine Marker-Datei (`cooler-boost-an.marker`); blieb sie nach hartem Beenden liegen, schaltet der nächste
  Start zurück.

## Installieren

```powershell
.\install.ps1                      # baut, installiert nach %LOCALAPPDATA%\Programs\FanMonitor, Startmenü-Eintrag
.\install.ps1 -DesktopShortcut -Autostart -Start   # zusätzlich Desktop-Verknüpfung und Autostart mit Administratorrechten
.\install.ps1 -Uninstall           # entfernt das Programm, die Daten bleiben (-RemoveData löscht sie auch)
```

Die Verknüpfungen (Startmenü, Desktop) sind auf „Als Administrator ausführen“ gestellt; Windows fragt bei jedem Start per UAC nach.
Einen Autostart über den Run-Schlüssel gibt es bewusst nicht, denn er kann keine Administratorrechte anfordern. Stattdessen richtet `-Autostart` eine
**geplante Aufgabe** „FanMonitor“ ein (bei Anmeldung, höchste Rechte, kein Zeitlimit, auch im Akkubetrieb). Das Einrichten fragt einmal per UAC nach,
die Anmeldung danach nicht mehr. `.\install.ps1 -AutostartOnly` richtet nur den Autostart ein; `-Uninstall` entfernt die Aufgabe wieder.

## Daten

Alle Daten liegen getrennt vom Programm unter `%MWG_DATASPACE%\CS_003.02_FanMonitor` (Standard `D:\Dataspace`):
`ereignisse.log` (jedes Einschalten, Zurückstellen und jeder Fehler), `luefter-maximum.txt` (gelernte Höchstdrehzahlen),
`cooler-boost-minuten.txt`, `luefter-prozent.txt`, `fenster.txt`, `luefter-sicherung.txt`, `cooler-boost-an.marker`.

## Prüfmodi

* `FanMonitor.exe --test [Prozent]` – Hardwaretest (als Administrator, rund 12 Sekunden, Standard 70 %): lehnt zu niedrige Werte ab,
  stellt die Drehzahl ein, schaltet zurück und prüft, dass die Lüfterkennlinie wieder identisch ist. Bericht: `fan-test.txt`.
* `FanMonitor.exe --snapshot <Datei.png> [--demo [Prozent]]` – speichert das Fenster als Bild und beendet sich (kein Eingriff in die Lüfter). Mit `--demo` zeigt es feste Beispielwerte, so lässt sich das Aussehen ohne Administratorrechte prüfen.

## Aufbau

```
src/FanMonitor/
  Domain/          FanPlan (Regeln, Prozentumrechnung), FanSupport (Firmware-Schutz), BoostTimer (Zeitlimit),
                   FanDisplay (Anzeigetexte), Records (FanState)
  Infrastructure/  MsiAcpi (WMI-Zugriff), Storage (Datenordner), SingleInstance
  Services/        FanService (1-Sekunden-Takt, Eingriffe, Rückstellung, Absturzschutz)
  Presentation/    App, MainWindow
tests/FanMonitor.Tests/   xUnit-Tests der Logik (ohne Hardwarezugriff)
```

`MsiAcpi`, `FanPlan`, `FanSupport` und `BoostTimer` stammen aus dem SystemMonitor; Änderungen dort sollten hier nachgezogen werden.

```powershell
dotnet test tests/FanMonitor.Tests/FanMonitor.Tests.csproj
```
