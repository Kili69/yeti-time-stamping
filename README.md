# Time-Stamping

Anonymer RFC-3161-Zeitstempeldienst fuer eine reine Windows-On-Prem-Installation
mit ASP.NET Core / .NET 10 LTS und Signaturen aus dem Windows-Zertifikatsspeicher.
RFC 5816 wird durch das signierte Attribut `SigningCertificateV2` unterstuetzt.

Die Konfiguration erfolgt ausschliesslich ueber eine JSON-Datei.
Es gibt keine Web-Administration, Azure-Abhaengigkeit oder Entra-Anmeldung.
Ohne TSA-Zertifikat, eigene Policy-OID und aktuelle Zeitsynchronisationspruefung
werden keine Zeitstempel ausgestellt. Die Anwendung ist keine qualifizierte
Vertrauensdienste-Loesung und erlangt nicht automatisch oeffentliches Vertrauen.
Ein produktiver Start erfordert die unten beschriebenen betrieblichen Voraussetzungen.

## Architektur

```text
Anonymer Client -- HTTPS POST /tsa --> ASP.NET Core
                                       |-- Clock-Attestation pruefen
                                       |-- TSTInfo + CMS SignedData erzeugen
                                       `-- Windows-Zertifikatsspeicher: RSA/SHA-256 signieren

ClockMonitor -- parallele NTP-/NTS-Messungen mit Quellenquorum
      `-- clock-attestation.json (atomar; Webdienst liest nur)
```

Der private TSA-Schluessel bleibt beim Kryptografieprovider des Windows-
Zertifikatsspeichers und wird von der Anwendung nicht exportiert. Das Zertifikat
wird ueber seinen explizit konfigurierten Fingerabdruck ausgewaehlt.
Jede Signatur wird lokal gegen das TSA-Zertifikat geprueft.

## Voraussetzungen

Voraussetzung: Windows, .NET 10 SDK sowie OpenSSL 3 fuer die Interoperabilitaetstests
(unter Windows auch die OpenSSL-Installation von Git for Windows).
Die SDK-Auswahl steht in [global.json](global.json).

## Komponenten-Versionierung

Produktversion: `<major>.<yyyyMMdd><counter>`, z. B. `1.2026120601`.
Ausserhalb von `main` wird der Branch angehaengt, z. B. `1.2026120601-dev`.
Slashs und andere fuer Versionssuffixe unzulaessige Zeichen werden zu Bindestrichen.
Rein numerische Branchnamen mit fuehrenden Nullen erhalten den Praefix `branch-`.

Der gemeinsame Major-Wert steht in [Directory.Build.props](Directory.Build.props)
als `VersionMajor` und wird manuell fuer beide Dienste erhoeht.
TSA-Server und Clock-Monitor haben getrennte Tageszaehler. Jeder tatsaechliche
Komponenten-Build erhoeht seinen Zaehler; Restore, Design-Time-Builds und Aufrufe
mit `--no-build` vergeben keine neue Version. Der Zaehler startet pro UTC-Tag bei
`01` und endet bei `99`. Danach bricht der Build mit einer Fehlermeldung ab;
es gibt keinen Ueberlauf und keine dritte Stelle.

Lokal werden die Zaehler pro Checkout in `.build-version/` gespeichert
(gitignoriert). Eine exklusive Sperre schuetzt gegen gleichzeitige Builds.
Diese lokalen Zaehler sind von GitHub getrennt; lokale Versionen sind somit
nicht automatisch weltweit eindeutige Release-Identifikatoren.
Nicht den Zaehlerstand loeschen, wenn lokale Versionsnummern eindeutig bleiben sollen.

GitHub vergibt je Push-Build eine Version pro Komponente fuer die komplette
Windows-/Linux-Matrix. Dauerhafte Tags `build-counter/server/yyyyMMddNN` und
`build-counter/clock-monitor/yyyyMMddNN` reservieren die Tageszaehler atomar,
auch bei gleichzeitigen Builds verschiedener Branches. Anschliessend werden
`server/v<version>` und `clock-monitor/v<version>` am gebauten Commit angelegt.
Reservierte Zaehler werden auch bei fehlgeschlagenen Builds nicht wiederverwendet.
Der Workflow benoetigt dafuer im Versionsjob `contents: write`.
Es werden keine automatischen Commits oder GitHub-Releases erzeugt.
Tag-Pushes starten keinen erneuten Build. Pull Requests erzeugen keine Tags und
verwenden isolierte Vorschauzaehler auf ihren Runnern.

Die getesteten CI-Binaerdateien werden mit `publish --no-build` unveraendert
publiziert. Ein erneuter Lauf des Versionsjobs vergibt neue Zaehler; ein erneuter
Testjob mit vorhandenen Versionsjob-Ausgaben verwendet deren zugewiesene Versionen.
Counter- und Versions-Tags nicht loeschen. Fehlende Schreibrechte oder ein
erschoepfter Tageszaehler verhindern den CI-Build.

.NET-Assembly- und Windows-Dateiversionen erlauben keine zehnstellige Komponente.
Deshalb verwenden sie das kompatible Zahlenformat `<major>.<yyyy>.<MMdd>.<counter>`,
z. B. `1.2026.1206.1`. Die Produkt-/Informationsversion bleibt exakt im
gewuenschten Schema, ohne automatisch angehaengten Commit-Hash.
Die Startseite zeigt die Produktversion der tatsaechlich geladenen Server-Assembly
zusammen mit dem Yeti-Logo im Footer.

Die oeffentlichen Zertifikatsdaten auf der Startseite stammen aus dem konfigurierten
TSA-Zertifikat (Subject, Issuer, Seriennummer, SHA-1-Thumbprint, SHA-256-Fingerabdruck,
Gueltigkeit in UTC und RSA-Schluesselgroesse). Die Oberflaeche veroeffentlicht keine
Angaben zum Speicherort oder Schutz des privaten Schluessels.
Die Policy-OID wird aus der Server-Konfiguration angezeigt, ohne daraus eine
ungepruefte Konformitaetsaussage abzuleiten.
Die Startseite verwendet die hoechstpriorisierte akzeptierte Browsersprache
aus `Accept-Language`: `de` und deutsche Regionalvarianten (z. B. `de-DE`,
`de-AT`, `de-CH`) erhalten Deutsch; jede andere bevorzugte Sprache sowie fehlende
oder ungueltige Sprachangaben erhalten Englisch. Qualitaetswerte werden beachtet;
Sprachen mit `q=0` werden ignoriert. Query-Parameter und Cookies ueberschreiben
die Browsersprache nicht. Texte und Beispiel-Platzhalter sind lokalisiert,
Zertifikatsdaten, OID, UTC-Datumsformat und Produktversion bleiben unveraendert.

## Lokal starten

```powershell
Set-Location C:\Repos\Time-Stamping
dotnet restore
dotnet test --configuration Release
dotnet run --project src\TimeStamping.Server --launch-profile https
```

Startseite: `https://localhost:7102/`.
Voraussetzung fuer HTTPS ist ein gueltiges Webserver-Zertifikat mit zugreifbarem
privaten Schluessel in `LocalMachine\My`. Das .NET-Entwicklungszertifikat wird
nicht automatisch verwendet. Fuer einen ausdruecklichen HTTP-Test
`WebServer.Protocol` auf `http` und `WebServer.Port` auf `5167` setzen.
Der Launch-Profile-Name aendert weder Protokoll noch Port.
Die Startseite und Protokoll-Fehlerantworten sind auch ohne TSA-Konfiguration nutzbar.
`/Admin`, `/login` und `/denied` existieren nicht mehr und antworten mit HTTP 404.

Falls .NET 10 benutzerlokal installiert wurde und `dotnet` noch auf ein aelteres
SDK zeigt, kann in PowerShell stattdessen folgender Aufruf verwendet werden:

```powershell
$dotnet = "$env:LOCALAPPDATA\TimeStamping\dotnet\dotnet.exe"
& $dotnet test --configuration Release
& $dotnet run --project src\TimeStamping.Server --launch-profile https
```

## Konfiguration per Datei

Alle Anwendungswerte stehen in [appsettings.json](src/TimeStamping.Server/appsettings.json),
im Betrieb in der gleichnamigen Datei im Content-Root des Dienstes. Die Datei ist
verpflichtend; fehlende oder ungueltige JSON-Dateien verhindern den Start.
Umgebungsvariablen, User Secrets, Kommandozeilenwerte und umgebungsspezifische
`appsettings.*.json`-Dateien ueberschreiben diese Anwendungswerte nicht.
Die Hostumgebung (z. B. `ASPNETCORE_ENVIRONMENT`) wird weiterhin vom .NET-Host bestimmt.
Nach jeder Konfigurationsaenderung den Dienst neu starten; es gibt kein Live-Reload.

| JSON-Schluessel | Bedeutung |
|---|---|
| `Timestamping:CertificateThumbprint` | Expliziter SHA-1-Fingerabdruck des TSA-Zertifikats: 40 Hexzeichen ohne Leerzeichen; SHA-1 dient nur der Auswahl, nicht der Signatur |
| `Timestamping:CertificateStoreName` | Zertifikatsspeicher, Standard `My` (Eigene Zertifikate) |
| `Timestamping:CertificateStoreLocation` | `LocalMachine` (Standard) oder `CurrentUser` des Dienstkontos |
| `Timestamping:PolicyOid` | Vom Betreiber kontrollierte TSA-Policy-OID |
| `Timestamping:ClockAttestationPath` | Absoluter Pfad zur Clock-Attestation; Backslashes in JSON als `\\` schreiben |
| `Timestamping:ClockAttestationMaxAgeSeconds` | Maximales Alter der Attestation, Standard 60 Sekunden |
| `Timestamping:MaximumClockOffsetMilliseconds` | Maximaler absoluter Zeitversatz, Standard 500 ms |
| `Timestamping:RequestsPerMinute` | Globales Limit fuer `/tsa` pro Instanz, Standard 60 |
| `Timestamping:ClientRequestIntervalSeconds` | Mindestwartezeit pro Quell-IP nach Abschluss einer zugelassenen `/tsa`-Anfrage, Standard 10 Sekunden |
| `Timestamping:BannedIpAddressesOrRanges` | JSON-Liste gesperrter IPv4-/IPv6-Adressen oder kanonischer CIDR-Netze; Standard leere Liste |
| `WebServer:Protocol` | `https` (Standard) oder ausdruecklich `http`; genau ein Listener, keine automatische HTTP-Rueckfalloption |
| `WebServer:Port` | TCP-Port 1 bis 65535; ohne Angabe HTTPS 443 bzw. HTTP 80; lokale Vorlage explizit 7102 |
| `WebServer:ListenAddress` | IP-Adresse der Bindung; Standard/lokale Vorlage `127.0.0.1`, Installer `0.0.0.0` |
| `WebServer:CertificateThumbprint` | Optionaler TLS-Thumbprint in `LocalMachine\My`; ohne Angabe das geeignete Zertifikat mit spaetestem NotAfter |
| `AllowedHosts` | Explizite externe Hostnamen, mit Semikolon getrennt |

Die Doppelpunktnotation in der Tabelle bezeichnet verschachtelte JSON-Objekte.
Datei-ACLs so setzen, dass nur berechtigte Betreiber schreiben und das Dienstkonto
lesen darf. Die Konfiguration enthaelt keinen privaten TSA-Schluessel oder dessen
Passwort. Keine betrieblichen Geheimnisse ins Repository aufnehmen.

### IP-Sperren und Schutz gegen Anfragefluten

Beispiel im `Timestamping`-Objekt (Dokumentationsadressen, keine vorgegebenen Bans):

```json
"ClientRequestIntervalSeconds": 10,
"BannedIpAddressesOrRanges": [
  "192.0.2.5",
  "198.51.100.0/24",
  "2001:db8::/32"
]
```

Sperren gelten fuer den gesamten Server, einschliesslich Startseite und
Health-Endpunkt, und liefern HTTP 403. Sie werden vor dem globalen Rate-Limit
geprueft. CIDR-Eintraege muessen die Netzwerkadresse enthalten, beispielsweise
`192.0.2.0/24`, nicht `192.0.2.5/24`. Ungueltige Eintraege verhindern den Start.
IPv4-mapped IPv6-Quelladressen werden konsistent als IPv4 behandelt.

Ein Client ist die Quell-IP der direkten Verbindung. Forwarded-/X-Forwarded-For-
Header werden nicht als Client-Identitaet akzeptiert. Hinter NAT teilen Clients
derselben Quell-IP die Wartezeit. Ein Reverse Proxy erfordert eine gesonderte
Konfiguration ausschliesslich vertrauenswuerdiger Proxies; sie wird nicht pauschal
aktiviert.

Waehrend einer zugelassenen `/tsa`-Anfrage sind weitere Anfragen derselben IP
gesperrt. Nach Abschluss beginnt die konfigurierbare Wartezeit, auch bei
Protokoll-, Transport- oder Signaturfehlern. Die naechste Anfrage ist erst nach
vollstaendigem Ablauf zugelassen. HTTP 429 enthaelt `Retry-After` in Sekunden;
bereits wegen der Wartezeit abgewiesene Anfragen verlaengern sie nicht.
Es gibt keine Warteschlange.

Die Pruefung verwendet eine monotone Uhr und ist damit unabhaengig von UTC-
Uhrkorrekturen. IP-Zustaende werden nur im Arbeitsspeicher gehalten und sind
auf 10.000 Eintraege begrenzt. Abgelaufene inaktive Zustaende werden bei Bedarf
entfernt. Bei ausgeschoepfter Kapazitaet werden neue Clients explizit mit HTTP 503
abgewiesen. Ein Neustart setzt die Wartezeiten zurueck; Datei-Bans bleiben erhalten.
Das bestehende globale Minutenlimit bleibt zusaetzlich aktiv. Diese Regeln gelten
je Instanz und ersetzen keinen vorgeschalteten, instanzuebergreifenden
Rate-Limiter oder Netzwerk-DDoS-Schutz.

## TSA-Zertifikat im Windows-Zertifikatsspeicher

1. Einen dedizierten RSA-Schluessel mit mindestens 2048 Bit, vorzugsweise 3072 Bit,
   auf dem Zielhost erzeugen, nach Moeglichkeit nicht exportierbar.
   Einen CSR an die CA uebergeben und das ausgestellte Zertifikat mit dem lokalen
   privaten Schluessel im Windows-Zertifikatsspeicher verknuepfen.
2. Von der CA genau **eine kritische Extended-Key-Usage**
   `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`) ausstellen lassen. Keine zusaetzliche
   Server- oder Client-Authentication-EKU. `KeyUsage` muss `digitalSignature`
   erlauben; das Zertifikat darf kein CA-Zertifikat sein.
3. Ein allgemeines TLS-Zertifikat oder ein Zertifikat mit nichtkritischer EKU
   ist nicht geeignet. Die Anwendung weist solche
   Zertifikate zurueck. Der Test-Signer mit selbstsigniertem Zertifikat existiert
   ausschliesslich im Testprojekt und ist nicht im Server registriert.
4. Fuer einen Dienst bevorzugt `LocalMachine\My` verwenden. Dem dedizierten
   Dienstkonto Zugriff auf den privaten Schluessel geben (z. B. ueber
   `certlm.msc` > Eigene Zertifikate > Zertifikat > Private Schluessel verwalten).
   `CurrentUser` bezieht sich auf das Konto des laufenden Dienstes, nicht das
   interaktiv angemeldete Administratorkonto.
5. Fingerabdruck, Speicherort und eigene Policy-OID in der JSON-Datei konfigurieren.
   Es gibt keinen Fallback auf ein anderes Zertifikat. Fehlendes Zertifikat,
   ungueltige Zertifikatsregeln oder fehlender privater RSA-Schluessel blockieren
   die Ausstellung. Zugriffssperren werden im Serverprotokoll gemeldet.
6. Zertifikatskette und Vertrauensanker separat fuer Clients veroeffentlichen.
   Ein Zeitstempel enthaelt bei `certReq=true` das TSA-Blattzertifikat, aber nicht
   automatisch die gesamte CA-Kette.

Das Zertifikat wird pro Prozess gecacht. Fuer eine geplante Rotation:
neues Zertifikat pruefen, Fingerabdruck aktualisieren und Instanzen kontrolliert
neu starten. Bereits laufende Instanzen verwenden bis zum Neustart ihr bisheriges
Zertifikat. Entfernen aus dem Speicher allein entzieht laufenden Instanzen nicht
den Zugriff auf einen bereits geoeffneten Schluessel. Bei Kompromittierung den
Dienst stoppen und Schluesselzugriff sperren. Die Zertifikatsgueltigkeit wird vor
jeder Signatur geprueft. Eine unabhaengige CA-Sperrpruefung ist nicht implementiert.
Nicht-Exportierbarkeit wird von der Anwendung nicht erzwungen; sie muss beim
Erzeugen des Schluessels und ueber den Kryptografieprovider abgesichert werden.

TLS-Zertifikat und TSA-Zertifikat sind getrennte Identitaeten. HTTPS ist der
Standard. Der Server verwendet ausschliesslich aktuell gueltige Nicht-CA-
Zertifikate mit privatem Schluessel und Server-Authentication-EKU aus
`LocalMachine\My`. Ohne `WebServer.CertificateThumbprint` wird das geeignete
Zertifikat mit der laengsten **verbleibenden** Gueltigkeit verwendet:

```json
{
  "WebServer": {
    "Protocol": "https",
    "Port": 443,
    "ListenAddress": "0.0.0.0",
    "CertificateThumbprint": ""
  }
}
```

Ein eingetragener Thumbprint wird exakt verwendet; bei einem ungueltigen,
fehlenden oder nicht zugreifbaren ausgewaehlten Schluessel bricht der Start ab.
Es gibt keinen Fallback auf ein anderes Zertifikat oder auf HTTP.
Die Wahl erfolgt beim Start, nicht bei jeder Verbindung; Zertifikatswechsel
erfordern einen Neustart. Bei automatischer Wahl nach einer Zertifikatsrotation
muss der Administrator der Server-Dienst-SID Zugriff auf den neuen privaten
Schluessel geben. Der Dienst aendert selbst keine Schluessel-ACLs.

Fuer reinen HTTP-Betrieb ausdruecklich `"Protocol": "http"` setzen und den
gewuenschten Port konfigurieren. Dann wird kein TLS-Zertifikat geladen.
Die frueheren `Kestrel:Endpoints`, `Kestrel:Certificates` und
`Tls:CertificateThumbprint` werden nicht mehr verwendet; bestehende
Konfigurationen auf `WebServer` umstellen.

## Verlaessliche Uhrzeit

Der Server allein kann keine NTP-Synchronisation garantieren. Ein unabhaengiger,
vertrauenswuerdiger Monitoring-Agent muss die **tatsaechliche Zeitsynchronisation
des Serverhosts** regelmaessig gegen geeignete Zeitquellen pruefen und danach eine
JSON-Datei atomar erneuern. Schema:

```json
{
  "CheckedAtUtc": "2026-11-11T12:00:00Z",
  "OffsetMilliseconds": 12.5
}
```

Das ist ein Schema-Beispiel, keine verwendbare Attestation. Keinen simplen Timer
verwenden, der ohne Synchronisationsmessung lediglich die aktuelle Zeit schreibt.
Der Agent muss bei fehlgeschlagener Messung aufhoeren zu attestieren. Nur der Agent
darf die Datei schreiben, der Webdienst benoetigt nur Leserechte. Die Attestation
muss den Host der jeweiligen Dienstinstanz betreffen. Zukunftszeit, fehlende Felder,
veraltete Messung oder zu hoher Versatz fuehren zu `timeNotAvailable`.
Der separate [ClockMonitor](src/TimeStamping.ClockMonitor/) ist Teil dieses Repos.
Die eigentliche Uhrensynchronisation und die vertrauenswuerdige NTP-Infrastruktur
muessen vom Betreiber bereitgestellt werden.

### Clock-Monitor konfigurieren

Der Monitor ist ein separater .NET-Worker mit Windows-Service-Unterstuetzung.
Er veraendert weder W32Time noch die Systemuhr. Stattdessen misst er die UTC-Uhr
dieses Hosts gegen konfigurierte NTP-/NTS-Quellen. Das belegt den gemessenen Versatz,
nicht den internen Betriebszustand oder die konfigurierte Quelle von W32Time.
W32Time muss unabhaengig davon korrekt eingerichtet und ueberwacht werden.

Die [Monitor-Konfiguration](src/TimeStamping.ClockMonitor/appsettings.json) wird
als `appsettings.json` neben die Monitor-EXE kopiert und ausschliesslich dort gelesen.
Die Quellvorlage wird bei `dotnet run` in den Build-Ordner kopiert.
Umgebungsvariablen und Kommandozeilenwerte ueberschreiben die Datei nicht.
Nach Aenderungen den Monitor neu starten. Ohne gueltige Quellen verweigert er den
Start. Die Vorlage enthaelt `ptbtime1.ptb.de`, `ptbtime2.ptb.de`, `ptbtime3.ptb.de`
und `ptbtime4.ptb.de`, jeweils fuer NTP und NTS. Die [PTB](https://time.ptb.de/)
bietet beide Protokolle auf diesen Hosts an. Die Quellen sind vor dem Betrieb
bewusst zu pruefen und gegebenenfalls zu ersetzen. Es gibt keine Ersatzmessung.

| JSON-Schluessel unter `ClockMonitor` | Bedeutung |
|---|---|
| `NtpServer` | Bisherige Einzel-NTP-Quelle; wird nur bei leerer/fehlender `Sources`-Liste verwendet |
| `NtpPort` | Bisheriger Einzel-NTP-UDP-Port, Standard 123 |
| `Sources` | Bis zu 16 unterschiedliche Protokoll-/Host-Kombinationen; nichtleere Liste ersetzt `NtpServer`/`NtpPort` vollstaendig |
| `Sources[].Protocol` | `ntp` oder `nts` |
| `Sources[].Server` | Hostname oder IP; bei NTS der TLS-authentifizierte NTS-KE-Server |
| `Sources[].Port` | Optional; bei NTP UDP 123, bei NTS TCP 4460. Der NTS-KE-Server handelt den NTP-UDP-Endpunkt aus |
| `MinimumSources` | Mindestzahl uebereinstimmender erfolgreicher Quellen, Standard 2; nur fuer Quellenlisten |
| `MinimumNtsSources` | Optionale Mindestzahl NTS-Quellen, Standard 0 (kein Zwang); nur fuer Quellenlisten |
| `AttestationPath` | Vollstaendiger lokaler Dateipfad; muss dem `Timestamping:ClockAttestationPath` des Webdienstes entsprechen |
| `IntervalSeconds` | Pause nach jeder Pruefung, Standard 15 Sekunden, zulaessig 5 bis 30 |
| `TimeoutSeconds` | Zeitlimit je paralleler Quelle inklusive DNS, NTS-KE/TLS und UDP-Messung, Standard 3 Sekunden |
| `MaximumClockOffsetMilliseconds` | Maximaler absoluter Versatz inklusive Messunsicherheit, Standard 500 ms |
| `MaximumRoundTripMilliseconds` | Maximaler NTP-Netzwerk-Roundtrip ohne Serververarbeitung, Standard 100 ms |
| `MaximumRootDistanceMilliseconds` | Maximale Unsicherheit aus Root-Delay, Root-Dispersion und Netzwerkverzoegerung, Standard 100 ms |

`OffsetMilliseconds` ist positiv, wenn die Host-Uhr gegenueber der Quelle vorgeht.
Der Monitor prueft NTP-Version/Servermodus, Stratum, Anfragezuordnung, Server-
Zeitstempel, Roundtrip und Unsicherheit. Unsynchronisierte Quellen und
angekuendigte Schaltsekunden werden abgelehnt. Ein waehrend der Abfrage erkannter
Uhrsprung von mehr als 10 ms verhindert ebenfalls eine Attestation.

Beispiel fuer paralleles NTP/NTS mit Quorum (Platzhalter durch eigene Quellen
ersetzen; die uebrigen Monitor-Einstellungen bleiben erhalten):

```json
"Sources": [
  { "Protocol": "ntp", "Server": "ntp.example.test", "Port": 123 },
  { "Protocol": "nts", "Server": "nts.example.test", "Port": 4460 },
  { "Protocol": "nts", "Server": "backup-nts.example.test", "Port": 4460 }
],
"MinimumSources": 2,
"MinimumNtsSources": 0
```

Alle Quellen werden parallel geprueft. Erfolgreiche Quellen zaehlen nur dann zum
Quorum, wenn ihre Offset-Intervalle inklusive Root-Distance eine gemeinsame
Schnittmenge haben. Der Monitor verwendet die Mitte und Halbbreite des eindeutig
zusammenhaengenden Quorum-Bereichs als Offset und Unsicherheit. Zwei getrennte,
jeweils ausreichende Quorums gelten als widerspruechlich und werden abgelehnt.
Die Attestation verwendet den aeltesten Messzeitpunkt der beteiligten Quellen.
Das Maximalalter im TSA-Server muss deshalb bei parallelen Quellen mindestens
`IntervalSeconds + 2 * TimeoutSeconds` abdecken; bei einer Einzelquelle genuegen
`IntervalSeconds + TimeoutSeconds`. Der Installer prueft diese Untergrenze.
Ausfaelle und Ausreisser werden einzeln protokolliert; nur ein weiterhin
ausreichendes, eindeutiges Quorum darf attestieren. Unmoegliche Quorums und doppelte
Protokoll-/Host-Kombinationen verhindern den Start. NTP und NTS desselben Hosts
zaehlen jeweils separat zum Quorum; die Standardkonfiguration hat somit acht
Abfragen gegen vier Hosts. Zwei erfolgreiche Protokollabfragen desselben Hosts
koennen bereits das Standardquorum erfuellen, sind aber keine zwei unabhaengigen
Uhren. Auch unterschiedliche Hostnamen garantieren keine Unabhaengigkeit:
Quellen verschiedener Betreiber und Netze bewusst auswaehlen.

Standardmaessig genuegen zwei uebereinstimmende Quellen, unabhaengig vom Protokoll:
zwei NTP-Quellen, zwei NTS-Quellen oder eine gemischte Kombination.
Nur mit einem expliziten `MinimumNtsSources: 1` muss mindestens eine beteiligte
Quelle NTS verwenden; reine NTP-Messungen koennen dann einen NTS-Ausfall nicht
ausgleichen. Fuer eine einzelne NTS-Quelle `MinimumSources` auf `1` setzen.
Eine leere/fehlende `Sources`-Liste behaelt den bisherigen Einzel-NTP-Betrieb bei;
die beiden Quorumwerte gelten dort nicht.

Klassisches NTP v3/v4 bleibt auf 48-Byte-Antworten beschraenkt und ist **nicht
kryptografisch authentifiziert**. NTP-MACs und beliebige NTP-Erweiterungen werden
nicht unterstuetzt. Ungesichertes NTP nur in einem abgesicherten Netz verwenden.
NTS folgt [RFC 8915](https://www.rfc-editor.org/rfc/rfc8915): TLS 1.3 mit ALPN
`ntske/1`, TLS-Exporter-Schluessel, AES-SIV-CMAC-256, zufaellige 32-Byte-Anfrage-IDs,
authentifizierte NTPv4-Pakete und erneuerte Cookies. Unauthentifizierte Antworten,
Wiederholungen und ungueltige TLS-Zertifikate zaehlen niemals zum NTS-Quorum.
Eine NTS-Quelle hat keinen automatischen Rueckfall auf ungesichertes NTP.
Andere konfigurierte NTP-Quellen duerfen im Standard jedoch weiterhin ein
ausreichendes Quorum bilden.

Das NTS-KE-Zertifikat muss zum konfigurierten Host passen, zeitlich gueltig und
fuer Server-Authentication geeignet sein. Vertrauen kommt aus dem
Betriebssystem-Zertifikatsspeicher des Dienstkontos. Der Server muss die
Zwischenzertifikate mitliefern; automatische Zertifikatsdownloads und
Online-Sperrlistenabfragen sind deaktiviert, damit die Messung zeitlich begrenzt
bleibt. Die Sperrung kompromittierter Zertifikate muss betrieblich sichergestellt
werden. Die Systemuhr muss bereits hinreichend korrekt fuer die TLS-Pruefung sein;
es gibt keine Ausnahme fuer abgelaufene oder noch nicht gueltige Zertifikate.
NTS authentifiziert die Quelle, garantiert aber weder deren korrekte Uhr noch
Schutz gegen Netzwerkverzoegerung; die bestehenden Messgrenzen bleiben aktiv.

NTS-Schluessel und Cookies bleiben nur im Arbeitsspeicher und werden beim
Beenden verworfen. Erfolgreiche Abfragen erneuern Cookies ohne neue TLS-Verbindung.
Nach Fehlern wird NTS-KE mit exponentieller Wartezeit (mindestens 10 Sekunden,
Faktor 1,5, maximal 5 Tage) erneut versucht. Netzwerkfreigaben muessen DNS,
NTP-UDP sowie NTS-KE-TCP und den ausgehandelten UDP-Endpunkt erlauben.

Erfolgreiche Messungen beziehungsweise Quorums werden im selben Verzeichnis in eine temporaere Datei
geschrieben, geflusht und atomar umbenannt. Bei Messfehlern, unzulaessigem Versatz
oder Schreibfehlern entfernt der Monitor eine vorherige Attestation und protokolliert
den Fehler. Danach wird im konfigurierten Intervall erneut gemessen. Auch beim Start
und beim kontrollierten Stoppen wird eine vorhandene Attestation entfernt.
Ist das Entfernen nicht moeglich, protokolliert der Monitor einen kritischen Fehler
und beendet die Verarbeitung. Bei einem Prozessabsturz oder sonstigem abruptem
Ausfall kann die Datei stehen bleiben; der Webdienst lehnt sie nach seinem
konfigurierten Maximalalter ab. Maximalalter und Versatzlimit des Webdienstes
sollten nicht lockerer als betrieblich erforderlich eingestellt werden.

### Beide Windows-Dienste automatisch installieren

[Install-YetiTsa.ps1](tools/Install-YetiTsa.ps1) installiert und konfiguriert den
TSA-Server und den Clock-Monitor aus **veroeffentlichten Windows-Programmen**.
Der Zielrechner benoetigt kein SDK. Windows PowerShell 5.1 und PowerShell 7
werden unterstuetzt; die Installation muss mit Administratorrechten erfolgen.

Das Skript enthaelt deutsche Hilfetexte fuer alle Parameter und Funktionen sowie
Kommentare zu den einzelnen Installationsschritten. Die vollstaendige Parameterhilfe
ist ohne Ausfuehren der Installation abrufbar:

```powershell
Get-Help .\tools\Install-YetiTsa.ps1 -Full
```

Zuerst aus dem aktuellen Quellstand ein Paket erstellen, beispielsweise fuer
Windows x64 mit enthaltenen Runtimes:

```powershell
dotnet publish src\TimeStamping.Server --configuration Release --runtime win-x64 --self-contained true --output C:\Packages\Yeti-TSA\Server
dotnet publish src\TimeStamping.ClockMonitor --configuration Release --runtime win-x64 --self-contained true --output C:\Packages\Yeti-TSA\ClockMonitor
Copy-Item tools\Install-YetiTsa.ps1 C:\Packages\Yeti-TSA\Install-YetiTsa.ps1
```

Fuer ARM64 entsprechend `win-arm64` verwenden. Alternativ kann mit
`--self-contained false` publiziert werden; dann muessen die .NET-10-Runtimes,
einschliesslich ASP.NET Core fuer den Server, bereits installiert sein.
Der Installer prueft die benoetigten Runtimes.

Interaktiv in einer administrativen PowerShell:

```powershell
C:\Packages\Yeti-TSA\Install-YetiTsa.ps1
```

Der Installer sucht ausschliesslich in `LocalMachine\My`:

- TSA: aktuell gueltig, privater RSA-Schluessel mit mindestens 2048 Bit, genau
  eine kritische `timeStamping`-EKU, `digitalSignature`, kein CA-Zertifikat.
- Bei mehreren geeigneten TSA-Zertifikaten wird das mit dem **spaetesten
  NotAfter**, also der laengsten verbleibenden Gueltigkeit, vorgeschlagen.
  Subject, Issuer, Thumbprint, Seriennummer und UTC-Gueltigkeit werden angezeigt.
  Interaktiv muss die Auswahl bestaetigt werden; eine Ablehnung bricht ohne
  Installation ab. Mit `-CertificateThumbprint` (Alias `-Thumbprint`) kann
  stattdessen ein bestimmtes Zertifikat gewaehlt werden.
- HTTPS benoetigt ein **separates** gueltiges Zertifikat mit privatem RSA- oder
  ECDSA-Schluessel und Server-Authentication-EKU. Gibt es mehrere geeignete
  TLS-Zertifikate, werden sie mit Nummer, Subject, Thumbprint und Ablaufdatum
  zur Auswahl angezeigt. Das ausgewaehlte Zertifikat wird angezeigt und
  bestaetigt. `-TlsCertificateThumbprint` waehlt ein Zertifikat direkt.
  Sein DNS-Name/SAN muss zu der von Clients verwendeten Adresse
  passen; Vertrauensanker und Zertifikatsketten muessen separat bereitgestellt werden.
- `-NtpServer` und `-NtsServer` sind optionale Serverlisten. Beide verwenden
  standardmaessig `ptbtime1.ptb.de`, `ptbtime2.ptb.de`, `ptbtime3.ptb.de` und
  `ptbtime4.ptb.de`. `-NtpPort` ist optional mit UDP-Port `123`, `-NtsPort`
  optional mit NTS-KE-TCP-Port `4460`. Interaktiv koennen kommagetrennte
  Quellenlisten angegeben werden; `-` deaktiviert die jeweilige Protokollgruppe.
  Bei mehreren Quellen/NTS werden auch die beiden Quorumwerte abgefragt.
- Installationsverzeichnis: `%ProgramFiles%\Yeti-TSA`; HTTPS-Port: `443`.
  Diese Werte werden interaktiv abgefragt. HTTPS bindet alle IPv4-Schnittstellen;
  der Entwicklungs-HTTP-Endpunkt wird nicht uebernommen.
- Reiner HTTP-Betrieb muss mit `-Http` ausdruecklich gewaehlt werden (Standardport
  `80`). Dann ist kein TLS-Zertifikat erforderlich; es werden nur die TSA-
  Schluesselrechte eingerichtet. `-Port` legt den Port fuer das gewaehlte
  Protokoll fest; `-HttpsPort` bleibt als Alias fuer `-Port` nutzbar.

Bei `-NonInteractive` ist **`-PolicyOid` Pflicht**; alle anderen Skriptparameter
sind optional. Interaktiv kann `-PolicyOid` entfallen, sofern die publizierte
Server-Konfiguration eine gueltige Policy-OID enthaelt. Die OID wird vor weiteren
Installationsschritten syntaktisch geprueft: mindestens zwei punktgetrennte
Dezimalkomponenten ohne Vorzeichen, Leerzeichen oder fuehrende Nullen; erste
Komponente `0`, `1` oder `2`, zweite bei `0`/`1` hoechstens `39`.
Die Pruefung bestaetigt keine Zuteilung oder Berechtigung fuer die OID.

Ohne Angabe gelten fuer die optionalen Parameter die beschriebenen Standardwerte.
Insbesondere gelten `MinimumSources: 2`,
`MinimumNtsSources: 0`, `%ProgramFiles%\Yeti-TSA` als Installationsverzeichnis,
das Skriptverzeichnis als Programmquelle, HTTPS-Port `443` beziehungsweise
HTTP-Port `80` und `AllowedHosts: *`. Gueltige Zertifikate, ein publiziertes Paket
und die sonstigen Installationsvoraussetzungen bleiben erforderlich.

Auch bei unbeaufsichtigter Installation sind **TSA- und TLS-Thumbprint optional**.
Ohne Angabe wird je Zweck automatisch das geeignete Zertifikat mit spaetestem
NotAfter gewaehlt. Fehlt ein geeignetes Zertifikat, bricht die Installation ab;
ein ungueltiger expliziter Thumbprint wird nicht durch automatische Auswahl ersetzt.
Es gibt keine Rueckfragen. Die Beispiel-OID durch die eigene, vom Betreiber
kontrollierte Policy-OID ersetzen:

```powershell
C:\Packages\Yeti-TSA\Install-YetiTsa.ps1 -NonInteractive `
    -PolicyOid '1.3.6.1.4.1.55555.1' `
    -InstallDirectory 'C:\Program Files\Yeti-TSA' -Port 443
```

Fuer HTTP beispielsweise:

```powershell
C:\Packages\Yeti-TSA\Install-YetiTsa.ps1 -NonInteractive -Http -Port 8080 `
    -PolicyOid '1.3.6.1.4.1.55555.1'
```

Fuer eigene NTP-/NTS-Quellen anstelle der PTB-Standardlisten:

```powershell
C:\Packages\Yeti-TSA\Install-YetiTsa.ps1 -NonInteractive `
    -PolicyOid '1.3.6.1.4.1.55555.1' `
    -NtpServer 'ntp.example.test' `
    -NtsServer 'nts.example.test','backup-nts.example.test' -NtsPort 4460 `
    -MinimumSources 2 -MinimumNtsSources 0
```

Fuer ausschliessliches NTS `-NtpServer @()` angeben, fuer ausschliessliches NTP
`-NtsServer @()`. `-NtpPort` gilt fuer alle
NTP-Quellen, `-NtsPort` fuer alle NTS-KE-Quellen. Unterschiedliche Ports je Quelle
koennen anschliessend in der Monitor-JSON konfiguriert werden. Der Installer
prueft Quellen und Quorum vor Aenderungen; er richtet weder NTS-Zertifikatsvertrauen
noch Firewallfreigaben ein. Fuer den bisherigen Einzel-NTP-Betrieb einen
einzelnen `-NtpServer` und `-NtsServer @()` angeben.

Der Installer schreibt den ausgewaehlten TSA-Thumbprint in `Timestamping` und den
ausgewaehlten TLS-Thumbprint in `WebServer`, sodass
die bestaetigte Auswahl beim Dienststart beibehalten wird. Fuer automatische
Wahl im Dienst kann der Konfigurationswert anschliessend geleert werden; die
Schluesselrechte fuer das dann ausgewaehlte Zertifikat muessen eingerichtet sein.

Weitere optionale Parameter: `-ProgramDirectory` (Standard: Skriptverzeichnis),
`-DataDirectory` (Standard: `%ProgramData%\Yeti-TSA`), `-AllowedHosts`
(Standard: `*`, optional auf eigene DNS-Namen begrenzen).
`-PolicyOid` ist nur interaktiv optional und bei `-NonInteractive` verpflichtend.
Die Policy-OID und die Schutz-/Messgrenzwerte stammen ansonsten aus den
publizierten JSON-Dateien; die OID muss gueltig und vom Betreiber festgelegt sein.
`-WhatIf` prueft die Voraussetzungen und zeigt die geplante Installation,
ohne Dateien, ACLs oder Dienste zu veraendern. Auch diese Pruefung benoetigt eine
administrative PowerShell, da die privaten Maschinen-Schluessel geoeffnet werden.
`HasPrivateKey` allein reicht nicht: Bei einem nicht zugreifbaren oder fehlenden
verknuepften Schluessel bricht die Installation ab, bevor Rechte geaendert werden.

Vorschau ohne Rueckfragen und ohne Aenderungen (die Beispiel-OID ersetzen):

```powershell
C:\Packages\Yeti-TSA\Install-YetiTsa.ps1 -WhatIf -NonInteractive `
    -PolicyOid '1.3.6.1.4.1.55555.1'
```

Installierte Dienste:

- `TimeStamping.Server` und `TimeStamping.ClockMonitor`: automatischer Start
  als **NT AUTHORITY\LocalService**, mit Wiederanlauf bei Dienstfehlern.
- Der Server haengt vom Monitor ab. Beide laden ihre Konfiguration aus dem
  eigenen Programmverzeichnis, auch wenn der Dienstmanager aus System32 startet.
- Die JSON-Dateien liegen unter `Server\appsettings.json` und
  `ClockMonitor\appsettings.json` im Installationsverzeichnis.
- Beide verwenden `%ProgramData%\Yeti-TSA\clock-attestation.json`, sofern kein
  anderes Datenverzeichnis angegeben wurde.
- Dienstspezifische SIDs trennen die Rechte trotz des gemeinsamen LocalService-
  Kontos: Beide lesen die Programme/Konfiguration; nur der Monitor darf die
  Attestation schreiben. **Nur die Server-Dienst-SID** erhaelt Lesezugriff auf
  die verwendeten privaten Schluessel. Es werden keine Schluessel exportiert und
  keine pauschalen Rechte fuer alle LocalService-Prozesse hinzugefuegt.
- Automatische Schluessel-ACLs unterstuetzen Maschinen-Schluessel des Microsoft
  Software Key Storage Providers (CNG) und dateibasierte RSA-CSP-Schluessel.
  HSM-/Hardware-/andere Provider werden explizit abgewiesen; ihre Zugriffsrechte
  muessen providerseitig separat eingerichtet werden.

Der Installer wartet auf eine gueltige NTP-Attestation und prueft anschliessend
den gewaehlten HTTP-/HTTPS-Listener sowie den TSA-Zertifikatszugriff
im Dienstkontext. Bei HTTPS wird exakt das ausgewaehlte TLS-Zertifikat geprueft
und diese lokale TLS-Pruefung ersetzt keine clientseitige
Vertrauensketten-/DNS-Pruefung. Ereignisse stehen unter **Anwendung** in der
Windows-Ereignisanzeige. Netzwerkfreigaben werden nicht automatisch eingerichtet:
eingehendes TCP fuer den HTTPS-Port sowie DNS und ausgehendes UDP zum NTP-Server
muessen betrieblich erlaubt sein.

Dies ist ein **Neuinstallationsskript**, kein Upgrade-/Deinstallationswerkzeug.
Vorhandene Dienste, Zielverzeichnisse und belegte Webserver-Ports werden abgewiesen.
Bei einem Fehler werden nur neu registrierte Dienste/Ereignisquellen und die
Schluessel-ACL-Aenderungen zurueckgenommen; verbleibende Installationsdateien
werden zur Pruefung nicht automatisch geloescht. Ruecknahmefehler werden
ausdruecklich gemeldet. Konfigurationsaenderungen erfordern einen Dienstneustart.

### Lokal pruefen und den Monitor manuell als Windows-Dienst installieren

1. Einen vertrauenswuerdigen NTP-Hostname in der Monitor-Konfiguration eintragen.
2. Das Ausgabe-Verzeichnis anlegen und sichern, standardmaessig
   `C:\ProgramData\TimeStamping`. Nur das Monitor-Dienstkonto und berechtigte
   Betreiber duerfen schreiben; das Webdienstkonto erhaelt ausschliesslich
   Lesezugriff. Das Verzeichnis wird absichtlich nicht automatisch angelegt.
   Keine Attestationen auf eine gemeinsame Netzwerkfreigabe legen.
3. Die Monitor- und Webdienst-Pfade sowie die Grenzwerte aufeinander abstimmen.
   Die Vorgaben passen zusammen: 15 Sekunden Pruefpause, 3 Sekunden Timeout,
   maximal 60 Sekunden Attestation-Alter und 500 ms Versatz.

Zum lokalen Testen ohne Installation:

```powershell
dotnet run --project src\TimeStamping.ClockMonitor --configuration Release
```

Fuer den Betrieb zuerst publizieren:

```powershell
dotnet publish src\TimeStamping.ClockMonitor --configuration Release --runtime win-x64 --self-contained false --output C:\Services\TimeStamping.ClockMonitor
```

Danach die publizierte `appsettings.json` bearbeiten und in einer administrativen
PowerShell den Dienst registrieren:

```powershell
if (-not [System.Diagnostics.EventLog]::SourceExists('TimeStamping.ClockMonitor')) {
    [System.Diagnostics.EventLog]::CreateEventSource('TimeStamping.ClockMonitor', 'Application')
}
sc.exe create TimeStamping.ClockMonitor binPath= '"C:\Services\TimeStamping.ClockMonitor\TimeStamping.ClockMonitor.exe"' start= auto obj= 'NT AUTHORITY\LocalService'
sc.exe failure TimeStamping.ClockMonitor reset= 86400 actions= restart/5000/restart/15000/restart/60000
sc.exe start TimeStamping.ClockMonitor
sc.exe query TimeStamping.ClockMonitor
```

Vor dem Start dem gewaehlten Konto die oben genannten Datei-ACLs, Zugriff auf die
Monitor-Konfiguration und DNS/UDP-Zugriff zum NTP-Server geben. Das Beispiel verwendet
LocalService statt LocalSystem; fuer strengere Isolation ein dediziertes, minimal
berechtigtes Dienstkonto verwenden. .NET 10 Runtime muss installiert sein.
Fehler stehen in der Windows-Ereignisanzeige unter Anwendung; im Konsolenbetrieb
werden erfolgreiche Messungen und Fehler direkt ausgegeben.
Nicht mehrere Monitor-Instanzen auf dieselbe Ausgabedatei schreiben lassen.
Der Monitor haelt dafuer eine exklusive Sperre auf `AttestationPath` plus `.lock`.
Die Sperrdatei bleibt nach dem Stoppen bestehen, ist dann aber nicht mehr gesperrt.
Nicht waehrend des Betriebs loeschen.

On-Prem und auf einer Azure-Windows-VM laufen Monitor und Zeitstempeldienst auf
demselben Host als getrennte Prozesse mit getrennten Rechten. Ein Container darf
nur die Attestation seines eigenen Hosts schreibgeschuetzt lesen. Eine Attestation
von einer anderen VM oder ein Sidecar ohne kontrollierte Host-Zeitquelle ersetzt
keine Pruefung des betroffenen Hosts. Managed Azure-Hosting ohne Zugriff auf die
Host-Uhr ist durch diese Implementierung nicht abgedeckt.

`genTime` wird in UTC mit Millisekundenaufloesung ausgegeben. Es wird keine
`accuracy` zugesichert und kein `ordering=true` behauptet. Die Seriennummern
sind positive kryptografisch zufaellige Werte mit bis zu 160 Bit; ihre
Eindeutigkeit ist probabilistisch, nicht durch einen persistenten Zaehler garantiert.
Eine TSA mit streng garantierter globaler Sequenz braucht vor Produktivbetrieb
einen transaktionalen, instanzuebergreifenden Seriennummernspeicher.

## RFC-3161-Schnittstelle

```powershell
openssl ts -query -data dokument.pdf -sha256 -cert -out request.tsq
curl.exe --fail-with-body -H "Content-Type: application/timestamp-query" --data-binary "@request.tsq" https://DEIN-HOST/tsa -o response.tsr
openssl ts -reply -in response.tsr -text
openssl ts -verify -queryfile request.tsq -in response.tsr -CAfile root-ca.pem -untrusted tsa-chain.pem
```

Bereits Authenticode-signierte PowerShell-Skripte koennen mit SignTool aus dem
Windows SDK nachtraeglich zeitgestempelt werden. Beispiel fuer den lokalen
HTTP-Testendpunkt (das Skript wird dabei nicht ausgefuehrt):
Hierfuer zuerst ausdruecklich `WebServer.Protocol: "http"` und
`WebServer.Port: 5167` konfigurieren; dieser Listener ist standardmaessig nicht aktiv.

```powershell
signtool timestamp /tr http://localhost:5167/tsa /td SHA256 skript.signed.ps1
signtool verify /pa /v skript.signed.ps1
Get-AuthenticodeSignature -LiteralPath .\skript.signed.ps1 | Format-List Status, SignerCertificate, TimeStamperCertificate
```

Das lokale HTTP-Beispiel ist keine Empfehlung fuer ungeschuetzten externen
Betrieb. Clients muessen der TSA-Zertifikatskette vertrauen. Vor dem Aendern einer
vorhandenen Signatur eine unveraenderte Kopie des Originals sichern.

- Unterstuetzte Imprints: SHA-256, SHA-384, SHA-512; CMS-Signatur: RSA PKCS#1 v1.5 / SHA-256.
- Anfragen werden streng auf Version, vollstaendige Dekodierung, Hashlaenge,
  Policy und Erweiterungen geprueft. Alle unbekannten Erweiterungen werden abgelehnt,
  auch nichtkritische. Nonce und `certReq` werden beachtet.
- Protokollablehnungen sind DER-kodierte `TimeStampResp` mit Status `rejection`,
  passendem `failInfo`, ohne Token, mit HTTP 200 und `application/timestamp-reply`.
  HTTP-Erfolg bedeutet deshalb **nicht**, dass ein Zeitstempel ausgestellt wurde.
- Transportfehler: HTTP 413 fuer ueber 16 KiB, 415 fuer falschen Content-Type,
  429 bei erschoepftem Rate-Limit. Diese Antworten sind keine Zeitstempelantworten.
- `/health/live` sagt nur, dass der Prozess lebt. Fuer Betriebsbereitschaft echte
  RFC-3161-Anfragen extern verifizieren und Zeitquelle, Zertifikat und Schluesselzugriff ueberwachen.

## Tests und CI

```powershell
dotnet test TimeStamping.sln --configuration Release
dotnet publish src\TimeStamping.Server --configuration Release --output publish
dotnet publish src\TimeStamping.ClockMonitor --configuration Release --output publish-monitor
```

Tests pruefen CMS/RFC-3161-Antworten unabhaengig mit den .NET-Verifizierern und OpenSSL 3,
alle angebotenen Hashalgorithmen, Nonce, `certReq`, die exakte DER-Zeitdarstellung,
ungueltige Requests, Fehlerbits, Zertifikatsregeln, Uhrzeit-Grenzwerte, HTTP-Transport,
Rate-Limit und die Entfernung der Admin-Endpunkte. Windows-Tests pruefen echte
Signaturen ueber einen separaten Test-Zertifikatsspeicher und entfernen ihre
Testzertifikate wieder. Der Test-Signer ist rein lokal. Dienstkonto-ACLs und der
Kryptografieprovider des Zielsystems muessen vor Freigabe zusaetzlich getestet werden.
Monitor-Tests pruefen NTP-Antworten und Era-Rollover, die exakten Versatz- und
Unsicherheitsgrenzen, UDP-Abfragen gegen einen lokalen Testserver, Timeouts,
atomare Dateierneuerung und das Entfernen der Attestation bei Fehlern.

[GitHub Actions](.github/workflows/ci.yml) baut, testet und publiziert auf Windows und Linux.
Der Produktiv-Signer benoetigt Windows; die Protokolltests laufen auf beiden Systemen.
Bekannte NuGet-Sicherheitswarnungen und Compilerwarnungen brechen den Build ab.
Dependabot prueft Paket- und Action-Aktualisierungen woechentlich.

## Vor einem oeffentlichen Betrieb

- HTTPS am Dienst oder am vertrauenswuerdigen Ingress erzwingen; den HTTP-Backend-Port
  nicht oeffentlich erreichbar machen. Die Anwendung selbst erzwingt keine
  Weiterleitung, damit binaere Clients nicht unbemerkt POST-Anfragen verlieren.
- Bei TLS-Terminierung korrekte, ausschliesslich fuer bekannte Proxies aktivierte
  Forwarded-Headers-Behandlung einrichten. Diese ist absichtlich nicht pauschal
  eingeschaltet.
- `AllowedHosts`, `WebServer`, Datei-ACLs und ein dediziertes Dienstkonto fuer das
  konkrete Hosting einrichten. HTTP nur ausdruecklich und ausschliesslich hinter
  einem vertrauenswuerdigen TLS-Ingress betreiben.
- Schluesselzugriffsrechte, sichere Sicherung/Wiederherstellung, Zertifikatsablauf,
  Schluesselsperrung, NTP-Ausfall und Alarmierung planen.
- Globale Edge-Rate-Limits, DDoS-Schutz und Kostenlimits ergaenzen. Das lokale
  Limit gilt pro Instanz und bietet keine vollstaendige Missbrauchsabwehr.
- Dokumente, Anfragekoerper, Hashes, Nonces und Tokens werden von dieser Anwendung
  nicht gespeichert oder geloggt. Infrastruktur-Logs und IP-Adressen muessen
  gesondert aufbewahrungsarm konfiguriert werden.
  Anonyme Nutzung bedeutet keine garantierte Unbeobachtbarkeit.
- TSA-Policy, Datenschutz, Aufbewahrung, Zertifikatsstatus, Vertrauenskette und
  etwaige regulatorische Anforderungen festlegen. Diese Implementierung ersetzt
  keine Konformitaetsbewertung, kein HSM-Audit und keinen qualifizierten Zeitstempeldienst.
- Build und CI erzeugen keine produktiven TSA-Zertifikate oder Zugangsdaten.
