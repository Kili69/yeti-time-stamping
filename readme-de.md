# yeti-time-stamping

[English](README.md) | [**Deutsch**](readme-de.md)

<p align="center"><img src="./src/Yeti.TimeStamping.Server/wwwroot/images/yeti-logo.png" alt="yeti-time-stamping Logo" width="180"></p>
<p align="center"><strong>Anonyme RFC-3161-Zeitstempel fuer Windows </strong></p>
<p align="center"><a href="developer.md#update"><img src="https://img.shields.io/badge/version%20format-1.yyyyMMddNN-0A66C2" alt="Komponenten-Versionsformat 1.yyyyMMddNN"></a> <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows"> <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10"> <img src="https://img.shields.io/badge/PowerShell-5.1%20%2F%207-5391FE?logo=powershell&logoColor=white" alt="Windows PowerShell 5.1 oder PowerShell 7"></p>
<p align="center">C# · ASP.NET Core · .NET 10 · PowerShell · Windows Services</p>

---

<p align="center"><a href="https://buymeacoffee.com/andreaslmuz"><img src="https://img.shields.io/badge/%E2%98%95-Buy_me_a_coffee-FFDD00?style=for-the-badge&logoColor=000000" alt="Buy me a coffee"></a></p>

<br>

## In diesem Artikel

<p align="center"><a href="#3-schnellstart">Schnellstart</a> &bull; <a href="#4-so-funktioniert-es">Architektur</a> &bull; <a href="#5-voraussetzungen">Voraussetzungen</a> &bull; <a href="#6-installation">Installation</a> &bull; <a href="#7-konfiguration">Konfiguration</a> &bull; <a href="#9-verlaessliche-uhrzeit">Zeitquellen</a> &bull; <a href="developer.md#update">Aktualisierung</a> &bull; <a href="#11-fehlerbehebung">Fehlerbehebung</a> &bull; <a href="#14-weitere-dokumentation">Dokumentation</a></p>

<details>
<summary><b>Alle Abschnitte</b></summary>

1. [Warum diese Loesung](#1-warum-diese-loesung)
2. [Was diese Loesung bietet](#2-was-diese-loesung-bietet)
3. [Schnellstart](#3-schnellstart)
4. [So funktioniert es](#4-so-funktioniert-es)
5. [Voraussetzungen](#5-voraussetzungen)
6. [Installation](#6-installation)
7. [Konfiguration](#7-konfiguration)
8. [Zertifikate und Schluesselzugriff](#8-zertifikate-und-schluesselzugriff)
9. [Verlaessliche Uhrzeit](#9-verlaessliche-uhrzeit)
10. [Client-Nutzung und Protokoll](#10-client-nutzung-und-protokoll)
11. [Fehlerbehebung](#11-fehlerbehebung)
12. [Sicherheit und Einschraenkungen](#12-sicherheit-und-einschraenkungen)
13. [Mitwirken und Support](#13-mitwirken-und-support)
14. [Weitere Dokumentation](#14-weitere-dokumentation)
15. [Lizenz](#15-lizenz)

</details>

## Überblick

yeti-time-stamping ist ein **anonymer RFC-3161-Zeitstempeldienst** fuer Windows-On-Prem-Umgebungen.
Beim **Time-Stamping** erhaelt der Hashwert einer Datei oder digitalen Signatur eine digital signierte Zeitbestaetigung: Sie belegt, dass die zugehoerigen Daten spaetestens zum angegebenen Zeitpunkt vorlagen.
Solche Zeitstempel werden beispielsweise fuer signierte Software, PowerShell-Skripte und digitale Dokumente genutzt, um deren zeitliche Existenz nachzuweisen und die langfristige Pruefung von Signaturen zu unterstuetzen.

## 1. Warum diese Loesung

Microsoft liefert mit Windows keinen fertig nutzbaren **RFC-3161-Zeitstempeldienst (TSA)** aus.
Signierwerkzeuge wie SignTool koennen Zeitstempel bei einer TSA anfordern, stellen aber selbst keinen TSA-Server bereit.
**yeti-time-stamping schliesst diese Luecke** und ermoeglicht dir, einen eigenen Zeitstempeldienst auf deiner Windows-Infrastruktur zu betreiben.

### Warum signierte Skripte einen Zeitstempel brauchen

Gerade bei der **Skriptsignierung** entsteht ein typisches Problem: Ohne vertrauenswuerdigen Zeitstempel kann eine Signatur nach Ablauf des **Code-Signing-Zertifikats** nicht mehr als gueltig gelten.
Verlangt die PowerShell-Ausfuehrungsrichtlinie eine gueltige Signatur, etwa bei `AllSigned`, kann das Skript deshalb blockiert werden, obwohl sein Inhalt unveraendert ist.

Hier setzt **Time-Stamping** an:

1. Das Skript wird mit einem zu diesem Zeitpunkt gueltigen Code-Signing-Zertifikat signiert.
2. Noch waehrend dessen Gueltigkeit fordert das Signierwerkzeug einen Zeitstempel fuer den Hashwert der Signatur an.
   Die Zeitstempelstelle (TSA) bestaetigt mit ihrer eigenen digitalen Signatur, dass diese Signatur spaetestens zum angegebenen Zeitpunkt existierte, und das Werkzeug fuegt den Zeitstempel der Skriptsignatur hinzu.
3. Bei einer spaeteren Pruefung kann Windows anhand dieses vertrauenswuerdigen Zeitstempels feststellen, dass das Code-Signing-Zertifikat zum bestaetigten Zeitpunkt gueltig war.
   Sein heutiges Ablaufdatum allein macht die damalige Signatur dadurch nicht ungueltig.

So kann ein unveraendertes Skript **auch nach Ablauf des Code-Signing-Zertifikats weiterhin als gueltig signiert erkannt und ausgefuehrt werden**, sofern die geltenden Richtlinien dies erlauben.
Es muss nicht allein wegen dieses Ablaufs neu signiert werden.
Beispiel: Ein im Dezember 2026 signiertes und vertrauenswuerdig zeitgestempeltes Skript kann auch 2027 nutzbar bleiben, obwohl das Code-Signing-Zertifikat Ende 2026 ablaeuft.

Der Zeitstempel muss innerhalb der Zertifikatsgueltigkeit ausgestellt werden; ein bereits abgelaufenes Zertifikat wird damit nicht nachtraeglich nutzbar.
Voraussetzungen sind ein unveraendertes Skript, ein gueltiger Zeitstempel und Vertrauen in die Signierer- und TSA-Zertifikatsketten.
Zertifikatssperren, Lifetime-Signing-Vorgaben und lokale Ausfuehrungsrichtlinien gelten weiterhin: Ein Zeitstempel verlaengert das Zertifikat nicht und ist keine pauschale Ausfuehrungserlaubnis.
Weitere Erklaerungen bietet Microsoft unter [Ablauf von Skriptsignaturen verhindern](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_signing#prevent-the-signature-from-expiring).

> [!IMPORTANT]
> Diese Implementierung ist kein qualifizierter Vertrauensdienst und erlangt nicht automatisch oeffentliches Vertrauen oder regulatorische Konformitaet.

## 2. Was diese Loesung bietet

| Funktion | Beschreibung |
|---|---|
| Unterstuetzung fuer Standard-Zeitstempelclients | RFC-3161-kompatible Clients wie SignTool und OpenSSL koennen Zeitstempel fuer digitale Signaturen und Dokument-Hashes anfordern. |
| Uhrzeitpruefung | Uhrzeitpruefung gegen definierte NTP/NTS-Quellen. |

## 3. Schnellstart

Erledige fuer einen neuen Host zuerst [Voraussetzungen](#5-voraussetzungen) und [Installation](#6-installation).
Mit konfiguriertem HTTPS-Endpunkt, OpenSSL und curl kannst du einen Zeitstempel anfordern und pruefen:

```powershell
openssl ts -query -data document.pdf -sha256 -cert -out request.tsq
curl.exe --fail-with-body -H "Content-Type: application/timestamp-query" --data-binary "@request.tsq" https://tsa.example.test/tsa -o response.tsr
openssl ts -reply -in response.tsr -text
openssl ts -verify -queryfile request.tsq -in response.tsr -CAfile root-ca.pem -untrusted tsa-chain.pem
```

Ersetze den Beispielhost und stelle die Dateien fuer deinen Vertrauensanker und die TSA-Kette bereit.
Erwartet werden eine gewaehrte Zeitstempelantwort und eine erfolgreiche OpenSSL-Verifikation.
HTTP 200 allein beweist **keine** Ausstellung: Auch eine RFC-3161-Ablehnung verwendet HTTP 200.
OpenSSL ist ein Client-/Pruefwerkzeug und keine Voraussetzung fuer die Serverinstallation.

## 4. So funktioniert es

```mermaid
flowchart LR
    C["Anonymer Client"] -->|"HTTPS POST /tsa"| S["Yeti.TimeStamping.Server<br/>Erstellt und prueft die Signatur"]
    T["Vertrauenswuerdige NTP-/NTS-Quellen"] -->|"Parallele Messungen"| M["Yeti.TimeStamping.ClockMonitor"]
    M -->|"Atomar schreiben"| A["Lokale clock-attestation.json"]
    A -->|"Lesen und pruefen"| S
    S -->|"Lokal gepruefte RFC-3161-Antwort"| C
```

| Komponente | Aufgabe und Grenze |
|---|---|
| `Yeti.TimeStamping.Server` | Prueft Anfragen, Attestation und TSA-Zertifikat; erstellt und verifiziert CMS-Signaturen im Serverdienst |
| `Yeti.TimeStamping.ClockMonitor` | Misst die UTC-Uhr desselben Hosts; attestiert nur akzeptable Messungen/Quorums |

Beide installierten Dienste laufen als `NT AUTHORITY\LocalService`, mit automatischem Start und Wiederanlauf bei Fehlern.
Dienstspezifische SIDs trennen die Rechte: Nur der Monitor schreibt Attestationen, nur die Server-SID erhaelt privaten Schluesselzugriff.
Der Server haengt vom Monitor ab.
Die [Repository-Struktur](code-map.md#repository-layout) beschreibt Dateizustaendigkeiten und Laufzeitablaeufe.

## 5. Voraussetzungen

- [ ] Windows auf x64 oder ARM64.
- [ ] Ein [TSA-Zertifikat](#8-zertifikate-und-schluesselzugriff) fuer die Zeitstempelsignatur.
- [ ] Ein TLS-Zertifikat fuer HTTPS.
- [ ] Eine eigene, eindeutige Policy-OID, vorzugsweise als Unter-OID einer deiner Organisation von der IANA zugeteilten **Private Enterprise Number (PEN)**, z. B. `1.3.6.1.4.1.<PEN>.<Policy>`.
- [ ] Eingerichtete **Windows-Zeitsynchronisierung**, unabhaengig von `Yeti.TimeStamping.ClockMonitor`.

Self-contained Pakete benoetigen auf dem Ziel **kein SDK, keinen Compiler, NuGet-Zugriff, OpenSSL oder separat installierte .NET-Runtimes**.
Die Installation selbst laedt nichts herunter; Zeitmessungen und Zertifikats-/Netzwerkabhaengigkeiten benoetigen weiterhin passende Verbindungen.
Quellcode-Build und Entwicklungswerkzeuge stehen unter [Entwicklungsvoraussetzungen](developer.md#prerequisites).

## 6. Installation

<a id="beide-windows-dienste-automatisch-installieren-oder-aktualisieren"></a>

1. Lade das zu deiner Architektur passende Paket unter [Releases](https://github.com/Kili69/yeti-time-stamping/releases) herunter:
   `yeti-time-stamping-win-x64.zip` oder `yeti-time-stamping-win-arm64.zip`.
   Die ersten Pakete sind noch nicht veroeffentlicht.
2. Entpacke das gesamte ZIP, beispielsweise nach `C:\Packages\yeti-time-stamping`.
   Es enthaelt `Install-YetiTsa.ps1`, `README.md`, `LICENSE`, `Server` und `ClockMonitor` mit Laufzeiten, Webdateien und JSON-Vorlagen.
   Zertifikate und private Schluessel sind nie enthalten.
3. Stelle die Zertifikate bereit und pruefe die Zeitquellen. Oeffne eine **administrative PowerShell** und lies die Hilfe:

   ```powershell
   Set-Location C:\Packages\yeti-time-stamping
   Get-Help .\Install-YetiTsa.ps1 -Full
   ```

4. Pruefe eine Neuinstallation ohne Aenderungen. Ersetze die Beispiel-OID durch deine eigene:

   ```powershell
   .\Install-YetiTsa.ps1 -WhatIf -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1'
   ```

5. Installiere mit denselben geprueften Einstellungen:

   ```powershell
   .\Install-YetiTsa.ps1 -NonInteractive `
       -PolicyOid '1.3.6.1.4.1.55555.1' `
       -InstallDirectory 'C:\Program Files\yeti-time-stamping' -Port 443
   ```

   Ohne `-NonInteractive` werden Zertifikate bestaetigt sowie Verzeichnisse, Port und Quellen abgefragt.
   Der Installer wartet auf eine gueltige Attestation und prueft Listener und TSA-Zertifikatszugriff im Dienstkontext.
6. Verifiziere einen echten Zeitstempel extern mit den [Schnellstartbefehlen](#3-schnellstart).
   Pruefe das Windows-Ereignisprotokoll **Anwendung** fuer beide Dienstnamen.

> [!TIP]
> `-WhatIf` prueft Voraussetzungen ohne Aenderungen an Dateien, Diensten, Ereignisquellen oder ACLs.
> Administratorrechte, ein publiziertes Paket und zugreifbare private Zertifikatsschluessel bleiben erforderlich.

Der [Installer](tools/Install-YetiTsa.ps1) unterstuetzt diese Neuinstallationsparameter:

| Parameter | Beschreibung | Standard |
|---|---|---|
| `-PolicyOid` | Eigene TSA-Policy; bei unbeaufsichtigter Neuinstallation Pflicht | Interaktiv kann ein gueltiger Paketwert erhalten bleiben |
| `-TsaCertificateThumbprint` | Explizites TSA-Zertifikat; Kompatibilitaetsaliase `-CertificateThumbprint` und `-Thumbprint` | Geeignetes, im Maschinenkontext vertrauenswuerdiges Zertifikat mit spaetestem `NotAfter` |
| `-TlsCertificateThumbprint` | Separates HTTPS-Zertifikat | Interaktive Auswahl; unbeaufsichtigt spaetestes geeignetes `NotAfter` |
| `-InstallDirectory` | Neues lokales Programmverzeichnis | `%ProgramFiles%\yeti-time-stamping` |
| `-DataDirectory` | Neues, nicht ueberlappendes lokales Verzeichnis fuer Attestation und Standardlogs | `%ProgramData%\yeti-time-stamping` |
| `-ProgramDirectory` | Publizierte Quelle mit beiden Komponenten | Installer-Verzeichnis |
| `-Port` | Listener-Port; Alias `-HttpsPort` | HTTPS 443; HTTP 80 |
| `-Http` | Ausdruecklich HTTP statt HTTPS, kein zusaetzlicher Listener | Aus |
| `-AllowedHosts` | HTTP-Hostfilter, durch Semikolon getrennt; keine Firewallregel | `*` |
| `-NtpServer` / `-NtsServer` | Quellenlisten; `@()` deaktiviert das Protokoll | Jeweils `ptbtime1.ptb.de` bis `ptbtime4.ptb.de` |
| `-NtpPort` / `-NtsPort` | NTP-UDP- / NTS-KE-TCP-Port | 123 / 4460 |
| `-MinimumSources` / `-MinimumNtsSources` | Uebereinstimmende Quellen / erforderlicher NTS-Anteil | 2 / 0 |
| `-NonInteractive` | Keine Rueckfragen oder Bestaetigungen | Aus |
| `-WhatIf` | Ohne Aenderungen pruefen und anzeigen | Aus |

Thumbprints sind auch unbeaufsichtigt optional. Eine ungueltige explizite Auswahl fuehrt zum Abbruch statt zu einer Ersatzwahl.
Der Installer verwendet englische Eingaben/Hilfe und trennt **TSA-Signatur** klar
von der **TLS-/HTTPS-Zertifikatsauswahl**. TSA-Kandidaten muessen die Kettenpruefung
im Maschinenkontext einschliesslich Zeitstempelzweck und Sperrpruefung bestehen.
Nicht vertrauenswuerdige Kandidaten werden mit Thumbprint und Kettenstatus
uebersprungen; eine explizite Auswahl wird abgewiesen. Verifizierte CA-Zertifikate
gehoeren in die Stamm-/Zwischenzertifizierungsstellenspeicher des Computers;
erforderliche CRL-/OCSP-Endpunkte muessen erreichbar sein.
Der Installer importiert keine Vertrauensanker und umgeht keine Prueffehler.
Die OID-Pruefung bestaetigt nur die Syntax, nicht die Zuteilung: mindestens zwei Dezimalkomponenten ohne Vorzeichen, Leerzeichen oder fuehrende Nullen; erste Komponente 0, 1 oder 2, zweite bei 0/1 hoechstens 39.
Der installierte Listener verwendet wie die Quellvorlage `ListenAddress: "*"` fuer alle verfuegbaren IPv4-/IPv6-Adressen.
Installation und Updates setzen Beschreibungen fuer beide Dienste und pflegen die
Windows-Firewallregel `Yeti.TimeStamping.Server.Inbound`: eingehendes TCP auf dem
konfigurierten Port, beschraenkt auf TSA-Programm/Dienst, auf allen Netzwerkprofilen.
Schraenke Quelladressen/Profile bei Bedarf ein; Updates setzen das Profil auf alle zurueck.
Domaenenrichtlinien oder vorgeschaltete Firewalls koennen den Zugriff weiterhin
blockieren. Zertifikatsvertrauen und W32Time werden nicht eingerichtet.

Ersetze fuer eigene Quellen die reservierten Beispielhosts durch tatsaechliche vertrauenswuerdige Quellen:

```powershell
.\Install-YetiTsa.ps1 -NonInteractive -PolicyOid '1.3.6.1.4.1.55555.1' `
    -NtpServer 'ntp.example.test' `
    -NtsServer 'nts.example.test','backup-nts.example.test' `
    -MinimumSources 2 -MinimumNtsSources 1
```

`-NtpServer @()` waehlt ausschliesslich NTS, `-NtsServer @()` ausschliesslich NTP.
Interaktive Quellenlisten sind kommagetrennt; `-` deaktiviert eine Protokollgruppe.
Ports gelten je Protokollliste; unterschiedliche Quellenports koennen danach in der Monitor-JSON gesetzt werden.
Fuer ausdrueckliches HTTP im geschuetzten Netz verwende `-Http -Port 8080`; TLS entfaellt, das TSA-Zertifikat bleibt Pflicht.

Vorhandene Zielverzeichnisse und belegte Listener-Ports verhindern eine Neuinstallation.
Bei Fehlern werden neue Dienste/Ereignisquellen und Schluessel-ACL-Aenderungen zurueckgenommen; Dateien bleiben zur Pruefung erhalten, Ruecknahmefehler werden gemeldet.
Frameworkabhaengig publizierte Programme werden ebenfalls unterstuetzt, benoetigen aber installierte .NET-10-/ASP.NET-Core-Runtimes; der Installer prueft sie.
Fuer vorhandene Dienste gilt [Aktualisierung](developer.md#update), nicht der Neuinstallationsparametersatz.

### Deinstallation

Fuehre das Installationsskript als Administrator aus; publizierte Programme sind nicht erforderlich:

```powershell
.\Install-YetiTsa.ps1 -Uninstall -WhatIf
.\Install-YetiTsa.ps1 -Uninstall
```

> [!CAUTION]
> Die Deinstallation loescht beide Dienste, Programme, Konfiguration,
> Attestationsdaten, Logverzeichnisse und Update-Backups endgueltig. Auch die
> verwaltete Firewallregel, Ereignisquellen und privaten Schluesselrechte der
> Server-SID werden entfernt. Zertifikate, private Schluessel und vorhandene
> Eintraege im Anwendungsereignisprotokoll bleiben erhalten.

Pruefe die angezeigten Pfade und bestaetige mit `YES`. `-NonInteractive` ueberspringt
diese Bestaetigung. Die Pfade stammen aus Dienstregistrierung und installierter
Konfiguration; Installationsparameter wie `-Port` oder `-DataDirectory` sind nicht erlaubt.
Wurden die Dienste bereits entfernt, gib das urspruengliche `-InstallDirectory` an.
Die installierte Konfiguration muss noch existieren; bei fehlenden Zertifikaten
wird ausdruecklich vor nicht bereinigbaren Schluesselrechten gewarnt.
Geschuetzte Verzeichnisse, Git-Repositories und Baeume mit Junctions/Symlinks werden abgelehnt.
Loeschungen werden nicht zurueckgenommen; pruefe bei Fehlern verbliebene Pfade vor einem erneuten Lauf.

<details>
<summary><b>Clock-Monitor manuell als Dienst registrieren</b></summary>

Bevorzuge den obigen Installer fuer abgestimmte Dienst- und Schluesselrechte.
Kopiere fuer eine manuelle Monitorinstallation publizierte Dateien nach `C:\Services\Yeti.TimeStamping.ClockMonitor`, bearbeite dessen JSON und erstelle/schuetze das lokale Attestationsverzeichnis selbst.
Stimme Server-/Monitorpfade ab; Monitor erhaelt Schreib-, Server nur Leserechte.
Erstelle ein eigenes geschuetztes Logverzeichnis mit Schreibrechten fuer den Monitor.
Bei frameworkabhaengiger Ausgabe muss die erforderliche Runtime installiert sein.
Fuehre danach in einer administrativen PowerShell aus:

```powershell
if (-not [System.Diagnostics.EventLog]::SourceExists('Yeti.TimeStamping.ClockMonitor')) {
    [System.Diagnostics.EventLog]::CreateEventSource('Yeti.TimeStamping.ClockMonitor', 'Application')
}
sc.exe create Yeti.TimeStamping.ClockMonitor binPath= '"C:\Services\Yeti.TimeStamping.ClockMonitor\Yeti.TimeStamping.ClockMonitor.exe"' start= auto obj= 'NT AUTHORITY\LocalService'
sc.exe failure Yeti.TimeStamping.ClockMonitor reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe start Yeti.TimeStamping.ClockMonitor
sc.exe query Yeti.TimeStamping.ClockMonitor
```

Richte vor dem Start Konfigurations-/Dateirechte und DNS-/UDP-/NTS-Zugriff ein.
Dies registriert nur den Monitor und ist keine vollstaendige Serverinstallation.
Konsolenentwicklung und Quellcode-Build stehen unter [Clock monitor](developer.md#clock-monitor).

</details>

## 7. Konfiguration

Anwendungswerte stammen **ausschliesslich aus der verpflichtenden `appsettings.json`** des jeweiligen Prozesses:
`Server\appsettings.json` und `ClockMonitor\appsettings.json` im Installationsverzeichnis.
Der Server verwendet seinen Content-Root, als Dienst das EXE-Verzeichnis; der Monitor immer sein EXE-Verzeichnis.
Fehlende oder ungueltige JSON-Dateien verhindern den Start. **Starte den betroffenen Dienst nach jeder Aenderung neu**; Live-Reload ist deaktiviert.

Umgebungsvariablen, User Secrets, Kommandozeilenwerte und `appsettings.*.json` ueberschreiben diese Werte nicht.
Die Hostumgebung, etwa `ASPNETCORE_ENVIRONMENT`, bleibt Aufgabe des .NET-Hosts.
Beschraenke Schreibzugriffe auf berechtigte Betreiber und Dienste auf die benoetigten Rechte; keine Geheimnisse oder privaten Schluessel ins Repository.

| # | Schritt | Wo | Pflicht |
|---|---|---|---|
| 1 | TSA-Zertifikat und Policy setzen | Server `Timestamping` | Ja |
| 2 | Protokoll, Port, Adresse, TLS-Zertifikat und Hosts waehlen | Server `WebServer` / `AllowedHosts` | Ja; TLS nur fuer HTTPS |
| 3 | Absolute Attestationspfade abstimmen | Server `Timestamping` / Monitor `ClockMonitor` | Ja |
| 4 | Quellen, Quorum und Messgrenzen waehlen | Monitor `ClockMonitor` | Ja |
| 5 | Maximalalter an Intervall/Timeouts anpassen und ACLs beschraenken | Beide Prozesse und lokale Verzeichnisse | Ja |
| 6 | Sperren und Limits pruefen, neu starten und extern verifizieren | Server und Betriebskontrollen | Vor Freigabe |

Die [Servervorlage](src/Yeti.TimeStamping.Server/appsettings.json) enthaelt diese Werte.
Doppelpunkte bezeichnen verschachtelte JSON-Objekte; Backslashes in JSON-Pfaden als `\\` schreiben.

| JSON-Schluessel | Bedeutung und Standard |
|---|---|
| `Timestamping:CertificateThumbprint` | In der Vorlage leer; 40 Hexzeichen ohne Leerzeichen konfigurieren. SHA-1 dient der Auswahl, nicht der Signatur |
| `Timestamping:CertificateStoreName` | Zertifikatsspeicher; `My` |
| `Timestamping:CertificateStoreLocation` | `LocalMachine`, auch in Quellvorlage und Installer; mit Schluesselberechtigung fuer `LocalService` geeignet |
| `Timestamping:PolicyOid` | Eigene Policy-OID; kein verwendbarer Produktivstandard |
| `Timestamping:ClockAttestationPath` | Absoluter lokaler Pfad wie beim Monitor |
| `Timestamping:ClockAttestationMaxAgeSeconds` | Maximalalter; 60 Sekunden |
| `Timestamping:MaximumClockOffsetMilliseconds` | Maximaler absoluter Versatz; 500 ms |
| `Timestamping:RequestsPerMinute` | Globales `/tsa`-Limit je Instanz; 60 |
| `Timestamping:ClientRequestIntervalSeconds` | Wartezeit nach Abschluss einer zugelassenen Anfrage; 10 Sekunden |
| `Timestamping:BannedIpAddressesOrRanges` | IPv4-/IPv6-Adressen oder kanonische CIDR-Netze; leere Liste |
| `WebServer:Protocol` | Genau ein `https`- (Standard) oder ausdruecklicher `http`-Listener |
| `WebServer:Port` | 1-65535; ohne Angabe HTTPS 443 / HTTP 80; Quellvorlage explizit 7102 |
| `WebServer:ListenAddress` | Standard `*`: alle verfuegbaren IPv4-/IPv6-Schnittstellen; eine konkrete IP beschraenkt die Bindung |
| `WebServer:CertificateThumbprint` | Standard leer; optionale TLS-Auswahl in `LocalMachine\My`, sonst spaetestes geeignetes `NotAfter` |
| `AllowedHosts` | Akzeptierte Hostnamen, semikolongetrennt; Standard `*` erlaubt jeden Host-Header, nicht nur vertrauenswuerdige Clients |

### Protokollierung

Beide Windows-Dienste schreiben **Information, Warning, Error und Critical** nach
**Windows-Protokolle > Anwendung**, mit `Yeti.TimeStamping.Server` beziehungsweise
`Yeti.TimeStamping.ClockMonitor` als Ereignisquelle. Der Installer registriert diese Quellen.
Konsolenstarts schreiben keine Windows-Ereignisse.

Zusaetzlich schreiben beide Dienste **Debug und hoeher** in UTF-8-Dateien,
einschliesslich UTC-Zeitstempel, Kategorien und Fehlerdetails:

| Dienst | Standard fuer `Logging:File:Path` |
|---|---|
| Server | `%ProgramData%\yeti-time-stamping\Logs\Server\server.log` |
| Clock-Monitor | `%ProgramData%\yeti-time-stamping\Logs\ClockMonitor\clock-monitor.log` |

Die aktive `.log` wird niemals groesser als **1 MiB (1.048.576 Bytes)**. Vor einer
Ueberschreitung wird ihr Inhalt in denselben Dateinamen mit der Erweiterung `.save`
kopiert, eine bisherige Sicherung ueberschrieben und die aktive Datei geleert.
Ein einzelner uebergrosser Eintrag wird an UTF-8-Zeichengrenzen aufgeteilt.
Erhalten bleiben nur die aktuelle Datei und eine Sicherung; dies ist Diagnoseprotokollierung,
kein dauerhaftes Auditarchiv.

`Logging:File:Path` in der bestehenden `appsettings.json` jedes Dienstes legt einen
absoluten lokalen `.log`-Pfad fest. Danach ist ein Neustart erforderlich.
Umgebungsvariablen innerhalb dieses Pfades werden expandiert. Beispiel fuer das
bestehende `Logging`-Objekt des Servers:

```json
"File": {
  "Path": "D:\\YetiLogs\\Server\\server.log",
  "LogLevel": {
    "Default": "Debug"
  }
}
```

Jeder Dienst benoetigt ein eigenes dediziertes Verzeichnis. Der Installer richtet
geschuetzte Verzeichnisse ein und gibt nur der jeweiligen Dienst-SID Schreibrechte;
der Server behaelt ausschliesslich Lesezugriff auf die Attestation.
Bei Neuinstallationen verschiebt `-DataDirectory` auch die Standard-Logunterverzeichnisse;
ausdruecklich angepasste Logpfade bleiben erhalten. Bei manuellen Pfadaenderungen
muessen Verzeichnis und ACLs vor dem Neustart bereitstehen.
Ungueltige Pfade sowie Schreib-/Rotationsfehler werden gemeldet statt Logs still zu verwerfen.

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

Sperren gelten fuer den gesamten Server einschliesslich Startseite und Health-Endpunkt; HTTP 403 erfolgt vor dem globalen Limit.
CIDR-Eintraege muessen die Netzwerkadresse angeben, etwa `192.0.2.0/24` statt `192.0.2.5/24`; ungueltige Eintraege verhindern den Start.
IPv4-mapped IPv6-Quelladressen werden als IPv4 behandelt.

Client-Identitaet ist die **Quell-IP der direkten Verbindung** (IPv6-Clients werden pro /64 erfasst), nicht `Forwarded` oder `X-Forwarded-For`.
Clients hinter derselben NAT-Adresse teilen sich die Wartezeit. Vertrauenswuerdige Proxybehandlung ist nicht automatisch aktiviert.
Pro IP darf nur eine zugelassene `/tsa`-Anfrage gleichzeitig laufen; nach Abschluss beginnt die Wartezeit, auch bei Protokoll-, Transport- oder Signaturfehlern.
HTTP 429 enthaelt `Retry-After`; abgewiesene Wiederholungen verlaengern die Wartezeit nicht, es gibt keine Warteschlange.
Die Zeitmessung verwendet eine monotone Uhr.

IP-Zustaende bleiben im Arbeitsspeicher, maximal 10.000 Eintraege; abgelaufene inaktive Eintraege werden bei Bedarf entfernt.
Bei voller Kapazitaet wird die aelteste abgeschlossene Wartezeit verdraengt; neue Clients erhalten HTTP 503 nur, wenn alle Eintraege laufende Anfragen sind. Neustarts loeschen Wartezeiten, nicht Datei-Sperren.
Das globale Minutenlimit gilt zusaetzlich und pro Instanz und wird nur fuer validierte Anfragen belastet, die zum Signieren gelangen; diese Regeln ersetzen keinen vorgeschalteten oder verteilten DDoS-Schutz.

### Clock-Monitor konfigurieren

Bearbeite die [Monitorvorlage](src/Yeti.TimeStamping.ClockMonitor/appsettings.json), im Betrieb neben der Monitor-EXE.
Die Vorlage verwendet `ptbtime1.ptb.de` bis `ptbtime4.ptb.de` fuer NTP und NTS; pruefe die [PTB-Dienstinformationen](https://time.ptb.de/) und bestaetige oder ersetze die Quellen bewusst.
Ohne gueltige Quelle scheitert der Start; es gibt keine erfundene Ersatzmessung.

| Schluessel unter `ClockMonitor` | Bedeutung und Standard |
|---|---|
| `NtpServer` / `NtpPort` | Bisherige NTP-Einzelquelle / UDP-Port 123; nur ohne Eintraege in `Sources` |
| `Sources` | Bis zu 16 unterschiedliche Protokoll-/Host-Kombinationen; nichtleere Liste ersetzt Einzelquelle vollstaendig |
| `Sources[].Protocol` / `Sources[].Server` | `ntp` oder `nts` und Hostname/IP; NTS verwendet den TLS-authentifizierten NTS-KE-Host |
| `Sources[].Port` | Optional; NTP-UDP 123 oder NTS-KE-TCP 4460; NTS handelt seinen UDP-Endpunkt aus |
| `MinimumSources` | Uebereinstimmende erfolgreiche Quellen; 2 |
| `MinimumNtsSources` | Erforderlicher NTS-Anteil; 0, also kein NTS-Zwang |
| `AttestationPath` | Absoluter lokaler Dateipfad wie beim Server |
| `IntervalSeconds` | Pause nach einer Pruefung; 15 Sekunden, erlaubt 5-30 |
| `TimeoutSeconds` | Gesamter Vorgang je Quelle mit DNS/TLS/UDP; 3 Sekunden |
| `MaximumClockOffsetMilliseconds` | Absoluter Versatz einschliesslich Unsicherheit; 500 ms |
| `MaximumRoundTripMilliseconds` | Netzwerk-Roundtrip ohne Serververarbeitung; 100 ms |
| `MaximumRootDistanceMilliseconds` | Unsicherheitsgrenze aus Root-Delay/-Dispersion und Netzwerk; 100 ms |

Quellen werden parallel geprueft. Erfolgreiche Offset-Intervalle einschliesslich Root-Distance muessen einen eindeutigen gemeinsamen Quorum-Bereich bilden.
Dessen Mitte/Halbbreite ergeben Versatz/Unsicherheit; getrennte ausreichende Quorums werden abgelehnt.
Der aelteste beteiligte Messzeitpunkt bestimmt das Attestationsalter.
Das Server-Maximalalter muss bei parallelen Quellen mindestens `IntervalSeconds + 2 * TimeoutSeconds`, bei einer Einzelquelle `IntervalSeconds + TimeoutSeconds` abdecken; der Installer prueft diese Untergrenze.
Unmoegliche Quorums und doppelte Protokoll-/Host-Paare verhindern den Start; Ausreisser und Fehler werden einzeln protokolliert.

> [!WARNING]
> Der Standard verlangt zwei passende Abfragen, **nicht zwei unabhaengige Uhren**: NTP und NTS desselben Hosts zaehlen separat.
> Acht Standardabfragen betreffen vier Hosts; ein reines NTP-Quorum reicht aus.
> Waehle unabhaengige Betreiber/Netze und setze `MinimumNtsSources` auf mindestens `1`, wenn Authentifizierung Pflicht sein soll.

Zwei NTP-Quellen, zwei NTS-Quellen oder ein gemischtes Paar koennen das Standardquorum erfuellen.
Setze fuer eine einzelne NTS-Quelle `MinimumSources` auf `1`.
Eine leere/fehlende `Sources`-Liste verwendet bisherigen Einzel-NTP-Betrieb; Quorumwerte gelten dort nicht.

<details>
<summary><b>Messpruefungen und NTS-Verhalten</b></summary>

Messungen pruefen NTP-Version/Servermodus, Stratum, Anfragezuordnung, Zeitstempel, Roundtrip und Unsicherheit.
Unsynchronisierte Quellen, angekuendigte Schaltsekunden und Uhrspruenge ueber 10 ms waehrend der Abfrage werden abgelehnt.
Klassisches NTP v3/v4 akzeptiert nur 48-Byte-Antworten und ist **nicht kryptografisch authentifiziert**; MACs und beliebige Erweiterungen werden nicht unterstuetzt.
Verwende es nur im abgesicherten Netz.

NTS implementiert [RFC 8915](https://www.rfc-editor.org/rfc/rfc8915): TLS 1.3 mit ALPN `ntske/1`, TLS-Exporter-Schluessel, AES-SIV-CMAC-256, zufaellige 32-Byte-Anfrage-IDs, authentifiziertes NTPv4 und erneuerte Cookies.
Unauthentifizierte/wiederholte Antworten und ungueltige TLS-Zertifikate zaehlen nie als NTS; eine NTS-Quelle wechselt nicht stillschweigend auf NTP.
Andere konfigurierte NTP-Quellen koennen weiter das Quorum bilden, solange `MinimumNtsSources` dies nicht verhindert.

Das NTS-KE-Zertifikat muss zum Host passen, zeitlich gueltig und fuer Server Authentication geeignet sein.
Vertrauen stammt aus dem Betriebssystem-Zertifikatsspeicher des Dienstkontos; Server muessen Zwischenzertifikate mitsenden.
Automatische Zertifikatsdownloads und Online-Sperrpruefungen sind zur zeitlichen Begrenzung deaktiviert; kompromittierte Zertifikate muessen betrieblich gesperrt werden.
Die Host-Uhr muss fuer TLS bereits hinreichend korrekt sein; Gueltigkeitspruefungen werden nicht umgangen.
NTS authentifiziert die Quelle, nicht ihre korrekte Uhr oder Schutz gegen Netzwerkverzoegerungen.

Schluessel/Cookies bleiben im Arbeitsspeicher und werden beim Beenden verworfen.
Erfolgreiche Abfragen erneuern Cookies ohne neue TLS-Verbindung.
Nach Fehlern verwendet NTS-KE exponentielle Wartezeiten: mindestens 10 Sekunden, Faktor 1,5, maximal 5 Tage.
Erlaube DNS, NTP-UDP, NTS-KE-TCP und den ausgehandelten UDP-Endpunkt im Netzwerk.

</details>

Der Monitor flusht eine temporaere Datei im selben Verzeichnis und ersetzt die Attestation atomar.
Er entfernt vorhandene Attestationen beim Start, bei Mess-/Schreibfehlern und beim kontrollierten Stoppen.
Schlaegt das Entfernen fehl, wird ein kritischer Fehler protokolliert und die Verarbeitung beendet; ein Absturz kann eine Datei hinterlassen, die der Server nach Ablauf des Maximalalters ablehnt.
Waehle Alters-/Versatzgrenzen nicht lockerer als betrieblich erforderlich.
Nur ein Schreiber darf einen Attestationspfad besitzen; seine `.lock`-Datei bleibt nach dem Stoppen bestehen, ist dann aber nicht mehr gesperrt.
Loesche diese Sperrdatei nicht waehrend des Betriebs.

## 8. Zertifikate und Schluesselzugriff

### TSA-Signaturzertifikat

Die [TSA-Zertifikatsanleitung](readme-tsa-certificates-de.md) beschreibt die
Beantragung bei Standalone- und Enterprise-AD-CS mit Maschinenschluessel in `LocalMachine\My`.

1. Erzeuge auf dem Zielhost einen dedizierten RSA-Schluessel mit mindestens 2048 Bit, vorzugsweise 3072, nach Moeglichkeit nicht exportierbar.
   Uebergib den CSR an deine CA und verknuepfe das ausgestellte Zertifikat mit dem lokalen privaten Schluessel.
2. Verlange genau **eine kritische EKU**, `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`), `KeyUsage` mit `digitalSignature` und ein Nicht-CA-Zertifikat.
   Allgemeine TLS-Zertifikate, zusaetzliche EKUs und nichtkritische Zeitstempel-EKUs werden abgewiesen.
3. Bevorzuge fuer Dienste `LocalMachine\My`. Gib der Server-Dienst-SID Zugriff auf den privaten Schluessel.
   `CurrentUser` meint das laufende Dienstkonto, nicht den angemeldeten Administrator.
   Der Installer unterstuetzt CNG-Schluessel des Microsoft Software Key Storage Providers und dateibasierte RSA-CSP-Schluessel.
   Automatische ACLs fuer Hardware-/HSM-/andere Provider werden abgewiesen; solche Bereitstellungen muessen separat providerseitig vorbereitet werden.
4. Konfiguriere den expliziten Thumbprint und deine Policy-OID. Es gibt keine Ersatzwahl fuer das TSA-Zertifikat.
   Fehlende/ungueltige Zertifikate, unzugreifbare Schluessel oder fehlende private RSA-Schluessel blockieren die Ausstellung; Zugriffsfehler werden protokolliert.
5. Veroeffentliche Kette und Vertrauensanker separat. Mit `certReq=true` enthaelt die Antwort das TSA-Blattzertifikat, nicht automatisch die gesamte CA-Kette.

Das Zertifikat wird pro Prozess gecacht; seine Gueltigkeit wird vor jeder Signatur geprueft.
Pruefe bei Rotation den Ersatz, aktualisiere Thumbprint/Rechte und starte Instanzen neu.
Entfernen aus dem Speicher entzieht einem laufenden Prozess allein keinen bereits geoeffneten Schluessel.
Stoppe bei Kompromittierung den Dienst und sperre den Schluesselzugriff. Eine unabhaengige CA-Sperrpruefung ist nicht implementiert.
Nicht-Exportierbarkeit muss bei der Schluesselerstellung und durch den Provider abgesichert werden, nicht durch diese Anwendung.
Der selbstsignierte Test-Signer existiert nur im Testprojekt und ist nicht produktiv registriert.

### HTTPS-Zertifikat

TLS- und TSA-Zertifikate sind getrennte Identitaeten.
HTTPS verwendet ein aktuell gueltiges Nicht-CA-Zertifikat aus `LocalMachine\My` mit privatem Schluessel und Server-Authentication-EKU; unterstuetzt werden RSA ab 2048 oder ECDSA ab 256 Bit.
SAN/DNS-Name und Kette muessen zu Adresse und Clientvertrauen passen.
Ohne expliziten TLS-Thumbprint waehlt der Dienst das geeignete Zertifikat mit spaetestem `NotAfter`.
Eine ungueltige explizite Auswahl oder ein unzugreifbarer ausgewaehlter Schluessel verhindert den Start: kein Zertifikats- oder HTTP-Fallback.

Die Auswahl erfolgt beim Start. Gib nach Rotation der Server-SID Zugriff auf den neuen Schluessel und starte neu; der laufende Dienst aendert keine Schluessel-ACLs.
Der Installer schreibt seine TSA-/TLS-Auswahl in die entsprechenden JSON-Abschnitte.
Leere den TLS-Thumbprint nur bei bewusst gewuenschter automatischer Auswahl und vorbereiteten Rechten.
Fuer ausdrueckliches HTTP setze `WebServer.Protocol` auf `http` und konfiguriere den Port; es gibt keinen zweiten Listener oder Redirect.
Alte `Kestrel:Endpoints`, `Kestrel:Certificates` und `Tls:CertificateThumbprint` muessen auf `WebServer` umgestellt werden.

## 9. Verlaessliche Uhrzeit

Der Monitor **misst die Host-Uhr; er stellt sie nicht und konfiguriert W32Time nicht**.
Eine Messung belegt den beobachteten Versatz, nicht W32Times internen Zustand oder dessen konfigurierte Quelle.
Betreibe beide Prozesse auf demselben Host und richte dessen vertrauenswuerdige Synchronisation unabhaengig ein.
Erzeuge niemals Attestationen mit einem Timer, der nur die aktuelle Zeit schreibt.

Die lokale Uebergabe hat dieses Schema; der historische Zeitpunkt ist nur ein Beispiel, keine verwendbare Attestation:

```json
{
  "CheckedAtUtc": "2026-11-11T12:00:00Z",
  "OffsetMilliseconds": 12.5
}
```

Ein positiver Versatz bedeutet, dass die Host-Uhr vorgeht.
Fehlende Felder, Zukunftszeit, veraltete Messung oder zu hoher Versatz fuehren zu `timeNotAvailable`.
Nur der Monitor darf schreiben; der Server braucht ausschliesslich Leserechte.

## 10. Client-Nutzung und Protokoll

Der [Schnellstart](#3-schnellstart) zeigt die unabhaengige OpenSSL-Pruefung.
Ein bereits Authenticode-signiertes PowerShell-Skript kann mit SignTool aus dem Windows SDK nachtraeglich zeitgestempelt werden, ohne es auszufuehren:

```powershell
signtool timestamp /tr https://tsa.example.test/tsa /td SHA256 script.signed.ps1
signtool verify /pa /v script.signed.ps1
Get-AuthenticodeSignature -LiteralPath .\script.signed.ps1 | Format-List Status, SignerCertificate, TimeStamperCertificate
```

Sichere vor einer Signaturaenderung das Original und stelle Clientvertrauen in die TSA-Kette sicher.
Konfiguriere fuer einen reinen Loopback-HTTP-Test ausdruecklich `WebServer.Protocol: "http"`, `WebServer.Port: 5167` und `WebServer.ListenAddress: "127.0.0.1"`; verwende danach `http://localhost:5167/tsa`.
Dieser Listener ist standardmaessig nicht aktiv und keine Empfehlung fuer externes HTTP.

- Imprints: SHA-256/384/512; CMS-Signatur: RSA PKCS#1 v1.5 / SHA-256.
- Strenge Pruefung von Version, vollstaendiger Dekodierung, Hashlaenge, Policy und Erweiterungen; alle unbekannten Erweiterungen werden abgelehnt, auch nichtkritische. Nonce und `certReq` werden beachtet.
- Protokollablehnung: DER-`TimeStampResp`, Status `rejection`, passendes `failInfo`, kein Token, HTTP 200 und `application/timestamp-reply`.
- Transportfehler sind keine Zeitstempelantworten: HTTP 413 ueber 16 KiB, 415 bei falschem Content-Type, 429 bei Limit/Wartezeit, 403 bei IP-Sperre und 503 bei ausgeschoepften IP-Zustaenden.
- `genTime` ist UTC mit Millisekundenaufloesung. Es gibt keine `accuracy`-Garantie oder Zusicherung von `ordering=true`.
- Positive zufaellige Seriennummern haben bis zu 160 Bit; Eindeutigkeit ist probabilistisch. Strenge globale Sequenzen erfordern vor Produktivbetrieb einen transaktionalen instanzuebergreifenden Seriennummernspeicher.
- `/health/live` belegt nur Prozesslebendigkeit. Ueberwache Zeitquellen, Zertifikate und Schluesselzugriff und verifiziere echte Anfragen extern fuer Betriebsbereitschaft.

## 11. Fehlerbehebung

| Symptom | Wahrscheinliche Ursache | Massnahme |
|---|---|---|
| HTTP 200 ohne Token | RFC-3161-Ablehnung | `response.tsr` mit `openssl ts -reply -text` dekodieren; Status/`failInfo` pruefen |
| `timeNotAvailable` | Fehlende, alte, zukuenftige oder unzulaessige Attestation | Monitorereignisse, Quellenerreichbarkeit/Quorum, Pfad, ACLs und Hostsynchronisation pruefen |
| Monitor beendet Verarbeitung | Attestation kann nicht entfernt werden oder Schreibsperre ist belegt | Verzeichnisrechte korrigieren; konkurrierende Schreiber stoppen; keine aktive Sperre entfernen |
| HTTPS startet nicht | Fehlendes/ungeeignetes TLS-Zertifikat oder unzugreifbarer Schluessel | `LocalMachine\My`, EKU, Gueltigkeit, Thumbprint und Server-SID-Rechte pruefen |
| TCP-Verbindung zum TSA-Port scheitert | Fehlender Listener, lokale/Domaenen-Firewallrichtlinie oder vorgeschalteter Filter | Lokal `Get-NetTCPConnection -State Listen -LocalPort 443` pruefen (Port anpassen); `Get-NetFirewallRule -Name Yeti.TimeStamping.Server.Inbound` und Netzrichtlinien kontrollieren; Altinstallationen benoetigen den aktualisierten Installer |
| Signatur scheitert | TSA-EKU/Schluessel/Policy ungueltig, abgelaufen oder unzugreifbar | Dedizierte Zertifikatsregeln, OID und Serverereignisse pruefen; nach Rotation neu starten |
| HTTP 403 / 429 / 503 | IP-Sperre / Wartezeit oder globales Limit / volle IP-Zustaende | Direkte Quell-IP, kanonische CIDRs, `Retry-After` und vorgeschaltete Limits pruefen |
| Einstellungen scheinbar ignoriert | Falsche JSON-Datei oder nicht unterstuetzte Ueberschreibung | Bereitgestellte `appsettings.json` des Prozesses bearbeiten und neu starten |
| Unbeaufsichtigte Neuinstallation lehnt OID ab | `-PolicyOid` fehlt oder ist ungueltig | Eigene gueltige Policy angeben; bei Updates keine Konfigurationsparameter verwenden |
| Installation/Update scheitert vor Aenderungen | Vorhandenes Ziel, belegter Port, Alt-/Teilinstallation oder nicht unterstuetzter Provider | Expliziten Installerfehler lesen und Voraussetzung korrigieren; Pruefung nicht umgehen |
| Liveness gesund, Zeitstempel scheitern | Liveness ist keine Bereitschaft | Echte RFC-3161-Antwort pruefen und Zertifikats-/Uhrbereitschaft ueberwachen |

Lies **Windows-Ereignisanzeige > Windows-Protokolle > Anwendung** mit den beiden Dienstnamen als Quellen.
Konsolenstarts zeigen Messergebnisse/Fehler direkt; Entwicklung beschreibt [Run locally](developer.md#run-locally).

## 12. Sicherheit und Einschraenkungen

- **HTTPS:** HTTPS schuetzt Zeitstempelanfragen bei der Uebertragung. Ausdruecklich aktiviertes HTTP ist nur fuer geschuetzte lokale Tests oder ein Backend hinter vertrauenswuerdigem TLS-Ingress vorgesehen. Eine automatische HTTP-zu-HTTPS-Weiterleitung findet nicht statt.
- **Host- und Netzwerkbeschraenkungen:** `AllowedHosts` begrenzt akzeptierte HTTP-Hostnamen, nicht die IP-Adressen der Clients. Die offenen `*`-Standards fuer Hosts und Listener sind keine Netzwerkzugriffskontrolle; eingeschraenkte Hostlisten, Listener-Bindings, Firewallregeln und IP-Sperren bestimmen die Freigabe. Ein HTTP-Backend-Port ist nicht fuer oeffentlichen Zugriff vorgesehen.
- **Reverse Proxies:** Beliebigen Forwarded-Headern wird nicht vertraut. Die Einbindung vertrauenswuerdiger Proxies erfordert eine separate Konfiguration; die Anwendung verwendet die direkte Quell-IP zur Clientidentifikation.
- **Zugriffsrechte:** Das Sicherheitsmodell setzt eingeschraenkte Schreibrechte fuer die Konfiguration und begrenzten Zugriff auf private Schluessel voraus. Dienstspezifische SIDs trennen den Schreibzugriff des Monitors vom Lese-/Signaturzugriff des Servers; pauschale LocalService-Rechte schwaechen diese Grenze.
- **Zertifikats- und Schluessellebenszyklus:** Zertifikatserneuerung, Sperrung, Reaktion auf Kompromittierung, Sicherung/Wiederherstellung und providerseitiger Schluesselschutz bleiben Aufgaben der Betriebsumgebung. Builds und CI erzeugen keine produktiven TSA-Zertifikate oder Zugangsdaten.
- **Verfuegbarkeit:** Arbeitsspeicherbasierte Anfragelimits gelten fuer eine Instanz und ersetzen weder globale Edge-Limits noch DDoS-Schutz. Uhr- oder Zeitquellenausfaelle koennen die Zeitstempelausstellung verhindern; Betriebsueberwachung und Alarmierung liegen ausserhalb der Anwendung.
- **Datenschutz:** Die Zeitstempelverarbeitung speichert oder protokolliert keine Dokumente, Anfragekoerper, Hashes, Nonces oder Tokens. Framework-Diagnoselogs koennen URLs, IP-Adressen und weitere Verbindungsmetadaten enthalten; Logzugriff und Aufbewahrung unterliegen deshalb betrieblichen Beschraenkungen. Infrastruktur-/Netzwerkkomponenten koennen weitere Metadaten speichern; anonymer Zugriff bedeutet keine Unbeobachtbarkeit.
- **Host-Uhr als Systemgrenze:** Der Monitor misst die Uhr des Hosts, auf dem er laeuft. Eine andere VM oder ein unkontrollierter Sidecar belegt dessen Zeit nicht. Container sind auf schreibgeschuetzten Zugriff auf die eigene Host-Attestation beschraenkt; Managed Hosting ohne Host-Uhrzugriff ist nicht abgedeckt.
- **Vertrauen und Konformitaet:** TSA-Policy, Datenschutz, Aufbewahrung, Zertifikatsstatus und Vertrauensketten haengen von der jeweiligen Bereitstellung ab. Diese Implementierung ist kein qualifizierter Zeitstempeldienst und ersetzt weder eine Konformitaetsbewertung noch ein HSM-Audit.

## 13. Mitwirken und Support

Beginne fuer Entwicklung, Quellcode-Build, Tests und Paketbau mit dem [Entwicklerhandbuch](developer.md#build-and-test) und seiner [Beitragscheckliste](developer.md#contribution-checklist).
Die [Code-Referenz](code-map.md) ordnet Komponenten und Tests zu, statt sie hier zu duplizieren.
Die Versionierung unterscheidet `main` von Branch-Builds; lies vor Aenderungen den verlinkten Versionierungsleitfaden.
Nimm keine Schluessel, Anfrageinhalte oder sensiblen Betriebsdaten in Meldungen auf.

[TODO: Supportkanal und Pull-Request-Regeln mit den Repository-Verantwortlichen bestaetigen.]

## 14. Weitere Dokumentation

- [TSA-Zertifikate](readme-tsa-certificates-de.md) - Ausstellung mit Standalone- und Enterprise-CA, Maschinenschluesselspeicher, Pruefung und Dienstrechte.
- [developer.md](developer.md) - Entwicklerhandbuch: Architektur, Datenfluesse, Schnittstellen, Sicherheit, Betrieb und Tests.
- [Oeffentliche Statusseite](developer.md#public-status-page) - Angezeigte Zertifikatsdaten und Sprachauswahl.
- [Aktualisierung](developer.md#update) - Update-Ablauf, Konfigurationserhalt und Ruecknahme bei Fehlern.
- [Code-Referenz](code-map.md) - Zweck und Zusammenhaenge aller Quell-, Skript-, Infrastruktur- und Testdateien.
- [changelog.md](changelog.md) - Wichtige Aenderungen, Versionshistorie und Migrationshinweise.

## 15. Lizenz

Quellcode, Dokumentation und projekteigene Ressourcen stehen unter der [Apache License 2.0](LICENSE) (`Apache-2.0`).
Drittanbieterkomponenten unterliegen weiterhin ihren jeweiligen Lizenzen.
