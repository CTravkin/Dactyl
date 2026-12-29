# BioKey Reset

BioKey Reset verwaltet Fingerabdrücke des aktuellen Windows-Kontos und zeigt den Status von Windows Hello, Sensor und Treiber. Für ausgewählte VeriMark-IT-Geräte bietet die App zusätzlich direkte Wartungsbefehle. Die Windows-Desktop-App basiert auf C# und WPF (.NET 8, x64) und benötigt keine externen NuGet-Pakete.

## Features
- **Fluent Dual Design**: Moderne Windows-11-Seitenleiste kombiniert mit klaren Einstellungs-Zeilen
- **Sprache** – Unter **Einstellungen → Sprache** folgt **Automatisch** der Windows-Anzeigesprache. Zur Auswahl stehen Englisch, Russisch, Spanisch, Deutsch, Portugiesisch und vereinfachtes Chinesisch. Alle portugiesischen Sprachvarianten verwenden dieselbe Übersetzung. Für nicht unterstützte Sprachen gilt Englisch
- **Startseite** – Die App speichert die Auswahl in `%LocalAppData%\BioKeyReset\settings.json` und öffnet beim nächsten Start **Übersicht** (Standard), **Fingerabdrücke**, **Scanner** oder **Protokoll**. Ist die Startseite nicht verfügbar, öffnet sich die Übersicht. Die Auswahl bleibt gespeichert
- **Design** – **Hell**, **Dunkel** oder **System**. Sprache und Design lassen sich ohne Neustart ändern und werden in derselben Datei gespeichert. Vorhandene Protokolleinträge behalten ihre ursprüngliche Sprache
- **Übersicht** – Die Karte „Windows Hello“ zeigt das Konto der App, ihre Rechte, den Windows-Build, Biometrierichtlinien, den ESS-Status und die Zahl der Fingerabdrücke für dieses Konto und diesen Leser. Bei älteren Windows-Versionen ohne passende ESS-Schnittstelle erscheint „—“. Die Karte öffnet **Fingerabdrücke**
- **Leser** – Die Gerätekarte zeigt Name, Sensormodell laut WinBio, Treiberversion und -datum, Geräte-ID und den eindeutigen Teil der Geräteinstanz-ID. Die vollständige ID ist im Tooltip verfügbar und bleibt für die Zuordnung maßgeblich. Der Status neben dem Sensor stammt aus dem Windows-Geräte-Manager und bestätigt keine erfolgreiche Anmeldung. Nach Bestätigung startet die App ab Windows 10 Version 2004 nur die ausgewählte Geräteinstanz über PnPUtil neu und fragt die Windows-Hello-Einträge erneut ab. Die Karte öffnet **Scanner**. Ohne Gerät entfällt die Karte
- **Meldungen** – Ergebnisse erscheinen bei der jeweiligen Aktion. Allgemeine Hinweise und Ergebnisse außerhalb des sichtbaren Bereichs erscheinen kurz unten rechts im Fenster
- **Treiberupdates** – „Nach Updates suchen“ fragt Windows Update manuell ab und zeigt Angebote für die Hardware-IDs des Lesers mit Originaltitel und Treiberdatum an. Wenn nur ein Teil der Quellen antwortet und kein passender Treiber vorliegt, wiederholt die App die Suche einmal. Unvollständige Ergebnisse sind gekennzeichnet. Die Installation erfordert eine vollständige Prüfung des Angebots. Die Version steht im Titel, sofern Windows sie dort angibt. Vor der Installation zeigt die App das konkrete Angebot und gegebenenfalls die Lizenzbedingungen im selben Bestätigungsfenster. Fehlen erforderliche Bedingungen, ist die Installation dieses Pakets gesperrt. Die App startet den PC nicht neu
- **Fingerabdrücke** – Die Liste zeigt die Einträge des aktuellen Kontos nach WinBio-Code. In der Handansicht bleiben Abdrücke ohne Fingerzuordnung als Karten sichtbar. Die App merkt sich die Ansicht. Bei leerer Liste zeigt die App beide Hände und einen Hinweis in der Statuszeile. Nach der ersten Registrierung erscheinen die Ansichtsauswahl und die zuletzt gewählte Ansicht wieder. Sobald mindestens ein Fingerabdruck vorliegt, erkennt Windows auf der aktiven Seite Berührungen automatisch und der passende Abdruck leuchtet kurz grün. Beim Wechsel der Seite, bei Fokusverlust und vor anderen Aktionen wird die Erkennung unterbrochen
- **Fingerabdruck hinzufügen** – Einen freien Finger auswählen oder die Zuordnung offenlassen. Der Assistent nutzt die vom Sensor gemeldete Anzahl der benötigten Aufnahmen und schlägt je nach Gerät passende Fingerbereiche vor. Die Fortschrittsanzeige in der Schaltfläche verwendet den von WinBio gemeldeten Wert oder schätzt ihn anhand der akzeptierten Berührungen. WinBio entscheidet, wann die Erfassung abgeschlossen ist. Erst „Speichern“ schließt die Registrierung über WinBio ab. Der Code bezeichnet einen wiederverwendbaren Platz. Vor dem Löschen prüft die App Gerät, Konto und Platz erneut. Die ausklappbare Leiste „Windows-Dienst“ zeigt Windows-Version, Build, Berechtigungen, Biometrie, ESS und Starttyp
- **Fingerabdruck ersetzen** – Bei Auswahl eines bereits registrierten Fingers wird der bisherige Abdruck erst nach einer gesonderten Bestätigung gelöscht. Der Vorgang lässt sich nicht rückgängig machen. Bei einem Fensterwechsel während der Erfassung bleibt der Assistent geöffnet. „Erneut versuchen“ startet nur die Erfassung für denselben Finger. Ein abgebrochener Ersatz stellt den alten Abdruck nicht wieder her
- **Scanner → Gerätespeicher** – „Aktualisieren“ lädt die verfügbaren Geräte-, Treiber- und Sensordaten. Bei bekanntem Zählerformat fragt „Auslesen“ nach Bestätigung zusätzlich den Speicherzähler ab. Auf dem VeriMark IT (`047D:8054`) mit Treiber `6.0.20.1123` änderte sich der erste 32-Bit-Wert beim Hinzufügen und Entfernen eines Fingerabdrucks von 4 auf 5 und zurück auf 4. Die App zeigt Werte von 1 bis 10 nur bei einer acht Byte langen Antwort mit einem zweiten Wert von null an. Die Zuordnung über mehrere Konten oder Computer ist nicht geprüft. Bei null, abweichenden Antworten und anderen Treiberversionen bleibt die Anzahl unbekannt. Der Zähler bestätigt keine Löschung
- **Scanner → Kontrollleuchte** – „Auslesen“ ermittelt die WBDI-Version und bei unterstützten Geräten den Zustand der Leuchte. Der Schalter ändert den Modus direkt und zeigt den vom Treiber zurückgelesenen Zustand an. Die biometrische Anmeldung wird dafür kurz unterbrochen. Auf dem VeriMark IT leuchtet die Anzeige bei Berührung des aktiven Sensors. Das Verhalten nach dem Abziehen ist nicht geprüft
- **Scanner → Sensortest** – „Testen“ wartet auf eine Berührung des ausgewählten Sensors, ohne den Finger zu identifizieren. Ein Seiten- oder Fensterwechsel beendet den Test. Die Treiberkarte zeigt auch INF-Datei und WinBio-ID. Ein Klick auf die Kopfzeile der Sensorleiste zeigt die von WinBio gemeldeten Eigenschaften und die Firmwareversion. Die Schaltfläche zum Neustart arbeitet unabhängig davon
- **Scanner** – Die Datenbanklöschung betrifft auch andere Konten und Computer. Das Zurücksetzen der Besitzerdaten erfordert die Eingabe von `RESET` im Bestätigungsdialog (Groß- und Kleinschreibung beliebig) und kann ein begrenztes Hardware-Kontingent verbrauchen. Bis zur erneuten Kopplung kann die Anmeldung per Fingerabdruck für alle Benutzer ausfallen. Beide Herstellerbefehle bleiben nach ausdrücklicher Bestätigung verfügbar. Ihr Erfolg ist nicht nachgewiesen, auch wenn die Übertragung gelingt
- **Protokoll** – System, biometrische Richtlinien, Treiber und Sensor beim Start, danach Änderungen, Aktionen, Laufzeiten und Fehler. Die Erkennung wird pro Sitzung zusammengefasst. Das Protokoll bleibt im Arbeitsspeicher und lässt sich kopieren oder leeren. Es enthält keine Fingerabdruckbilder, Kontonamen, SIDs oder Geräteinstanzpfade

## Geräte und Schnittstellen

Bei einem Leser erfolgt die Auswahl automatisch. Bei mehreren Lesern erscheint über den Einstellungen eine Auswahlliste. Beim Wechsel verwirft die App die bisherige Liste, den Speicherzähler und die Treiberangebote. Laufende Aktionen werden nicht auf ein anderes Gerät übertragen.

Unter **Einstellungen → Kompatibilität** zeigt die App für jede Funktion, ob ihre Voraussetzungen erfüllt sind. Die Anzeige ist keine Funktionsprüfung. Die Szenarien mit mehreren Lesern, ohne Gerät und mit deaktivierter Biometrie wurden mit Testdaten geprüft. Nicht verfügbare Aktionen und Abschnitte werden ausgeblendet. Ohne Leser bleiben Übersicht, Protokoll und Einstellungen zugänglich. Bei deaktivierter Windows-Biometrie entfallen die Fingerabdruckfunktionen. Bei einer leeren Liste bleibt die Registrierung möglich.

| Gerät | USB-ID | Prüfstatus |
| --- | --- | --- |
| Kensington VeriMark IT | `047D:8054` | Mit Treiber `6.0.20.1123` wurden die Registrierung, die Windows-Anmeldung, der Geräteneustart, die Kontrollleuchte und die Änderung des Speicherzählers geprüft |
| Synaptics OEM | `06CB:00D6` | Im selben Treiberpaket aufgeführt. Löschen und Zurücksetzen freigegeben, kein bestätigtes Zählerformat. Am Gerät nicht geprüft |
| VeriMark DT | `047D:00F2`, `06CB:00DE` | Modellzuordnung im Code, keine Synaptics-Befehle. Am Gerät nicht geprüft |
| VeriMark | `06CB:0088` | Modellzuordnung im Code, keine Synaptics-Befehle. Am Gerät nicht geprüft |

Auch andere Leser kommen infrage, wenn Windows die erforderlichen Schnittstellen bereitstellt. Eine bekannte Modellbezeichnung garantiert keine bestimmte Funktion. Weder das Löschen der gesamten Datenbank noch das Zurücksetzen der Besitzerdaten wurde an einem Gerät verifiziert.

- **SetupAPI und Plug and Play** liefern angeschlossene Geräte, Instanz, Hardware-IDs, Treiberdaten und Gerätestatus. Für einen Neustart ruft die App `pnputil /restart-device` mit der konkreten Instanz auf
- **[Windows Biometric Framework](https://learn.microsoft.com/en-us/windows/win32/secbiomet/biometric-service-api-reference)** liefert Sensordaten, Registrierungsanforderungen und die Einträge des aktuellen Kontos. Für Erkennung, Sensortest, Registrierung und Löschung muss der Leser eindeutig einer Einheit im Systempool zugeordnet sein. Microsoft unterstützt WinBio bei ESS-Fingerabdrucksensoren nicht
- **Windows Update** wird nur auf Anforderung nach Treibern durchsucht. Die App gleicht Angebote mit den Hardware-IDs des ausgewählten Geräts ab
- **[WBDI](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/winbio_ioctl/)** liefert die Schnittstellenversion und unterstützt optional die Steuerung der Kontrollleuchte. Das Auslesen und Umschalten erfolgt für das ausgewählte Gerät mit Administratorrechten. Beim Öffnen einer Seite erfolgt kein direkter Zugriff
- Der **Synaptics-Treiber** erhält direkte Anfragen zum Speicherzähler, Löschen der Datenbank und Zurücksetzen der Besitzerdaten nur für die beiden freigegebenen USB-IDs und nach Bestätigung. Der Zähler ist vom Treiber abhängig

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
