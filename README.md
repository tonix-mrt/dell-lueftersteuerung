<p align="center"><img src="Assets/logo128.png" width="96" alt="Logo"></p>

# Dell Lüftersteuerung

Windows-App (C# / .NET 8, WinForms) zur Steuerung der Thermalprofile eines **Dell Pro 16 Plus (PB16250)** – ohne Dell-Software und ohne Kernel-Treiber.

## Funktionen

- **BIOS-Thermalprofile** (Optimiert, Kühl, Leise, Ultra-Performance) über die im BIOS integrierte Dell-WMI-Schnittstelle `root\dcim\sysman\biosattributes`
- **Leise+**: BIOS-Profil „Leise“ plus eine Kopie des Energieplans mit begrenzter CPU-Leistung und deaktiviertem Turbo – weniger Abwärme, leisere Lüfter
- **Manuelle Steuerung**: BIOS-Profil, Turbo und maximale CPU-Leistung (20–100 %)
- **Automatik** nach Netzteil/Akku sowie Temperatur/CPU-Last, mit Hysterese und Mindestabstand zwischen BIOS-Schreibzugriffen
- **Sensoren (experimentell)**: Dell Data Vault (DDV) per WMI und Roh-WMI (`WmiExecuteMethodW`) für Temperaturen, Lüfterdrehzahl und Akku-Temperatur; ACPI-Thermalzonen als Fallback
- **Infobereich (System-Tray)**: Symbol mit Status (Profil, Temperatur, Last), Profilwechsel, Automatik und Autostart per Rechtsklick; das Schließen-Kreuz lässt die App im Hintergrund weiterlaufen
- **Autostart mit Adminrechten**: Aufgabe `DellLuefter` in der Aufgabenplanung („Bei Anmeldung“, „Mit höchsten Privilegien“, ohne Laufzeitlimit, auch im Akkubetrieb, Neustart bei Fehler). Die EXE wird dafür nach `%ProgramFiles%\DellLuefter` kopiert und mit `--tray` gestartet.
- Sensor-Diagnose, Einstellungen und Log unter `%APPDATA%\DellLuefter`

## Hintergrundbetrieb

| Aktion | Wirkung |
|---|---|
| `DellLuefter.exe --tray` | Start direkt im Infobereich ohne Fenster |
| Zweiter Programmstart | holt das laufende Fenster nach vorn |
| Häkchen „Mit Windows starten“ | legt die Aufgabe an bzw. entfernt sie samt installierter Kopie |
| Update | App beenden, neue EXE starten, Autostart einmal aus- und wieder einschalten |

Der Run-Schlüssel der Registry wird bewusst nicht verwendet: Windows startet darüber keine Programme, die Administratorrechte anfordern. Der Autostart funktioniert nur, wenn das angemeldete Konto selbst Administrator ist; bei einem separaten Admin-Konto lehnt die App das Einrichten ab.

## Grenzen

- Eine direkte Drehzahlvorgabe ist nicht möglich; die Lüfter regelt das BIOS innerhalb des gewählten Profils.
- Temperatur und Drehzahl sind nur verfügbar, wenn das BIOS sie über DDV bereitstellt.
- Benötigt Administratorrechte. Auf verwalteten Geräten können Gruppenrichtlinien Energiepläne oder BIOS-Änderungen überschreiben.

## Bauen

Voraussetzung: .NET 8 SDK

```cmd
dotnet publish DellLuefter.csproj -c Release -o release
```

Ergebnis: `release\DellLuefter.exe` (eigenständige Einzeldatei, keine Laufzeit-Installation nötig). Alternativ `build.cmd` ausführen.

## Projektstruktur

| Datei | Inhalt |
|---|---|
| `MainForm.cs` | Oberfläche, Automatik, Anwenden der Profile |
| `DellBios.cs` | Lesen/Setzen des BIOS-Attributs `ThermalManagement` |
| `Sensors.cs` | DDV-Zugriff (CIM und Roh-WMI), ACPI-Fallback, Diagnose |
| `PowerPlan.cs` | Energieplan „Leise+“ über `powercfg` |
| `AppConfig.cs` | Einstellungen (JSON) |
| `Autostart.cs` | Aufgabenplanung, Installation nach `%ProgramFiles%` |
| `Program.cs` | Einzelinstanz, `--tray`, Fehlerprotokoll |
| `AppIcon.cs`, `Assets/` | Logo und Icons |

## Haftung

Nutzung auf eigene Verantwortung. Kein offizielles Dell-Produkt; „Dell“ ist eine Marke von Dell Inc.
