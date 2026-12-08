# TSA-Zertifikate mit Windows AD CS

[English](README-TSA-CERTIFICATES.md) | [**Deutsch**](readme-tsa-certificates-de.md)

Diese Anleitung erstellt ein dediziertes RFC-3161-TSA-Signaturzertifikat fuer
yeti-time-stamping mit einer vorhandenen **Windows Active Directory Certificate
Services (AD CS)** Standalone- oder Enterprise-Zertifizierungsstelle (CA).
Beide Varianten erzeugen den privaten Schluessel auf dem TSA-Host im
**Maschinenkontext** und installieren das Zertifikat in **`LocalMachine\My`**.

Dies ist keine Anleitung zur Installation einer CA. Eine Standalone-CA ist eine
AD-CS-Zertifizierungsstelle ohne Zertifikatvorlagen, kein selbstsigniertes
TSA-Zertifikat. TSA-Signaturzertifikat, HTTPS-Zertifikat und Code-Signing-Zertifikat
des Clients sind getrennte Zertifikate.

## Inhalt

1. [Zertifikatsprofil](#1-zertifikatsprofil)
2. [Vorbereitung](#2-vorbereitung)
3. [Anfrage mit Maschinenschluessel erstellen](#3-anfrage-mit-maschinenschluessel-erstellen)
4. [Standalone-CA](#4-standalone-ca)
5. [Enterprise-CA](#5-enterprise-ca)
6. [Zertifikat installieren und pruefen](#6-zertifikat-installieren-und-pruefen)
7. [Server und Schluesselrechte konfigurieren](#7-server-und-schluesselrechte-konfigurieren)
8. [Vertrauen, Erneuerung und Fehlerbehebung](#8-vertrauen-erneuerung-und-fehlerbehebung)
9. [Referenzen](#9-referenzen)

## 1. Zertifikatsprofil

Das ausgestellte Zertifikat muss die
[Zertifikatsregeln des Servers](src/Yeti.TimeStamping.Server/Signing.cs) erfuellen,
nicht nur die in einer CSR angefragten Werte.

| Eigenschaft | Erforderliches Profil |
|---|---|
| Speicher | Lokaler Computer, Eigene Zertifikate: `Cert:\LocalMachine\My` |
| Schluessel | Dedizierter RSA-Schluessel, mindestens 2048 Bit; diese Beispiele verwenden 3072 Bit |
| Provider | `Microsoft Software Key Storage Provider` (CNG), vom Installer unterstuetzt |
| Exportierbarkeit | Nicht exportierbar; kein PFX-Transfer und keine private Schluesselarchivierung in diesem Ablauf |
| Schluesselverwendung | `digitalSignature` (`0x80`) |
| Erweiterte Schluesselverwendung | Genau eine EKU-Erweiterung (`2.5.29.37`), **kritisch**, ausschliesslich mit `id-kp-timeStamping` (`1.3.6.1.5.5.7.3.8`) |
| Basiseinschraenkungen | Endzertifikat, keine CA (`CA=FALSE`) |
| Gueltigkeit | Aktuell gueltig; die CA legt den ausgestellten Gueltigkeitszeitraum fest |
| Privater Schluesselzugriff | Der Serverdienst benoetigt Zugriff, der Clock-Monitor nicht |

> [!IMPORTANT]
> Eine nichtkritische EKU oder zusaetzliche Zwecke wie Server Authentication,
> Client Authentication oder Code Signing machen das Zertifikat ungeeignet.
> Entscheidend ist die genaue RFC-3161-OID oben, nicht eine aehnlich benannte
> Microsoft-spezifische Zeitstempel-OID. Die TSA-Policy-OID in
> `Timestamping.PolicyOid` ist ein separater Wert und nicht die Time-Stamping-EKU.

## 2. Vorbereitung

- Anfrageerstellung und Zertifikatsannahme erfolgen auf dem **tatsaechlichen
  TSA-Host** in einer erhoehten Windows PowerShell 5.1 oder PowerShell 7.
- Die CA muss betriebsbereit und zur Ausstellung dieses Profils berechtigt
  sein. CA-Verwaltung und Zertifikatsfreigabe erfordern die jeweiligen
  delegierten Berechtigungen; lokale Administratorrechte auf dem TSA-Host
  verleihen diese nicht.
- Die Enterprise-Variante verwendet Domaenenregistrierung mit Zugriff auf AD DS
  und die ausstellende Enterprise-CA. Eine Vorlagenadministration bereitet eine
  dedizierte Vorlage vor.
- Verwende einen freigegebenen Antragstellernamen. `CN=Yeti TSA`,
  `ca01.example.test` und die folgenden CA-Namen sind Beispiele, keine
  ermittelten Werte der Betriebsumgebung.
- Die ausstehende Anfrage und der Maschinenschluessel bleiben bis zum Abschluss
  der Ausstellung auf dem TSA-Host. Das Kopieren der CSR zur CA uebertraegt
  keinen privaten Schluessel.

Erstelle auf dem TSA-Host ein neues Arbeitsverzeichnis:

```powershell
New-Item -ItemType Directory -Path C:\TsaEnrollment -ErrorAction Stop
Set-Location C:\TsaEnrollment
```

Existiert das Verzeichnis bereits, verwende ein neues dediziertes Verzeichnis,
statt einen frueheren Antrag zu ueberschreiben. Die folgenden Antragstellerbefehle
werden dort ausgefuehrt.

## 3. Anfrage mit Maschinenschluessel erstellen

Speichere den folgenden Text unveraendert mit einem ASCII-Texteditor als
`C:\TsaEnrollment\tsa.inf`. Passe den Subject an die freigegebene TSA-Identitaet
an. Die INF gilt fuer beide CA-Typen und enthaelt bewusst keinen Vorlagennamen.

```ini
[Version]
Signature = "$Windows NT$"

[NewRequest]
Subject = "CN=Yeti TSA"
FriendlyName = "Yeti TSA signing"
RequestType = PKCS10
MachineKeySet = TRUE
Exportable = FALSE
ExportableEncrypted = FALSE
ProviderName = "Microsoft Software Key Storage Provider"
ProviderType = 0
KeyAlgorithm = RSA
KeyLength = 3072
KeySpec = 0
KeyUsage = 0x80
KeyUsageProperty = NCRYPT_ALLOW_SIGNING_FLAG
HashAlgorithm = SHA256
SMIME = FALSE
UserProtected = FALSE
UseExistingKeySet = FALSE

[Extensions]
2.5.29.19 = "{text}CA=FALSE"
2.5.29.37 = "{text}1.3.6.1.5.5.7.3.8"
Critical = 2.5.29.37
```

Erzeuge und pruefe die Anfrage **auf dem TSA-Host**:

```powershell
certreq.exe -new -machine .\tsa.inf .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request creation failed.' }
certutil.exe -dump .\tsa.req
if ($LASTEXITCODE -ne 0) { throw 'TSA request inspection failed.' }
```

`MachineKeySet = TRUE` und `-machine` waehlen den Maschinenschluesselkontext.
`KeySpec = 0` passt zum gewaehlten CNG-Provider. `KeyUsageProperty` beschraenkt den
Schluessel auf Signaturen; die Exporteinstellungen untersagen den
Schluesselexport. `Critical = 2.5.29.37` fordert eine kritische EKU an.

Das Ergebnis ist eine PKCS-#10-CSR (`tsa.req`) und eine ausstehende Anfrage im
Maschinenkontext mit lokal gespeichertem privaten Schluessel. Die CSR enthaelt
keinen privaten Schluessel. Das TSA-Signaturzertifikat benoetigt keinen DNS-SAN
des HTTPS-Endpunkts; HTTPS verwendet ein anderes Zertifikat.

Waehle jetzt **einen** der folgenden CA-Ablaeufe. Erzeuge keinen weiteren
Schluessel, solange die urspruengliche Anfrage aussteht.

## 4. Standalone-CA

### CSR einreichen

Ersetze auf dem TSA-Host den CA-Konfigurationsnamen durch den tatsaechlichen
Wert `CAHostName\CAName`:

```powershell
$ca = 'ca01.example.test\Example Standalone Issuing CA'
certreq.exe -submit -config $ca .\tsa.req .\tsa.cer
```

Fuege **kein** `CertificateTemplate` hinzu: Standalone-CAs verwenden keine
Vorlagen. Die Standardrichtlinie haelt Antraege zunaechst ausstehend.
Notiere die **Anforderungs-ID (Request ID)** und pruefe den Status. Eine
ausstehende Antwort ist noch kein ausgestelltes Zertifikat und kann einen
Exitcode ungleich null liefern. Bei anderen Fehlern endet der Ablauf bis zur
Klaerung des Fehlers.

Bei einer Offline-CA oder fehlender CA-Verbindung wird nur `tsa.req` ueber den
freigegebenen Weg uebertragen. Die CA-Verwaltung kann sie auf einem verbundenen
Verwaltungsrechner oder ueber **Zertifizierungsstelle > Alle Aufgaben >
Neue Anforderung einreichen** uebermitteln. Nur das oeffentliche ausgestellte
Zertifikat geht an den TSA-Host zurueck; der private Schluessel bleibt dort.

### Auf der CA pruefen und ausstellen

Eine berechtigte Zertifikatsverwaltung oeffnet `certsrv.msc`, verbindet sich mit
der ausstellenden CA und sucht die notierte ID unter **Ausstehende Anforderungen**.

1. Antragsteller, freigegebenen Subject, RSA-Schluesselgroesse, reine
   Signaturverwendung, Endzertifikatsstatus und ausschliesslich kritische
   Time-Stamping-EKU pruefen.
2. Bestaetigen, dass die CA-Ausstellungsrichtlinie genau dieses Profil erlaubt.
   Angefragte CSR-Erweiterungen garantieren nicht den Inhalt des ausgestellten
   Zertifikats.
3. Die gepruefte Anfrage auswaehlen und **Alle Aufgaben > Ausstellen** ausfuehren.

Diese Anleitung erfordert weder eine CA-weite Lockerung der Richtlinien noch
eine automatische Freigabe. Entfernt oder veraendert die CA eine erforderliche
Erweiterung, muss die CA-Administration das freigegebene Ausstellungsprofil
korrigieren und einen passenden Ersatz ausstellen; die TSA-Pruefung bleibt aktiv.

### Ausgestelltes Zertifikat abholen

Verwende nach der Freigabe die tatsaechliche Request ID auf dem TSA-Host:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

Bei Offline-Registrierung wird das ausgestellte Zertifikat auf CA-Seite als
oeffentliche `.cer`-Datei abgeholt oder exportiert und nach
`C:\TsaEnrollment\tsa.cer` uebertragen. Hat die urspruengliche Einreichung
`tsa.cer` bereits ausgestellt und gespeichert, entfaellt das Abholen.
Weiter geht es mit [Installation und Pruefung](#6-zertifikat-installieren-und-pruefen).

## 5. Enterprise-CA

### Dedizierte Maschinenzertifikatvorlage vorbereiten

Eine Vorlagenadministration oeffnet `certtmpl.msc` und dupliziert eine geeignete
**Computervorlage**, beispielsweise **Computer**, statt eine integrierte Vorlage
zu bearbeiten. Fuer das Duplikat gelten die folgenden Einstellungen; die
Oberflaechenbezeichnungen haengen von der Windows-Sprache ab.

| Vorlagenbereich | Einstellungen |
|---|---|
| Kompatibilitaet | CA- und Empfaengerstufen mit CNG/KSP-Unterstuetzung, beispielsweise Windows Server 2016 und Windows 10 / Windows Server 2016, sofern alle Beteiligten sie unterstuetzen |
| Allgemein | Anzeigename `Yeti TSA Signing`; interner Vorlagenname `YetiTsaSigning`; Gueltigkeit und Erneuerungszeitraum gemaess CA-Richtlinie |
| Anforderungsverarbeitung | Zweck **Signatur**; Export und Archivierung privater Schluessel deaktiviert; keine interaktiven Schluesselabfragen fuer den Dienst |
| Kryptografie | **Schluesselspeicheranbieter / Key Storage Provider**, RSA, mindestens 3072 Bit; Provider auf **Microsoft Software Key Storage Provider** beschraenken |
| Antragstellername | **Informationen werden in der Anforderung angegeben / Supply in the request**, passend zum freigegebenen Subject in `tsa.inf` |
| Erweiterungen: Anwendungsrichtlinien | Alle geerbten Zwecke entfernen; nur **Zeitstempel / Time Stamping**, OID `1.3.6.1.5.5.7.3.8`, hinzufuegen und **Diese Erweiterung als kritisch markieren / Make this extension critical** aktivieren |
| Erweiterungen: Schluesselverwendung | Nur **Digitale Signatur**; keine Schluesselverschluesselung, Zertifikats- oder CRL-Signatur |
| Erweiterungen: Basiseinschraenkungen | Endzertifikat, keine CA |
| Ausstellungsvoraussetzungen | **Genehmigung von Zertifikatverwaltungsstelle / CA certificate manager approval** fuer kontrollierte TSA-Registrierung verlangen |
| Sicherheit | **Lesen** und **Registrieren / Enroll** nur fuer berechtigte Registrierungsidentitaeten; kein pauschales Autoenroll; die ausstellende CA behaelt **Lesen** |

Da die Vorlage einen angegebenen Subject erlaubt, bilden Registrierungsrechte
und Freigabe eine Sicherheitsgrenze. Fuer `certreq -submit` unten muss das
tatsaechlich einreichende Konto berechtigt sein. Ein Maschinenschluesselspeicher
macht dieses Konto nicht automatisch zum Computerkonto. Bei der
Computerregistrierung ueber MMC benoetigt das Computerkonto die passenden
Registrierungsrechte.

Veroeffentliche das Duplikat auf der ausstellenden CA mit `certsrv.msc`:
**Zertifikatvorlagen > Neu > Auszustellende Zertifikatvorlage > Yeti TSA Signing**.
Warte die AD-Replikation ab.

> [!IMPORTANT]
> Die Vorlage bestimmt das ausgestellte Zertifikat. Entscheidend ist die
> ausgestellte **EKU-Erweiterung `2.5.29.37`** einschliesslich Kritisch-Flag,
> nicht nur der Vorlagenname oder die separate Microsoft-Erweiterung fuer
> Anwendungsrichtlinien.

### Mit internem Vorlagennamen einreichen

Auf dem TSA-Host mit der Anfrage aus
[Abschnitt 3](#3-anfrage-mit-maschinenschluessel-erstellen):

```powershell
$ca = 'ca01.example.test\Example Enterprise Issuing CA'
certreq.exe -submit -config $ca -attrib 'CertificateTemplate:YetiTsaSigning' .\tsa.req .\tsa.cer
```

Verwende den **internen Vorlagennamen**, nicht den Anzeigenamen. Notiere die
Request ID. Bei aktivierter Verwaltungsfreigabe ist die Antwort ausstehend und
noch kein ausgestelltes Zertifikat; dieser Status kann einen Exitcode ungleich
null liefern. Andere Fehler muessen vor dem Fortfahren behoben werden.

Die berechtigte Zertifikatsverwaltung prueft die Anfrage in `certsrv.msc` unter
**Ausstehende Anforderungen** und waehlt nach Freigabe **Alle Aufgaben >
Ausstellen**. Hole sie anschliessend auf dem TSA-Host ab:

```powershell
$requestId = Read-Host 'Issued Request ID'
certreq.exe -retrieve -config $ca $requestId .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'TSA certificate retrieval failed.' }
```

Erlaubte die CA-Richtlinie bereits eine sofortige Ausstellung und wurde
`tsa.cer` gespeichert, entfaellt das Abholen. Lokale Administratorrechte allein
erfuellen weder Vorlagenregistrierungs- noch CA-Freigabeberechtigungen.

## 6. Zertifikat installieren und pruefen

Pruefe bei beiden CA-Typen zuerst das **ausgestellte** oeffentliche Zertifikat:

```powershell
certutil.exe -dump .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Issued certificate inspection failed.' }
```

Vergleiche Subject, Schluesselgroesse, EKU-Kritisch-Flag, ausschliesslich erlaubte
EKU-OID, `digitalSignature`, Endzertifikatsstatus und Gueltigkeit mit
[dem Profil](#1-zertifikatsprofil). Bei Abweichungen wird die Ausstellung
korrigiert, bevor das Zertifikat verwendet wird.

Akzeptiere es in einer erhoehten Sitzung **auf demselben TSA-Host, der die
Anfrage erzeugt hat**:

```powershell
certreq.exe -accept -machine .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Machine-context certificate installation failed.' }
certlm.msc
```

Das Zertifikat muss unter **Zertifikate (Lokaler Computer) > Eigene Zertifikate >
Zertifikate** mit zugeordnetem privaten Schluessel erscheinen. `certmgr.msc`
zeigt den aktuellen Benutzerspeicher und ist fuer diesen Ablauf nicht die
richtige Konsole. Ein reiner `.cer`-Import auf einem anderen Rechner uebertraegt
keinen privaten Schluessel.

Kopiere den SHA-1-Thumbprint aus den Details des ausgestellten Zertifikats,
ersetze den Platzhalter und pruefe den Maschinenspeicher:

```powershell
$thumbprint = ('<TSA-CERTIFICATE-THUMBPRINT>' -replace '\s', '').ToUpperInvariant()
$certificate = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumbprint" -ErrorAction Stop
$certificate | Format-List Subject, Thumbprint, NotBefore, NotAfter, HasPrivateKey
$certificate.Extensions |
    Where-Object { $_.Oid.Value -eq '2.5.29.37' } |
    Format-List Critical, EnhancedKeyUsages
```

Erwartet werden `HasPrivateKey = True`, `Critical = True` und genau eine EKU
ausschliesslich mit `1.3.6.1.5.5.7.3.8`. Der SHA-1-Thumbprint identifiziert das
Zertifikat; er waehlt nicht SHA-1 als Signaturalgorithmus.

Der paketierte [Installer](tools/Install-YetiTsa.ps1) enthaelt dieselbe
Eignungspruefung wie der Installationsablauf. Dot-Sourcing laedt seine Funktionen,
ohne eine Installation auszufuehren:

```powershell
. 'C:\Packages\yeti-time-stamping\Install-YetiTsa.ps1'
if (-not (Test-YetiCertificate -Certificate $certificate -Purpose TSA)) {
    throw 'The installed machine certificate does not meet the TSA requirements.'
}
```

Diese Hilfsfunktion validiert das Profil und die Zuordnung des privaten Schluessels,
nicht das Vertrauen in die Zertifikatskette oder den tatsaechlichen
Schluesselzugriff des Serverdienstes. Bei der Auswahl verlangt der Installer
zusaetzlich eine gueltige, im Maschinenkontext vertrauenswuerdige TSA-Kette.

## 7. Server und Schluesselrechte konfigurieren

Uebergib den geprueften TSA-Thumbprint bei einer **Neuinstallation** an den
Installer:

```powershell
Set-Location C:\Packages\yeti-time-stamping
.\Install-YetiTsa.ps1 -TsaCertificateThumbprint $thumbprint
```

Der interaktive Installer konfiguriert auch das separat erforderliche
HTTPS-Zertifikat, die Policy-OID und die Zeitquellen. Voraussetzungen und
Vorschauoptionen beschreibt die [Installationsanleitung](readme-de.md#6-installation).
Der Installer gibt der Server-Dienst-SID Zugriff auf unterstuetzte
TSA-/TLS-Schluessel; der Monitor erhaelt keinen privaten Schluesselzugriff.

Fuege bei einer **bestehenden Installation oder Zertifikatsrotation** diese
Felder in das vorhandene `Timestamping`-Objekt der bereitgestellten
Serverkonfiguration ein:

```json
{
  "CertificateThumbprint": "<TSA-CERTIFICATE-THUMBPRINT>",
  "CertificateStoreName": "My",
  "CertificateStoreLocation": "LocalMachine"
}
```

Ersetze den Platzhalter und erhalte die anderen Einstellungen einschliesslich
eigener Policy-OID und Clock-Attestation-Konfiguration. Die Quell-JSON waehlt bereits
`LocalMachine\My`; ihr leerer Thumbprint muss noch auf das ausgestellte TSA-Zertifikat zeigen.

Der Installer-Updatepfad erhaelt Konfiguration und vorhandene Schluessel-ACLs.
Er vergibt bei Rotation keine Rechte fuer einen neu ausgewaehlten Schluessel.
Bei bereits installiertem Serverdienst:

1. Oeffne `certlm.msc`, suche das TSA-Zertifikat unter **Eigene Zertifikate >
   Zertifikate** und waehle **Alle Aufgaben > Private Schluessel verwalten**.
2. Waehle den lokalen Computer als Suchpfad und erteile
   **`NT SERVICE\Yeti.TimeStamping.Server`** **Lesen** fuer diesen Schluessel.
   Erhalte notwendige vorhandene System-/Administratorrechte.
3. Weder Monitor noch `Everyone` oder das allgemeine `LocalService`-Konto
   erhalten Zugriff. Die Server-Dienst-SID muss wie bei Installerinstallation
   aktiviert sein.
4. Starte den Server nach Aenderung von Thumbprint oder Schluesselrechten neu:

   ```powershell
   Restart-Service -Name Yeti.TimeStamping.Server -ErrorAction Stop
   ```

Pruefe eine echte RFC-3161-Anfrage mit dem [Schnellstart](readme-de.md#3-schnellstart)
und lies das Windows-Ereignisprotokoll **Anwendung**. Erfolgreicher
Administratorschluesselzugriff, eine sichtbare Statusseite oder HTTP 200 allein
belegen keine Ausstellung durch den Dienst.

## 8. Vertrauen, Erneuerung und Fehlerbehebung

### Zertifikatskette und Vertrauen

Beide CA-Typen bilden eine **private PKI**, nicht automatisch oeffentliches
Vertrauen. Das verifizierte Root-CA-Zertifikat gehoert in die passenden Speicher
**Vertrauenswuerdige Stammzertifizierungsstellen**, Zwischen-CA-Zertifikate in
**Zwischenzertifizierungsstellen** auf TSA-Host und pruefenden Clients.
Auf dem TSA-Host sind die Speicher des **lokalen Computers** erforderlich, nicht
nur die des angemeldeten Administrators: Der Installer verwendet die Maschinen-Kettenpruefung.
CA-Fingerabdruecke werden ueber einen freigegebenen unabhaengigen Kanal
verifiziert. Das TSA-Endzertifikat ist kein Stammzertifikat.

Soweit die Netzwerkrichtlinie AIA-/CRL-Zugriff erlaubt, lassen sich Kette und
Sperrinformationsabruf separat pruefen:

```powershell
Set-Location C:\TsaEnrollment
certutil.exe -verify -urlfetch .\tsa.cer
if ($LASTEXITCODE -ne 0) { throw 'Certificate chain or revocation validation failed.' }
```

Der Installer prueft TSA-Kette und Sperrstatus vor Installation oder Update;
ohne zwischengespeicherte Informationen muessen CRL-/OCSP-Endpunkte erreichbar sein.
Fehler wie `UntrustedRoot`, `PartialChain`, `Revoked` oder
`RevocationStatusUnknown` schliessen einen Kandidaten auch bei explizitem Thumbprint aus.
Diese Vorpruefung fuehrt keine laufende Sperrueberwachung im Server ein.
Auch die obige Diagnose kann Zertifikatsverteilpunkte kontaktieren. Bei `certReq=true` enthalten
TSA-Antworten das TSA-Endzertifikat, nicht automatisch die gesamte CA-Kette.
Ein AD-CS-Zertifikat macht den Dienst nicht zum qualifizierten Vertrauensdienst.

### Erneuerung

Beantrage vor Ablauf einen Ersatz mit neuem Maschinenschluessel in einem neuen
Arbeitsverzeichnis. Pruefe das ausgestellte Profil, bereite den Zugriff der
Server-Dienst-SID auf den neuen Schluessel vor, aktualisiere den Thumbprint und
starte den Server neu. Oeffentliche historische Ketten bleiben gemaess Richtlinie
fuer Verifikation verfuegbar; ein nicht exportierbarer Softwareschluessel ist
weder ein HSM noch eine portable PFX-Sicherung.

### Haeufige Fehler

| Symptom | Ursache und Abhilfe |
|---|---|
| Nur in `certmgr.msc` sichtbar | Falscher Speicherkontext; Anfrage auf dem TSA-Host mit `MachineKeySet=TRUE` erzeugen und mit `-machine` akzeptieren |
| Zertifikat ohne privaten Schluessel | Falscher Host/Kontext, fehlende ausstehende Anfrage/Schluessel oder reiner oeffentlicher Import; die urspruengliche Maschinenanfrage suchen, statt einen Schluessel zu exportieren oder eine Ersatzzuordnung zu erfinden |
| EKU nichtkritisch oder mit weiteren Zwecken | CA-Profil/Vorlage korrigieren und Ersatz beantragen; Serverpruefungen nicht abschalten |
| Vorlage nicht unterstuetzt oder Zugriff verweigert | Internen Vorlagennamen, CA-Veroeffentlichung, AD-Replikation, CA-Lesezugriff und Lesen/Registrieren des tatsaechlich einreichenden Kontos pruefen |
| Anfrage bleibt ausstehend | Berechtigte Zertifikatsverwaltung muss die notierte Request ID pruefen und ausstellen |
| Administrator kann signieren, der Dienst nicht | Schluesselrecht der genauen Server-Dienst-SID und konfigurierten Thumbprint pruefen; Dienstereignisse auswerten |
| Schluesselzugriff mit anderem Provider schlaegt fehl | Automatische Installer-ACLs unterstuetzen Microsoft Software KSP und dateibasierte RSA-CSP-Schluessel, auch Microsoft-RSA-SChannel-Schluessel ueber einen CNG-Adapter. Der Schluessel muss im Maschinenkontext liegen; Administratorrechte machen aus einem Benutzerschluessel keinen Maschinenschluessel. Andere HSM-/Providerbereitstellungen benoetigen separate Rechte |
| Ketten- oder Sperrpruefung schlaegt fehl | Verifizierte Vertrauensanker, Zwischenzertifikate, Gueltigkeit und AIA-/CDP-Erreichbarkeit pruefen; Vertrauensfehler nicht umgehen |
| Installer ueberspringt ein nicht vertrauenswuerdiges TSA-Zertifikat | Gemeldeten Kettenstatus auswerten, verifizierte CA-Kette im lokalen Computerspeicher bereitstellen und bei Bedarf CRL-/OCSP-Zugriff wiederherstellen |

## 9. Referenzen

- [Microsoft: certreq- und INF-Referenz](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/certreq_1)
- [Microsoft: Zertifikate mit der Zertifikate-MMC beantragen und erneuern](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/request-renew-certificates-certificates-mmc)
- [Microsoft: Zertifikatvorlagen einer Enterprise-CA verwalten](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/manage-certificate-templates)
- [Microsoft: Ausstehende Anforderungen pruefen und ausstellen](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/review-dispose-pending-certificate-requests)
- [Microsoft: Kritische Erweiterungen aus Zertifikatvorlagen](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-wcce/5c5b630c-4da9-4f37-bf43-067e1491520e)
- [RFC 3161, Abschnitt 2.3: TSA-Schluessel und Zertifikatsanforderungen](https://www.rfc-editor.org/rfc/rfc3161#section-2.3)
- [Entwicklerhandbuch](developer.md) und [Code-Referenz](code-map.md)
