# Windows Time Stamping Service

[English](README.md) | [**Deutsch**](readme-de.md)

<p align="center"><img src="./src/Yeti.TimeStamping.Server/wwwroot/images/yeti-logo.png" alt="yeti-time-stamping Logo" width="180"></p>
<p align="center"><strong>Anonyme RFC-3161-Zeitstempel Windows Service</strong></p>
<p align="center"><a href="developer.md#update"><img src="https://img.shields.io/badge/version%20format-1.yyyyMMddNN-0A66C2" alt="Komponenten-Versionsformat 1.yyyyMMddNN"></a> <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows"> <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"> <img src="https://img.shields.io/badge/PowerShell-5.1%20%2F%207-5391FE?logo=powershell&logoColor=white" alt="Windows PowerShell 5.1 oder PowerShell 7"></p>
<p align="center">C# · ASP.NET Core · .NET 10 · PowerShell · Windows Services</p>

---

<p align="center"><a href="https://buymeacoffee.com/andreaslmuz"><img src="https://img.shields.io/badge/%E2%98%95-Buy_me_a_coffee-FFDD00?style=for-the-badge&logoColor=000000" alt="Buy me a coffee"></a></p>

<br>

## In diesem Artikel

<p align="center"><a href="#3-schnellstart">Schnellstart</a> &bull; <a href="#4-so-funktioniert-es">Architektur</a> &bull; <a href="#5-voraussetzungen">Voraussetzungen</a> &bull; <a href="#6-installation">Installation</a> &bull; <a href="#7-konfiguration">Konfiguration</a> &bull; <a href="#9-verlässliche-uhrzeit">Zeitquellen</a> &bull; <a href="developer.md#update">Aktualisierung</a> &bull; <a href="#11-fehlerbehebung">Fehlerbehebung</a> &bull; <a href="#14-weitere-dokumentation">Dokumentation</a></p>

<details>
<summary><b>Alle Abschnitte</b></summary>

1. [Warum diese Lösung](#1-warum-diese-lösung)
2. [Was diese Lösung bietet](#2-was-diese-lösung-bietet)
3. [Schnellstart](#3-schnellstart)
4. [So funktioniert es](#4-so-funktioniert-es)
5. [Voraussetzungen](#5-voraussetzungen)
6. [Installation](#6-installation)
7. [Konfiguration](#7-konfiguration)
8. [Zertifikate und Schlüsselzugriff](#8-zertifikate-und-schlüsselzugriff)
9. [Verlässliche Uhrzeit](#9-verlässliche-uhrzeit)
10. [Client-Nutzung und Protokoll](#10-client-nutzung-und-protokoll)
11. [Fehlerbehebung](#11-fehlerbehebung)
12. [Sicherheit und Einschränkungen](#12-sicherheit-und-einschränkungen)
13. [Mitwirken und Support](#13-mitwirken-und-support)
14. [Weitere Dokumentation](#14-weitere-dokumentation)
15. [Lizenz](#15-lizenz)

</details>

## Überblick

yeti-time-stamping ist ein **anonymer RFC-3161-Zeitstempeldienst** für Windows-On-Prem-Umgebungen.
Beim **Time-Stamping** erhält der Hashwert einer Datei oder digitalen Signatur eine digital signierte Zeitbestätigung: Sie belegt, dass die zugehörigen Daten spätestens zum angegebenen Zeitpunkt vorlagen.
Solche Zeitstempel werden beispielsweise für signierte Software, PowerShell-Skripte und digitale Dokumente genutzt, um deren zeitliche Existenz nachzuweisen und die langfristige Prüfung von Signaturen zu unterstützen.

## 1. Warum diese Lösung

Microsoft liefert mit Windows keinen fertig nutzbaren **RFC-3161-Zeitstempeldienst (TSA)** aus.
Signierwerkzeuge wie SignTool können Zeitstempel bei einer TSA anfordern, stellen aber selbst keinen TSA-Server bereit.
**yeti-time-stamping schliesst diese Lücke** und ermöglicht, einen Zeitstempeldienst auf einer Windows-Infrastruktur zu betreiben.

### Warum signierte Skripte einen Zeitstempel brauchen

Gerade bei der **Skriptsignierung** entsteht ein typisches Problem: Ohne vertrauenswürdigen Zeitstempel kann eine Signatur nach Ablauf des **Code-Signing-Zertifikats** nicht mehr als gültig gelten.
Verlangt die PowerShell-Ausführungsrichtlinie eine gültige Signatur, etwa bei `AllSigned`, kann das Skript deshalb blockiert werden, obwohl sein Inhalt unverändert ist.

Hier setzt **Time-Stamping** an:

1. Das Skript wird mit einem zu diesem Zeitpunkt gültigen Code-Signing-Zertifikat signiert.
2. Noch während dessen Gültigkeit fordert das Signierwerkzeug einen Zeitstempel für den Hashwert der Signatur an.
   Die Zeitstempelstelle (TSA) bestätigt mit ihrer eigenen digitalen Signatur, dass diese Signatur spätestens zum angegebenen Zeitpunkt existierte, und das Werkzeug fügt den Zeitstempel der Skriptsignatur hinzu.
3. Bei einer späteren Prüfung kann Windows anhand dieses vertrauenswürdigen Zeitstempels feststellen, dass das Code-Signing-Zertifikat zum bestätigten Zeitpunkt gültig war.
   Sein heutiges Ablaufdatum allein macht die damalige Signatur dadurch nicht ungültig.

So kann ein unverändertes Skript **auch nach Ablauf des Code-Signing-Zertifikats weiterhin als gültig signiert erkannt und ausgeführt werden**, sofern die geltenden Richtlinien dies erlauben.
Es muss nicht allein wegen dieses Ablaufs neu signiert werden.
Beispiel: Ein im Dezember 2026 signiertes und vertrauenswürdig zeitgestempeltes Skript kann auch 2027 nutzbar bleiben, obwohl das Code-Signing-Zertifikat Ende 2026 abläuft.

Der Zeitstempel muss innerhalb der Zertifikatsgültigkeit ausgestellt werden; ein bereits abgelaufenes Zertifikat wird damit nicht nachträglich nutzbar.
Voraussetzungen sind ein unverändertes Skript, ein gültiger Zeitstempel und Vertrauen in die Signierer- und TSA-Zertifikatsketten.
Zertifikatssperren, Lifetime-Signing-Vorgaben und lokale Ausführungsrichtlinien gelten weiterhin: Ein Zeitstempel verlängert das Zertifikat nicht und ist keine pauschale Ausführungserlaubnis.
Weitere Erklärungen bietet Microsoft unter [Ablauf von Skriptsignaturen verhindern](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_signing#prevent-the-signature-from-expiring).

> [!IMPORTANT]
> Diese Implementierung ist kein qualifizierter Vertrauensdienst und erlangt nicht automatisch öffentliches Vertrauen oder regulatorische Konformität.

## 2. Was diese Lösung bietet

| Funktion | Beschreibung |
|---|---|
| Unterstützung für Standard-Zeitstempelclients | RFC-3161-kompatible Clients wie SignTool und OpenSSL können Zeitstempel für digitale Signaturen und Dokument-Hashes anfordern. |
| Uhrzeitprüfung | Uhrzeitprüfung gegen definierte NTP/NTS-Quellen. |

## 3. Schnellstart

Für einen neuen Host sind zuerst [Voraussetzungen](#5-voraussetzungen) und [Installation](#6-installation) zu erledigen.
Mit konfiguriertem HTTPS-Endpunkt, OpenSSL und curl lässt sich ein Zeitstempel anfordern und prüfen:

```powershell
openssl ts -query -data document.pdf -sha256 -cert -out request.tsq
curl.exe --fail-with-body -H "Content-Type: application/timestamp-query" --data-binary "@request.tsq" https://tsa.example.test/tsa -o response.tsr
openssl ts -reply -in response.tsr -text
openssl ts -verify -queryfile request.tsq -in response.tsr -CAfile root-ca.pem -untrusted tsa-chain.pem
```

Der Beispielhost ist zu ersetzen; die Dateien für den Vertrauensanker und die TSA-Kette müssen bereitgestellt werden.
Erwartet werden eine gewährte Zeitstempelantwort und eine erfolgreiche OpenSSL-Verifikation.
HTTP 200 allein beweist **keine** Ausstellung: Auch eine RFC-3161-Ablehnung verwendet HTTP 200.
OpenSSL ist ein Client-/Prüfwerkzeug und keine Voraussetzung für die Serverinstallation.

**Alternativ mit dem Windows SignTool** (Bestandteil des Windows SDK): Eine Datei lässt sich in einem Schritt signieren und mit Zeitstempel versehen oder ein bereits Authenticode-signiertes Skript nachträglich zeitstempeln:

```powershell
# Signieren und zeitstempeln in einem Schritt
signtool sign /fd SHA256 /sha1 <Thumbprint-des-Code-Signing-Zertifikats> /tr https://tsa.example.test/tsa /td SHA256 script.ps1

# Bereits signierte Datei nachträglich zeitstempeln
signtool timestamp /tr https://tsa.example.test/tsa /td SHA256 script.signed.ps1

# Signatur und Zeitstempel prüfen
signtool verify /pa /v script.signed.ps1
```

`/tr` verwendet RFC 3161; `/td SHA256` legt den Hashalgorithmus der Zeitstempelanfrage fest und ist zusammen mit `/tr` erforderlich.
Der Client muss der TSA-Kette vertrauen, damit `signtool verify` erfolgreich ist.
Weitere Hinweise stehen unter [Client-Nutzung und Protokoll](#10-client-nutzung-und-protokoll).

## 4. So funktioniert es

```mermaid
flowchart LR
    C["Anonymer Client"] -->|"HTTPS POST /tsa"| S["Yeti.TimeStamping.Server<br/>Erstellt und prüft die Signatur"]
    T["Vertrauenswürdige NTP-/NTS-Quellen"] -->|"Parallele Messungen"| M["Yeti.TimeStamping.ClockMonitor"]
    M -->|"Atomar schreiben"| A["Lokale clock-attestation.json"]
    A -->|"Lesen und prüfen"| S
    S -->|"Lokal geprüfte RFC-3161-Antwort"| C
```

| Komponente | Aufgabe und Grenze |
|---|---|
| `Yeti.TimeStamping.Server` | Prüft Anfragen, Attestation und TSA-Zertifikat; erstellt und verifiziert CMS-Signaturen im Serverdienst |
| `Yeti.TimeStamping.ClockMonitor` | Misst die UTC-Uhr desselben Hosts; attestiert nur akzeptable Messungen/Quorums |

Beide installierten Dienste laufen als `NT AUTHORITY\LocalService`, mit automatischem Start und Wiederanlauf bei Fehlern.
Dienstspezifische SIDs trennen die Rechte: Nur der Monitor schreibt Attestationen, nur die Server-SID erhält privaten Schlüsselzugriff.
Der Server hängt vom Monitor ab.
Die [Repository-Struktur](code-map.md#repository-layout) beschreibt Dateizuständigkeiten und Laufzeitabläufe.

## 5. Voraussetzungen

- [ ] Windows auf x64 oder ARM64.
- [ ] Ein [TSA-Zertifikat](#8-zertifikate-und-schlüsselzugriff) für die Zeitstempelsignatur.
- [ ] Ein TLS-Zertifikat für HTTPS.
- [ ] Eine eigene, eindeutige Policy-OID, vorzugsweise als Unter-OID einer der Organisation von der IANA zugeteilten **Private Enterprise Number (PEN)**, z. B. `1.3.6.1.4.1.<PEN>.<Policy>`.
- [ ] Eingerichtete **Windows-Zeitsynchronisierung**, unabhängig von `Yeti.TimeStamping.ClockMonitor`.

Self-contained Pakete benötigen auf dem Ziel **kein SDK, keinen Compiler, NuGet-Zugriff, OpenSSL oder separat installierte .NET-Runtimes**.
Die Installation selbst lädt nichts herunter; Zeitmessungen und Zertifikats-/Netzwerkabhängigkeiten benötigen weiterhin passende Verbindungen.
Quellcode-Build und Entwicklungswerkzeuge stehen unter [Entwicklungsvoraussetzungen](developer.md#prerequisites).

## 6. Installation

<a id="beide-windows-dienste-automatisch-installieren-oder-aktualisieren"></a>

1. Das zur Architektur passende Paket unter [Releases](https://github.com/Kili69/yeti-time-stamping/releases) herunterladen:
   `yeti-time-stamping-win-x64.zip` oder `yeti-time-stamping-win-arm64.zip`.
   Jeder erfolgreiche `main`-Build veröffentlicht beide Installations-ZIPs und
   SHA-256-Prüfsummen als versioniertes GitHub-Release.
2. Das gesamte ZIP entpacken, beispielsweise nach `C:\Packages\yeti-time-stamping`.
   Es enthält `Install-YetiTsa.ps1`, englische/deutsche READMEs und Zertifikatsanleitungen, `LICENSE`, `Server` und `ClockMonitor` mit Laufzeiten, Webdateien und JSON-Vorlagen.
   Zertifikate und private Schlüssel sind nie enthalten.
3. Die Zertifikate bereitstellen und die Zeitquellen prüfen. Eine **administrative PowerShell** öffnen und die Hilfe lesen:

   ```powershell
   Set-Location C:\Packages\yeti-time-stamping
   Get-Help .\Install-YetiTsa.ps1 -Full
   ```

4. Eine Neuinstallation ohne Änderungen prüfen. Die Beispiel-OID ist durch eine eigene zu ersetzen:

   ```powershell
   .\Install-YetiTsa.ps1 -WhatIf -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1'
   ```

5. Mit denselben geprüften Einstellungen installieren:

   ```powershell
   .\Install-YetiTsa.ps1 -NonInteractive `
       -PolicyOid '1.3.6.1.4.1.55555.1' `
       -InstallDirectory 'C:\Program Files\yeti-time-stamping' -Port 443
   ```

   Ohne `-NonInteractive` werden Zertifikate bestätigt sowie Verzeichnisse, Port und Quellen abgefragt.
   Fehlt `-PolicyOid`, fragt der Installer zusätzlich die eigene Policy-OID als Pflichteingabe ohne Vorgabewert ab.
   Neuinstallationen prüfen NTP/NTS-Protokollantworten ohne RTT-, Versatz- oder Unsicherheitsgrenzen.
   Nicht erreichbare/ungültige Quellen und Messungen ausserhalb der Laufzeitgrenzen erzeugen Warnungen statt Rollback.
   Beide Dienste starten; der Installer prüft Listener und TSA-Zertifikatszugriff im Dienstkontext.
   Die Zeitstempelausstellung bleibt gesperrt, bis der Monitor eine zulässige Messung mit passendem Quorum erhält.
   Passe die Quellen in `Config\ClockMonitor\appsettings.json` im Datenverzeichnis an RTT- und weitere Messgrenzen an und starte den Monitor neu.
6. Einen echten Zeitstempel extern mit den [Schnellstartbefehlen](#3-schnellstart) verifizieren.
   Das Windows-Ereignisprotokoll **Anwendung** ist für beide Dienstnamen zu prüfen.

> [!TIP]
> `-WhatIf` prüft Voraussetzungen ohne Änderungen an Dateien, Diensten, Ereignisquellen oder ACLs.
> Administratorrechte, ein publiziertes Paket und zugreifbare private Zertifikatsschlüssel bleiben erforderlich.

Der [Installer](tools/Install-YetiTsa.ps1) unterstützt diese Neuinstallationsparameter:

| Parameter | Beschreibung | Standard |
|---|---|---|
| `-PolicyOid` | Eigene TSA-Policy; bei unbeaufsichtigter Neuinstallation Pflicht | Keiner; wird interaktiv abgefragt, wenn nicht angegeben |
| `-TsaCertificateThumbprint` | Explizites TSA-Zertifikat; Kompatibilitätsaliase `-CertificateThumbprint` und `-Thumbprint` | Geeignetes, im Maschinenkontext vertrauenswürdiges Zertifikat mit spätestem `NotAfter` |
| `-TlsCertificateThumbprint` | Separates HTTPS-Zertifikat | Interaktive Auswahl; unbeaufsichtigt spätestes geeignetes `NotAfter` |
| `-InstallDirectory` | Neues lokales Programmverzeichnis | `%ProgramFiles%\yeti-time-stamping` |
| `-DataDirectory` | Neues, nicht überlappendes lokales Verzeichnis für Konfiguration, Attestation und Standardlogs | `%ProgramData%\yeti-time-stamping` |
| `-ProgramDirectory` | Publizierte Quelle mit beiden Komponenten | Installer-Verzeichnis |
| `-Port` | Listener-Port; Alias `-HttpsPort` | HTTPS 443; HTTP 80 |
| `-Http` | Ausdrücklich HTTP statt HTTPS, kein zusätzlicher Listener | Aus |
| `-AllowedHosts` | HTTP-Hostfilter, durch Semikolon getrennt; keine Firewallregel | `*` |
| `-NtpServer` / `-NtsServer` | Quellenlisten; `@()` deaktiviert das Protokoll | NTP: `time.windows.com`, `time.nist.gov`; NTS: `time.cloudflare.com`, `nts.netnod.se` |
| `-NtpPort` / `-NtsPort` | NTP-UDP- / NTS-KE-TCP-Port | 123 / 4460 |
| `-MinimumSources` / `-MinimumNtsSources` | Übereinstimmende Quellen / erforderlicher NTS-Anteil | 2 / 0 |
| `-NonInteractive` | Keine Rückfragen oder Bestätigungen | Aus |
| `-WhatIf` | Ohne Änderungen prüfen und anzeigen | Aus |

Thumbprints sind auch unbeaufsichtigt optional. Eine ungültige explizite Auswahl führt zum Abbruch statt zu einer Ersatzwahl.
Der Installer verwendet englische Eingaben/Hilfe und trennt **TSA-Signatur** klar
von der **TLS-/HTTPS-Zertifikatsauswahl**. TSA-Kandidaten müssen die Kettenprüfung
im Maschinenkontext einschliesslich Zeitstempelzweck und Sperrprüfung bestehen.
Nicht vertrauenswürdige Kandidaten werden mit Thumbprint und Kettenstatus
übersprungen; eine explizite Auswahl wird abgewiesen. Verifizierte CA-Zertifikate
gehören in die Stamm-/Zwischenzertifizierungsstellenspeicher des Computers;
erforderliche CRL-/OCSP-Endpunkte müssen erreichbar sein.
Der Installer importiert keine Vertrauensanker und umgeht keine Prüffehler.
Die OID-Prüfung bestätigt nur die Syntax, nicht die Zuteilung: mindestens zwei Dezimalkomponenten ohne Vorzeichen, Leerzeichen oder führende Nullen; erste Komponente 0, 1 oder 2, zweite bei 0/1 höchstens 39.
Der installierte Listener verwendet wie die Quellvorlage `ListenAddress: "*"` für alle verfügbaren IPv4-/IPv6-Adressen.
Installation und Updates setzen Beschreibungen für beide Dienste und pflegen die
Windows-Firewallregel `Yeti.TimeStamping.Server.Inbound`: eingehendes TCP auf dem
konfigurierten Port, beschränkt auf TSA-Programm/Dienst, auf allen Netzwerkprofilen.
Quelladressen/Profile sind bei Bedarf einzuschränken; Updates setzen das Profil auf alle zurück.
Domänenrichtlinien oder vorgeschaltete Firewalls können den Zugriff weiterhin
blockieren. Zertifikatsvertrauen und W32Time werden nicht eingerichtet.

Für eigene Quellen sind die reservierten Beispielhosts durch tatsächliche vertrauenswürdige Quellen zu ersetzen:

```powershell
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' `
    -NtpServer 'ntp.example.test' `
    -NtsServer 'nts.example.test','backup-nts.example.test' `
    -MinimumSources 2 -MinimumNtsSources 1
```

`-NtpServer @()` wählt ausschliesslich NTS, `-NtsServer @()` ausschliesslich NTP.
Interaktive Quellenlisten sind kommagetrennt; `-` deaktiviert eine Protokollgruppe.
Ports gelten je Protokollliste; unterschiedliche Quellenports können danach in der Monitor-JSON gesetzt werden.
Für ausdrückliches HTTP im geschützten Netz ist `-Http -Port 8080` zu verwenden; TLS entfällt, das TSA-Zertifikat bleibt Pflicht.

Vorhandene Zielverzeichnisse und belegte Listener-Ports verhindern eine Neuinstallation.
Bei Fehlern werden neue Dienste/Ereignisquellen und Schlüssel-ACL-Änderungen zurückgenommen; Dateien bleiben zur Prüfung erhalten, Rücknahmefehler werden gemeldet.
Frameworkabhängig publizierte Programme werden ebenfalls unterstützt, benötigen aber installierte .NET-10-/ASP.NET-Core-Runtimes; der Installer prüft sie.
Für vorhandene Dienste gilt [Aktualisierung](developer.md#update), nicht der Neuinstallationsparametersatz.

### Deinstallation

Das Installationsskript ist als Administrator auszuführen; publizierte Programme sind nicht erforderlich:

```powershell
.\Install-YetiTsa.ps1 -Uninstall -WhatIf
.\Install-YetiTsa.ps1 -Uninstall
```

> [!CAUTION]
> Die Deinstallation löscht beide Dienste, Programme, Konfiguration,
> Attestationsdaten, Logverzeichnisse und Update-Backups endgültig. Auch die
> verwaltete Firewallregel, Ereignisquellen und privaten Schlüsselrechte der
> Server-SID werden entfernt. Zertifikate, private Schlüssel und vorhandene
> Einträge im Anwendungsereignisprotokoll bleiben erhalten.

Die angezeigten Pfade sind zu prüfen und mit `YES` zu bestätigen. `-NonInteractive` überspringt
diese Bestätigung. Die Pfade stammen aus Dienstregistrierung und installierter
Konfiguration; Installationsparameter wie `-Port` oder `-DataDirectory` sind nicht erlaubt.
Wurden die Dienste bereits entfernt, ist das ursprüngliche `-InstallDirectory` anzugeben.
Die installierte Konfiguration muss noch existieren; bei fehlenden Zertifikaten
wird ausdrücklich vor nicht bereinigbaren Schlüsselrechten gewarnt.
Geschützte Verzeichnisse, Git-Repositories und Bäume mit Junctions/Symlinks werden abgelehnt.
Löschungen werden nicht zurückgenommen; bei Fehlern sind verbliebene Pfade vor einem erneuten Lauf zu prüfen.

<details>
<summary><b>Clock-Monitor manuell als Dienst registrieren</b></summary>

Der obige Installer ist für abgestimmte Dienst- und Schlüsselrechte zu bevorzugen.
Für eine manuelle Monitorinstallation sind publizierte Dateien nach `C:\Services\yeti-time-stamping\ClockMonitor` zu kopieren.
Die JSON-Vorlage ist nach `%ProgramData%\yeti-time-stamping\Config\ClockMonitor\appsettings.json` zu kopieren
und deren Verzeichnis auf Schreibrechte für Administratoren/SYSTEM und Leserechte für den Monitor zu beschränken.
Programmverzeichnis und Pfadverweis sind ebenso zu schützen; dem Monitor sind
Lese-/Durchgangsrechte für das Konfigurationshauptverzeichnis zu geben.
Das lokale Attestationsverzeichnis ist selbst zu erstellen und zu schützen.
Server-/Monitorpfade sind abzustimmen; der Monitor erhält Schreib-, der Server nur Leserechte.
Ein eigenes geschütztes Logverzeichnis mit Schreibrechten für den Monitor ist zu erstellen.
Bei frameworkabhängiger Ausgabe muss die erforderliche Runtime installiert sein.
Danach ist in einer administrativen PowerShell auszuführen:

```powershell
if (-not [System.Diagnostics.EventLog]::SourceExists('Yeti.TimeStamping.ClockMonitor')) {
    [System.Diagnostics.EventLog]::CreateEventSource('Yeti.TimeStamping.ClockMonitor', 'Application')
}
[IO.File]::WriteAllText('C:\Services\yeti-time-stamping\configuration-directory.txt', 'C:\ProgramData\yeti-time-stamping\Config')
sc.exe create Yeti.TimeStamping.ClockMonitor binPath= '"C:\Services\yeti-time-stamping\ClockMonitor\Yeti.TimeStamping.ClockMonitor.exe"' start= auto obj= 'NT AUTHORITY\LocalService'
sc.exe sidtype Yeti.TimeStamping.ClockMonitor unrestricted
sc.exe failure Yeti.TimeStamping.ClockMonitor reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe start Yeti.TimeStamping.ClockMonitor
sc.exe query Yeti.TimeStamping.ClockMonitor
```

Vor dem Start sind Konfigurations-/Dateirechte und DNS-/UDP-/NTS-Zugriff einzurichten.
Dies registriert nur den Monitor und ist keine vollständige Serverinstallation.
Konsolenentwicklung und Quellcode-Build stehen unter [Clock monitor](developer.md#clock-monitor).

</details>

## 7. Konfiguration

Anwendungswerte stammen **ausschliesslich aus der verpflichtenden `appsettings.json`** des jeweiligen Prozesses.
Die installierten Standardpfade sind:

```text
C:\ProgramData\yeti-time-stamping\Config\Server\appsettings.json
C:\ProgramData\yeti-time-stamping\Config\ClockMonitor\appsettings.json
```

`-DataDirectory` verschiebt diesen `Config`-Baum zusammen mit Attestation und Standardlogs.
Nur Administratoren/SYSTEM dürfen Konfigurationen ändern; jeder Dienst darf sein
eigenes geschütztes Konfigurationsverzeichnis lesen, aber weder verändern noch
die JSON des anderen Dienstes lesen.
Im Programmverzeichnis speichert der Installer nur den geschützten Pfadverweis
`configuration-directory.txt`; Paketvorlagen ändern keinen installierten Dienst.
Updates behalten die JSON-Bytes bei und migrieren die bisherige Ablage neben den EXE-Dateien einmalig.
Ein vorhandenes Migrationsziel wird niemals überschrieben. Ohne Pfadverweis starten
Windows-Dienste nicht mit Paketstandardwerten. Quellcode-/Konsolenentwicklung ohne
installierten Pfadverweis behält die JSON im Server-Content-Root beziehungsweise Monitor-EXE-Verzeichnis.
Fehlende oder ungültige JSON-Dateien verhindern den Start. **Der betroffene Dienst ist nach jeder Änderung neu zu starten**; Live-Reload ist deaktiviert.

Umgebungsvariablen, User Secrets, Kommandozeilenwerte und `appsettings.*.json` überschreiben diese Werte nicht.
Die Hostumgebung, etwa `ASPNETCORE_ENVIRONMENT`, bleibt Aufgabe des .NET-Hosts.
Schreibzugriffe sind auf berechtigte Betreiber und Dienste mit den benötigten Rechten zu beschränken; keine Geheimnisse oder privaten Schlüssel ins Repository.

| # | Schritt | Wo | Pflicht |
|---|---|---|---|
| 1 | TSA-Zertifikat und Policy setzen | Server `Timestamping` | Ja |
| 2 | Protokoll, Port, Adresse, TLS-Zertifikat und Hosts wählen | Server `WebServer` / `AllowedHosts` | Ja; TLS nur für HTTPS |
| 3 | Absolute Attestationspfade abstimmen | Server `Timestamping` / Monitor `ClockMonitor` | Ja |
| 4 | Quellen, Quorum und Messgrenzen wählen | Monitor `ClockMonitor` | Ja |
| 5 | Maximalalter an Intervall/Timeouts anpassen und ACLs beschränken | Beide Prozesse und lokale Verzeichnisse | Ja |
| 6 | Sperren und Limits prüfen, neu starten und extern verifizieren | Server und Betriebskontrollen | Vor Freigabe |

Die [Servervorlage](src/Yeti.TimeStamping.Server/appsettings.json) enthält diese Werte.
Doppelpunkte bezeichnen verschachtelte JSON-Objekte; Backslashes in JSON-Pfaden als `\\` schreiben.

| JSON-Schlüssel | Bedeutung und Standard |
|---|---|
| `Timestamping:CertificateThumbprint` | In der Vorlage leer; 40 Hexzeichen ohne Leerzeichen konfigurieren. SHA-1 dient der Auswahl, nicht der Signatur |
| `Timestamping:CertificateStoreName` | Zertifikatsspeicher; `My` |
| `Timestamping:CertificateStoreLocation` | `LocalMachine`, auch in Quellvorlage und Installer; mit Schlüsselberechtigung für `LocalService` geeignet |
| `Timestamping:PolicyOid` | Eigene Policy-OID; kein verwendbarer Produktivstandard |
| `Timestamping:ClockAttestationPath` | Absoluter lokaler Pfad wie beim Monitor |
| `Timestamping:ClockAttestationMaxAgeSeconds` | Maximalalter; 90 Sekunden |
| `Timestamping:MaximumClockOffsetMilliseconds` | Maximaler absoluter Versatz; 500 ms |
| `Timestamping:RequestsPerMinute` | Globales `/tsa`-Limit je Instanz; 60 |
| `Timestamping:ClientRequestIntervalSeconds` | Wartezeit nach Abschluss einer zugelassenen Anfrage; 10 Sekunden |
| `Timestamping:BannedIpAddressesOrRanges` | IPv4-/IPv6-Adressen oder kanonische CIDR-Netze; leere Liste |
| `WebServer:Protocol` | Genau ein `https`- (Standard) oder ausdrücklicher `http`-Listener |
| `WebServer:Port` | 1-65535; ohne Angabe HTTPS 443 / HTTP 80; Quellvorlage explizit 7102 |
| `WebServer:ListenAddress` | Standard `*`: alle verfügbaren IPv4-/IPv6-Schnittstellen; eine konkrete IP beschränkt die Bindung |
| `WebServer:CertificateThumbprint` | Standard leer; optionale TLS-Auswahl in `LocalMachine\My`, sonst spätestes geeignetes `NotAfter` |
| `WebServer:PageTitle` | Überschrift und Browser-Titel als Klartext; `Digital Time Stamping` |
| `WebServer:BackgroundColor` | Einfarbiger Seitenhintergrund als Hex-Farbe (`#RGB` oder `#RRGGBB`); `#eaf4ff` (helles Blau). Textfarben wechseln automatisch zwischen hellem und dunklem Hintergrund |
| `WebServer:BackgroundImagePath` | Standard leer (kein Bild); optionaler absoluter lokaler Pfad zu einem vorhandenen Bild, etwa PNG, JPEG, SVG oder WebP, über der Hintergrundfarbe |
| `WebServer:HeaderLogoPath` | Standard leer (kein Logo); optionaler absoluter lokaler Bildpfad für das Logo am rechten Ende der Kopfleiste |
| `AllowedHosts` | Akzeptierte Hostnamen, semikolongetrennt; Standard `*` erlaubt jeden Host-Header, nicht nur vertrauenswürdige Clients |

### Aussehen der Website

Die Seite besteht aus einer Kopfleiste (Uhr-Bild links, optionales eigenes Logo und eine Illustration
einer gestempelten Uhr rechts), einer fest haftenden Abschnittsnavigation, einer kurzen TSA-Beschreibung mit RFC-Konformitätshinweis, dem TSA-Zertifikat, der
Nutzung der RFC-3161-Schnittstelle, TSA-Policy und Datenschutz sowie der Yeti-Fußzeile
mit Versionsnummer. Ein Seitenfeld am rechten Rand zeigt die aktuelle Zeit in UTC und
in der lokalen Zeitzone des Browsers; es nutzt ein kleines Skript derselben Herkunft
(`script-src 'self'`).

Das vorhandene `WebServer`-Objekt in der installierten Serverkonfiguration bearbeiten, beispielsweise:

```json
"PageTitle": "Beispiel-TSA",
"BackgroundColor": "#14202e",
"HeaderLogoPath": "C:\\ProgramData\\yeti-time-stamping\\Config\\Server\\logo.png",
"BackgroundImagePath": ""
```

Die Bilder sind an diese Pfade zu kopieren; der Server-Dienst-SID ist das Lesen zu erlauben;
Schreibrechte bleiben auf Administratoren/SYSTEM beschränkt. Das geschützte
Server-Konfigurationsverzeichnis stellt diese Rechte bereits bereit.
`Yeti.TimeStamping.Server` ist neu zu starten. Leere Bildpfade entfernen die Bilder. Ungültige
Titel oder Farben, fehlende Bilder, relative/UNC-Pfade und
Dateiendungen ohne Bildtyp verhindern den Start.
Die Bilder sind unter `/background-image` und `/header-logo` öffentlich; ihr Verzeichnis
und lokaler Pfad werden nicht veröffentlicht. Externe Bildquellen und Inline-CSS bleiben
gesperrt. Eigene Bilder sind ausserhalb des Programmverzeichnisses abzulegen, damit
sie bei Updates erhalten bleiben.

### Protokollierung

Beide Windows-Dienste schreiben **Information, Warning, Error und Critical** nach
**Windows-Protokolle > Anwendung**, mit `Yeti.TimeStamping.Server` beziehungsweise
`Yeti.TimeStamping.ClockMonitor` als Ereignisquelle. Der Installer registriert diese Quellen.
Konsolenstarts schreiben keine Windows-Ereignisse.
Der Windows-Meldungstext enthält nur die Anwendungsmeldung und Fehlerdetails.
Quelle, Event-ID und Schweregrad bleiben Ereignismetadaten; Kategorie und
HTTP-Tracing-Scopes werden nicht im Meldungstext wiederholt.

Der Clock-Monitor schreibt Windows-Ereignisse nur bei Start/Ende und
Zustandswechseln: Attestationsverfügbarkeit, Quellenausfall/Wiederherstellung
und Über-/Unterschreiten der 100-ms-Warnschwellen. Wiederholte Fehler und
Routinemessungen bleiben im Debug-Dateilog. Der Server meldet Start/Ende,
Warnungen/Fehler und je eine Information für jede erfolgreich signierte
Zeitstempelantwort. TLS-Auswahl und Framework-Informationen bleiben im Dateilog.

| Dienst | Event-IDs | Bedeutung |
|---|---|---|
| Clock-Monitor | `1000` / `1001` | Gestartet / beendet |
| Clock-Monitor | `1003` | Attestation erstmals oder wieder verfügbar |
| Clock-Monitor | `1100` / `1101` | Absoluter Versatz über 100 ms / wieder innerhalb |
| Clock-Monitor | `1102` / `1103` | Roundtrip über 100 ms / wieder innerhalb |
| Clock-Monitor | `1200` / `1202` | Attestation nicht verfügbar / kritischer Fehler beim Invalidieren |
| Clock-Monitor | `1301` / `1302` | Quelle ausgefallen / wieder verfügbar |
| Server | `2000` / `2001` | Gestartet / beendet |
| Server | `2100` | Zeitstempel ausgestellt, mit Hashalgorithmus, vollständigem Message-Imprint und UTC-Tokenzeit; kein Nachweis der Dateisignierung beim Client |
| Server | `2200` / `2201` / `2202` | Ungültiger Sprachheader / fehlende Quell-IP / erschöpfte Anfrageverwaltung |
| Server | `2203` / `2204` | Attestation nicht lesbar / Zeitstempelausstellung gesperrt |
| Server | `2205` / `2206` | Zeitstempelsignierung fehlgeschlagen / öffentliches Zertifikat nicht verfügbar |

Event `2100` protokolliert den tatsächlich zeitgestempelten Message-Imprint,
nicht einen separat berechneten Dateihash. Bei Authenticode ist dies der Hash
des Signaturwerts. RFC 3161 übermittelt keinen Dateinamen; er wird weder
abgeleitet noch protokolliert. Die TSA-Zeit entspricht der Millisekundengenauigkeit
des signierten Tokens, nicht dem Zeitpunkt des Log-Schreibens.

Zusätzlich schreiben beide Dienste **Debug und höher** in UTF-8-Dateien,
einschliesslich UTC-Zeitstempel, Event-IDs, Kategorien und Fehlerdetails.
Event-IDs nur für Debug stehen im [Entwicklerhandbuch](developer.md#service-logging):

| Dienst | Standard für `Logging:File:Path` |
|---|---|
| Server | `%ProgramData%\yeti-time-stamping\Logs\Server\server.log` |
| Clock-Monitor | `%ProgramData%\yeti-time-stamping\Logs\ClockMonitor\clock-monitor.log` |

Die aktive `.log` wird niemals grösser als **1 MiB (1.048.576 Bytes)**. Vor einer
Überschreitung wird ihr Inhalt in denselben Dateinamen mit der Erweiterung `.save`
kopiert, eine bisherige Sicherung überschrieben und die aktive Datei geleert.
Ein einzelner übergrosser Eintrag wird an UTF-8-Zeichengrenzen aufgeteilt.
Erhalten bleiben nur die aktuelle Datei und eine Sicherung; dies ist Diagnoseprotokollierung,
kein dauerhaftes Auditarchiv.

`Logging:File:Path` in der bestehenden `appsettings.json` jedes Dienstes legt einen
absoluten lokalen `.log`-Pfad fest. Danach ist ein Neustart erforderlich.
Umgebungsvariablen innerhalb dieses Pfades werden expandiert. Beispiel für das
bestehende `Logging`-Objekt des Servers:

```json
"File": {
  "Path": "D:\\YetiLogs\\Server\\server.log",
  "LogLevel": {
    "Default": "Debug"
  }
}
```

Jeder Dienst benötigt ein eigenes dediziertes Verzeichnis. Der Installer richtet
geschützte Verzeichnisse ein und gibt nur der jeweiligen Dienst-SID Schreibrechte;
der Server behält ausschliesslich Lesezugriff auf die Attestation.
Bei Neuinstallationen verschiebt `-DataDirectory` auch die Standard-Logunterverzeichnisse;
ausdrücklich angepasste Logpfade bleiben erhalten. Bei manuellen Pfadänderungen
müssen Verzeichnis und ACLs vor dem Neustart bereitstehen.
Ungültige Pfade sowie Schreib-/Rotationsfehler werden gemeldet statt Logs still zu verwerfen.

### IP-Sperren und Anfragezulassung

Beispieleigenschaften innerhalb des bestehenden `Timestamping`-Objekts:

```json
"ClientRequestIntervalSeconds": 10,
"BannedIpAddressesOrRanges": [
  "192.0.2.5",
  "198.51.100.0/24",
  "2001:db8::/32"
]
```

Sperren gelten für den gesamten Server einschliesslich Startseite und Health-Endpunkt; HTTP 403 erfolgt vor dem globalen Limit.
CIDR-Einträge müssen die Netzwerkadresse angeben, etwa `192.0.2.0/24` statt `192.0.2.5/24`; ungültige Einträge verhindern den Start.
IPv4-mapped IPv6-Quelladressen werden als IPv4 behandelt.

Client-Identität ist die **Quell-IP der direkten Verbindung** (IPv6-Clients werden pro /64 erfasst), nicht `Forwarded` oder `X-Forwarded-For`.
Clients hinter derselben NAT-Adresse teilen sich die Wartezeit. Vertrauenswürdige Proxybehandlung ist nicht automatisch aktiviert.
Pro IP darf nur eine zugelassene `/tsa`-Anfrage gleichzeitig laufen; nach Abschluss beginnt die Wartezeit, auch bei Protokoll-, Transport- oder Signaturfehlern.
HTTP 429 enthält `Retry-After`; abgewiesene Wiederholungen verlängern die Wartezeit nicht, es gibt keine Warteschlange.
Die Zeitmessung verwendet eine monotone Uhr.

IP-Zustände bleiben im Arbeitsspeicher, maximal 10.000 Einträge; abgelaufene inaktive Einträge werden bei Bedarf entfernt.
Bei voller Kapazität wird die älteste abgeschlossene Wartezeit verdrängt; neue Clients erhalten HTTP 503 nur, wenn alle Einträge laufende Anfragen sind. Neustarts löschen Wartezeiten, nicht Datei-Sperren.
Das globale Minutenlimit gilt zusätzlich und pro Instanz und wird nur für validierte Anfragen belastet, die zum Signieren gelangen; diese Regeln ersetzen keinen vorgeschalteten oder verteilten DDoS-Schutz.

### Clock-Monitor konfigurieren

`Config\ClockMonitor\appsettings.json` im installierten Datenverzeichnis bearbeiten.
Die [Monitorvorlage](src/Yeti.TimeStamping.ClockMonitor/appsettings.json) liefert nur die Standardwerte für Neuinstallationen.
Die Vorlage führt für NTP zuerst `time.windows.com` und danach `time.nist.gov` auf.
NTS bleibt getrennt und führt zuerst `time.cloudflare.com` und danach `nts.netnod.se` auf; die Dienstinformationen von [Cloudflare](https://developers.cloudflare.com/time-services/nts/) und [Netnod](https://www.netnod.se/netnod-time/how-to-use-nts) sind zu prüfen und die Quellen bewusst zu bestätigen oder zu ersetzen.
NTS-KE-TCP-Port 4460 und die ausgehandelten UDP-Endpunkte sind ausgehend zu erlauben; Netnod verwendet derzeit UDP-Port 4123.
Quellen werden parallel abgefragt, nicht als geordnete Ausweichkette. Der Standard für NTP-Einzelbetrieb ist `time.windows.com`.
Ohne zulässiges Quellenquorum bleibt die Zeitstempelausstellung gesperrt; es gibt keine erfundene Ersatzmessung.
Neuinstallationen behalten beide Dienste bei und warnen statt Rollback bei Quellen- oder Messgrenzenproblemen.

| Schlüssel unter `ClockMonitor` | Bedeutung und Standard |
|---|---|
| `NtpServer` / `NtpPort` | Bisherige NTP-Einzelquelle / UDP-Port 123; nur ohne Einträge in `Sources` |
| `Sources` | Bis zu 16 unterschiedliche Protokoll-/Host-Kombinationen; nichtleere Liste ersetzt Einzelquelle vollständig |
| `Sources[].Protocol` / `Sources[].Server` | `ntp` oder `nts` und Hostname/IP; NTS verwendet den TLS-authentifizierten NTS-KE-Host |
| `Sources[].Port` | Optional; NTP-UDP 123 oder NTS-KE-TCP 4460; NTS handelt seinen UDP-Endpunkt aus |
| `MinimumSources` | Übereinstimmende erfolgreiche Quellen; 2 |
| `MinimumNtsSources` | Erforderlicher NTS-Anteil; 0, also kein NTS-Zwang |
| `AttestationPath` | Absoluter lokaler Dateipfad wie beim Server |
| `IntervalSeconds` | Pause nach einer abgeschlossenen Prüfung; 60 Sekunden, erlaubt 5-1800 |
| `TimeoutSeconds` | Gesamter Vorgang je Quelle mit DNS/TLS/UDP; 3 Sekunden |
| `MaximumClockOffsetMilliseconds` | Absoluter Versatz einschliesslich Unsicherheit; 500 ms |
| `MaximumRoundTripMilliseconds` | Netzwerk-Roundtrip ohne Serververarbeitung; 500 ms |
| `MaximumRootDistanceMilliseconds` | Unsicherheitsgrenze aus Root-Delay/-Dispersion und Netzwerk; 500 ms |

Erfolgreiche Prüfungen protokollieren jeweils eine Warnung, wenn der absolute Uhrversatz oder der Netzwerk-Roundtrip erstmals 100 ms überschreitet.
Unveränderte Warnungen wiederholen sich nicht in Windows-Ereignissen; die Rückkehr innerhalb der Schwelle meldet die Wiederherstellung.
Genau 100 ms lösen keine Warnung aus. Warnungen blockieren die Ausstellung nicht, solange alle Annahmeprüfungen bestanden sind;
das Standardbudget für absoluten Versatz plus Unsicherheit bleibt 500 ms.
Neuinstallationen übernehmen diese Standardwerte aus dem Paket. Updates behalten explizit konfigurierte Grenzen bei;
bestehende Monitorkonfigurationen sind vor einer Änderung zu prüfen.

Quellen werden parallel geprüft. Erfolgreiche Offset-Intervalle einschliesslich Root-Distance müssen einen eindeutigen gemeinsamen Quorum-Bereich bilden.
Dessen Mitte/Halbbreite ergeben Versatz/Unsicherheit; getrennte ausreichende Quorums werden abgelehnt.
Der älteste beteiligte Messzeitpunkt bestimmt das Attestationsalter.
Das Server-Maximalalter muss bei parallelen Quellen mindestens `IntervalSeconds + 2 * TimeoutSeconds`, bei einer Einzelquelle `IntervalSeconds + TimeoutSeconds` abdecken; der Installer prüft diese Untergrenze.
Standard sind 60 Sekunden Pause und 90 Sekunden Maximalalter mit Reserve für
Messung und Ablaufplanung. Updates behalten bestehende Werte bei: Für
ein neues Intervall sind `ClockMonitor:IntervalSeconds` und das zugehörige
Server-Maximalalter in den installierten JSON-Dateien anzupassen und beide
Dienste neu zu starten. Ausdrücklich kürzere Intervalle bleiben unterstützt.
Unmögliche Quorums und doppelte Protokoll-/Host-Paare verhindern den Start; Ausreisser und Fehler werden einzeln protokolliert.

> [!WARNING]
> Der Standard verlangt zwei passende Abfragen, **nicht zwei unabhängige Uhren**: NTP und NTS desselben Hosts zählen separat.
> Vier Standardabfragen betreffen vier Hostnamen; ein reines NTP-Quorum reicht aus.
> Unabhängige Betreiber/Netze wählen und `MinimumNtsSources` auf mindestens `1` setzen, wenn Authentifizierung Pflicht sein soll.

Zwei NTP-Quellen, zwei NTS-Quellen oder ein gemischtes Paar können das Standardquorum erfüllen.
Für eine einzelne NTS-Quelle ist `MinimumSources` auf `1` zu setzen.
Eine leere/fehlende `Sources`-Liste verwendet bisherigen Einzel-NTP-Betrieb; Quorumwerte gelten dort nicht.

<details>
<summary><b>Messprüfungen und NTS-Verhalten</b></summary>

Messungen prüfen NTP-Version/Servermodus, Stratum, Anfragezuordnung, Zeitstempel, Roundtrip und Unsicherheit.
Unsynchronisierte Quellen, angekündigte Schaltsekunden und Uhrsprünge über 10 ms während der Abfrage werden abgelehnt.
Klassisches NTP v3/v4 akzeptiert nur 48-Byte-Antworten und ist **nicht kryptografisch authentifiziert**; MACs und beliebige Erweiterungen werden nicht unterstützt.
Es sollte nur im abgesicherten Netz verwendet werden.

NTS implementiert [RFC 8915](https://www.rfc-editor.org/rfc/rfc8915): TLS 1.3 mit ALPN `ntske/1`, TLS-Exporter-Schlüssel, AES-SIV-CMAC-256, zufällige 32-Byte-Anfrage-IDs, authentifiziertes NTPv4 und erneuerte Cookies.
Unauthentifizierte/wiederholte Antworten und ungültige TLS-Zertifikate zählen nie als NTS; eine NTS-Quelle wechselt nicht stillschweigend auf NTP.
Andere konfigurierte NTP-Quellen können weiter das Quorum bilden, solange `MinimumNtsSources` dies nicht verhindert.

Das NTS-KE-Zertifikat muss zum Host passen, zeitlich gültig und für Server Authentication geeignet sein.
Vertrauen stammt aus dem Betriebssystem-Zertifikatsspeicher des Dienstkontos; Server müssen Zwischenzertifikate mitsenden.
Automatische Zertifikatsdownloads und Online-Sperrprüfungen sind zur zeitlichen Begrenzung deaktiviert; kompromittierte Zertifikate müssen betrieblich gesperrt werden.
Die Host-Uhr muss für TLS bereits hinreichend korrekt sein; Gültigkeitsprüfungen werden nicht umgangen.
NTS authentifiziert die Quelle, nicht ihre korrekte Uhr oder Schutz gegen Netzwerkverzögerungen.

Schlüssel/Cookies bleiben im Arbeitsspeicher und werden beim Beenden verworfen.
Erfolgreiche Abfragen erneuern Cookies ohne neue TLS-Verbindung.
Nach Fehlern verwendet NTS-KE exponentielle Wartezeiten: mindestens 10 Sekunden, Faktor 1,5, maximal 5 Tage.
DNS, NTP-UDP, NTS-KE-TCP und der ausgehandelte UDP-Endpunkt sind im Netzwerk zu erlauben.

</details>

Der Monitor flusht eine temporäre Datei im selben Verzeichnis und ersetzt die Attestation atomar.
Er entfernt vorhandene Attestationen beim Start, bei Mess-/Schreibfehlern und beim kontrollierten Stoppen.
Schlägt das Entfernen fehl, wird ein kritischer Fehler protokolliert und die Verarbeitung beendet; ein Absturz kann eine Datei hinterlassen, die der Server nach Ablauf des Maximalalters ablehnt.
Alters-/Versatzgrenzen sollten nicht lockerer als betrieblich erforderlich gewählt werden.
Nur ein Schreiber darf einen Attestationspfad besitzen; seine `.lock`-Datei bleibt nach dem Stoppen bestehen, ist dann aber nicht mehr gesperrt.
Diese Sperrdatei darf nicht während des Betriebs gelöscht werden.

## 8. Zertifikate und Schlüsselzugriff

### TSA-Signaturzertifikat

Die [TSA-Zertifikatsanleitung](readme-tsa-certificates-de.md) beschreibt die
Beantragung bei Standalone- und Enterprise-AD-CS mit Maschinenschlüssel in `LocalMachine\My`.

1. Auf dem Zielhost einen dedizierten RSA-Schlüssel mit mindestens 2048 Bit, vorzugsweise 3072, nach Möglichkeit nicht exportierbar erzeugen.
   Den CSR an die CA übergeben und das ausgestellte Zertifikat mit dem lokalen privaten Schlüssel verknüpfen.
2. Verlangt wird genau **eine kritische EKU**, `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`), `KeyUsage` mit `digitalSignature` und ein Nicht-CA-Zertifikat.
   Allgemeine TLS-Zertifikate, zusätzliche EKUs und nichtkritische Zeitstempel-EKUs werden abgewiesen.
3. Für Dienste ist `LocalMachine\My` zu bevorzugen. Der Server-Dienst-SID ist Zugriff auf den privaten Schlüssel zu geben.
   `CurrentUser` meint das laufende Dienstkonto, nicht den angemeldeten Administrator.
   Der Installer unterstützt CNG-Schlüssel des Microsoft Software Key Storage Providers und dateibasierte RSA-CSP-Schlüssel.
   Automatische ACLs für Hardware-/HSM-/andere Provider werden abgewiesen; solche Bereitstellungen müssen separat providerseitig vorbereitet werden.
4. Der explizite Thumbprint und die Policy-OID sind zu konfigurieren. Es gibt keine Ersatzwahl für das TSA-Zertifikat.
   Fehlende/ungültige Zertifikate, unzugreifbare Schlüssel oder fehlende private RSA-Schlüssel blockieren die Ausstellung; Zugriffsfehler werden protokolliert.
5. Kette und Vertrauensanker sind separat zu veröffentlichen. Mit `certReq=true` enthält die Antwort das TSA-Blattzertifikat, nicht automatisch die gesamte CA-Kette.

Das Zertifikat wird pro Prozess gecacht; seine Gültigkeit wird vor jeder Signatur geprüft.
Bei Rotation sind der Ersatz zu prüfen, Thumbprint/Rechte zu aktualisieren und Instanzen neu zu starten.
Entfernen aus dem Speicher entzieht einem laufenden Prozess allein keinen bereits geöffneten Schlüssel.
Bei Kompromittierung sind der Dienst zu stoppen und der Schlüsselzugriff zu sperren. Eine unabhängige CA-Sperrprüfung ist nicht implementiert.
Nicht-Exportierbarkeit muss bei der Schlüsselerstellung und durch den Provider abgesichert werden, nicht durch diese Anwendung.
Der selbstsignierte Test-Signer existiert nur im Testprojekt und ist nicht produktiv registriert.

### HTTPS-Zertifikat

TLS- und TSA-Zertifikate sind getrennte Identitäten.
HTTPS verwendet ein aktuell gültiges Nicht-CA-Zertifikat aus `LocalMachine\My` mit privatem Schlüssel und Server-Authentication-EKU; unterstützt werden RSA ab 2048 oder ECDSA ab 256 Bit.
SAN/DNS-Name und Kette müssen zu Adresse und Clientvertrauen passen.
Ohne expliziten TLS-Thumbprint wählt der Dienst das geeignete Zertifikat mit spätestem `NotAfter`.
Eine ungültige explizite Auswahl oder ein unzugreifbarer ausgewählter Schlüssel verhindert den Start: kein Zertifikats- oder HTTP-Fallback.

Die Auswahl erfolgt beim Start. Nach Rotation ist der Server-SID Zugriff auf den neuen Schlüssel zu geben und neu zu starten; der laufende Dienst ändert keine Schlüssel-ACLs.
Der Installer schreibt seine TSA-/TLS-Auswahl in die entsprechenden JSON-Abschnitte.
Der TLS-Thumbprint ist nur bei bewusst gewünschter automatischer Auswahl und vorbereiteten Rechten zu leeren.
Für ausdrückliches HTTP sind `WebServer.Protocol` auf `http` zu setzen und der Port zu konfigurieren; es gibt keinen zweiten Listener oder Redirect.
Alte `Kestrel:Endpoints`, `Kestrel:Certificates` und `Tls:CertificateThumbprint` müssen auf `WebServer` umgestellt werden.

## 9. Verlässliche Uhrzeit

Der Monitor **misst die Host-Uhr; er stellt sie nicht und konfiguriert W32Time nicht**.
Eine Messung belegt den beobachteten Versatz, nicht W32Times internen Zustand oder dessen konfigurierte Quelle.
Beide Prozesse sind auf demselben Host zu betreiben; dessen vertrauenswürdige Synchronisation ist unabhängig einzurichten.
Attestationen dürfen niemals mit einem Timer erzeugt werden, der nur die aktuelle Zeit schreibt.

Die lokale Übergabe hat dieses Schema; der historische Zeitpunkt ist nur ein Beispiel, keine verwendbare Attestation:

```json
{
  "CheckedAtUtc": "2026-11-11T12:00:00Z",
  "OffsetMilliseconds": 12.5,
  "MinimumSources": 2,
  "Sources": [
    { "Protocol": "ntp", "Server": "time.windows.com", "Port": 123 },
    { "Protocol": "nts", "Server": "time.cloudflare.com", "Port": 4460 }
  ]
}
```

Ein positiver Versatz bedeutet, dass die Host-Uhr vorgeht.
Fehlendes `CheckedAtUtc`/`OffsetMilliseconds`, Zukunftszeit, veraltete Messung oder zu hoher Versatz führen zu `timeNotAvailable`.
`MinimumSources` und `Sources` sind rein informativ: Der Monitor übernimmt sie aus seiner
`ClockMonitor`-Konfiguration, damit die öffentliche Startseite die Referenzzeitquellen anzeigen kann.
Jede Quelle kann `OffsetMilliseconds`, `RoundTripMilliseconds`, `UncertaintyMilliseconds` und `InQuorum`
der letzten Messung enthalten (null bei einer Quelle ohne Antwort); der Server veröffentlicht sie anonym unter
`/clock-status`, und die Startseite zeigt sie live unter der Uhr an.
Nur der Monitor darf schreiben; der Server braucht ausschliesslich Leserechte.

## 10. Client-Nutzung und Protokoll

Der [Schnellstart](#3-schnellstart) zeigt die unabhängige OpenSSL-Prüfung.
Ein bereits Authenticode-signiertes PowerShell-Skript kann mit SignTool aus dem Windows SDK nachträglich zeitgestempelt werden, ohne es auszuführen:

```powershell
signtool timestamp /tr https://tsa.example.test/tsa /td SHA256 script.signed.ps1
signtool verify /pa /v script.signed.ps1
Get-AuthenticodeSignature -LiteralPath .\script.signed.ps1 | Format-List Status, SignerCertificate, TimeStamperCertificate
```

Vor einer Signaturänderung sind das Original zu sichern und Clientvertrauen in die TSA-Kette sicherzustellen.
Für einen reinen Loopback-HTTP-Test sind ausdrücklich `WebServer.Protocol: "http"`, `WebServer.Port: 5167` und `WebServer.ListenAddress: "127.0.0.1"` zu konfigurieren; danach ist `http://localhost:5167/tsa` zu verwenden.
Dieser Listener ist standardmässig nicht aktiv und keine Empfehlung für externes HTTP.

- Imprints: SHA-256/384/512; CMS-Signatur: RSA PKCS#1 v1.5 / SHA-256.
- Strenge Prüfung von Version, vollständiger Dekodierung, Hashlänge, Policy und Erweiterungen; alle unbekannten Erweiterungen werden abgelehnt, auch nichtkritische. Nonce und `certReq` werden beachtet.
- Protokollablehnung: DER-`TimeStampResp`, Status `rejection`, passendes `failInfo`, kein Token, HTTP 200 und `application/timestamp-reply`.
- Transportfehler sind keine Zeitstempelantworten: HTTP 413 über 16 KiB, 415 bei falschem Content-Type, 429 bei Limit/Wartezeit, 403 bei IP-Sperre und 503 bei ausgeschöpften IP-Zuständen.
- `genTime` ist UTC mit Millisekundenauflösung. Es gibt keine `accuracy`-Garantie oder Zusicherung von `ordering=true`.
- Positive zufällige Seriennummern haben bis zu 160 Bit; Eindeutigkeit ist probabilistisch. Strenge globale Sequenzen erfordern vor Produktivbetrieb einen transaktionalen instanzübergreifenden Seriennummernspeicher.
- `/health/live` belegt nur Prozesslebendigkeit. Zeitquellen, Zertifikate und Schlüsselzugriff sind zu überwachen und echte Anfragen für die Betriebsbereitschaft extern zu verifizieren.

## 11. Fehlerbehebung

| Symptom | Wahrscheinliche Ursache | Massnahme |
|---|---|---|
| HTTP 200 ohne Token | RFC-3161-Ablehnung | `response.tsr` mit `openssl ts -reply -text` dekodieren; Status/`failInfo` prüfen |
| `timeNotAvailable` | Fehlende, alte, zukünftige oder unzulässige Attestation | Monitorereignisse, Quellenerreichbarkeit/Quorum, Pfad, ACLs und Hostsynchronisation prüfen |
| Installation endet mit Zeitquellenwarnungen | Quellen ungültig/nicht erreichbar oder RTT/Versatz/Unsicherheit ausserhalb der Laufzeitgrenzen | Quellen in `Config\ClockMonitor\appsettings.json` im Datenverzeichnis korrigieren und Monitor neu starten; Dienste bleiben installiert, Ausstellung bleibt bis zu gültigen Uhrprüfungen gesperrt |
| Monitor beendet Verarbeitung | Attestation kann nicht entfernt werden oder Schreibsperre ist belegt | Verzeichnisrechte korrigieren; konkurrierende Schreiber stoppen; keine aktive Sperre entfernen |
| HTTPS startet nicht | Fehlendes/ungeeignetes TLS-Zertifikat oder unzugreifbarer Schlüssel | `LocalMachine\My`, EKU, Gültigkeit, Thumbprint und Server-SID-Rechte prüfen |
| TCP-Verbindung zum TSA-Port scheitert | Fehlender Listener, lokale/Domänen-Firewallrichtlinie oder vorgeschalteter Filter | Lokal `Get-NetTCPConnection -State Listen -LocalPort 443` prüfen (Port anpassen); `Get-NetFirewallRule -Name Yeti.TimeStamping.Server.Inbound` und Netzrichtlinien kontrollieren; Altinstallationen benötigen den aktualisierten Installer |
| Signatur scheitert | TSA-EKU/Schlüssel/Policy ungültig, abgelaufen oder unzugreifbar | Dedizierte Zertifikatsregeln, OID und Serverereignisse prüfen; nach Rotation neu starten |
| HTTP 403 / 429 / 503 | IP-Sperre / Wartezeit oder globales Limit / volle IP-Zustände | Direkte Quell-IP, kanonische CIDRs, `Retry-After` und vorgeschaltete Limits prüfen |
| Einstellungen scheinbar ignoriert | Falsche JSON-Datei oder nicht unterstützte Überschreibung | Bereitgestellte `appsettings.json` des Prozesses bearbeiten und neu starten |
| Unbeaufsichtigte Neuinstallation lehnt OID ab | `-PolicyOid` fehlt oder ist ungültig | Eigene gültige Policy angeben; bei Updates keine Konfigurationsparameter verwenden |
| Installation/Update scheitert vor Änderungen | Vorhandenes Ziel, belegter Port, Alt-/Teilinstallation oder nicht unterstützter Provider | Expliziten Installerfehler lesen und Voraussetzung korrigieren; Prüfung nicht umgehen |
| Liveness gesund, Zeitstempel scheitern | Liveness ist keine Bereitschaft | Echte RFC-3161-Antwort prüfen und Zertifikats-/Uhrbereitschaft überwachen |

**Windows-Ereignisanzeige > Windows-Protokolle > Anwendung** ist mit den beiden Dienstnamen als Quellen zu lesen.
Konsolenstarts zeigen Messergebnisse/Fehler direkt; Entwicklung beschreibt [Run locally](developer.md#run-locally).

## 12. Sicherheit und Einschränkungen

- **HTTPS:** HTTPS schützt Zeitstempelanfragen bei der Übertragung. Ausdrücklich aktiviertes HTTP ist nur für geschützte lokale Tests oder ein Backend hinter vertrauenswürdigem TLS-Ingress vorgesehen. Eine automatische HTTP-zu-HTTPS-Weiterleitung findet nicht statt.
- **Host- und Netzwerkbeschränkungen:** `AllowedHosts` begrenzt akzeptierte HTTP-Hostnamen, nicht die IP-Adressen der Clients. Die offenen `*`-Standards für Hosts und Listener sind keine Netzwerkzugriffskontrolle; eingeschränkte Hostlisten, Listener-Bindings, Firewallregeln und IP-Sperren bestimmen die Freigabe. Ein HTTP-Backend-Port ist nicht für öffentlichen Zugriff vorgesehen.
- **Reverse Proxies:** Beliebigen Forwarded-Headern wird nicht vertraut. Die Einbindung vertrauenswürdiger Proxies erfordert eine separate Konfiguration; die Anwendung verwendet die direkte Quell-IP zur Clientidentifikation.
- **Zugriffsrechte:** Das Sicherheitsmodell setzt eingeschränkte Schreibrechte für die Konfiguration und begrenzten Zugriff auf private Schlüssel voraus. Dienstspezifische SIDs trennen den Schreibzugriff des Monitors vom Lese-/Signaturzugriff des Servers; pauschale LocalService-Rechte schwächen diese Grenze.
- **Zertifikats- und Schlüssellebenszyklus:** Zertifikatserneuerung, Sperrung, Reaktion auf Kompromittierung, Sicherung/Wiederherstellung und providerseitiger Schlüsselschutz bleiben Aufgaben der Betriebsumgebung. Builds und CI erzeugen keine produktiven TSA-Zertifikate oder Zugangsdaten.
- **Verfügbarkeit:** Arbeitsspeicherbasierte Anfragelimits gelten für eine Instanz und ersetzen weder globale Edge-Limits noch DDoS-Schutz. Uhr- oder Zeitquellenausfälle können die Zeitstempelausstellung verhindern; Betriebsüberwachung und Alarmierung liegen ausserhalb der Anwendung.
- **Datenschutz:** Erfolgreiche Ausstellungen protokollieren Hashalgorithmus, vollständigen übermittelten Message-Imprint und signierte TSA-UTC-Zeit in Event `2100` und im Dateilog. Dokumente, Dateinamen, vollständige Anfragekörper, Nonces und Tokens werden nicht protokolliert. Framework-Diagnose-Dateilogs können URLs, IP-Adressen und weitere Verbindungsmetadaten enthalten; Logzugriff und Aufbewahrung unterliegen deshalb betrieblichen Beschränkungen. Infrastruktur-/Netzwerkkomponenten können weitere Metadaten speichern; anonymer Zugriff bedeutet keine Unbeobachtbarkeit.
- **Host-Uhr als Systemgrenze:** Der Monitor misst die Uhr des Hosts, auf dem er läuft. Eine andere VM oder ein unkontrollierter Sidecar belegt dessen Zeit nicht. Container sind auf schreibgeschützten Zugriff auf die eigene Host-Attestation beschränkt; Managed Hosting ohne Host-Uhrzugriff ist nicht abgedeckt.
- **Vertrauen und Konformität:** TSA-Policy, Datenschutz, Aufbewahrung, Zertifikatsstatus und Vertrauensketten hängen von der jeweiligen Bereitstellung ab. Diese Implementierung ist kein qualifizierter Zeitstempeldienst und ersetzt weder eine Konformitätsbewertung noch ein HSM-Audit.

## 13. Mitwirken und Support

Das Projekt wird vollständig über [GitHub Issues](https://github.com/Kili69/yeti-time-stamping/issues) verwaltet: Fehlermeldungen, Funktionswünsche, Fragen und Supportanfragen werden dort als Issue erfasst und diskutiert.
Vor dem Anlegen sollte geprüft werden, ob bereits ein passendes Issue existiert. Eine Meldung sollte Version (siehe Startseite des Dienstes), Windows-Version, Installationsart, erwartetes und tatsächliches Verhalten sowie relevante Auszüge aus dem Windows-Ereignisprotokoll **Anwendung** enthalten.
Änderungen am Quellcode oder an der Dokumentation werden als Pull Request eingereicht und mit dem zugehörigen Issue verknüpft.
Für Entwicklung, Quellcode-Build, Tests und Paketbau ist mit dem [Entwicklerhandbuch](developer.md#build-and-test) und seiner [Beitragscheckliste](developer.md#contribution-checklist) zu beginnen.
Die [Code-Referenz](code-map.md) ordnet Komponenten und Tests zu, statt sie hier zu duplizieren.
Schlüssel, Anfrageinhalte oder sensible Betriebsdaten dürfen nicht in Issues, Pull Requests oder Logauszüge aufgenommen werden.

## 14. Weitere Dokumentation

- [TSA-Zertifikate](readme-tsa-certificates-de.md) - Ausstellung mit Standalone- und Enterprise-CA, Maschinenschlüsselspeicher, Prüfung und Dienstrechte.
- [developer.md](developer.md) - Entwicklerhandbuch: Architektur, Datenflüsse, Schnittstellen, Sicherheit, Betrieb und Tests.
- [Öffentliche Statusseite](developer.md#public-status-page) - Angezeigte Zertifikatsdaten und Sprachauswahl.
- [Aktualisierung](developer.md#update) - Update-Ablauf, Konfigurationserhalt und Rücknahme bei Fehlern.
- [Code-Referenz](code-map.md) - Zweck und Zusammenhänge aller Quell-, Skript-, Infrastruktur- und Testdateien.
- [changelog.md](changelog.md) - Wichtige Änderungen, Versionshistorie und Migrationshinweise.

## 15. Lizenz

Quellcode, Dokumentation und projekteigene Ressourcen stehen unter der [Apache License 2.0](LICENSE) (`Apache-2.0`).
Drittanbieterkomponenten unterliegen weiterhin ihren jeweiligen Lizenzen.
