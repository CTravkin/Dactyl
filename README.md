# BioKey Reset

Windows-Desktop-App (**C# / WPF, .NET 8, x64**, ohne externe NuGet-Abhängigkeiten) zur Diagnose, Verwaltung und zum Flash-Reset des **Kensington VeriMark IT Fingerprint Key** (`USB\VID_047D&PID_8054`).

## Features
- **Fluent Dual Design**: Moderne Windows-11-Seitenleiste kombiniert mit klaren Einstellungs-Zeilen
- **Sprache** – Unter **Einstellungen → Sprache** folgt **Automatisch** der Windows-Anzeigesprache. Zur Auswahl stehen Englisch, Russisch, Spanisch, Deutsch, Portugiesisch und vereinfachtes Chinesisch. Alle portugiesischen Sprachvarianten verwenden dieselbe Übersetzung. Für nicht unterstützte Sprachen gilt Englisch
- **Design** – **Hell**, **Dunkel** oder **System**. Sprache und Design lassen sich ohne Neustart ändern und werden in `%LocalAppData%\BioKeyReset\settings.json` gespeichert. Vorhandene Protokolleinträge behalten ihre ursprüngliche Sprache
- **Startseite** – Die App speichert die Auswahl in derselben Datei und öffnet beim nächsten Start **Übersicht** (Standard), **Fingerabdrücke**, **Scanner** oder **Protokoll**
- **Übersicht** – Die Karte „Windows Hello“ zeigt das Konto der App, ihre Rechte, den Windows-Build, Biometrierichtlinien, den ESS-Status und die Zahl der Fingerabdrücke für dieses Konto und diesen Leser. Bei älteren Windows-Versionen ohne passende ESS-Schnittstelle erscheint „—“. Die Karte öffnet **Fingerabdrücke**
- **Leser** – Die Gerätekarte zeigt Name, Sensormodell laut WinBio, Treiberversion und -datum, Geräte-ID und den eindeutigen Teil der Geräteinstanz-ID. Die vollständige ID ist im Tooltip verfügbar und bleibt für die Zuordnung maßgeblich. Der Status neben dem Sensor stammt aus dem Windows-Geräte-Manager und bestätigt keine erfolgreiche Anmeldung. Nach Bestätigung startet die App ab Windows 10 Version 2004 nur die ausgewählte Geräteinstanz über PnPUtil neu und fragt die Windows-Hello-Einträge erneut ab. Die Karte öffnet **Scanner**. Ohne Gerät entfällt die Karte
- **Meldungen** – Ergebnisse erscheinen bei der jeweiligen Aktion. Allgemeine Hinweise und Ergebnisse außerhalb des sichtbaren Bereichs erscheinen kurz unten rechts im Fenster
- **Treiberupdates** – „Nach Updates suchen“ fragt Windows Update manuell ab und zeigt Angebote für die Hardware-IDs des Lesers mit Originaltitel und Treiberdatum an. Wenn nur ein Teil der Quellen antwortet und kein passender Treiber vorliegt, wiederholt die App die Suche einmal. Unvollständige Ergebnisse sind gekennzeichnet. Die Installation erfordert eine vollständige Prüfung des Angebots. Die Version steht im Titel, sofern Windows sie dort angibt. Vor der Installation zeigt die App das konkrete Angebot und gegebenenfalls die Lizenzbedingungen im selben Bestätigungsfenster. Fehlen erforderliche Bedingungen, ist die Installation dieses Pakets gesperrt. Die App startet den PC nicht neu
- **Fingerabdrücke** – Die Liste zeigt die Einträge des aktuellen Kontos nach WinBio-Code. In der Handansicht bleiben Abdrücke ohne Fingerzuordnung als Karten sichtbar. Die App merkt sich die Ansicht. Bei leerer Liste zeigt die App beide Hände und einen Hinweis in der Statuszeile. Nach der ersten Registrierung erscheinen die Ansichtsauswahl und die zuletzt gewählte Ansicht wieder. Sobald mindestens ein Fingerabdruck vorliegt, erkennt Windows auf der aktiven Seite Berührungen automatisch und der passende Abdruck leuchtet kurz grün. Beim Wechsel der Seite, bei Fokusverlust und vor anderen Aktionen wird die Erkennung unterbrochen
- **Fingerabdruck hinzufügen** – Einen freien Finger auswählen oder die Zuordnung offenlassen. Der Assistent nutzt die vom Sensor gemeldete Anzahl der benötigten Aufnahmen und schlägt je nach Gerät passende Fingerbereiche vor. Die Fortschrittsanzeige in der Schaltfläche verwendet den von WinBio gemeldeten Wert oder schätzt ihn anhand der akzeptierten Berührungen. WinBio entscheidet, wann die Erfassung abgeschlossen ist. Erst „Speichern“ schließt die Registrierung über WinBio ab. Der Code bezeichnet einen wiederverwendbaren Platz. Vor dem Löschen prüft die App Gerät, Konto und Platz erneut. Die ausklappbare Leiste „Windows-Dienst“ zeigt Windows-Version, Build, Berechtigungen, Biometrie, ESS und Starttyp
- **Fingerabdruck ersetzen** – Bei Auswahl eines bereits registrierten Fingers wird der bisherige Abdruck erst nach einer gesonderten Bestätigung gelöscht. Der Vorgang lässt sich nicht rückgängig machen. Bei einem Fensterwechsel während der Erfassung bleibt der Assistent geöffnet. „Erneut versuchen“ startet nur die Erfassung für denselben Finger. Ein abgebrochener Ersatz stellt den alten Abdruck nicht wieder her
- **Scanner → Gerätespeicher** – „Auslesen“ aktualisiert Geräte-, Treiber- und Sensordaten. Bei unterstützten Geräten fragt die App nach Bestätigung zusätzlich die Anzahl der gespeicherten Fingerabdrücke ab. Auf dem VeriMark IT (`047D:8054`) mit Treiber `6.0.20.1123` änderte sich der erste 32-Bit-Wert beim Hinzufügen und Entfernen eines Fingerabdrucks von 4 auf 5 und zurück auf 4. Die App zeigt Werte von 1 bis 10 nur bei einer acht Byte langen Antwort mit einem zweiten Wert von null an. Die Zuordnung über mehrere Konten oder Computer ist nicht geprüft. Bei null, abweichenden Antworten und anderen Treiberversionen bleibt die Anzahl unbekannt. Der Zähler bestätigt keine Löschung
- **Scanner → Sensortest** – „Testen“ wartet auf eine Berührung des ausgewählten Sensors, ohne den Finger zu identifizieren. Ein Seiten- oder Fensterwechsel beendet den Test. Die Treiberkarte zeigt auch INF-Datei und WinBio-ID. Ein Klick auf die Kopfzeile der Sensorleiste zeigt die von WinBio gemeldeten Eigenschaften und die Firmwareversion. Die Schaltfläche zum Neustart arbeitet unabhängig davon
- **Scanner** – Die Datenbanklöschung betrifft auch andere Konten und Computer. Das Zurücksetzen der Besitzerdaten erfordert die Eingabe von `RESET` im Bestätigungsdialog (Groß- und Kleinschreibung beliebig) und kann ein begrenztes Hardware-Kontingent verbrauchen. Bis zur erneuten Kopplung kann die Anmeldung per Fingerabdruck für alle Benutzer ausfallen. Beide Herstellerbefehle bleiben nach ausdrücklicher Bestätigung verfügbar. Ihr Erfolg ist nicht nachgewiesen, auch wenn die Übertragung gelingt
- **Protokoll** – System, biometrische Richtlinien, Treiber und Sensor beim Start, danach Änderungen, Aktionen, Laufzeiten und Fehler. Die Erkennung wird pro Sitzung zusammengefasst. Das Protokoll bleibt im Arbeitsspeicher und lässt sich kopieren oder leeren. Es enthält keine Fingerabdruckbilder, Kontonamen, SIDs oder Geräteinstanzpfade

## Download & Starten
- Windows x64 mit [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) erforderlich
- [Releases dieses Forks](https://github.com/CTravkin/BioKey_Reset/releases) – ZIP entpacken und `BioKeyReset.exe` starten (UAC). [Originalprojekt](https://github.com/tonix-mrt/BioKeyReset)
- Beim Start und bei der Statusaktualisierung fragt die App Windows Hello über WinBio ab. Windows startet `WbioSrvc` bei Bedarf. In der Übersicht lässt sich ein gestoppter Dienst starten oder ein laufender Dienst nach Bestätigung neu starten. Ein Neustart unterbricht die biometrische Anmeldung kurzzeitig für alle Benutzer. Der Starttyp bleibt unverändert. Auch ein bestätigter Direktzugriff auf den Sensor kann den Dienst vorübergehend anhalten

## Offizieller Treiber-Download (Hersteller)
- [Kensington VeriMark Setup & Treiber-Download](https://www.kensington.com/software/verimark-setup/) — offizielles Portal von Kensington für die **VeriMark IT Fingerprint Key**-Treiber (`USB\VID_047D&PID_8054`).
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
