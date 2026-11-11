# Time-Stamping

Anonymer RFC-3161-Zeitstempeldienst mit ASP.NET Core / .NET 10 LTS,
Azure-Key-Vault-Signaturen und einer Microsoft-Entra-geschuetzten Administration.
RFC 5816 wird durch das signierte Attribut `SigningCertificateV2` unterstuetzt.

**Status:** Anwendung und automatisierte Tests, kein Azure-Deployment.
Ohne TSA-Zertifikat, eigene Policy-OID und aktuelle Zeitsynchronisationspruefung
werden keine Zeitstempel ausgestellt. Die Anwendung ist keine qualifizierte
Vertrauensdienste-Loesung und erlangt nicht automatisch oeffentliches Vertrauen.
Ein produktiver Start erfordert die unten beschriebenen betrieblichen Voraussetzungen.

## Architektur

```text
Anonymer Client -- HTTPS POST /tsa --> ASP.NET Core
                                       |-- Clock-Attestation pruefen
                                       |-- TSTInfo + CMS SignedData erzeugen
                                       `-- Azure Key Vault: RSA/SHA-256 signieren

Owner / Contributor -- Entra OIDC --> /Admin
```

Der private TSA-Schluessel bleibt im Key Vault. Die Anwendung liest nur das
oeffentliche Zertifikat und verwendet die Key-Vault-Signatur-API. Weder PFX-Download
noch Zugriff auf Key-Vault-Secrets sind fuer den TSA-Schluessel erforderlich.
Die zur Zertifikatsversion gehoerende Key-ID wird verwendet; jede zurueckgelieferte
Signatur wird lokal gegen das TSA-Zertifikat geprueft.

## Lokal starten

Voraussetzung: .NET 10 SDK sowie OpenSSL 3 fuer die Interoperabilitaetstests
(unter Windows auch die OpenSSL-Installation von Git for Windows).
Die SDK-Auswahl steht in [global.json](global.json).

```powershell
Set-Location C:\Repos\Time-Stamping
dotnet restore
dotnet test --configuration Release
dotnet dev-certs https --trust
dotnet run --project src\TimeStamping.Server --launch-profile https
```

Startseite: `https://localhost:7102/`, Administration: `https://localhost:7102/Admin`.
Ohne Entra-Konfiguration meldet `/login` explizit HTTP 503; die Administration ist
nicht anonym zugaenglich. Die Startseite und die Protokoll-Fehlerantworten sind
auch ohne Azure-Konfiguration nutzbar.

Falls .NET 10 benutzerlokal installiert wurde und `dotnet` noch auf ein aelteres
SDK zeigt, kann in PowerShell stattdessen folgender Aufruf verwendet werden:

```powershell
$dotnet = "$env:LOCALAPPDATA\TimeStamping\dotnet\dotnet.exe"
& $dotnet test --configuration Release
& $dotnet dev-certs https --trust
& $dotnet run --project src\TimeStamping.Server --launch-profile https
```

## Konfiguration

Die Vorlage [appsettings.json](src/TimeStamping.Server/appsettings.json) enthaelt
keine Zugangsdaten. Konfiguriere Werte ueber Umgebungsvariablen oder fuer lokale
Entwicklung ueber .NET User Secrets.

| Umgebungsvariable | Bedeutung |
|---|---|
| `Timestamping__VaultUri` | HTTPS-URI des Key Vaults |
| `Timestamping__CertificateName` | Name des TSA-Zertifikats |
| `Timestamping__CertificateVersion` | Explizit freigegebene, aktuelle Zertifikatsversion |
| `Timestamping__PolicyOid` | Vom Betreiber kontrollierte TSA-Policy-OID |
| `Timestamping__ClockAttestationPath` | Absoluter Pfad zur Clock-Attestation |
| `Timestamping__ClockAttestationMaxAgeSeconds` | Maximales Alter der Attestation, Standard 60 Sekunden |
| `Timestamping__MaximumClockOffsetMilliseconds` | Maximaler absoluter Zeitversatz, Standard 500 ms |
| `Timestamping__RequestsPerMinute` | Globales Limit fuer `/tsa` pro Instanz, Standard 60 |
| `Entra__TenantId` | Konkrete Entra-Tenant-ID, keine `common`-Authority |
| `Entra__ClientId` | Client-ID der Web-App-Registrierung |
| `Entra__ClientSecret` | OIDC-Client-Secret, ausschliesslich geschuetzt bereitstellen |
| `AllowedHosts` | Explizite externe Hostnamen, mit Semikolon getrennt |

Die lokale Azure-Anmeldung erfolgt ueber `az login`; in Azure wird eine Managed
Identity empfohlen. `DefaultAzureCredential` wird fuer Key Vault verwendet.
Ein OIDC-Client-Secret dient nur der Admin-Anmeldung, nicht der TSA-Signatur.
Es gehoert nicht ins Repository. Fuer Azure sind geschuetzte App-Einstellungen
oder eine Key-Vault-Referenz des Hosting-Dienstes vorzusehen.

## TSA-Zertifikat im Key Vault

1. Einen dedizierten RSA-Schluessel mit mindestens 2048 Bit, vorzugsweise 3072 Bit,
   ueber die Key-Vault-Zertifikatsfunktion erzeugen. Die Zertifikatsrichtlinie
   muss `exportable: false` setzen. Fuer externes CA-Signing einen CSR im Vault
   erstellen, an die CA uebergeben und das ausgestellte Zertifikat anschliessend
   mit der ausstehenden Anfrage zusammenfuehren. Keinen privaten Schluessel importieren.
2. Von der CA genau **eine kritische Extended-Key-Usage**
   `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`) ausstellen lassen. Keine zusaetzliche
   Server- oder Client-Authentication-EKU. `KeyUsage` muss `digitalSignature`
   erlauben; das Zertifikat darf kein CA-Zertifikat sein.
3. Ein allgemeines TLS-Zertifikat oder ein automatisch erzeugtes Vault-Zertifikat
   mit nichtkritischer EKU ist nicht geeignet. Die Anwendung weist solche
   Zertifikate zurueck. Der Test-Signer mit selbstsigniertem Zertifikat existiert
   ausschliesslich im Testprojekt und ist nicht im Server registriert.
4. Die Managed Identity braucht `certificates/get` und `keys/sign`, beispielsweise
   ueber **Key Vault Reader** und **Key Vault Crypto User**, moeglichst eng
   zugewiesen. Nicht `Key Vault Secrets User` fuer das TSA-Zertifikat vergeben.
   Die Azure-RBAC-Owner-/Contributor-Rollen ersetzen diese Datenebenenrechte nicht.
5. Aktuelle Zertifikatsversion und eigene Policy-OID konfigurieren. Die Anwendung
   prueft beim Laden, dass die angeheftete Version aktuell und die zugehoerige
   Zertifikatsrichtlinie nicht exportierbar ist.
6. Zertifikatskette und Vertrauensanker separat fuer Clients veroeffentlichen.
   Ein Zeitstempel enthaelt bei `certReq=true` das TSA-Blattzertifikat, aber nicht
   automatisch die gesamte CA-Kette.

Zertifikat und Key-ID werden pro Prozess gecacht. Fuer eine geplante Rotation:
neue Version pruefen, Versionskonfiguration aktualisieren und Instanzen kontrolliert
neu starten. Es gibt keinen stillen Wechsel auf `latest`. Bereits laufende Instanzen
verwenden bis zum Neustart ihre bisherige Version. Bei Schluesselkompromittierung
den alten Vault-Schluessel sofort deaktivieren und den Dienst stoppen; Laufzeit-
Gueltigkeit wird vor jeder Signatur, Vault-Schluesselstatus beim Signieren geprueft.
Eine unabhaengige CA-Sperrpruefung ist im Server nicht implementiert.

## Entra-Administration

1. Single-Tenant-Web-App in Microsoft Entra registrieren.
2. Redirect-URI lokal `https://localhost:7102/signin-oidc`, produktiv
   `https://DEIN-HOST/signin-oidc` konfigurieren.
3. Zwei Anwendungsrollen mit den **Werten** `Owner` und `Contributor` anlegen
   (`allowedMemberTypes: ["User"]`), aktivieren und berechtigten Benutzern/Gruppen
   ueber die Enterprise Application zuweisen. Zuweisungspflicht aktivieren.
4. Tenant-ID, Client-ID und ein geschuetztes Client-Secret bereitstellen.

Die Rollen sind **Entra-Anwendungsrollen**, keine Azure-RBAC- oder GitHub-Rollen.
Beide erlauben die Betriebsansicht und den bewussten Signatur-Funktionstest.
Die Oberflaeche bietet Zertifikatsfingerabdruck, Gueltigkeit, Konfigurationsuebersicht,
Clock-Status und Prozesszaehler. Sie bearbeitet keine Vault-Berechtigungen oder
TSA-Policy. Der Funktionstest fuehrt eine echte kostenpflichtige Signatur aus.
POST-Aktionen und Abmeldung sind durch Antiforgery-Token geschuetzt.
Admin-Cookies sind Secure und HttpOnly; es werden keine OIDC-Tokens im Cookie gespeichert.
Rollenentzug wirkt fuer bestehende Cookies spaetestens nach deren Ablauf (30 Minuten);
fuer sofortigen Entzug auch die Server-Sitzungsschluessel kontrolliert austauschen.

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
Monitoring-Agent und Zeitsynchronisationsinfrastruktur sind nicht Teil dieses Repos.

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

- Unterstuetzte Imprints: SHA-256, SHA-384, SHA-512; CMS-Signatur: RSA PKCS#1 v1.5 / SHA-256.
- Anfragen werden streng auf Version, vollstaendige Dekodierung, Hashlaenge,
  Policy und Erweiterungen geprueft. Alle unbekannten Erweiterungen werden abgelehnt,
  auch nichtkritische. Nonce und `certReq` werden beachtet.
- Protokollablehnungen sind DER-kodierte `TimeStampResp` mit Status `rejection`,
  passendem `failInfo`, ohne Token, mit HTTP 200 und `application/timestamp-reply`.
  HTTP-Erfolg bedeutet deshalb **nicht**, dass ein Zeitstempel ausgestellt wurde.
- Transportfehler: HTTP 413 fuer ueber 16 KiB, 415 fuer falschen Content-Type,
  429 bei erschoepftem Rate-Limit. Diese Antworten sind keine Zeitstempelantworten.
- `/health/live` sagt nur, dass der Prozess lebt. Fuer Betriebsbereitschaft den
  authentifizierten Funktionstest und externe Zeit-/Key-Vault-Ueberwachung nutzen.

## Tests und CI

```powershell
dotnet test TimeStamping.sln --configuration Release
dotnet publish src\TimeStamping.Server --configuration Release --output publish
```

Tests pruefen CMS/RFC-3161-Antworten unabhaengig mit den .NET-Verifizierern und OpenSSL 3,
alle angebotenen Hashalgorithmen, Nonce, `certReq`, die exakte DER-Zeitdarstellung,
ungueltige Requests, Fehlerbits, Zertifikatsregeln, Uhrzeit-Grenzwerte, HTTP-Transport,
Rate-Limit, Rollen und CSRF. Der Test-Signer ist rein lokal. Echte Key-Vault- und
Entra-Integration muessen mit dem Zielsystem vor Freigabe zusaetzlich getestet werden.

[GitHub Actions](.github/workflows/ci.yml) baut, testet und publiziert auf Linux.
Bekannte NuGet-Sicherheitswarnungen und Compilerwarnungen brechen den Build ab.
Dependabot prueft Paket- und Action-Aktualisierungen woechentlich.

## Vor einem oeffentlichen Betrieb

- HTTPS am Dienst oder am vertrauenswuerdigen Ingress erzwingen; den HTTP-Backend-Port
  nicht oeffentlich erreichbar machen. Die Anwendung selbst erzwingt keine
  Weiterleitung, damit binaere Clients nicht unbemerkt POST-Anfragen verlieren.
- Bei TLS-Terminierung korrekte, ausschliesslich fuer bekannte Proxies aktivierte
  Forwarded-Headers-Behandlung einrichten. Diese ist absichtlich nicht pauschal
  eingeschaltet. OIDC braucht extern korrekt rekonstruierte HTTPS-URLs.
- `AllowedHosts`, Entra-Konfiguration, persistente/verschluesselte ASP.NET-
  Data-Protection-Schluessel und Managed Identity fuer das konkrete Hosting einrichten.
- Key-Vault-Netzwerkzugriff, Soft Delete/Purge Protection, Zertifikatsablauf,
  Schluesselsperrung, NTP-Ausfall, Alarmierung und Wiederherstellung planen.
- Globale Edge-Rate-Limits, DDoS-Schutz und Kostenlimits ergaenzen. Das lokale
  Limit gilt pro Instanz und bietet keine vollstaendige Missbrauchsabwehr.
- Dokumente, Anfragekoerper, Hashes, Nonces und Tokens werden von dieser Anwendung
  nicht gespeichert oder geloggt. Infrastruktur-Logs, IP-Adressen und Entra-
  Anmeldeprotokolle muessen gesondert aufbewahrungsarm konfiguriert werden.
  Anonyme Nutzung bedeutet keine garantierte Unbeobachtbarkeit.
- TSA-Policy, Datenschutz, Aufbewahrung, Zertifikatsstatus, Vertrauenskette und
  etwaige regulatorische Anforderungen festlegen. Diese Implementierung ersetzt
  keine Konformitaetsbewertung, kein HSM-Audit und keinen qualifizierten Zeitstempeldienst.
- Keine Azure-Ressourcen, Kosten oder produktiven Zugangsdaten werden durch
  den Build oder diese CI automatisch angelegt.
