# BioKey Reset

Windows-Desktop-App (**C# / WPF, .NET 8, x64**, ohne externe NuGet-Abhängigkeiten) zur Diagnose, Verwaltung und zum Flash-Reset des **Kensington VeriMark IT Fingerprint Key** (`USB\VID_047D&PID_8054`, Treiberpaket `kensington-123`).

## Features
- **Fluent Dual Design**: Moderne Windows-11-Seitenleiste kombiniert mit klaren Einstellungs-Zeilen
- **Sprache** – Unter **Einstellungen → Sprache** folgt **Automatisch** der Windows-Anzeigesprache. Zur Auswahl stehen Englisch, Russisch, Spanisch, Deutsch, Portugiesisch und vereinfachtes Chinesisch. Alle portugiesischen Sprachvarianten verwenden dieselbe Übersetzung. Für nicht unterstützte Sprachen gilt Englisch
- **Design** – **Hell**, **Dunkel** oder **System**. Sprache und Design lassen sich ohne Neustart ändern und werden in `%LocalAppData%\BioKeyReset\settings.json` gespeichert. Vorhandene Protokolleinträge behalten ihre ursprüngliche Sprache
- **Übersicht** – Gerätename, Treiberversion, Geräte-ID und Geräteinstanz-ID. Das angezeigte Windows-Konto ist das Konto, unter dem die App läuft
- **Windows Hello** – Registrierungen dieses Kontos anzeigen, Finger testen und einzelne Einträge löschen. Gerät, Konto und Finger-Slot müssen übereinstimmen
- **Stick-Speicher** – Manuelle Abfrage der Rohdaten für alle Konten. Für die Treiber `6.0.20.1123` und `6.0.25.1123` ist das Zählerformat nicht bestätigt. Aus den Daten lässt sich weder die Belegung noch die Zugehörigkeit zu einem Konto sicher ableiten
- **Wartung** – Soft-Reset mit Prüfung des WBDI-Status. Die Datenbanklöschung betrifft auch andere Konten und Computer. Der Ownership-Reset kann ein begrenztes Hardware-Kontingent verbrauchen. Beide Herstellerbefehle bleiben nach ausdrücklicher Bestätigung verfügbar. Ihr Erfolg ist nicht nachgewiesen, auch wenn die Übertragung gelingt
- **Diagnose** – Protokoll und `--probe` ohne Gerätepfad oder Seriennummer

## Download & Starten
- Windows x64 mit [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) erforderlich
- [Releases dieses Forks](https://github.com/CTravkin/BioKey_Reset/releases) – ZIP entpacken und `BioKeyReset.exe` starten (UAC). [Originalprojekt](https://github.com/tonix-mrt/BioKeyReset)
- Beim Start und bei der Statusaktualisierung fragt die App Windows Hello über WinBio ab. Windows startet `WbioSrvc` bei Bedarf. In der Übersicht lässt sich ein gestoppter Dienst starten oder ein laufender Dienst nach Bestätigung neu starten. Ein Neustart unterbricht die biometrische Anmeldung kurzzeitig für alle Benutzer. Der Starttyp bleibt unverändert. Auch ein bestätigter Direktzugriff auf den Sensor kann den Dienst vorübergehend anhalten

## Offizieller Treiber-Download (Hersteller)
- [Kensington VeriMark Setup & Treiber-Download](https://www.kensington.com/software/verimark-setup/) — offizielles Portal von Kensington für die **VeriMark IT Fingerprint Key**-Treiber (`USB\VID_047D&PID_8054`, Paket `kensington-123` / `v6.0.25.1123`).
- In der Regel wird der Treiber auch automatisch über Windows Update (bzw. *Optionale Updates → Synaptics Incorporated – Biometric*) installiert.

## Build, Versionsverwaltung & Sicherheit
- Die Projektdatei enthält die Version `X.Y.Z` und die fortlaufende Buildnummer. Neue Funktionen erhöhen `Y` und setzen `Z` auf null. Fehlerkorrekturen erhöhen `Z`. Der erste Fork-Build ist `1.2.1 (11)` nach zehn Commits im Originalprojekt. Tags dieses Forks haben drei Teile und kein Präfix (`1.2.1`)
- Lokal mit .NET 8 SDK bauen und ohne Gerätezugriff testen

```powershell
dotnet build BioKeyReset.csproj -c Release -p:Platform=x64
dotnet bin/x64/Release/net8.0-windows/BioKeyReset.dll --self-test
```

- Unter **Actions → Build & Release** auf `main` erhöht ein manueller Release Version und Buildnummer. Die Option `none (nur bauen)` ändert keine Version. Ein passender Versions-Tag veröffentlicht die bereits eingetragene Version
- Die ZIP-Datei enthält die unsignierte Anwendung und die MIT-Lizenz. Die Prüfsumme steht in `SHA256SUMS.txt`

## Lizenz
Dieses Projekt steht unter der [MIT-Lizenz](LICENSE).

## Marken- & Haftungshinweis
**BioKey Reset** ist ein unabhängiges Open-Source-Projekt und steht in **keiner Verbindung** zu Kensington, ACCO Brands oder Synaptics und wird von diesen weder unterstützt noch gesponsert. Alle genannten Markennamen (z. B. *Kensington*, *VeriMark*, *Synaptics*) gehören ihren jeweiligen Rechteinhabern und werden ausschließlich zur Beschreibung der Hardware-Kompatibilität (`USB\VID_047D&PID_8054`) genannt.
